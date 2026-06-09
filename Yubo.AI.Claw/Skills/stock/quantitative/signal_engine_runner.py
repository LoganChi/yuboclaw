"""
SignalEngine 回测执行器
======================

从文件加载 SignalEngine 类，获取数据，执行回测，输出规范化产物。

用法:
    python signal_engine_runner.py \
        --config config.json \
        --signal-engine signal_engine.py \
        --output ./run_dir

config.json 格式:
    {
        "codes": ["000001.SZ"],
        "start_date": "20200101",
        "end_date": "20260101",
        "initial_cash": 1000000,
        "commission": 0.001
    }

signal_engine.py 要求:
    class SignalEngine:
        def generate(self, data_map: dict) -> dict:
            # data_map: code -> DataFrame(OHLCV)
            # return: code -> signal Series, range [-1.0, 1.0]

输出文件:
    run_dir/metrics.json  — 回测指标
    run_dir/equity.csv    — 每日净值
    run_dir/trades.csv    — 交易记录
    run_dir/run_card.json — 运行卡片
"""

import argparse
import hashlib
import importlib.util
import json
import os
import sys
import traceback
from datetime import datetime
from pathlib import Path

import numpy as np
import pandas as pd


def load_signal_engine(filepath: str):
    """从文件动态加载 SignalEngine 类。"""
    filepath = os.path.abspath(filepath)
    if not os.path.exists(filepath):
        raise FileNotFoundError(f"SignalEngine 文件不存在: {filepath}")

    # AST 语法检查
    import ast
    with open(filepath, "r", encoding="utf-8") as f:
        source = f.read()
    try:
        ast.parse(source)
    except SyntaxError as e:
        raise ValueError(f"SignalEngine 语法错误: {e}")

    # 动态加载
    spec = importlib.util.spec_from_file_location("signal_engine_module", filepath)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)

    if not hasattr(module, "SignalEngine"):
        raise ValueError("文件未定义 SignalEngine 类")

    engine_cls = module.SignalEngine
    if not hasattr(engine_cls, "generate"):
        raise ValueError("SignalEngine 类未定义 generate 方法")

    return engine_cls()


def fetch_data(codes: list, start_date: str, end_date: str) -> dict:
    """
    获取 OHLCV 数据。

    使用 data_fetcher.TushareAPI 获取 A 股日线数据。
    返回 dict: code -> DataFrame
    """
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    from data_fetcher import TushareAPI
    from config import get_config

    cfg = get_config()
    if not cfg.tushare.token:
        raise ValueError(
            "Tushare Token 未配置。"
            "请设置环境变量 TUSHARE_TOKEN 或在 config 中配置 token。"
        )

    api = TushareAPI()
    data_map = {}

    for code in codes:
        print(f"  获取数据: {code} ({start_date} ~ {end_date})")
        df = api.get_stock_daily(
            ts_code=code,
            start_date=start_date,
            end_date=end_date,
        )
        if df.empty:
            print(f"  警告: {code} 无数据")
            continue

        df = df.set_index("trade_date")
        # 统一列名为小写
        df.columns = [c.lower() for c in df.columns]
        data_map[code] = df

    return data_map


def run_backtest(
    signal_engine,
    data_map: dict,
    initial_cash: float = 1_000_000,
    commission: float = 0.001,
) -> dict:
    """
    执行回测。

    核心逻辑:
    1. 生成信号
    2. Signal shift 1 bar（防未来函数）
    3. Signal clip [-1, 1]
    4. 逐日撮合
    5. 计算 metrics
    """
    # 1. 生成信号
    print("  生成信号...")
    raw_signals = signal_engine.generate(data_map)

    # 2+3. Signal 后处理：clip + shift + 归一化
    signals = {}
    for code, sig in raw_signals.items():
        if isinstance(sig, (int, float)):
            sig = pd.Series(float(sig), index=data_map[code].index)
        sig = sig.clip(-1.0, 1.0)
        sig = sig.shift(1).fillna(0.0)  # shift 1 bar，防未来函数
        # A 股不能做空，负信号视为 0（平仓信号）
        sig = sig.clip(lower=0.0)
        signals[code] = sig

    # 4. 归一化：多标的时按绝对值归一，防止总仓位超过 100%
    all_dates_sorted = sorted(set().union(*(s.index for s in signals.values())))
    for date in all_dates_sorted:
        total_abs = sum(abs(s.get(date, 0.0)) for s in signals.values() if date in s.index)
        if total_abs > 1.0:
            scale = 1.0 / total_abs
            for code in signals:
                if date in signals[code].index:
                    signals[code].loc[date] *= scale

    # 4. 逐日撮合
    print("  执行回测...")

    # 合并所有标的的交易日期
    all_dates = sorted(set().union(*(df.index for df in data_map.values())))

    cash = initial_cash
    positions = {}  # code -> shares
    equity_curve = []
    trades = []

    for date in all_dates:
        # 当日市值 = cash + positions * 当日收盘价
        pos_value = 0.0
        for code, shares in positions.items():
            if code in data_map and date in data_map[code].index:
                price = data_map[code].loc[date, "close"]
                if not np.isnan(price):
                    pos_value += shares * price

        current_equity = cash + pos_value

        # 根据信号调仓
        for code in signals:
            if code not in data_map or date not in data_map[code].index:
                continue

            price = data_map[code].loc[date, "close"]
            if np.isnan(price) or price <= 0:
                continue

            target_signal = signals[code].get(date, 0.0) if date in signals[code].index else 0.0
            target_value = target_signal * current_equity

            current_shares = positions.get(code, 0)
            current_value = current_shares * price

            diff_value = target_value - current_value
            if abs(diff_value) < price:  # 最小交易单位
                continue

            # 买入时预留手续费预算
            if diff_value > 0:
                max_buy_value = cash / (1 + commission)
                diff_value = min(diff_value, max_buy_value)
                if diff_value < price:
                    continue

            # 交易
            trade_shares = int(diff_value / price)
            if trade_shares == 0:
                continue

            trade_value = abs(trade_shares * price)
            trade_cost = trade_value * commission

            if trade_shares > 0:  # 买入
                if cash < trade_value + trade_cost:
                    continue
                cash -= trade_value + trade_cost
                positions[code] = current_shares + trade_shares
            else:  # 卖出
                if current_shares < abs(trade_shares):
                    trade_shares = -current_shares
                    if trade_shares == 0:
                        continue
                    trade_value = abs(trade_shares * price)
                    trade_cost = trade_value * commission
                cash += trade_value - trade_cost
                positions[code] = current_shares + trade_shares

            trades.append({
                "date": date,
                "code": code,
                "action": "buy" if trade_shares > 0 else "sell",
                "shares": abs(trade_shares),
                "price": price,
                "value": trade_value,
                "commission": trade_cost,
            })

        # 记录当日净值
        pos_value = 0.0
        for code, shares in positions.items():
            if code in data_map and date in data_map[code].index:
                p = data_map[code].loc[date, "close"]
                if not np.isnan(p):
                    pos_value += shares * p

        equity_curve.append({
            "date": date,
            "equity": cash + pos_value,
        })

    # 5. 计算 metrics
    eq_df = pd.DataFrame(equity_curve).set_index("date")
    trades_df = pd.DataFrame(trades) if trades else pd.DataFrame(
        columns=["date", "code", "action", "shares", "price", "value", "commission"]
    )

    final_value = eq_df["equity"].iloc[-1] if not eq_df.empty else initial_cash
    total_return = (final_value - initial_cash) / initial_cash

    # 年化收益（用交易日，A 股一年约 242 个交易日）
    TRADING_DAYS_PER_YEAR = 242
    if len(eq_df) > 1:
        trading_days = len(eq_df)
        years = max(trading_days / TRADING_DAYS_PER_YEAR, 0.01)
        annual_return = (1 + total_return) ** (1 / years) - 1
    else:
        annual_return = 0.0

    # 最大回撤
    peak = eq_df["equity"].cummax()
    drawdown = (eq_df["equity"] - peak) / peak
    max_drawdown = drawdown.min() if not drawdown.empty else 0.0

    # 夏普比率
    if len(eq_df) > 1:
        daily_returns = eq_df["equity"].pct_change().dropna()
        sharpe = daily_returns.mean() / daily_returns.std() * np.sqrt(252) if daily_returns.std() > 0 else 0.0
    else:
        sharpe = 0.0

    # 胜率
    if not trades_df.empty:
        buy_trades = trades_df[trades_df["action"] == "buy"]
        sell_trades = trades_df[trades_df["action"] == "sell"]
        winning = 0
        total_pairs = 0
        for _, sell in sell_trades.iterrows():
            matching_buys = buy_trades[
                (buy_trades["code"] == sell["code"]) & (buy_trades["date"] <= sell["date"])
            ]
            if not matching_buys.empty:
                last_buy = matching_buys.iloc[-1]
                total_pairs += 1
                if sell["price"] > last_buy["price"]:
                    winning += 1
        win_rate = winning / total_pairs if total_pairs > 0 else 0.0
    else:
        win_rate = 0.0

    metrics = {
        "total_return": round(float(total_return), 6),
        "annual_return": round(float(annual_return), 6),
        "max_drawdown": round(float(max_drawdown), 6),
        "sharpe_ratio": round(float(sharpe), 4),
        "win_rate": round(float(win_rate), 4),
        "trade_count": len(trades),
        "initial_cash": initial_cash,
        "final_value": round(float(final_value), 2),
    }

    # Hard gates
    passed = (
        not eq_df.empty
        and len(trades) > 0
        and not eq_df["equity"].isna().any()
    )

    return {
        "metrics": metrics,
        "equity": eq_df,
        "trades": trades_df,
        "passed": passed,
    }


def write_artifacts(output_dir: str, config: dict, result: dict, engine_path: str):
    """写入规范化产物文件。"""
    out = Path(output_dir)
    out.mkdir(parents=True, exist_ok=True)

    # metrics.json
    with open(out / "metrics.json", "w", encoding="utf-8") as f:
        json.dump(result["metrics"], f, indent=2, ensure_ascii=False)

    # equity.csv
    result["equity"].to_csv(out / "equity.csv")

    # trades.csv
    result["trades"].to_csv(out / "trades.csv", index=False)

    # run_card.json
    with open(engine_path, "r", encoding="utf-8") as f:
        engine_source = f.read()

    run_card = {
        "run_id": f"run_{datetime.now().strftime('%Y%m%d_%H%M%S')}",
        "created_at": datetime.now().isoformat(),
        "strategy_path": os.path.abspath(engine_path),
        "config_hash": hashlib.sha256(
            json.dumps(config, sort_keys=True).encode()
        ).hexdigest()[:16],
        "codes": config.get("codes", []),
        "period": [config.get("start_date", ""), config.get("end_date", "")],
        "metrics": result["metrics"],
        "passed": result["passed"],
        "caveats": [],
    }

    with open(out / "run_card.json", "w", encoding="utf-8") as f:
        json.dump(run_card, f, indent=2, ensure_ascii=False)

    print(f"\n产物写入: {out.resolve()}")


def main():
    parser = argparse.ArgumentParser(description="SignalEngine 回测执行器")
    parser.add_argument("--config", required=True, help="config.json 路径")
    parser.add_argument("--signal-engine", required=True, help="signal_engine.py 路径")
    parser.add_argument("--output", default="./run_dir", help="输出目录")
    args = parser.parse_args()

    # 加载配置
    with open(args.config, "r", encoding="utf-8") as f:
        config = json.load(f)

    codes = config.get("codes", [])
    start_date = config.get("start_date", "")
    end_date = config.get("end_date", "")
    initial_cash = config.get("initial_cash", 1_000_000)
    commission = config.get("commission", 0.001)

    print(f"=== SignalEngine 回测 ===")
    print(f"标的: {codes}")
    print(f"区间: {start_date} ~ {end_date}")
    print(f"资金: {initial_cash:,.0f}")

    # 加载 SignalEngine
    print("\n[1/3] 加载 SignalEngine...")
    try:
        engine = load_signal_engine(args.signal_engine)
        print("  SignalEngine 加载成功")
    except Exception as e:
        print(f"  错误: {e}")
        traceback.print_exc()
        sys.exit(1)

    # 获取数据
    print("\n[2/3] 获取数据...")
    data_map = fetch_data(codes, start_date, end_date)
    if not data_map:
        print("  错误: 无法获取任何数据")
        sys.exit(1)
    for code, df in data_map.items():
        print(f"  {code}: {len(df)} 条记录")

    # 执行回测
    print("\n[3/3] 执行回测...")
    result = run_backtest(engine, data_map, initial_cash, commission)

    # 输出结果
    m = result["metrics"]
    print(f"\n=== 回测结果 ===")
    print(f"总收益率: {m['total_return']:.2%}")
    print(f"年化收益: {m['annual_return']:.2%}")
    print(f"最大回撤: {m['max_drawdown']:.2%}")
    print(f"夏普比率: {m['sharpe_ratio']:.4f}")
    print(f"胜率: {m['win_rate']:.2%}")
    print(f"交易次数: {m['trade_count']}")
    print(f"Hard Gates: {'PASSED' if result['passed'] else 'FAILED'}")

    # 写产物
    write_artifacts(args.output, config, result, args.signal_engine)

    sys.exit(0 if result["passed"] else 1)


if __name__ == "__main__":
    main()

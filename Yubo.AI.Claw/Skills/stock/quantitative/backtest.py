"""
策略回测框架
============

对交易策略进行历史回测，评估策略效果。
支持：
- 单股回测
- 组合回测
- 多策略对比
- 绩效指标计算
- 回测报告生成
"""

import pandas as pd
import numpy as np
from typing import Dict, List, Optional, Tuple
from datetime import datetime
from dataclasses import dataclass, field

from .data_fetcher import DataFetcher
from .strategies import BaseStrategy, Signal, StrategyResult, get_strategy
from .risk_manager import Portfolio, RiskManager
from .indicators import compute_all_indicators
from .config import get_config, BacktestConfig

import logging

logger = logging.getLogger(__name__)


@dataclass
class BacktestResult:
    """回测结果"""
    strategy_name: str = ""
    start_date: str = ""
    end_date: str = ""
    initial_capital: float = 0
    final_value: float = 0
    total_return: float = 0.0
    annual_return: float = 0.0
    max_drawdown: float = 0.0
    sharpe_ratio: float = 0.0
    win_rate: float = 0.0
    profit_loss_ratio: float = 0.0
    trade_count: int = 0
    avg_holding_days: float = 0.0
    trades: List[Dict] = field(default_factory=list)
    daily_values: List[Dict] = field(default_factory=list)
    benchmark_return: float = 0.0
    alpha: float = 0.0

    def summary(self) -> str:
        lines = [
            f"========== 回测报告 ==========",
            f"策略: {self.strategy_name}",
            f"区间: {self.start_date} ~ {self.end_date}",
            f"初始资金: {self.initial_capital:,.0f}",
            f"最终资金: {self.final_value:,.0f}",
            f"总收益率: {self.total_return:.2%}",
            f"年化收益率: {self.annual_return:.2%}",
            f"最大回撤: {self.max_drawdown:.2%}",
            f"夏普比率: {self.sharpe_ratio:.2f}",
            f"胜率: {self.win_rate:.2%}",
            f"盈亏比: {self.profit_loss_ratio:.2f}",
            f"交易次数: {self.trade_count}",
            f"平均持仓天数: {self.avg_holding_days:.1f}",
            f"基准收益: {self.benchmark_return:.2%}",
            f"Alpha: {self.alpha:.2%}",
            f"================================",
        ]
        return "\n".join(lines)

    def to_dict(self) -> Dict:
        return {
            "strategy_name": self.strategy_name,
            "start_date": self.start_date,
            "end_date": self.end_date,
            "initial_capital": self.initial_capital,
            "final_value": self.final_value,
            "total_return": self.total_return,
            "annual_return": self.annual_return,
            "max_drawdown": self.max_drawdown,
            "sharpe_ratio": self.sharpe_ratio,
            "win_rate": self.win_rate,
            "profit_loss_ratio": self.profit_loss_ratio,
            "trade_count": self.trade_count,
            "benchmark_return": self.benchmark_return,
            "alpha": self.alpha,
        }


class Backtester:
    """
    回测引擎

    支持单只股票的完整历史回测
    """

    def __init__(self, config: BacktestConfig = None,
                 fetcher: DataFetcher = None):
        self.config = config or get_config().backtest
        self.fetcher = fetcher or DataFetcher()

    def run(self, strategy: BaseStrategy,
            ts_code: str,
            start_date: str = "",
            end_date: str = "",
            benchmark: str = "") -> BacktestResult:
        """
        执行单股回测

        Args:
            strategy: 策略实例
            ts_code: 股票代码
            start_date: 开始日期 YYYYMMDD
            end_date: 结束日期 YYYYMMDD
            benchmark: 基准指数代码

        Returns:
            BacktestResult
        """
        benchmark = benchmark or self.config.benchmark

        # 获取数据
        df = self.fetcher.get_stock_data(ts_code, days=500)
        if df.empty:
            return BacktestResult(strategy_name=strategy.name)

        # 日期过滤
        if start_date:
            df = df[df["trade_date"] >= pd.Timestamp(start_date)]
        if end_date:
            df = df[df["trade_date"] <= pd.Timestamp(end_date)]

        if len(df) < 60:
            logger.warning(f"数据不足: {len(df)} 行")
            return BacktestResult(strategy_name=strategy.name)

        # 初始化
        portfolio = Portfolio(self.config.initial_capital)
        risk_mgr = RiskManager()

        daily_values = []
        trades = []
        position_entry_date = None

        # 逐日回测
        for i in range(60, len(df)):
            window = df.iloc[:i + 1].copy()
            window = compute_all_indicators(window)

            current = df.iloc[i]
            date_str = current["trade_date"].strftime("%Y-%m-%d")
            price = current["close"]

            # 更新持仓价格
            portfolio.update_prices({ts_code: price})

            # 生成信号
            result = strategy.generate_signal(window)

            # 执行交易逻辑
            if ts_code in portfolio.positions:
                # 持仓状态 - 检查是否卖出
                should_sell, reason, action = risk_mgr.check_sell(
                    portfolio, ts_code, price
                )

                # 策略信号卖出
                if result.signal in (Signal.SELL, Signal.STRONG_SELL):
                    should_sell = True
                    reason = f"策略信号: {result.signal.value}"
                    action = "策略卖出"

                if should_sell:
                    profit = portfolio.remove_position(ts_code, price, reason)
                    if profit is not None:
                        hold_days = (
                            pd.Timestamp(date_str) - pd.Timestamp(position_entry_date)
                        ).days if position_entry_date else 0
                        trades.append({
                            "code": ts_code,
                            "buy_date": position_entry_date,
                            "sell_date": date_str,
                            "buy_price": trades[-1]["buy_price"] if trades else 0,
                            "sell_price": price,
                            "profit": profit,
                            "hold_days": hold_days,
                            "reason": reason,
                        })

                    if profit and profit < 0:
                        risk_mgr.consecutive_losses += 1
                    else:
                        risk_mgr.consecutive_losses = 0

            else:
                # 空仓状态 - 检查是否买入
                if result.signal in (Signal.BUY, Signal.STRONG_BUY):
                    # 计算买入量
                    shares = risk_mgr.suggest_position_size(
                        portfolio, price, result.score
                    )
                    shares = max(shares, 100)  # 最少一手

                    allowed, reason = risk_mgr.check_buy(
                        portfolio, ts_code, price, shares
                    )

                    if allowed and shares * price <= portfolio.cash:
                        if portfolio.add_position(ts_code, "", shares, price):
                            # 设置止损止盈
                            pos = portfolio.positions[ts_code]
                            if "atr" in window.columns:
                                pos.stop_loss_price = risk_mgr.calculate_stop_loss(
                                    price, window["atr"].iloc[-1]
                                )
                            else:
                                pos.stop_loss_price = risk_mgr.calculate_stop_loss(price)
                            pos.take_profit_price = risk_mgr.calculate_take_profit(
                                price, stop_loss_price=pos.stop_loss_price
                            )
                            position_entry_date = date_str

            # 记录每日价值
            risk_mgr.update_drawdown(portfolio.total_value)
            daily_values.append({
                "date": date_str,
                "total_value": portfolio.total_value,
                "cash": portfolio.cash,
                "position_value": portfolio.position_value,
                "position_ratio": portfolio.position_ratio,
                "signal": result.signal.value,
                "score": result.score,
            })

        # 计算绩效指标
        result = self._calculate_metrics(
            strategy.name, df, daily_values, trades, benchmark
        )

        return result

    def _calculate_metrics(self, strategy_name: str,
                            df: pd.DataFrame,
                            daily_values: List[Dict],
                            trades: List[Dict],
                            benchmark_code: str) -> BacktestResult:
        """计算回测绩效指标"""
        if not daily_values:
            return BacktestResult(strategy_name=strategy_name)

        dv = pd.DataFrame(daily_values)

        # 基础指标
        initial = self.config.initial_capital
        final = dv["total_value"].iloc[-1]
        total_return = (final - initial) / initial

        # 年化收益
        days = len(dv)
        years = days / 252
        annual_return = (1 + total_return) ** (1 / max(years, 0.01)) - 1 if years > 0 else 0

        # 最大回撤
        peak = dv["total_value"].expanding().max()
        drawdown = (dv["total_value"] - peak) / peak
        max_dd = drawdown.min()

        # 夏普比率（假设无风险利率 3%）
        daily_returns = dv["total_value"].pct_change().dropna()
        if len(daily_returns) > 0 and daily_returns.std() > 0:
            sharpe = (daily_returns.mean() - 0.03 / 252) / daily_returns.std() * np.sqrt(252)
        else:
            sharpe = 0

        # 胜率
        if trades:
            wins = [t for t in trades if t.get("profit", 0) > 0]
            losses = [t for t in trades if t.get("profit", 0) <= 0]
            win_rate = len(wins) / len(trades) if trades else 0

            avg_win = np.mean([t["profit"] for t in wins]) if wins else 0
            avg_loss = abs(np.mean([t["profit"] for t in losses])) if losses else 1
            pl_ratio = avg_win / avg_loss if avg_loss > 0 else 0

            avg_hold = np.mean([t.get("hold_days", 0) for t in trades])
        else:
            win_rate = 0
            pl_ratio = 0
            avg_hold = 0

        # 基准收益
        benchmark_return = 0.0
        try:
            bench_df = self.fetcher.get_market_data(benchmark_code, days=len(df) + 30)
            if not bench_df.empty:
                start_idx = bench_df[bench_df["trade_date"] >= df["trade_date"].iloc[0]]
                end_idx = bench_df[bench_df["trade_date"] <= df["trade_date"].iloc[-1]]
                if not start_idx.empty and not end_idx.empty:
                    b_start = start_idx.iloc[0]["close"]
                    b_end = end_idx.iloc[-1]["close"]
                    benchmark_return = (b_end - b_start) / b_start
        except Exception:
            pass

        alpha = total_return - benchmark_return

        return BacktestResult(
            strategy_name=strategy_name,
            start_date=dv["date"].iloc[0],
            end_date=dv["date"].iloc[-1],
            initial_capital=initial,
            final_value=final,
            total_return=total_return,
            annual_return=annual_return,
            max_drawdown=max_dd,
            sharpe_ratio=sharpe,
            win_rate=win_rate,
            profit_loss_ratio=pl_ratio,
            trade_count=len(trades),
            avg_holding_days=avg_hold,
            trades=trades,
            daily_values=daily_values,
            benchmark_return=benchmark_return,
            alpha=alpha,
        )

    def compare_strategies(self, strategies: List[BaseStrategy],
                            ts_code: str,
                            start_date: str = "",
                            end_date: str = "") -> pd.DataFrame:
        """
        多策略对比回测

        Returns:
            对比结果 DataFrame
        """
        results = []
        for strategy in strategies:
            bt_result = self.run(strategy, ts_code, start_date, end_date)
            results.append(bt_result.to_dict())

        return pd.DataFrame(results)


class MultiStockBacktester:
    """多股回测"""

    def __init__(self, config: BacktestConfig = None,
                 fetcher: DataFetcher = None):
        self.config = config or get_config().backtest
        self.fetcher = fetcher or DataFetcher()
        self.backtester = Backtester(self.config, self.fetcher)

    def run(self, strategy: BaseStrategy,
            ts_codes: List[str],
            start_date: str = "",
            end_date: str = "") -> Dict[str, BacktestResult]:
        """
        多股回测

        Returns:
            {ts_code: BacktestResult}
        """
        results = {}
        for code in ts_codes:
            try:
                result = self.backtester.run(strategy, code, start_date, end_date)
                results[code] = result
                logger.info(f"{code}: 收益 {result.total_return:.2%}, "
                            f"回撤 {result.max_drawdown:.2%}, "
                            f"夏普 {result.sharpe_ratio:.2f}")
            except Exception as e:
                logger.error(f"{code} 回测失败: {e}")

        return results

    def summary(self, results: Dict[str, BacktestResult]) -> str:
        """汇总报告"""
        if not results:
            return "无回测结果"

        total_returns = [r.total_return for r in results.values()]
        avg_return = np.mean(total_returns)
        win_rate = sum(1 for r in total_returns if r > 0) / len(total_returns)
        avg_sharpe = np.mean([r.sharpe_ratio for r in results.values()])
        avg_drawdown = np.mean([r.max_drawdown for r in results.values()])

        lines = [
            "========== 多股回测汇总 ==========",
            f"策略: {list(results.values())[0].strategy_name}",
            f"股票数: {len(results)}",
            f"平均收益: {avg_return:.2%}",
            f"盈利股票占比: {win_rate:.2%}",
            f"平均夏普: {avg_sharpe:.2f}",
            f"平均最大回撤: {avg_drawdown:.2%}",
            "---",
        ]

        # 按收益排序
        sorted_results = sorted(results.items(), key=lambda x: x[1].total_return,
                                reverse=True)
        for code, r in sorted_results:
            lines.append(f"  {code}: 收益 {r.total_return:.2%}, "
                         f"回撤 {r.max_drawdown:.2%}, "
                         f"夏普 {r.sharpe_ratio:.2f}")

        lines.append("=" * 40)
        return "\n".join(lines)

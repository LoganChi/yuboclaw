"""
智能量化交易系统 - 主入口
==========================

使用方法:
1. 命令行运行:
   python main.py --token YOUR_TUSHARE_TOKEN --mode screen
   python main.py --token YOUR_TUSHARE_TOKEN --mode analyze --code 600519.SH
   python main.py --token YOUR_TUSHARE_TOKEN --mode market
   python main.py --token YOUR_TUSHARE_TOKEN --mode full
   python main.py --token YOUR_TUSHARE_TOKEN --mode backtest --code 600519.SH

2. 作为模块导入:
   from quantitative import QuantEngine
   engine = QuantEngine(token="YOUR_TOKEN")
   report = engine.run_full_analysis()

环境变量:
   TUSHARE_TOKEN: Tushare Pro API Token
"""

import sys
import argparse
import json
import logging
from datetime import datetime

from .quant_engine import QuantEngine
from .config import init_config


def setup_logging(level: str = "INFO"):
    """配置日志"""
    logging.basicConfig(
        level=getattr(logging, level.upper()),
        format="%(asctime)s [%(levelname)s] %(name)s: %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )


def cmd_market(engine: QuantEngine, args):
    """大盘分析"""
    print("\n📊 正在分析大盘走势...\n")

    overview = engine.get_market_overview()

    print(f"{'=' * 50}")
    print(f"  大盘综合分析")
    print(f"  {datetime.now().strftime('%Y-%m-%d %H:%M')}")
    print(f"{'=' * 50}")
    print(f"  综合评分: {overview.get('composite_score', 'N/A')}")
    print(f"  市场趋势: {overview.get('trend', 'N/A')}")
    print(f"  市场阶段: {overview.get('phase', 'N/A')}")
    print(f"  市场热度: {overview.get('market_heat', 'N/A')}")
    print(f"  操作建议: {overview.get('action', 'N/A')}")
    print(f"  建议仓位: {overview.get('position_advice', 'N/A')}")
    print()

    # 指数详情
    details = overview.get("index_details", {})
    if details:
        print(f"{'─' * 50}")
        print("  主要指数:")
        for name, info in details.items():
            if isinstance(info, dict) and "error" not in info:
                pct = info.get("pct_chg", 0)
                arrow = "🔴" if pct < 0 else "🟢" if pct > 0 else "⚪"
                print(f"    {arrow} {name}: {info.get('close', 'N/A')} "
                      f"({'+'if pct >= 0 else ''}{pct:.2f}%) "
                      f"[趋势: {info.get('trend', 'N/A')}]")
        print()

    # 交易建议
    should = engine.should_trade()
    print(f"{'─' * 50}")
    if should["should_trade"]:
        print(f"  ✅ 建议: 可以交易 (置信度: {should['confidence']})")
    else:
        print(f"  ⚠️ 建议: 谨慎交易或观望")
    print(f"{'=' * 50}")


def cmd_analyze(engine: QuantEngine, args):
    """个股分析"""
    code = args.code
    if not code:
        print("错误: 请指定股票代码 (--code)")
        return

    # 自动转换代码格式
    if "." not in code:
        from .data_fetcher import TushareAPI
        code = TushareAPI.code_to_tushare(code)

    print(f"\n🔍 正在分析 {code}...\n")

    result = engine.analyze_stock(code)

    if "error" in result:
        print(f"  ❌ {result['error']}")
        return

    signal = result["signal"]
    tech = result.get("technical", {})
    fund = result.get("fundamental", {})

    print(f"{'=' * 50}")
    print(f"  {result['ts_code']} 分析报告")
    print(f"  日期: {result['date']}")
    print(f"{'=' * 50}")
    print(f"  收盘价: {result['close']:.2f}")
    print(f"  涨跌幅: {'+'if result['pct_chg'] >= 0 else ''}{result['pct_chg']:.2f}%")
    print()

    # 策略信号
    print(f"{'─' * 50}")
    print(f"  📈 策略信号: {signal['signal']}")
    print(f"  综合评分: {signal['score']:.1f}/100")
    print(f"  分析依据: {signal['reason'][:200]}")
    print()

    # 技术指标
    print(f"{'─' * 50}")
    print("  📊 技术指标:")
    print(f"    MA5={tech.get('ma5', 'N/A')}  MA20={tech.get('ma20', 'N/A')}  MA60={tech.get('ma60', 'N/A')}")
    print(f"    MACD: DIF={tech.get('macd_dif', 'N/A')}  DEA={tech.get('macd_dea', 'N/A')}  HIST={tech.get('macd_hist', 'N/A')}")
    print(f"    RSI: RSI6={tech.get('rsi6', 'N/A')}  RSI12={tech.get('rsi12', 'N/A')}")
    print(f"    KDJ: K={tech.get('k', 'N/A')}  D={tech.get('d', 'N/A')}  J={tech.get('j', 'N/A')}")
    print(f"    布林带: 上={tech.get('boll_upper', 'N/A')}  中={tech.get('boll_mid', 'N/A')}  下={tech.get('boll_lower', 'N/A')}")
    print(f"    ATR={tech.get('atr', 'N/A')}  量比={tech.get('vol_ratio', 'N/A')}")
    print()

    # 基本面
    if fund:
        print(f"{'─' * 50}")
        print("  📋 基本面:")
        print(f"    PE(TTM): {fund.get('pe_ttm', 'N/A')}")
        print(f"    PB: {fund.get('pb', 'N/A')}")
        print(f"    总市值: {fund.get('total_mv', 'N/A')} 亿")
        print(f"    流通市值: {fund.get('circ_mv', 'N/A')} 亿")
        print(f"    换手率: {fund.get('turnover_rate', 'N/A')}%")
        print()

    # 信号检测
    signals = result.get("signals", [])
    if signals:
        print(f"{'─' * 50}")
        print("  🚦 检测信号:")
        for s in signals:
            print(f"    • {s}")
        print()

    # 大盘环境
    mkt = result.get("market_context", {})
    print(f"{'─' * 50}")
    print(f"  大盘环境: {mkt.get('trend', 'N/A')} (评分: {mkt.get('score', 'N/A')})")

    print(f"{'=' * 50}")
    print("  ⚠️ 以上分析仅供参考，不构成投资建议")
    print(f"{'=' * 50}")


def cmd_screen(engine: QuantEngine, args):
    """智能选股"""
    mode = args.screen_mode or "auto"
    top_n = args.top_n or 20

    print(f"\n🎯 智能选股 (模式: {mode}, 数量: {top_n})...\n")

    df = engine.screen_stocks(mode=mode, top_n=top_n)

    if df.empty:
        print("  ❌ 未筛选到符合条件的股票")
        return

    print(f"{'=' * 70}")
    print(f"  选股结果 (共 {len(df)} 只)")
    print(f"{'=' * 70}")

    # 显示关键列
    display_cols = []
    for col in ["ts_code", "name", "close", "pct_chg", "total_score",
                "momentum_score", "value_score", "technical_score"]:
        if col in df.columns:
            display_cols.append(col)

    if display_cols:
        print(df[display_cols].to_string(index=False))
    else:
        print(df.to_string(index=False))

    print(f"\n{'=' * 70}")
    print("  ⚠️ 以上筛选结果仅供参考，不构成投资建议")
    print(f"{'=' * 70}")


def cmd_full(engine: QuantEngine, args):
    """完整分析流程"""
    top_n = args.top_n or 20

    print("\n🚀 执行完整量化分析流程...\n")

    report = engine.run_full_analysis(top_n=top_n)

    # 输出格式化报告
    text = engine.format_report(report)
    print(text)

    # 可选保存 JSON
    if args.output:
        with open(args.output, "w", encoding="utf-8") as f:
            json.dump(report, f, ensure_ascii=False, indent=2, default=str)
        print(f"\n📁 报告已保存到: {args.output}")


def cmd_backtest(engine: QuantEngine, args):
    """策略回测"""
    code = args.code or "000001.SH"
    strategy = args.strategy or "market_linked"

    if "." not in code:
        from .data_fetcher import TushareAPI
        code = TushareAPI.code_to_tushare(code)

    print(f"\n📈 策略回测: {strategy} @ {code}\n")

    result = engine.backtest(strategy, code, args.start_date, args.end_date)
    print(result.summary())


def main():
    parser = argparse.ArgumentParser(
        description="智能量化交易系统 - 基于大盘走势的智能选股",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="""
示例:
  # 大盘分析
  python -m quantitative.main --token YOUR_TOKEN --mode market

  # 个股分析
  python -m quantitative.main --token YOUR_TOKEN --mode analyze --code 600519

  # 智能选股
  python -m quantitative.main --token YOUR_TOKEN --mode screen --top_n 20

  # 完整分析（大盘+选股+策略+风控）
  python -m quantitative.main --token YOUR_TOKEN --mode full --output report.json

  # 策略回测
  python -m quantitative.main --token YOUR_TOKEN --mode backtest --code 600519 --strategy macd
        """
    )

    parser.add_argument("--token", type=str, default="",
                        help="Tushare Pro API Token")
    parser.add_argument("--mode", type=str, default="full",
                        choices=["market", "analyze", "screen", "full", "backtest"],
                        help="运行模式")
    parser.add_argument("--code", type=str, default="",
                        help="股票代码 (analyze/backtest 模式)")
    parser.add_argument("--strategy", type=str, default="market_linked",
                        help="策略名称 (backtest 模式)")
    parser.add_argument("--screen_mode", type=str, default="auto",
                        choices=["auto", "conservative", "balanced", "aggressive"],
                        help="选股模式")
    parser.add_argument("--top_n", type=int, default=20,
                        help="返回数量")
    parser.add_argument("--output", type=str, default="",
                        help="输出文件路径 (JSON)")
    parser.add_argument("--start_date", type=str, default="",
                        help="回测开始日期 (YYYYMMDD)")
    parser.add_argument("--end_date", type=str, default="",
                        help="回测结束日期 (YYYYMMDD)")
    parser.add_argument("--log_level", type=str, default="INFO",
                        help="日志级别")

    args = parser.parse_args()

    # 设置日志
    setup_logging(args.log_level)

    # 获取 token
    import os
    token = args.token or os.environ.get("TUSHARE_TOKEN", "")

    if not token:
        print("⚠️  未设置 Tushare Token!")
        print("   请通过 --token 参数或 TUSHARE_TOKEN 环境变量设置")
        print("   申请地址: https://tushare.pro/register")
        print()
        print("   部分功能（如实时行情）不需要 Token，仍可使用。")
        print()

    # 初始化引擎
    engine = QuantEngine(token=token)

    # 执行
    cmd_map = {
        "market": cmd_market,
        "analyze": cmd_analyze,
        "screen": cmd_screen,
        "full": cmd_full,
        "backtest": cmd_backtest,
    }

    cmd_func = cmd_map.get(args.mode)
    if cmd_func:
        cmd_func(engine, args)
    else:
        parser.print_help()


if __name__ == "__main__":
    main()

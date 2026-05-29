"""
量化系统全面功能测试脚本
========================

使用提供的 Tushare Token 测试所有核心模块的功能。
运行方式: cd D:\Job\self\Yubo.AI.Claw\Yubo.AI.Claw\Skills\stock && python -u quantitative\test_all.py
"""

import sys
import os
import logging
import traceback
import time
import json

# 设置 Python 路径
project_dir = os.path.dirname(os.path.abspath(__file__))
parent_dir = os.path.dirname(project_dir)
if parent_dir not in sys.path:
    sys.path.insert(0, parent_dir)

# 配置日志
logging.basicConfig(
    level=logging.INFO,
    format="%(asctime)s [%(levelname)s] %(name)s: %(message)s"
)
logger = logging.getLogger("test_all")

# Tushare Token
TUSHARE_TOKEN = "2876ea85cb005fb5fa17c809a98174f2d5aae8b1f830110a5ead6211"

# 测试结果收集
results = []

def record(module: str, test_name: str, passed: bool, detail: str = ""):
    status = "✅ PASS" if passed else "❌ FAIL"
    results.append({
        "module": module,
        "test": test_name,
        "passed": passed,
        "detail": detail
    })
    print(f"{status} [{module}] {test_name}: {detail}", flush=True)


def test_01_config():
    """测试1: 配置模块"""
    print("\n" + "="*60)
    print("TEST 1: 配置模块 (config)")
    print("="*60)

    try:
        from quantitative.config import (
            SystemConfig, TushareConfig, MarketConfig, ScreenerConfig,
            StrategyConfig, RiskConfig, BacktestConfig,
            get_config, init_config, set_config
        )
        record("config", "import", True, "所有配置类导入成功")
    except Exception as e:
        record("config", "import", False, str(e))
        return False

    # 初始化配置
    try:
        init_config(TUSHARE_TOKEN)
        cfg = get_config()
        assert cfg.tushare.token == TUSHARE_TOKEN, "Token 设置不正确"
        record("config", "init_config", True, f"Token 设置成功")
    except Exception as e:
        record("config", "init_config", False, str(e))
        return False

    # 验证配置结构
    try:
        cfg = get_config()
        assert isinstance(cfg.tushare, TushareConfig)
        assert isinstance(cfg.market, MarketConfig)
        assert isinstance(cfg.screener, ScreenerConfig)
        assert isinstance(cfg.strategy, StrategyConfig)
        assert isinstance(cfg.risk, RiskConfig)
        assert isinstance(cfg.backtest, BacktestConfig)
        record("config", "config_structure", True, "所有配置子模块结构正确")
    except Exception as e:
        record("config", "config_structure", False, str(e))

    # 验证市场指数代码
    try:
        cfg = get_config()
        assert "上证指数" in cfg.market.index_codes
        assert cfg.market.index_codes["上证指数"] == "000001.SH"
        record("config", "market_codes", True, f"市场指数代码: {list(cfg.market.index_codes.keys())}")
    except Exception as e:
        record("config", "market_codes", False, str(e))

    return True


def test_02_tushare_api():
    """测试2: TushareAPI 数据获取"""
    print("\n" + "="*60)
    print("TEST 2: TushareAPI (data_fetcher)")
    print("="*60)

    try:
        from quantitative.data_fetcher import TushareAPI
        api = TushareAPI(TUSHARE_TOKEN)
        record("data_fetcher", "TushareAPI_init", True, "API 初始化成功")
    except Exception as e:
        record("data_fetcher", "TushareAPI_init", False, str(e))
        return False

    # 测试获取指数日线
    try:
        df = api.get_index_daily("000001.SH", start_date="20250101", end_date="20250601")
        if df.empty:
            record("data_fetcher", "index_daily", False, "返回空数据")
        else:
            record("data_fetcher", "index_daily", True,
                   f"获取上证指数日线 {len(df)} 条, 列: {list(df.columns)}")
            print(f"   最新数据: date={df.iloc[-1]['trade_date']}, close={df.iloc[-1]['close']}")
    except Exception as e:
        record("data_fetcher", "index_daily", False, str(e))
        traceback.print_exc()

    # 测试获取个股日线
    try:
        df = api.get_stock_daily(ts_code="600519.SH", start_date="20250101", end_date="20250601")
        if df.empty:
            record("data_fetcher", "stock_daily", False, "返回空数据")
        else:
            record("data_fetcher", "stock_daily", True,
                   f"获取贵州茅台日线 {len(df)} 条")
    except Exception as e:
        record("data_fetcher", "stock_daily", False, str(e))
        traceback.print_exc()

    # 测试获取每日指标
    try:
        df = api.get_daily_basic(ts_code="600519.SH", start_date="20250501", end_date="20250601")
        if df.empty:
            record("data_fetcher", "daily_basic", False, "返回空数据")
        else:
            record("data_fetcher", "daily_basic", True,
                   f"获取每日指标 {len(df)} 条")
    except Exception as e:
        record("data_fetcher", "daily_basic", False, str(e))
        traceback.print_exc()

    # 测试获取股票列表
    try:
        df = api.get_stock_basic()
        if df.empty:
            record("data_fetcher", "stock_basic", False, "返回空数据")
        else:
            record("data_fetcher", "stock_basic", True,
                   f"获取股票列表 {len(df)} 只")
    except Exception as e:
        record("data_fetcher", "stock_basic", False, str(e))
        traceback.print_exc()

    # 测试交易日历
    try:
        df = api.get_trade_cal(start_date="20250101", end_date="20250601")
        if df.empty:
            record("data_fetcher", "trade_cal", False, "返回空数据")
        else:
            record("data_fetcher", "trade_cal", True,
                   f"获取交易日历 {len(df)} 个交易日")
    except Exception as e:
        record("data_fetcher", "trade_cal", False, str(e))
        traceback.print_exc()

    # 测试代码转换
    try:
        assert TushareAPI.code_to_tushare("600519") == "600519.SH"
        assert TushareAPI.code_to_tushare("000001") == "000001.SZ"
        assert TushareAPI.code_to_tencent("600519") == "sh600519"
        record("data_fetcher", "code_convert", True, "代码格式转换正确")
    except Exception as e:
        record("data_fetcher", "code_convert", False, str(e))

    return True


def test_03_data_fetcher():
    """测试3: DataFetcher 统一接口"""
    print("\n" + "="*60)
    print("TEST 3: DataFetcher 统一接口")
    print("="*60)

    try:
        from quantitative.data_fetcher import DataFetcher
        fetcher = DataFetcher(TUSHARE_TOKEN)
        record("data_fetcher", "DataFetcher_init", True, "DataFetcher 初始化成功")
    except Exception as e:
        record("data_fetcher", "DataFetcher_init", False, str(e))
        return False

    # 获取大盘数据
    try:
        df = fetcher.get_market_data("000001.SH", days=120)
        if df.empty:
            record("data_fetcher", "get_market_data", False, "返回空数据")
        else:
            record("data_fetcher", "get_market_data", True,
                   f"获取上证指数 {len(df)} 条数据")
    except Exception as e:
        record("data_fetcher", "get_market_data", False, str(e))
        traceback.print_exc()

    # 获取个股数据
    try:
        df = fetcher.get_stock_data("600519.SH", days=120)
        if df.empty:
            record("data_fetcher", "get_stock_data", False, "返回空数据")
        else:
            record("data_fetcher", "get_stock_data", True,
                   f"获取贵州茅台 {len(df)} 条数据")
    except Exception as e:
        record("data_fetcher", "get_stock_data", False, str(e))
        traceback.print_exc()

    return True


def test_04_indicators():
    """测试4: 技术指标计算"""
    print("\n" + "="*60)
    print("TEST 4: 技术指标计算 (indicators)")
    print("="*60)

    try:
        from quantitative.indicators import (
            ma, ema, sma, multiple_ma, macd, rsi, kdj, boll,
            obv, volume_ratio, atr, momentum, compute_all_indicators,
            is_golden_cross, is_death_cross, is_macd_golden,
            is_rsi_oversold, is_volume_breakout, is_price_above_ma
        )
        record("indicators", "import", True, "所有指标函数导入成功")
    except Exception as e:
        record("indicators", "import", False, str(e))
        return False

    # 获取真实数据
    try:
        from quantitative.data_fetcher import DataFetcher
        fetcher = DataFetcher(TUSHARE_TOKEN)
        df = fetcher.get_stock_data("600519.SH", days=300)
        if df.empty:
            record("indicators", "data_prep", False, "无法获取测试数据")
            return False
        record("indicators", "data_prep", True, f"获取 {len(df)} 条测试数据")
    except Exception as e:
        record("indicators", "data_prep", False, str(e))
        return False

    # 测试 compute_all_indicators
    try:
        df_ind = compute_all_indicators(df)
        expected_cols = ["ma5", "ma10", "ma20", "ma60", "macd_dif", "macd_dea",
                         "rsi6", "rsi12", "k", "d", "j", "boll_upper", "boll_mid",
                         "boll_lower", "obv", "vol_ratio", "atr", "mom_5", "pct_chg"]
        missing = [c for c in expected_cols if c not in df_ind.columns]
        if missing:
            record("indicators", "compute_all", False, f"缺少列: {missing}")
        else:
            latest = df_ind.iloc[-1]
            record("indicators", "compute_all", True,
                   f"所有指标计算成功, 共 {len(df_ind.columns)} 列, "
                   f"MA5={latest['ma5']:.2f}, MACD_DIF={latest['macd_dif']:.3f}, "
                   f"RSI6={latest['rsi6']:.1f}")
    except Exception as e:
        record("indicators", "compute_all", False, str(e))
        traceback.print_exc()

    # 测试金叉死叉
    try:
        golden = is_golden_cross(df_ind, "ma5", "ma20")
        death = is_death_cross(df_ind, "ma5", "ma20")
        record("indicators", "cross_signals", True,
               f"金叉信号数: {golden.sum()}, 死叉信号数: {death.sum()}")
    except Exception as e:
        record("indicators", "cross_signals", False, str(e))

    return True


def test_05_market_analyzer():
    """测试5: 大盘分析模块"""
    print("\n" + "="*60)
    print("TEST 5: 大盘分析模块 (market_analyzer)")
    print("="*60)

    try:
        from quantitative.market_analyzer import (
            MarketAnalyzer, MarketTrend, MarketPhase
        )
        from quantitative.data_fetcher import DataFetcher
        fetcher = DataFetcher(TUSHARE_TOKEN)
        analyzer = MarketAnalyzer(fetcher)
        record("market_analyzer", "init", True, "MarketAnalyzer 初始化成功")
    except Exception as e:
        record("market_analyzer", "init", False, str(e))
        traceback.print_exc()
        return False

    # 分析单个指数
    try:
        result = analyzer.analyze_index("000001.SH", days=250)
        if "error" in result:
            record("market_analyzer", "analyze_index", False, result["error"])
        else:
            record("market_analyzer", "analyze_index", True,
                   f"上证指数分析: close={result.get('close', 'N/A')}, "
                   f"trend={result.get('trend', 'N/A')}")
            print(f"   MA排列: {result.get('ma_analysis', {}).get('arrangement', 'N/A')}")
            print(f"   MACD评分: {result.get('macd_analysis', {}).get('score', 'N/A')}")
            print(f"   趋势: {result.get('trend', 'N/A')}")
    except Exception as e:
        record("market_analyzer", "analyze_index", False, str(e))
        traceback.print_exc()

    # 市场全景
    try:
        overview = analyzer.get_market_overview()
        record("market_analyzer", "market_overview", True,
               f"综合评分: {overview.get('composite_score', 'N/A')}, "
               f"趋势: {overview.get('trend', 'N/A')}")
    except Exception as e:
        record("market_analyzer", "market_overview", False, str(e))
        traceback.print_exc()

    # 是否应交易
    try:
        should = analyzer.should_trade()
        record("market_analyzer", "should_trade", True,
               f"score={should.get('score', 'N/A')}, "
               f"action={should.get('action', 'N/A')}")
    except Exception as e:
        record("market_analyzer", "should_trade", False, str(e))
        traceback.print_exc()

    return True


def test_06_strategies():
    """测试6: 策略模块"""
    print("\n" + "="*60)
    print("TEST 6: 策略模块 (strategies)")
    print("="*60)

    try:
        from quantitative.strategies import (
            Signal, StrategyResult, BaseStrategy,
            MACrossStrategy, MACDStrategy, MomentumStrategy,
            BreakoutStrategy, MarketLinkedStrategy,
            CompositeStrategy, get_strategy, list_strategies
        )
        record("strategies", "import", True, "所有策略类导入成功")
    except Exception as e:
        record("strategies", "import", False, str(e))
        traceback.print_exc()
        return False

    # 获取真实数据
    try:
        from quantitative.data_fetcher import DataFetcher
        from quantitative.indicators import compute_all_indicators
        fetcher = DataFetcher(TUSHARE_TOKEN)
        df = fetcher.get_stock_data("600519.SH", days=250)
        if df.empty:
            record("strategies", "data_prep", False, "无法获取测试数据")
            return False
        record("strategies", "data_prep", True, f"准备 {len(df)} 条数据")
    except Exception as e:
        record("strategies", "data_prep", False, str(e))
        return False

    # 测试各策略 (注意: MarketLinkedStrategy 和 CompositeStrategy 不需要 market_context)
    strategy_tests = [
        ("MA均线交叉", MACrossStrategy()),
        ("MACD策略", MACDStrategy()),
        ("动量策略", MomentumStrategy()),
        ("突破策略", BreakoutStrategy()),
        ("组合策略", CompositeStrategy()),
    ]

    for name, strategy in strategy_tests:
        try:
            result = strategy.generate_signal(df)
            record("strategies", f"strategy_{strategy.name}", True,
                   f"{name}: signal={result.signal.value}, "
                   f"score={result.score:.1f}, reason={result.reason[:60]}")
        except Exception as e:
            record("strategies", f"strategy_{strategy.name}", False,
                   f"{name}: {str(e)}")
            traceback.print_exc()

    # MarketLinkedStrategy 单独测试 (会尝试获取大盘数据)
    try:
        from quantitative.data_fetcher import DataFetcher
        mls = MarketLinkedStrategy(DataFetcher(TUSHARE_TOKEN))
        result = mls.generate_signal(df)
        record("strategies", "strategy_market_linked", True,
               f"大盘联动策略: signal={result.signal.value}, "
               f"score={result.score:.1f}")
    except Exception as e:
        record("strategies", "strategy_market_linked", False, str(e))
        traceback.print_exc()

    # 测试 list_strategies
    try:
        strats = list_strategies()
        record("strategies", "list_strategies", True,
               f"可用策略: {[s['name'] for s in strats]}")
    except Exception as e:
        record("strategies", "list_strategies", False, str(e))

    return True


def test_07_risk_manager():
    """测试7: 风控模块"""
    print("\n" + "="*60)
    print("TEST 7: 风控模块 (risk_manager)")
    print("="*60)

    try:
        from quantitative.risk_manager import Portfolio, RiskManager, Position, TradeRecord
        record("risk_manager", "import", True, "导入成功")
    except Exception as e:
        record("risk_manager", "import", False, str(e))
        return False

    # 测试 Portfolio
    try:
        portfolio = Portfolio(1_000_000)
        assert portfolio.total_value == 1_000_000
        assert portfolio.cash == 1_000_000
        record("risk_manager", "portfolio_init", True,
               f"初始资金: {portfolio.total_value:,.0f}")
    except Exception as e:
        record("risk_manager", "portfolio_init", False, str(e))
        return False

    # 测试买入
    try:
        success = portfolio.add_position("600519.SH", "贵州茅台", 100, 1800.0, "白酒")
        assert success
        assert portfolio.position_value > 0
        record("risk_manager", "buy_stock", True,
               f"买入成功, 持仓市值: {portfolio.position_value:,.0f}, "
               f"现金: {portfolio.cash:,.0f}")
    except Exception as e:
        record("risk_manager", "buy_stock", False, str(e))

    # 测试更新价格
    try:
        portfolio.update_prices({"600519.SH": 1850.0})
        pos = portfolio.positions["600519.SH"]
        record("risk_manager", "update_price", True,
               f"更新后价格: {pos.current_price}, 盈亏: {pos.profit_pct:.2f}%")
    except Exception as e:
        record("risk_manager", "update_price", False, str(e))

    # 测试卖出
    try:
        profit = portfolio.remove_position("600519.SH", 1850.0, "止盈")
        assert profit is not None
        record("risk_manager", "sell_stock", True,
               f"卖出成功, 盈亏: {profit:,.0f}")
    except Exception as e:
        record("risk_manager", "sell_stock", False, str(e))

    # 测试 RiskManager
    try:
        rm = RiskManager()
        record("risk_manager", "risk_mgr_init", True, "RiskManager 初始化成功")
    except Exception as e:
        record("risk_manager", "risk_mgr_init", False, str(e))

    return True


def test_08_quant_engine():
    """测试8: 量化引擎核心"""
    print("\n" + "="*60)
    print("TEST 8: 量化引擎核心 (quant_engine)")
    print("="*60)

    try:
        from quantitative.quant_engine import QuantEngine
        engine = QuantEngine(token=TUSHARE_TOKEN)
        record("quant_engine", "init", True,
               f"QuantEngine 初始化成功, token={engine._initialized}")
    except Exception as e:
        record("quant_engine", "init", False, str(e))
        traceback.print_exc()
        return False

    # 分析大盘
    try:
        result = engine.analyze_market("000001.SH")
        if "error" in result:
            record("quant_engine", "analyze_market", False, result["error"])
        else:
            record("quant_engine", "analyze_market", True,
                   f"close={result.get('close', 'N/A')}, "
                   f"trend={result.get('trend', 'N/A')}")
    except Exception as e:
        record("quant_engine", "analyze_market", False, str(e))
        traceback.print_exc()

    # 分析个股
    try:
        result = engine.analyze_stock("600519.SH", strategy_name="ma_cross")
        if "error" in result:
            record("quant_engine", "analyze_stock", False, result["error"])
        else:
            signal = result.get("signal", {})
            record("quant_engine", "analyze_stock", True,
                   f"贵州茅台分析: signal={signal.get('signal', 'N/A')}, "
                   f"score={signal.get('score', 'N/A')}")
    except Exception as e:
        record("quant_engine", "analyze_stock", False, str(e))
        traceback.print_exc()

    return True


def test_09_backtest():
    """测试9: 回测模块"""
    print("\n" + "="*60)
    print("TEST 9: 回测模块 (backtest)")
    print("="*60)

    try:
        from quantitative.backtest import Backtester, BacktestResult
        from quantitative.data_fetcher import DataFetcher
        from quantitative.strategies import MACrossStrategy
        fetcher = DataFetcher(TUSHARE_TOKEN)
        backtester = Backtester(fetcher=fetcher)
        record("backtest", "init", True, "Backtester 初始化成功")
    except Exception as e:
        record("backtest", "init", False, str(e))
        traceback.print_exc()
        return False

    # 运行简单回测
    try:
        strategy = MACrossStrategy()
        result = backtester.run(
            strategy=strategy,
            ts_code="600519.SH",
            start_date="20240101",
            end_date="20250601"
        )
        record("backtest", "run_backtest", True,
               f"总收益: {result.total_return:.2%}, "
               f"最大回撤: {result.max_drawdown:.2%}, "
               f"交易次数: {result.trade_count}")
        print(f"\n{result.summary()}")
    except Exception as e:
        record("backtest", "run_backtest", False, str(e))
        traceback.print_exc()

    return True


def test_10_stock_screener():
    """测试10: 股票筛选模块"""
    print("\n" + "="*60)
    print("TEST 10: 股票筛选模块 (stock_screener)")
    print("="*60)

    try:
        from quantitative.stock_screener import StockScreener, ScreenMode
        from quantitative.data_fetcher import DataFetcher
        fetcher = DataFetcher(TUSHARE_TOKEN)
        screener = StockScreener(fetcher)
        record("stock_screener", "init", True, "StockScreener 初始化成功")
    except Exception as e:
        record("stock_screener", "init", False, str(e))
        traceback.print_exc()
        return False

    # 测试技术面筛选
    try:
        test_codes = ["600519.SH", "000858.SZ", "601318.SH", "000001.SZ", "600036.SH"]
        result = screener.screen_by_technical(test_codes, top_n=5)
        if result.empty:
            record("stock_screener", "screen_technical", False, "返回空结果")
        else:
            record("stock_screener", "screen_technical", True,
                   f"筛选出 {len(result)} 只股票, 列: {list(result.columns)}")
    except Exception as e:
        record("stock_screener", "screen_technical", False, str(e))
        traceback.print_exc()

    return True


if __name__ == "__main__":
    print("=" * 60)
    print("  量化交易系统 全面功能测试")
    print(f"  Tushare Token: {TUSHARE_TOKEN[:10]}...")
    print(f"  Python: {sys.executable}")
    print(f"  工作目录: {os.getcwd()}")
    print("=" * 60)

    start_time = time.time()

    # 运行所有测试
    test_01_config()
    test_02_tushare_api()
    test_03_data_fetcher()
    test_04_indicators()
    test_05_market_analyzer()
    test_06_strategies()
    test_07_risk_manager()
    test_08_quant_engine()
    test_09_backtest()
    test_10_stock_screener()

    elapsed = time.time() - start_time

    # 汇总结果
    print("\n" + "=" * 60)
    print("  测试结果汇总")
    print("=" * 60)

    total = len(results)
    passed = sum(1 for r in results if r["passed"])
    failed = total - passed

    print(f"\n总测试数: {total}")
    print(f"通过: {passed}")
    print(f"失败: {failed}")
    print(f"耗时: {elapsed:.1f} 秒")

    if failed > 0:
        print("\n❌ 失败的测试:")
        for r in results:
            if not r["passed"]:
                print(f"  - [{r['module']}] {r['test']}: {r['detail']}")

    # 保存结果到文件
    report_path = os.path.join(project_dir, "test_report.json")
    with open(report_path, "w", encoding="utf-8") as f:
        json.dump({
            "total": total,
            "passed": passed,
            "failed": failed,
            "elapsed_seconds": round(elapsed, 1),
            "results": results
        }, f, ensure_ascii=False, indent=2)
    print(f"\n测试报告已保存到: {report_path}")

    print("\n" + "=" * 60)
    if failed == 0:
        print("🎉 所有测试通过！系统功能正常运行。")
    else:
        print(f"⚠️  有 {failed} 个测试失败，请检查上述错误。")
    print("=" * 60)

    sys.exit(0 if failed == 0 else 1)

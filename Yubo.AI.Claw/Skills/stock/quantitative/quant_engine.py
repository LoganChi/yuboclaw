"""
量化引擎核心
============

整合所有模块的统一入口，提供完整的量化分析和选股流程。

核心工作流:
1. 初始化系统 → 配置 + 数据源
2. 分析大盘 → 趋势判断 + 环境评估
3. 筛选股票 → 多条件筛选 + 排序
4. 策略评分 → 技术面 + 基本面 + 大盘联动
5. 风控审核 → 仓位 + 止损止盈
6. 生成报告 → 综合分析结果
"""

import pandas as pd
import numpy as np
from typing import Dict, List, Optional, Tuple
from datetime import datetime

from .config import SystemConfig, get_config, init_config
from .data_fetcher import DataFetcher, TushareAPI
from .indicators import compute_all_indicators
from .market_analyzer import MarketAnalyzer, MarketTrend
from .stock_screener import StockScreener, ScreenMode
from .strategies import (
    BaseStrategy, MarketLinkedStrategy, MACrossStrategy,
    MACDStrategy, MomentumStrategy, BreakoutStrategy,
    CompositeStrategy, Signal, get_strategy, list_strategies
)
from .risk_manager import Portfolio, RiskManager
from .backtest import Backtester, BacktestResult

import logging

logger = logging.getLogger(__name__)


class QuantEngine:
    """
    量化引擎 - 智能选股系统核心

    一站式量化分析入口，整合大盘分析、股票筛选、
    策略评估、风控管理。
    """

    def __init__(self, token: str = "", config: SystemConfig = None):
        """
        初始化量化引擎

        Args:
            token: Tushare API Token
            config: 系统配置（可选）
        """
        # 初始化配置
        if config:
            from .config import set_config
            set_config(config)
        elif token:
            init_config(token)

        self.config = get_config()
        self.fetcher = DataFetcher(token)
        self.market_analyzer = MarketAnalyzer(self.fetcher)
        self.screener = StockScreener(self.fetcher)
        self.risk_manager = RiskManager()
        self.portfolio = Portfolio(self.config.backtest.initial_capital)

        self._initialized = bool(self.config.tushare.token)
        if not self._initialized:
            logger.warning("Tushare Token 未设置，部分功能受限")

    # ==================== 大盘分析 ====================

    def analyze_market(self, index_code: str = "000001.SH") -> Dict:
        """
        分析大盘走势

        Args:
            index_code: 指数代码 (默认上证指数)

        Returns:
            大盘分析结果
        """
        return self.market_analyzer.analyze_index(index_code)

    def get_market_overview(self) -> Dict:
        """
        市场全景分析

        Returns:
            包含多指数分析、综合评分、操作建议
        """
        return self.market_analyzer.get_market_overview()

    def should_trade(self) -> Dict:
        """
        当前是否适合交易

        Returns:
            交易建议
        """
        return self.market_analyzer.should_trade()

    # ==================== 股票筛选 ====================

    def screen_stocks(self, mode: str = "auto",
                      top_n: int = 20) -> pd.DataFrame:
        """
        智能选股

        Args:
            mode: 筛选模式 "auto"/"conservative"/"balanced"/"aggressive"
            top_n: 返回数量

        Returns:
            筛选结果 DataFrame
        """
        mode_map = {
            "auto": None,
            "conservative": ScreenMode.CONSERVATIVE,
            "balanced": ScreenMode.BALANCED,
            "aggressive": ScreenMode.AGGRESSIVE,
        }
        screen_mode = mode_map.get(mode, None)
        return self.screener.screen(mode=screen_mode, top_n=top_n)

    def screen_by_technical(self, ts_codes: List[str],
                             top_n: int = 20) -> pd.DataFrame:
        """
        技术面深度筛选

        Args:
            ts_codes: 股票代码列表
            top_n: 返回数量

        Returns:
            技术面评分排序结果
        """
        return self.screener.screen_by_technical(ts_codes, top_n=top_n)

    # ==================== 策略分析 ====================

    def analyze_stock(self, ts_code: str,
                      strategy_name: str = "market_linked") -> Dict:
        """
        分析单只股票

        Args:
            ts_code: 股票代码
            strategy_name: 策略名称

        Returns:
            综合分析结果
        """
        # 获取数据
        df = self.fetcher.get_stock_data(ts_code, days=250)
        if df.empty:
            return {"error": f"无法获取 {ts_code} 数据"}

        df = compute_all_indicators(df)

        # 大盘环境
        try:
            market_ctx = self.get_market_overview()
        except Exception:
            market_ctx = {"trend": "未知", "composite_score": 50}

        # 策略分析
        strategy = get_strategy(strategy_name)
        signal = strategy.generate_signal(df, market_ctx)

        # 最新行情
        latest = df.iloc[-1]
        prev = df.iloc[-2] if len(df) > 1 else latest

        result = {
            "ts_code": ts_code,
            "date": latest["trade_date"].strftime("%Y-%m-%d"),
            "close": latest["close"],
            "pct_chg": round(latest.get("pct_chg", 0), 2),
            "signal": signal.to_dict(),
            "market_context": {
                "trend": market_ctx.get("trend", "未知"),
                "score": market_ctx.get("composite_score", 50),
            },
            "technical": {
                "ma5": round(latest.get("ma5", 0), 2),
                "ma10": round(latest.get("ma10", 0), 2),
                "ma20": round(latest.get("ma20", 0), 2),
                "ma60": round(latest.get("ma60", 0), 2),
                "macd_dif": round(latest.get("macd_dif", 0), 3),
                "macd_dea": round(latest.get("macd_dea", 0), 3),
                "macd_hist": round(latest.get("macd_hist", 0), 3),
                "rsi6": round(latest.get("rsi6", 0), 1),
                "rsi12": round(latest.get("rsi12", 0), 1),
                "k": round(latest.get("k", 0), 1),
                "d": round(latest.get("d", 0), 1),
                "j": round(latest.get("j", 0), 1),
                "boll_upper": round(latest.get("boll_upper", 0), 2),
                "boll_mid": round(latest.get("boll_mid", 0), 2),
                "boll_lower": round(latest.get("boll_lower", 0), 2),
                "atr": round(latest.get("atr", 0), 2),
                "vol_ratio": round(latest.get("vol_ratio", 0), 2),
            },
            "signals": self._detect_signals(df),
        }

        # 基本面数据
        basic = self.fetcher.get_all_today_basic()
        if not basic.empty:
            stock_basic = basic[basic["ts_code"] == ts_code]
            if not stock_basic.empty:
                b = stock_basic.iloc[0]
                result["fundamental"] = {
                    "pe_ttm": round(b.get("pe_ttm", 0), 1),
                    "pb": round(b.get("pb", 0), 2),
                    "total_mv": round(b.get("total_mv", 0), 1),
                    "circ_mv": round(b.get("circ_mv", 0), 1),
                    "turnover_rate": round(b.get("turnover_rate", 0), 2),
                    "volume_ratio": round(b.get("volume_ratio", 0), 2),
                }

        return result

    def _detect_signals(self, df: pd.DataFrame) -> List[str]:
        """检测技术信号"""
        signals = []
        latest = df.iloc[-1]

        # 均线信号
        for fast, slow in [("ma5", "ma20"), ("ma10", "ma30"), ("ma20", "ma60")]:
            if fast in df.columns and slow in df.columns:
                prev = df.iloc[-2]
                if prev[fast] <= prev[slow] and latest[fast] > latest[slow]:
                    signals.append(f"{fast}/{slow} 金叉")
                elif prev[fast] >= prev[slow] and latest[fast] < latest[slow]:
                    signals.append(f"{fast}/{slow} 死叉")

        # MACD 信号
        if "macd_dif" in df.columns:
            if latest["macd_dif"] > latest["macd_dea"] and latest["macd_dif"] < 0:
                signals.append("MACD 零轴下金叉")
            elif latest["macd_dif"] > 0:
                signals.append("MACD 零轴上方")

        # RSI 信号
        if "rsi6" in df.columns:
            rsi = latest["rsi6"]
            if rsi < 20:
                signals.append("RSI 极度超卖")
            elif rsi < 30:
                signals.append("RSI 超卖")
            elif rsi > 80:
                signals.append("RSI 极度超买")
            elif rsi > 70:
                signals.append("RSI 超买")

        # 量价信号
        if "vol_ratio" in df.columns:
            if latest["vol_ratio"] > 2:
                signals.append(f"显著放量 (量比{latest['vol_ratio']:.1f})")

        return signals

    # ==================== 完整选股流程 ====================

    def run_full_analysis(self, top_n: int = 20) -> Dict:
        """
        执行完整选股流程

        1. 分析大盘环境
        2. 筛选候选股
        3. 策略评估
        4. 风控审核
        5. 生成报告

        Returns:
            完整分析报告
        """
        report = {
            "generated_at": datetime.now().strftime("%Y-%m-%d %H:%M:%S"),
            "step1_market": {},
            "step2_screen": {},
            "step3_strategy": [],
            "step4_risk": {},
            "step5_recommendation": [],
        }

        # Step 1: 大盘分析
        logger.info("Step 1: 分析大盘走势...")
        try:
            market = self.get_market_overview()
            report["step1_market"] = market
        except Exception as e:
            logger.error(f"大盘分析失败: {e}")
            report["step1_market"] = {"error": str(e)}
            market = {"composite_score": 50, "trend": "未知"}

        # Step 2: 股票筛选
        logger.info("Step 2: 筛选候选股票...")
        try:
            screened = self.screen_stocks(mode="auto", top_n=top_n * 3)
            report["step2_screen"] = {
                "count": len(screened),
                "top_stocks": screened.head(10).to_dict("records") if not screened.empty else [],
            }
        except Exception as e:
            logger.error(f"股票筛选失败: {e}")
            screened = pd.DataFrame()
            report["step2_screen"] = {"error": str(e), "count": 0}

        # Step 3: 策略评估
        logger.info("Step 3: 策略评估...")
        recommendations = []

        if not screened.empty:
            # 取前 top_n 做深度分析
            codes = screened["ts_code"].head(top_n).tolist() if "ts_code" in screened.columns else []

            for code in codes:
                try:
                    analysis = self.analyze_stock(code, "market_linked")
                    if "error" not in analysis:
                        report["step3_strategy"].append(analysis)

                        # Step 4: 风控过滤
                        if analysis["signal"]["score"] >= 60:
                            recommendations.append({
                                "ts_code": code,
                                "signal": analysis["signal"]["signal"],
                                "score": analysis["signal"]["score"],
                                "reason": analysis["signal"]["reason"],
                                "close": analysis["close"],
                                "pct_chg": analysis["pct_chg"],
                            })
                except Exception as e:
                    logger.debug(f"分析 {code} 失败: {e}")

        # Step 5: 排序输出
        recommendations.sort(key=lambda x: x["score"], reverse=True)
        report["step5_recommendation"] = recommendations[:10]

        # 风控建议
        market_score = market.get("composite_score", 50)
        report["step4_risk"] = {
            "max_position": f"{min(90, market_score)}%",
            "stop_loss": f"{self.config.risk.daily_stop_loss:.0%}",
            "max_holdings": self.config.risk.max_holdings,
        }

        return report

    # ==================== 回测 ====================

    def backtest(self, strategy_name: str = "market_linked",
                 ts_code: str = "000001.SH",
                 start_date: str = "",
                 end_date: str = "") -> BacktestResult:
        """
        策略回测

        Args:
            strategy_name: 策略名
            ts_code: 股票代码
            start_date: 开始日期
            end_date: 结束日期

        Returns:
            BacktestResult
        """
        strategy = get_strategy(strategy_name)
        bt = Backtester(fetcher=self.fetcher)
        return bt.run(strategy, ts_code, start_date, end_date)

    # ==================== 便捷方法 ====================

    @staticmethod
    def list_strategies() -> List[Dict]:
        """列出所有可用策略"""
        return list_strategies()

    def get_stock_data(self, ts_code: str, days: int = 120) -> pd.DataFrame:
        """获取股票历史数据"""
        return self.fetcher.get_stock_data(ts_code, days)

    def get_realtime_quote(self, symbols: List[str]) -> pd.DataFrame:
        """获取实时行情"""
        return self.fetcher.api.get_stock_realtime(symbols)

    def format_report(self, report: Dict) -> str:
        """格式化报告为可读文本"""
        lines = []
        lines.append("=" * 60)
        lines.append("   智能量化选股报告")
        lines.append(f"   生成时间: {report.get('generated_at', '')}")
        lines.append("=" * 60)

        # 大盘分析
        mkt = report.get("step1_market", {})
        lines.append("\n📊 大盘分析")
        lines.append("-" * 40)
        lines.append(f"  综合评分: {mkt.get('composite_score', 'N/A')}")
        lines.append(f"  市场趋势: {mkt.get('trend', 'N/A')}")
        lines.append(f"  市场阶段: {mkt.get('phase', 'N/A')}")
        lines.append(f"  操作建议: {mkt.get('action', 'N/A')}")
        lines.append(f"  建议仓位: {mkt.get('position_advice', 'N/A')}")
        lines.append(f"  市场热度: {mkt.get('market_heat', 'N/A')}")

        # 指数详情
        details = mkt.get("index_details", {})
        if details:
            lines.append("\n  主要指数:")
            for name, info in details.items():
                if isinstance(info, dict) and "error" not in info:
                    lines.append(
                        f"    {name}: {info.get('close', 'N/A')} "
                        f"({'+'if info.get('pct_chg', 0) >= 0 else ''}"
                        f"{info.get('pct_chg', 'N/A')}%)"
                    )

        # 推荐股票
        recs = report.get("step5_recommendation", [])
        lines.append(f"\n🏆 推荐股票 (共 {len(recs)} 只)")
        lines.append("-" * 40)
        for i, rec in enumerate(recs, 1):
            lines.append(
                f"  {i}. {rec['ts_code']} | "
                f"信号: {rec['signal']} | "
                f"评分: {rec['score']:.0f} | "
                f"价格: {rec['close']:.2f} | "
                f"涨跌: {rec['pct_chg']:.2f}%"
            )

        # 风控建议
        risk = report.get("step4_risk", {})
        lines.append("\n🛡️ 风控建议")
        lines.append("-" * 40)
        lines.append(f"  最大仓位: {risk.get('max_position', 'N/A')}")
        lines.append(f"  止损线: {risk.get('stop_loss', 'N/A')}")
        lines.append(f"  最大持仓数: {risk.get('max_holdings', 'N/A')}")

        lines.append("\n" + "=" * 60)
        lines.append("⚠️ 以上分析仅供参考，不构成投资建议")
        lines.append("=" * 60)

        return "\n".join(lines)

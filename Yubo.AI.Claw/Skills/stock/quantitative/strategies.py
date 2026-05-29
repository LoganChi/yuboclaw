"""
交易策略模块
============

内置多种经典量化交易策略：
- 均线策略 (MA Cross)
- 动量策略 (Momentum)
- 突破策略 (Breakout)
- 均值回归策略 (Mean Reversion)
- 多因子策略 (Multi-Factor)
- 大盘联动策略 (Market-Linked) - 核心策略

每个策略统一接口，方便组合和回测。
"""

import pandas as pd
import numpy as np
from typing import Dict, List, Optional, Tuple
from abc import ABC, abstractmethod
from enum import Enum

from .data_fetcher import DataFetcher
from .indicators import (
    compute_all_indicators, ma, ema, is_golden_cross, is_death_cross,
    is_macd_golden, is_rsi_oversold, is_volume_breakout, is_price_above_ma
)
from .market_analyzer import MarketAnalyzer, MarketTrend
from .config import get_config

import logging

logger = logging.getLogger(__name__)


class Signal(Enum):
    """交易信号"""
    STRONG_BUY = "强烈买入"
    BUY = "买入"
    HOLD = "持有"
    SELL = "卖出"
    STRONG_SELL = "强烈卖出"


class StrategyResult:
    """策略结果"""

    def __init__(self, signal: Signal, score: float = 50.0,
                 reason: str = "", details: Dict = None):
        self.signal = signal
        self.score = score  # 0-100, 越高越看多
        self.reason = reason
        self.details = details or {}

    def to_dict(self) -> Dict:
        return {
            "signal": self.signal.value,
            "score": round(self.score, 1),
            "reason": self.reason,
            "details": self.details,
        }

    def __repr__(self):
        return f"StrategyResult({self.signal.value}, score={self.score:.1f}, {self.reason})"


class BaseStrategy(ABC):
    """策略基类"""

    name: str = "base"
    description: str = ""

    @abstractmethod
    def generate_signal(self, df: pd.DataFrame,
                        market_context: Dict = None) -> StrategyResult:
        """
        生成交易信号

        Args:
            df: 股票历史数据（已计算指标）
            market_context: 大盘环境信息

        Returns:
            StrategyResult
        """
        pass

    def prepare_data(self, df: pd.DataFrame) -> pd.DataFrame:
        """准备数据（计算指标）"""
        return compute_all_indicators(df)

    def score_to_signal(self, score: float) -> Signal:
        """评分转信号"""
        if score >= 80:
            return Signal.STRONG_BUY
        elif score >= 65:
            return Signal.BUY
        elif score >= 40:
            return Signal.HOLD
        elif score >= 25:
            return Signal.SELL
        else:
            return Signal.STRONG_SELL


class MACrossStrategy(BaseStrategy):
    """
    均线交叉策略

    通过短期和长期均线的交叉关系判断买卖点。
    经典的 金叉/死叉 策略。
    """

    name = "ma_cross"
    description = "均线交叉策略（金叉买入，死叉卖出）"

    def __init__(self, fast: int = 5, slow: int = 20,
                 volume_confirm: bool = True):
        self.fast = fast
        self.slow = slow
        self.volume_confirm = volume_confirm

    def generate_signal(self, df: pd.DataFrame,
                        market_context: Dict = None) -> StrategyResult:
        if len(df) < self.slow + 5:
            return StrategyResult(Signal.HOLD, 50, "数据不足")

        df = self.prepare_data(df)
        latest = df.iloc[-1]
        prev = df.iloc[-2]

        fast_col = f"ma{self.fast}"
        slow_col = f"ma{self.slow}"

        score = 50
        reasons = []

        # 金叉/死叉判断
        if fast_col in df.columns and slow_col in df.columns:
            fast_ma = latest[fast_col]
            slow_ma = latest[slow_col]
            prev_fast = prev[fast_col]
            prev_slow = prev[slow_col]

            # 当前金叉
            if prev_fast <= prev_slow and fast_ma > slow_ma:
                score += 30
                reasons.append(f"MA{self.fast}/MA{self.slow} 金叉")
            # 当前死叉
            elif prev_fast >= prev_slow and fast_ma < slow_ma:
                score -= 30
                reasons.append(f"MA{self.fast}/MA{self.slow} 死叉")
            # 短期在上
            elif fast_ma > slow_ma:
                score += 15
                reasons.append(f"MA{self.fast} 在 MA{self.slow} 上方")
            # 短期在下
            else:
                score -= 10
                reasons.append(f"MA{self.fast} 在 MA{self.slow} 下方")

            # 价格与均线距离
            price_pct = (latest["close"] - fast_ma) / fast_ma * 100
            if abs(price_pct) > 5:
                score -= abs(price_pct)
                reasons.append(f"价格偏离均线 {price_pct:.1f}%")

        # 量价确认
        if self.volume_confirm and "vol_ratio" in df.columns:
            vol_r = latest["vol_ratio"]
            if vol_r > 1.5 and latest["pct_chg"] > 0:
                score += 10
                reasons.append("放量上涨确认")
            elif vol_r < 0.5:
                score -= 5
                reasons.append("缩量")

        # MA60 趋势
        if "ma60" in df.columns:
            if latest["close"] > latest["ma60"]:
                score += 10
                reasons.append("价格在 MA60 上方")
            else:
                score -= 10
                reasons.append("价格在 MA60 下方")

        score = max(0, min(100, score))
        signal = self.score_to_signal(score)
        reason = "; ".join(reasons) if reasons else "无明显信号"

        return StrategyResult(signal, score, reason)


class MACDStrategy(BaseStrategy):
    """
    MACD 策略

    利用 MACD 的 DIF、DEA 和柱状图判断趋势
    """

    name = "macd"
    description = "MACD 趋势策略"

    def generate_signal(self, df: pd.DataFrame,
                        market_context: Dict = None) -> StrategyResult:
        if len(df) < 35:
            return StrategyResult(Signal.HOLD, 50, "数据不足")

        df = self.prepare_data(df)
        latest = df.iloc[-1]
        prev = df.iloc[-2]

        score = 50
        reasons = []

        if "macd_dif" not in df.columns:
            return StrategyResult(Signal.HOLD, 50, "MACD 指标计算失败")

        dif = latest["macd_dif"]
        dea = latest["macd_dea"]
        hist = latest["macd_hist"]
        prev_dif = prev["macd_dif"]
        prev_dea = prev["macd_dea"]
        prev_hist = prev["macd_hist"]

        # MACD 金叉/死叉
        if prev_dif <= prev_dea and dif > dea:
            score += 30
            reasons.append("MACD 金叉")
        elif prev_dif >= prev_dea and dif < dea:
            score -= 30
            reasons.append("MACD 死叉")

        # DIF 位置
        if dif > 0:
            score += 15
            reasons.append("DIF > 0（多头市场）")
        else:
            score -= 10
            reasons.append("DIF < 0（空头市场）")

        # 柱状图趋势
        if hist > prev_hist and hist > 0:
            score += 15
            reasons.append("红柱放大")
        elif hist < prev_hist and hist < 0:
            score -= 15
            reasons.append("绿柱放大")
        elif hist > prev_hist and hist < 0:
            score += 10
            reasons.append("绿柱缩小（可能转多）")

        # 底背离检测
        if len(df) >= 40:
            recent_low = df["close"].tail(20).min()
            prev_low = df["close"].iloc[-40:-20].min()
            recent_macd_low = df["macd_hist"].tail(20).min()
            prev_macd_low = df["macd_hist"].iloc[-40:-20].min()

            if recent_low < prev_low and recent_macd_low > prev_macd_low:
                score += 20
                reasons.append("MACD 底背离")

        score = max(0, min(100, score))
        signal = self.score_to_signal(score)
        reason = "; ".join(reasons) if reasons else "无明显信号"

        return StrategyResult(signal, score, reason)


class MomentumStrategy(BaseStrategy):
    """
    动量策略

    选择近期涨幅领先、动量强劲的股票
    """

    name = "momentum"
    description = "动量策略（追涨强势股）"

    def __init__(self, period: int = 20, rsi_overbought: float = 75):
        self.period = period
        self.rsi_overbought = rsi_overbought

    def generate_signal(self, df: pd.DataFrame,
                        market_context: Dict = None) -> StrategyResult:
        if len(df) < self.period + 5:
            return StrategyResult(Signal.HOLD, 50, "数据不足")

        df = self.prepare_data(df)
        latest = df.iloc[-1]

        score = 50
        reasons = []

        # N 日动量
        mom_col = f"mom_{self.period}"
        if mom_col in df.columns:
            mom = latest[mom_col]
            if mom > 10:
                score += 25
                reasons.append(f"{self.period}日动量 {mom:.1f}%（强势）")
            elif mom > 5:
                score += 20
                reasons.append(f"{self.period}日动量 {mom:.1f}%")
            elif mom > 0:
                score += 10
                reasons.append(f"{self.period}日动量 {mom:.1f}%（偏正）")
            else:
                score -= 15
                reasons.append(f"{self.period}日动量 {mom:.1f}%（负动量）")

        # RSI 检查（防止追高）
        if "rsi6" in df.columns:
            rsi_val = latest["rsi6"]
            if rsi_val > self.rsi_overbought:
                score -= 20
                reasons.append(f"RSI {rsi_val:.1f} 超买警告")
            elif rsi_val > 60:
                score += 5
                reasons.append(f"RSI {rsi_val:.1f} 强势区间")

        # 成交量配合
        if "vol_ratio" in df.columns:
            vr = latest["vol_ratio"]
            if vr > 1.5:
                score += 10
                reasons.append(f"量比 {vr:.1f} 放量配合")

        # 新高检测
        if len(df) >= 60:
            high_60 = df["high"].tail(60).max()
            if latest["close"] >= high_60 * 0.98:
                score += 15
                reasons.append("接近或创60日新高")

        score = max(0, min(100, score))
        signal = self.score_to_signal(score)
        reason = "; ".join(reasons) if reasons else "无明显信号"

        return StrategyResult(signal, score, reason)


class BreakoutStrategy(BaseStrategy):
    """
    突破策略

    检测价格突破关键阻力位、布林带上轨突破等
    """

    name = "breakout"
    description = "突破策略（价格突破阻力位）"

    def __init__(self, period: int = 20, vol_ratio: float = 1.5):
        self.period = period
        self.vol_ratio = vol_ratio

    def generate_signal(self, df: pd.DataFrame,
                        market_context: Dict = None) -> StrategyResult:
        if len(df) < self.period + 5:
            return StrategyResult(Signal.HOLD, 50, "数据不足")

        df = self.prepare_data(df)
        latest = df.iloc[-1]
        prev = df.iloc[-2]

        score = 50
        reasons = []

        # N 日高点突破
        high_n = df["high"].iloc[-self.period - 1:-1].max()
        if latest["close"] > high_n:
            score += 30
            reasons.append(f"突破{self.period}日新高")
        elif latest["high"] > high_n and latest["close"] < high_n:
            score += 10
            reasons.append("盘中突破但未能站稳")

        # 布林带突破
        if "boll_upper" in df.columns:
            if latest["close"] > latest["boll_upper"]:
                score += 15
                reasons.append("突破布林上轨")
            elif latest["close"] > latest["boll_mid"]:
                score += 5
                reasons.append("在布林中轨上方")

        # 放量确认
        if "vol_ratio" in df.columns:
            if latest["vol_ratio"] > self.vol_ratio:
                score += 15
                reasons.append(f"放量突破（量比{latest['vol_ratio']:.1f}）")

        # 回踩确认
        if prev["close"] > high_n and latest["close"] > high_n:
            score += 10
            reasons.append("连续两日站上阻力位")

        score = max(0, min(100, score))
        signal = self.score_to_signal(score)
        reason = "; ".join(reasons) if reasons else "无明显信号"

        return StrategyResult(signal, score, reason)


class MarketLinkedStrategy(BaseStrategy):
    """
    大盘联动策略（核心策略）

    根据大盘走势自动调整选股偏好：
    - 强势市场: 激进选股，追强势板块
    - 震荡市场: 选抗跌股、低波动股
    - 弱势市场: 选防御性品种、高股息股
    """

    name = "market_linked"
    description = "大盘联动策略（根据大盘环境选股）"

    def __init__(self, fetcher: DataFetcher = None):
        self.fetcher = fetcher or DataFetcher()
        self.market_analyzer = MarketAnalyzer(self.fetcher)

        # 子策略组合
        self.ma_strategy = MACrossStrategy()
        self.macd_strategy = MACDStrategy()
        self.momentum_strategy = MomentumStrategy()
        self.breakout_strategy = BreakoutStrategy()

    def generate_signal(self, df: pd.DataFrame,
                        market_context: Dict = None) -> StrategyResult:
        if len(df) < 65:
            return StrategyResult(Signal.HOLD, 50, "数据不足")

        # 获取大盘环境
        if market_context is None:
            try:
                market_context = self.market_analyzer.get_market_overview()
            except Exception as e:
                logger.warning(f"获取大盘环境失败: {e}")
                market_context = {"trend": "未知", "composite_score": 50}

        trend = market_context.get("trend", "未知")
        market_score = market_context.get("composite_score", 50)

        # 根据大盘调整策略权重
        if market_score >= 65:
            # 强势市场: 偏重动量和突破
            weights = {
                "ma": 0.15, "macd": 0.25, "momentum": 0.35,
                "breakout": 0.25
            }
        elif market_score >= 45:
            # 震荡市场: 偏重技术面
            weights = {
                "ma": 0.30, "macd": 0.30, "momentum": 0.20,
                "breakout": 0.20
            }
        else:
            # 弱势市场: 偏重防守
            weights = {
                "ma": 0.35, "macd": 0.35, "momentum": 0.10,
                "breakout": 0.20
            }

        # 运行子策略
        ma_result = self.ma_strategy.generate_signal(df, market_context)
        macd_result = self.macd_strategy.generate_signal(df, market_context)
        mom_result = self.momentum_strategy.generate_signal(df, market_context)
        brk_result = self.breakout_strategy.generate_signal(df, market_context)

        # 加权综合
        composite_score = (
            ma_result.score * weights["ma"] +
            macd_result.score * weights["macd"] +
            mom_result.score * weights["momentum"] +
            brk_result.score * weights["breakout"]
        )

        # 大盘调节
        market_adjustment = (market_score - 50) * 0.2
        composite_score += market_adjustment
        composite_score = max(0, min(100, composite_score))

        signal = self.score_to_signal(composite_score)

        reasons = [
            f"大盘趋势: {trend}(评分{market_score:.0f})",
            f"均线策略: {ma_result.signal.value}({ma_result.score:.0f})",
            f"MACD策略: {macd_result.signal.value}({macd_result.score:.0f})",
            f"动量策略: {mom_result.signal.value}({mom_result.score:.0f})",
            f"突破策略: {brk_result.signal.value}({brk_result.score:.0f})",
        ]

        return StrategyResult(
            signal, composite_score,
            "; ".join(reasons),
            details={
                "market_context": market_context,
                "weights": weights,
                "sub_results": {
                    "ma": ma_result.to_dict(),
                    "macd": macd_result.to_dict(),
                    "momentum": mom_result.to_dict(),
                    "breakout": brk_result.to_dict(),
                }
            }
        )


class CompositeStrategy(BaseStrategy):
    """
    组合策略

    自由组合多个策略，可自定义权重
    """

    name = "composite"
    description = "组合策略（多策略加权融合）"

    def __init__(self, strategies: List[Tuple[BaseStrategy, float]] = None):
        """
        Args:
            strategies: [(strategy_instance, weight), ...]
        """
        if strategies is None:
            self.strategies = [
                (MACrossStrategy(), 0.25),
                (MACDStrategy(), 0.25),
                (MomentumStrategy(), 0.25),
                (BreakoutStrategy(), 0.25),
            ]
        else:
            self.strategies = strategies

    def generate_signal(self, df: pd.DataFrame,
                        market_context: Dict = None) -> StrategyResult:
        total_score = 0
        total_weight = 0
        all_reasons = []

        for strategy, weight in self.strategies:
            result = strategy.generate_signal(df, market_context)
            total_score += result.score * weight
            total_weight += weight
            all_reasons.append(f"[{strategy.name}]{result.signal.value}({result.score:.0f})")

        if total_weight > 0:
            total_score /= total_weight

        total_score = max(0, min(100, total_score))
        signal = self.score_to_signal(total_score)
        reason = "; ".join(all_reasons)

        return StrategyResult(signal, total_score, reason)


# ==================== 策略注册 ====================

STRATEGY_REGISTRY: Dict[str, type] = {
    "ma_cross": MACrossStrategy,
    "macd": MACDStrategy,
    "momentum": MomentumStrategy,
    "breakout": BreakoutStrategy,
    "market_linked": MarketLinkedStrategy,
    "composite": CompositeStrategy,
}


def get_strategy(name: str, **kwargs) -> BaseStrategy:
    """获取策略实例"""
    cls = STRATEGY_REGISTRY.get(name)
    if cls is None:
        raise ValueError(f"未知策略: {name}，可选: {list(STRATEGY_REGISTRY.keys())}")
    return cls(**kwargs)


def list_strategies() -> List[Dict]:
    """列出所有可用策略"""
    return [
        {"name": name, "description": cls.description or name}
        for name, cls in STRATEGY_REGISTRY.items()
    ]

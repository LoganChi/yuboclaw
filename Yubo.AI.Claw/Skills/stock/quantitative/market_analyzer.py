"""
大盘走势分析模块
================

对主要指数进行多维度分析，判断市场整体趋势和风险水平，
为个股筛选提供大盘环境依据。

核心功能:
- 趋势判断（牛市/熊市/震荡）
- 市场情绪指标
- 资金流向分析
- 行业板块热度分析
- 市场综合评分
"""

import pandas as pd
import numpy as np
from typing import Dict, List, Optional, Tuple
from datetime import datetime
from enum import Enum

from .data_fetcher import DataFetcher
from .indicators import (ma, ema, macd, rsi, kdj, boll, momentum,
                          compute_all_indicators, is_golden_cross, is_death_cross)
from .config import get_config

import logging

logger = logging.getLogger(__name__)


class MarketTrend(Enum):
    """市场趋势枚举"""
    STRONG_BULL = "强势牛市"
    BULL = "牛市"
    BULL_SHAKE = "牛市震荡"
    SIDEWAYS = "横盘震荡"
    BEAR_RALLY = "熊市反弹"
    BEAR = "熊市"
    STRONG_BEAR = "强势熊市"


class MarketPhase(Enum):
    """市场阶段"""
    ACCUMULATION = "蓄势期"
    BREAKOUT = "突破期"
    TRENDING_UP = "上升期"
    DISTRIBUTION = "派发期"
    BREAKDOWN = "破位期"
    TRENDING_DOWN = "下降期"


class MarketAnalyzer:
    """
    大盘走势分析器

    基于上证指数、沪深300等主要指数，
    综合技术面分析大盘趋势。
    """

    def __init__(self, fetcher: DataFetcher = None):
        config = get_config()
        self.fetcher = fetcher or DataFetcher()
        self.index_codes = config.market.index_codes

    def analyze_index(self, ts_code: str = "000001.SH",
                      days: int = 250) -> Dict:
        """
        分析单个指数的技术面

        Args:
            ts_code: 指数代码
            days: 分析天数

        Returns:
            分析结果字典
        """
        df = self.fetcher.get_market_data(ts_code, days)
        if df.empty:
            return {"error": f"无法获取 {ts_code} 数据"}

        df = compute_all_indicators(df)

        # 最新数据
        latest = df.iloc[-1]
        result = {
            "ts_code": ts_code,
            "trade_date": latest.get("trade_date", ""),
            "close": latest["close"],
            "pct_chg": latest.get("pct_chg", 0),
            "volume": latest.get("vol", 0),
            "amount": latest.get("amount", 0),
        }

        # 1. 均线分析
        result["ma_analysis"] = self._analyze_ma(df)

        # 2. MACD 分析
        result["macd_analysis"] = self._analyze_macd(df)

        # 3. RSI 分析
        result["rsi_analysis"] = self._analyze_rsi(df)

        # 4. KDJ 分析
        result["kdj_analysis"] = self._analyze_kdj(df)

        # 5. 布林带分析
        result["boll_analysis"] = self._analyze_boll(df)

        # 6. 趋势判断
        result["trend"] = self._determine_trend(df)

        # 7. 量价关系
        result["volume_price"] = self._analyze_volume_price(df)

        return result

    def _analyze_ma(self, df: pd.DataFrame) -> Dict:
        """均线多头/空头排列分析"""
        latest = df.iloc[-1]
        close = latest["close"]

        mas = {}
        for period in [5, 10, 20, 30, 60, 120, 250]:
            col = f"ma{period}"
            if col in df.columns and not pd.isna(latest.get(col)):
                mas[col] = latest[col]

        if not mas:
            return {"status": "数据不足", "score": 50}

        # 均线排列分数 (多头排列越高分)
        ma_values = list(mas.values())
        short_above_long = 0
        total_pairs = 0

        for i in range(len(ma_values)):
            for j in range(i + 1, len(ma_values)):
                total_pairs += 1
                if ma_values[i] > ma_values[j]:  # 短期在上
                    short_above_long += 1

        arrangement_score = (short_above_long / total_pairs * 100) if total_pairs > 0 else 50

        # 价格与均线关系
        above_ma20 = close > mas.get("ma20", 0)
        above_ma60 = close > mas.get("ma60", 0)

        # 金叉/死叉信号
        signals = []
        if "ma5" in mas and "ma20" in mas:
            golden = is_golden_cross(df, "ma5", "ma20")
            if golden.iloc[-1]:
                signals.append("MA5/MA20 金叉")
            death = is_death_cross(df, "ma5", "ma20")
            if death.iloc[-1]:
                signals.append("MA5/MA20 死叉")

        return {
            "mas": {k: round(v, 2) for k, v in mas.items()},
            "price_above_ma20": above_ma20,
            "price_above_ma60": above_ma60,
            "arrangement": "多头排列" if arrangement_score > 65 else
                           ("空头排列" if arrangement_score < 35 else "交叉排列"),
            "arrangement_score": round(arrangement_score, 1),
            "score": round(arrangement_score, 1),
            "signals": signals,
        }

    def _analyze_macd(self, df: pd.DataFrame) -> Dict:
        """MACD 分析"""
        if "macd_dif" not in df.columns:
            return {"status": "数据不足", "score": 50}

        latest = df.iloc[-1]
        prev = df.iloc[-2] if len(df) > 1 else latest

        dif = latest["macd_dif"]
        dea = latest["macd_dea"]
        hist = latest["macd_hist"]
        prev_hist = prev["macd_hist"]

        # DIF 和 DEA 位置
        above_zero = dif > 0

        # 柱状图变化
        hist_rising = hist > prev_hist

        # 金叉/死叉
        signal = "无明显信号"
        if prev["macd_dif"] <= prev["macd_dea"] and dif > dea:
            signal = "MACD 金叉"
        elif prev["macd_dif"] >= prev["macd_dea"] and dif < dea:
            signal = "MACD 死叉"

        # 评分
        score = 50
        if above_zero:
            score += 20
        if hist > 0:
            score += 15
        if hist_rising:
            score += 10
        if "金叉" in signal:
            score += 15
        elif "死叉" in signal:
            score -= 15

        return {
            "dif": round(dif, 3),
            "dea": round(dea, 3),
            "hist": round(hist, 3),
            "above_zero": above_zero,
            "hist_rising": hist_rising,
            "signal": signal,
            "score": min(100, max(0, score)),
        }

    def _analyze_rsi(self, df: pd.DataFrame) -> Dict:
        """RSI 分析"""
        if "rsi6" not in df.columns:
            return {"status": "数据不足", "score": 50}

        latest = df.iloc[-1]
        rsi6 = latest.get("rsi6", 50)
        rsi12 = latest.get("rsi12", 50)
        rsi24 = latest.get("rsi24", 50)

        # RSI 位置判断
        if rsi6 > 80:
            zone = "极度超买"
        elif rsi6 > 70:
            zone = "超买区"
        elif rsi6 > 50:
            zone = "强势区"
        elif rsi6 > 30:
            zone = "弱势区"
        elif rsi6 > 20:
            zone = "超卖区"
        else:
            zone = "极度超卖"

        # 评分（50-70 最佳）
        if 50 <= rsi6 <= 70:
            score = 70 + (70 - abs(rsi6 - 60)) * 1.5
        elif 30 <= rsi6 < 50:
            score = 40 + (rsi6 - 30) * 1.5
        elif rsi6 > 70:
            score = 70 - (rsi6 - 70) * 2
        else:
            score = 30 + rsi6 * 0.3

        return {
            "rsi6": round(rsi6, 1),
            "rsi12": round(rsi12, 1),
            "rsi24": round(rsi24, 1),
            "zone": zone,
            "score": round(min(100, max(0, score)), 1),
        }

    def _analyze_kdj(self, df: pd.DataFrame) -> Dict:
        """KDJ 分析"""
        if "k" not in df.columns:
            return {"status": "数据不足", "score": 50}

        latest = df.iloc[-1]
        k = latest["k"]
        d = latest["d"]
        j = latest["j"]

        # K 线与 D 线关系
        if k > d:
            signal = "多头"
            if j > 100:
                signal += "（J 值过高）"
        else:
            signal = "空头"
            if j < 0:
                signal += "（J 值过低）"

        # 评分
        if k > 80:
            score = 60 - (k - 80) * 1.5
        elif k > 50:
            score = 60 + (k - 50) * 1.0
        elif k > 20:
            score = 30 + (k - 20) * 1.0
        else:
            score = 20 + k * 0.5

        return {
            "k": round(k, 1),
            "d": round(d, 1),
            "j": round(j, 1),
            "signal": signal,
            "score": round(min(100, max(0, score)), 1),
        }

    def _analyze_boll(self, df: pd.DataFrame) -> Dict:
        """布林带分析"""
        if "boll_upper" not in df.columns:
            return {"status": "数据不足", "score": 50}

        latest = df.iloc[-1]
        close = latest["close"]
        upper = latest["boll_upper"]
        mid = latest["boll_mid"]
        lower = latest["boll_lower"]
        width = latest.get("boll_width", 0)

        # 价格位置百分比 (0=下轨, 100=上轨)
        band_range = upper - lower
        position = ((close - lower) / band_range * 100) if band_range > 0 else 50

        # 带宽判断
        if width < 0.05:
            width_status = "极窄（可能突破）"
        elif width < 0.10:
            width_status = "偏窄"
        elif width < 0.20:
            width_status = "正常"
        else:
            width_status = "偏宽（波动大）"

        # 评分
        if 30 <= position <= 70:
            score = 70
        elif position < 30:
            score = 50 + position * 0.5  # 下轨附近可能反弹
        else:
            score = 70 - (position - 70) * 1.5  # 上轨附近注意风险

        return {
            "upper": round(upper, 2),
            "mid": round(mid, 2),
            "lower": round(lower, 2),
            "position": round(position, 1),
            "width": round(width, 4),
            "width_status": width_status,
            "score": round(min(100, max(0, score)), 1),
        }

    def _analyze_volume_price(self, df: pd.DataFrame) -> Dict:
        """量价关系分析"""
        if len(df) < 5:
            return {"status": "数据不足", "score": 50}

        recent = df.tail(5)
        avg_vol_5 = recent["vol"].mean()
        avg_vol_20 = df.tail(20)["vol"].mean() if len(df) >= 20 else avg_vol_5

        latest = df.iloc[-1]
        vol_ratio = latest["vol"] / avg_vol_5 if avg_vol_5 > 0 else 1

        # 量价配合判断
        price_up = latest["pct_chg"] > 0
        volume_up = vol_ratio > 1.2

        if price_up and volume_up:
            pattern = "放量上涨（健康）"
            score = 80
        elif price_up and not volume_up:
            pattern = "缩量上涨（量价背离）"
            score = 55
        elif not price_up and volume_up:
            pattern = "放量下跌（注意风险）"
            score = 35
        else:
            pattern = "缩量下跌（可能见底）"
            score = 45

        return {
            "vol_ratio": round(vol_ratio, 2),
            "avg_vol_5": round(avg_vol_5, 0),
            "avg_vol_20": round(avg_vol_20, 0),
            "pattern": pattern,
            "score": score,
        }

    def _determine_trend(self, df: pd.DataFrame) -> Dict:
        """
        综合判断市场趋势

        基于均线排列、MACD、价格位置等多维度综合判断
        """
        close = df["close"]
        latest_close = close.iloc[-1]

        # 均线趋势
        ma20 = df["ma20"].iloc[-1] if "ma20" in df.columns else None
        ma60 = df["ma60"].iloc[-1] if "ma60" in df.columns else None
        ma120 = df["ma120"].iloc[-1] if "ma120" in df.columns else None

        above_ma20 = ma20 is not None and latest_close > ma20
        above_ma60 = ma60 is not None and latest_close > ma60
        above_ma120 = ma120 is not None and latest_close > ma120

        # 短期趋势 (20 日收益率)
        ret_20 = (close.iloc[-1] / close.iloc[-20] - 1) * 100 if len(df) > 20 else 0

        # 中期趋势 (60 日收益率)
        ret_60 = (close.iloc[-1] / close.iloc[-60] - 1) * 100 if len(df) > 60 else 0

        # 趋势综合判断
        bull_score = 0
        if above_ma20:
            bull_score += 25
        if above_ma60:
            bull_score += 25
        if above_ma120:
            bull_score += 20
        if ret_20 > 5:
            bull_score += 15
        elif ret_20 > 0:
            bull_score += 8
        if ret_60 > 10:
            bull_score += 15
        elif ret_60 > 0:
            bull_score += 8

        # 确定趋势
        if bull_score >= 85:
            trend = MarketTrend.STRONG_BULL
        elif bull_score >= 65:
            trend = MarketTrend.BULL
        elif bull_score >= 50:
            trend = MarketTrend.BULL_SHAKE
        elif bull_score >= 40:
            trend = MarketTrend.SIDEWAYS
        elif bull_score >= 25:
            trend = MarketTrend.BEAR_RALLY
        elif bull_score >= 15:
            trend = MarketTrend.BEAR
        else:
            trend = MarketTrend.STRONG_BEAR

        # 市场阶段
        if trend in (MarketTrend.STRONG_BULL, MarketTrend.BULL):
            if ret_20 > 3 and df["vol"].iloc[-1] > df["vol"].rolling(20).mean().iloc[-1]:
                phase = MarketPhase.BREAKOUT
            else:
                phase = MarketPhase.TRENDING_UP
        elif trend == MarketTrend.BULL_SHAKE:
            phase = MarketPhase.ACCUMULATION
        elif trend == MarketTrend.SIDEWAYS:
            phase = MarketPhase.ACCUMULATION
        elif trend == MarketTrend.BEAR_RALLY:
            phase = MarketPhase.DISTRIBUTION
        elif trend == MarketTrend.BEAR:
            phase = MarketPhase.TRENDING_DOWN
        else:
            phase = MarketPhase.BREAKDOWN

        return {
            "trend": trend.value,
            "trend_enum": trend,
            "phase": phase.value,
            "phase_enum": phase,
            "bull_score": bull_score,
            "ret_20d": round(ret_20, 2),
            "ret_60d": round(ret_60, 2),
            "above_ma20": above_ma20,
            "above_ma60": above_ma60,
            "above_ma120": above_ma120,
        }

    def get_market_overview(self) -> Dict:
        """
        获取市场全景分析

        分析上证指数、沪深300、创业板指等多个指数，
        给出市场综合评估。

        Returns:
            综合分析结果
        """
        config = get_config()

        # 分析主要指数
        index_results = {}
        for name, code in list(config.market.index_codes.items())[:4]:
            try:
                index_results[name] = self.analyze_index(code, days=250)
            except Exception as e:
                logger.warning(f"分析 {name}({code}) 失败: {e}")
                index_results[name] = {"error": str(e)}

        # 以上证指数为主判断
        sh_result = index_results.get("上证指数", {})

        if "error" in sh_result:
            return {
                "status": "error",
                "message": "无法获取上证指数数据",
                "details": index_results,
            }

        # 综合评分
        scores = []
        score_weights = {
            "上证指数": 0.35,
            "沪深300": 0.25,
            "深证成指": 0.20,
            "创业板指": 0.20,
        }

        for name, result in index_results.items():
            if "error" in result:
                continue
            s = []
            for key in ["ma_analysis", "macd_analysis", "rsi_analysis",
                        "kdj_analysis", "boll_analysis", "volume_price"]:
                if key in result and "score" in result[key]:
                    s.append(result[key]["score"])
            if s:
                avg_score = np.mean(s)
                weight = score_weights.get(name, 0.1)
                scores.append((avg_score, weight))

        total_weight = sum(w for _, w in scores)
        composite_score = sum(s * w for s, w in scores) / total_weight if total_weight > 0 else 50

        # 趋势建议
        trend_info = sh_result.get("trend", {})
        trend_enum = trend_info.get("trend_enum", MarketTrend.SIDEWAYS)

        if trend_enum in (MarketTrend.STRONG_BULL, MarketTrend.BULL):
            action = "积极做多，可以适当加大仓位"
            position_advice = "70-90%"
        elif trend_enum == MarketTrend.BULL_SHAKE:
            action = "持股为主，逢低加仓"
            position_advice = "50-70%"
        elif trend_enum == MarketTrend.SIDEWAYS:
            action = "高抛低吸，控制仓位"
            position_advice = "30-50%"
        elif trend_enum == MarketTrend.BEAR_RALLY:
            action = "谨慎参与反弹，快进快出"
            position_advice = "20-40%"
        else:
            action = "防御为主，降低仓位或空仓"
            position_advice = "0-30%"

        overview = {
            "date": datetime.now().strftime("%Y-%m-%d %H:%M"),
            "composite_score": round(composite_score, 1),
            "trend": trend_info.get("trend", "未知"),
            "phase": trend_info.get("phase", "未知"),
            "action": action,
            "position_advice": position_advice,
            "market_heat": self._get_market_heat_label(composite_score),
            "index_details": {},
        }

        # 简化各指数结果
        for name, result in index_results.items():
            if "error" in result:
                overview["index_details"][name] = {"error": result["error"]}
            else:
                overview["index_details"][name] = {
                    "close": result.get("close"),
                    "pct_chg": result.get("pct_chg"),
                    "trend": result.get("trend", {}).get("trend", "N/A"),
                    "trend_score": result.get("trend", {}).get("bull_score", 0),
                }

        return overview

    @staticmethod
    def _get_market_heat_label(score: float) -> str:
        """根据评分获取市场热度标签"""
        if score >= 80:
            return "🔥🔥🔥🔥🔥 极度活跃"
        elif score >= 70:
            return "🔥🔥🔥🔥 活跃"
        elif score >= 60:
            return "🔥🔥🔥 偏暖"
        elif score >= 50:
            return "🔥🔥 中性"
        elif score >= 40:
            return "❄️ 偏冷"
        elif score >= 30:
            return "❄️❄️ 冷"
        else:
            return "❄️❄️❄️ 极冷"

    def should_trade(self) -> Dict:
        """
        判断当前是否适合交易

        Returns:
            包含交易建议的字典
        """
        overview = self.get_market_overview()
        score = overview["composite_score"]

        return {
            "should_trade": score >= 40,
            "confidence": "高" if score >= 70 else ("中" if score >= 50 else "低"),
            "position_limit": overview["position_advice"],
            "trend": overview["trend"],
            "score": score,
            "advice": overview["action"],
            "overview": overview,
        }

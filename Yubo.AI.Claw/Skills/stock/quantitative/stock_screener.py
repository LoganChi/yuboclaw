"""
股票筛选引擎
============

基于大盘环境、技术指标、基本面数据的多条件筛选系统。
支持多种选股策略和自定义筛选条件。

核心功能:
- 多因子评分选股
- 技术形态筛选
- 基本面筛选
- 量价异动筛选
- 概念/行业筛选
- 自定义条件组合
"""

import pandas as pd
import numpy as np
from typing import Dict, List, Optional, Callable, Tuple
from datetime import datetime, timedelta
from enum import Enum

from .data_fetcher import DataFetcher, TushareAPI
from .indicators import compute_all_indicators
from .market_analyzer import MarketAnalyzer, MarketTrend
from .config import get_config

import logging

logger = logging.getLogger(__name__)


class ScreenMode(Enum):
    """筛选模式"""
    CONSERVATIVE = "保守"  # 大盘弱势时
    BALANCED = "均衡"  # 大盘震荡时
    AGGRESSIVE = "积极"  # 大盘强势时


class StockScreener:
    """
    智能股票筛选器

    根据大盘环境自动调整筛选策略，
    多维度评分排序选出最优标的。
    """

    def __init__(self, fetcher: DataFetcher = None):
        self.fetcher = fetcher or DataFetcher()
        self.config = get_config()
        self.market_analyzer = MarketAnalyzer(self.fetcher)

    def screen(self, mode: ScreenMode = None,
               custom_filters: List[Callable] = None,
               top_n: int = 20) -> pd.DataFrame:
        """
        执行股票筛选

        Args:
            mode: 筛选模式，如果为 None 自动根据大盘判断
            custom_filters: 自定义过滤函数列表
            top_n: 返回数量

        Returns:
            筛选结果 DataFrame
        """
        # 1. 自动判断模式
        if mode is None:
            mode = self._auto_mode()

        logger.info(f"选股模式: {mode.value}")

        # 2. 获取基础数据
        trade_date = self.fetcher.api.get_recent_trade_date()
        stock_list = self.fetcher.get_stock_list()
        daily_basic = self.fetcher.get_all_today_basic(trade_date)

        if stock_list.empty:
            logger.error("无法获取股票列表")
            return pd.DataFrame()

        # 3. 合并基础数据
        df = self._merge_basic_data(stock_list, daily_basic)

        # 4. 应用基础过滤
        df = self._apply_basic_filters(df, mode)

        if df.empty:
            logger.warning("基础过滤后无股票")
            return pd.DataFrame()

        # 5. 应用模式特定策略
        df = self._apply_strategy_filters(df, mode)

        # 6. 应用自定义过滤
        if custom_filters:
            for f in custom_filters:
                df = f(df)

        # 7. 多因子评分
        df = self._score_stocks(df, mode, trade_date)

        # 8. 排序返回
        df = df.sort_values("total_score", ascending=False).head(top_n)

        return df.reset_index(drop=True)

    def _auto_mode(self) -> ScreenMode:
        """根据大盘走势自动判断筛选模式"""
        try:
            should = self.market_analyzer.should_trade()
            score = should["score"]

            if score >= 70:
                return ScreenMode.AGGRESSIVE
            elif score >= 45:
                return ScreenMode.BALANCED
            else:
                return ScreenMode.CONSERVATIVE
        except Exception:
            return ScreenMode.BALANCED

    def _merge_basic_data(self, stock_list: pd.DataFrame,
                           daily_basic: pd.DataFrame) -> pd.DataFrame:
        """合并股票列表和每日指标"""
        if daily_basic.empty:
            return stock_list.copy()

        merged = stock_list.merge(
            daily_basic,
            on="ts_code",
            how="left"
        )
        return merged

    def _apply_basic_filters(self, df: pd.DataFrame,
                              mode: ScreenMode) -> pd.DataFrame:
        """应用基础过滤条件"""
        cfg = self.config.screener

        # 排除 ST
        if cfg.exclude_st and "name" in df.columns:
            df = df[~df["name"].str.contains("ST", na=False)]

        # 排除北交所
        if cfg.exclude_bse and "ts_code" in df.columns:
            df = df[~df["ts_code"].str.endswith(".BJ")]

        # 市值过滤
        if "total_mv" in df.columns:
            df = df[
                (df["total_mv"] >= cfg.min_market_cap) &
                (df["total_mv"] <= cfg.max_market_cap)
            ]

        # 成交额过滤
        if "amount" in df.columns:
            df = df[df["amount"] >= cfg.min_amount]

        # 换手率过滤
        if "turnover_rate" in df.columns:
            df = df[
                (df["turnover_rate"] >= cfg.min_turnover) &
                (df["turnover_rate"] <= cfg.max_turnover)
            ]

        # 涨跌幅过滤
        if "pct_chg" in df.columns:
            df = df[
                (df["pct_chg"] >= cfg.min_pct_change) &
                (df["pct_chg"] <= cfg.max_pct_change)
            ]

        # PE 过滤
        if "pe_ttm" in df.columns and mode != ScreenMode.AGGRESSIVE:
            df = df[
                (df["pe_ttm"] >= cfg.min_pe) &
                (df["pe_ttm"] <= cfg.max_pe)
            ]

        # PB 过滤
        if "pb" in df.columns and mode != ScreenMode.AGGRESSIVE:
            df = df[
                (df["pb"] >= cfg.min_pb) &
                (df["pb"] <= cfg.max_pb)
            ]

        # 上市天数过滤
        if "list_date" in df.columns:
            min_list_date = (
                datetime.now() - timedelta(days=cfg.min_list_days)
            ).strftime("%Y%m%d")
            df = df[df["list_date"] <= min_list_date]

        return df.reset_index(drop=True)

    def _apply_strategy_filters(self, df: pd.DataFrame,
                                 mode: ScreenMode) -> pd.DataFrame:
        """根据模式应用策略过滤"""
        if mode == ScreenMode.CONSERVATIVE:
            # 保守模式: 只选强势股，低波动
            if "pct_chg" in df.columns:
                df = df[
                    (df["pct_chg"] >= -3) &
                    (df["pct_chg"] <= 5)
                ]
            # 偏好大盘股
            if "total_mv" in df.columns:
                df = df[df["total_mv"] >= 100]

        elif mode == ScreenMode.AGGRESSIVE:
            # 积极模式: 允许小盘成长
            if "total_mv" in df.columns:
                df = df[df["total_mv"] >= 10]

        # BALANCED 模式不做额外过滤
        return df

    def _score_stocks(self, df: pd.DataFrame, mode: ScreenMode,
                      trade_date: str) -> pd.DataFrame:
        """
        多因子评分

        评分维度:
        1. 动量因子 (涨跌幅动量)
        2. 价值因子 (PE/PB)
        3. 质量因子 (ROE/盈利能力)
        4. 成长因子 (营收增长)
        5. 技术因子 (量价配合)
        """
        scores = pd.DataFrame(index=df.index)

        # 动量因子
        scores["momentum_score"] = self._score_momentum(df)

        # 价值因子
        scores["value_score"] = self._score_value(df)

        # 质量因子
        scores["quality_score"] = self._score_quality(df)

        # 技术因子
        scores["technical_score"] = self._score_technical(df, trade_date)

        # 综合评分
        weights = self.config.strategy.factor_weights
        scores["total_score"] = (
            scores["momentum_score"] * weights.get("momentum", 0.25) +
            scores["value_score"] * weights.get("value", 0.20) +
            scores["quality_score"] * weights.get("quality", 0.20) +
            scores["technical_score"] * weights.get("technical", 0.20) +
            50 * weights.get("growth", 0.15)  # 成长因子暂时用默认值
        )

        # 合并到原 DataFrame
        for col in scores.columns:
            df[col] = scores[col]

        return df

    def _score_momentum(self, df: pd.DataFrame) -> pd.Series:
        """动量因子评分"""
        score = pd.Series(50.0, index=df.index)

        if "pct_chg" in df.columns:
            pct = df["pct_chg"].fillna(0)
            # 涨幅在 1-5% 区间最优
            score = np.where(
                (pct >= 1) & (pct <= 5), 80,
                np.where(
                    (pct > 0) & (pct < 1), 65,
                    np.where(
                        (pct > 5) & (pct <= 8), 70,
                        np.where(pct <= 0, 40, 50)
                    )
                )
            )
            score = pd.Series(score, index=df.index, dtype=float)

        return score

    def _score_value(self, df: pd.DataFrame) -> pd.Series:
        """价值因子评分"""
        score = pd.Series(50.0, index=df.index)

        if "pe_ttm" in df.columns:
            pe = df["pe_ttm"].fillna(30)
            # PE 在 10-30 区间最优
            pe_score = np.where(
                (pe >= 10) & (pe <= 30), 80,
                np.where(
                    (pe > 0) & (pe < 10), 70,
                    np.where(
                        (pe > 30) & (pe <= 50), 60,
                        np.where(pe > 50, 40, 50)
                    )
                )
            )
            score = pd.Series(pe_score, index=df.index, dtype=float)

        if "pb" in df.columns:
            pb = df["pb"].fillna(2)
            pb_score = np.where(
                (pb >= 1) & (pb <= 3), 80,
                np.where(
                    (pb > 0) & (pb < 1), 65,
                    np.where(
                        (pb > 3) & (pb <= 6), 60,
                        40
                    )
                )
            )
            score = (score + pd.Series(pb_score, index=df.index, dtype=float)) / 2

        return score

    def _score_quality(self, df: pd.DataFrame) -> pd.Series:
        """质量因子评分"""
        score = pd.Series(50.0, index=df.index)

        if "total_mv" in df.columns:
            mv = df["total_mv"].fillna(100)
            # 市值越大，稳定性越好
            mv_score = np.where(
                mv >= 500, 80,
                np.where(mv >= 200, 70,
                         np.where(mv >= 100, 60,
                                  np.where(mv >= 50, 50, 40)))
            )
            score = pd.Series(mv_score, index=df.index, dtype=float)

        if "turnover_rate" in df.columns:
            tr = df["turnover_rate"].fillna(3)
            # 换手率 2-8% 最活跃且不过度投机
            tr_score = np.where(
                (tr >= 2) & (tr <= 8), 80,
                np.where(
                    (tr >= 1) & (tr < 2), 60,
                    np.where(
                        (tr > 8) & (tr <= 15), 55,
                        40
                    )
                )
            )
            score = (score + pd.Series(tr_score, index=df.index, dtype=float)) / 2

        return score

    def _score_technical(self, df: pd.DataFrame,
                          trade_date: str) -> pd.Series:
        """
        技术因子评分

        对每只候选股获取历史数据并计算技术指标评分
        由于 API 频率限制，这里仅对候选股做快速评估
        """
        score = pd.Series(50.0, index=df.index)

        # 使用已有的日度数据做简单评估
        if "pct_chg" in df.columns and "vol" in df.columns:
            pct = df["pct_chg"].fillna(0)
            vol = df["vol"].fillna(0)

            # 量价齐升加分
            vol_strong = vol > vol.median() if vol.median() > 0 else False
            price_up = pct > 0

            tech_score = np.where(
                price_up & vol_strong, 80,
                np.where(price_up, 65,
                         np.where(~price_up & vol_strong, 45, 40))
            )
            score = pd.Series(tech_score, index=df.index, dtype=float)

        return score

    def screen_by_technical(self, ts_codes: List[str],
                             days: int = 60) -> pd.DataFrame:
        """
        技术面深度筛选

        对给定股票列表逐一进行技术分析筛选

        Args:
            ts_codes: 股票代码列表
            days: 分析天数

        Returns:
            技术面评分排序结果
        """
        results = []

        for code in ts_codes:
            try:
                df = self.fetcher.get_stock_data(code, days)
                if df.empty or len(df) < 30:
                    continue

                df = compute_all_indicators(df)
                latest = df.iloc[-1]

                tech_score = 50.0

                # 均线多头排列
                if all(col in df.columns for col in ["ma5", "ma10", "ma20", "ma60"]):
                    if latest["ma5"] > latest["ma10"] > latest["ma20"] > latest["ma60"]:
                        tech_score += 20
                    elif latest["close"] > latest["ma20"] > latest["ma60"]:
                        tech_score += 10

                # MACD 金叉
                if all(col in df.columns for col in ["macd_dif", "macd_dea"]):
                    if latest["macd_dif"] > latest["macd_dea"]:
                        tech_score += 10
                    if latest["macd_dif"] > 0:
                        tech_score += 5

                # RSI 合理区间
                if "rsi6" in df.columns:
                    rsi_val = latest["rsi6"]
                    if 40 <= rsi_val <= 70:
                        tech_score += 10

                # 放量
                if "vol_ratio" in df.columns:
                    if latest["vol_ratio"] > 1.5:
                        tech_score += 5

                results.append({
                    "ts_code": code,
                    "close": latest["close"],
                    "pct_chg": latest.get("pct_chg", 0),
                    "tech_score": min(tech_score, 100),
                    "volume": latest.get("vol", 0),
                })

            except Exception as e:
                logger.debug(f"技术分析 {code} 失败: {e}")
                continue

        if not results:
            return pd.DataFrame()

        result_df = pd.DataFrame(results)
        return result_df.sort_values("tech_score", ascending=False).reset_index(drop=True)


class SectorScreener:
    """行业/板块筛选器"""

    def __init__(self, fetcher: DataFetcher = None):
        self.fetcher = fetcher or DataFetcher()

    def get_hot_sectors(self, top_n: int = 10) -> pd.DataFrame:
        """
        获取热门行业板块

        基于当日行业涨跌幅排序
        """
        # 通过 Tushare 获取行业数据
        api = self.fetcher.api

        # 获取最近交易日的板块数据
        trade_date = api.get_recent_trade_date()

        # 获取行业分类
        try:
            df = api._request("industry", {
                "src": "sw"
            })
            return df.head(top_n)
        except Exception as e:
            logger.warning(f"获取行业数据失败: {e}")
            return pd.DataFrame()

    def screen_by_concept(self, concept_id: str = "",
                           top_n: int = 20) -> pd.DataFrame:
        """根据概念板块筛选成分股"""
        api = self.fetcher.api

        try:
            df = api.get_concept_detail(concept_id)
            if not df.empty:
                return df.head(top_n)
        except Exception as e:
            logger.warning(f"获取概念板块成分失败: {e}")

        return pd.DataFrame()

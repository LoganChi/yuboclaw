"""
技术指标计算模块
================

提供常用技术分析指标的计算函数，包括：
- 移动平均线 (MA, EMA, SMA)
- MACD
- RSI
- KDJ
- 布林带 (BOLL)
- 成交量指标 (OBV, VMA)
- ATR
- 动量指标
- 形态识别
"""

import pandas as pd
import numpy as np
from typing import Tuple, Optional


# ==================== 移动平均线 ====================

def ma(series: pd.Series, period: int = 5) -> pd.Series:
    """简单移动平均线"""
    return series.rolling(window=period, min_periods=period).mean()


def ema(series: pd.Series, period: int = 12) -> pd.Series:
    """指数移动平均线"""
    return series.ewm(span=period, adjust=False).mean()


def sma(series: pd.Series, period: int = 5, weight: int = 1) -> pd.Series:
    """加权移动平均线"""
    weights = np.arange(1, period + 1) * weight
    return series.rolling(window=period).apply(
        lambda x: np.dot(x, weights) / weights.sum(), raw=True
    )


def multiple_ma(df: pd.DataFrame, periods: list = None) -> pd.DataFrame:
    """
    计算多条移动平均线

    Args:
        df: 包含 close 列的 DataFrame
        periods: 周期列表

    Returns:
        添加了 MA 列的 DataFrame
    """
    if periods is None:
        periods = [5, 10, 20, 30, 60, 120, 250]

    for p in periods:
        df[f"ma{p}"] = ma(df["close"], p)
    return df


# ==================== MACD ====================

def macd(df: pd.DataFrame, fast: int = 12, slow: int = 26,
         signal: int = 9) -> pd.DataFrame:
    """
    MACD 指标

    Args:
        df: 包含 close 列
        fast: 快线周期
        slow: 慢线周期
        signal: 信号线周期

    Returns:
        添加了 macd_dif, macd_dea, macd_hist 列的 DataFrame
    """
    close = df["close"]
    ema_fast = ema(close, fast)
    ema_slow = ema(close, slow)

    df["macd_dif"] = ema_fast - ema_slow
    df["macd_dea"] = ema(df["macd_dif"], signal)
    df["macd_hist"] = 2 * (df["macd_dif"] - df["macd_dea"])
    return df


# ==================== RSI ====================

def rsi(df: pd.DataFrame, periods: list = None) -> pd.DataFrame:
    """
    相对强弱指标 RSI

    Args:
        df: 包含 close 列
        periods: RSI 周期列表

    Returns:
        添加了 rsi 列的 DataFrame
    """
    if periods is None:
        periods = [6, 12, 24]

    close = df["close"]
    delta = close.diff()

    for period in periods:
        gain = delta.where(delta > 0, 0.0)
        loss = -delta.where(delta < 0, 0.0)

        avg_gain = gain.ewm(alpha=1 / period, min_periods=period).mean()
        avg_loss = loss.ewm(alpha=1 / period, min_periods=period).mean()

        rs = avg_gain / avg_loss.replace(0, np.nan)
        df[f"rsi{period}"] = 100 - (100 / (1 + rs))

    return df


# ==================== KDJ ====================

def kdj(df: pd.DataFrame, n: int = 9, m1: int = 3, m2: int = 3) -> pd.DataFrame:
    """
    KDJ 随机指标

    Args:
        df: 包含 high, low, close 列
        n: RSV 周期
        m1: K 平滑周期
        m2: D 平滑周期

    Returns:
        添加了 k, d, j 列的 DataFrame
    """
    low_n = df["low"].rolling(window=n, min_periods=n).min()
    high_n = df["high"].rolling(window=n, min_periods=n).max()

    rsv = (df["close"] - low_n) / (high_n - low_n) * 100
    rsv = rsv.fillna(50)

    k = rsv.ewm(com=m1 - 1, adjust=False).mean()
    d = k.ewm(com=m2 - 1, adjust=False).mean()
    j = 3 * k - 2 * d

    df["k"] = k
    df["d"] = d
    df["j"] = j
    return df


# ==================== 布林带 ====================

def boll(df: pd.DataFrame, period: int = 20, std_dev: float = 2.0) -> pd.DataFrame:
    """
    布林带指标

    Args:
        df: 包含 close 列
        period: 周期
        std_dev: 标准差倍数

    Returns:
        添加了 boll_upper, boll_mid, boll_lower 列的 DataFrame
    """
    mid = ma(df["close"], period)
    std = df["close"].rolling(window=period).std()

    df["boll_upper"] = mid + std_dev * std
    df["boll_mid"] = mid
    df["boll_lower"] = mid - std_dev * std
    df["boll_width"] = (df["boll_upper"] - df["boll_lower"]) / mid
    return df


# ==================== 成交量指标 ====================

def obv(df: pd.DataFrame) -> pd.DataFrame:
    """能量潮指标"""
    direction = np.sign(df["close"].diff())
    direction.iloc[0] = 0
    df["obv"] = (direction * df["vol"]).cumsum()
    df["obv_ma5"] = ma(df["obv"], 5)
    df["obv_ma10"] = ma(df["obv"], 10)
    return df


def volume_ratio(df: pd.DataFrame, period: int = 5) -> pd.DataFrame:
    """量比计算"""
    avg_vol = df["vol"].rolling(window=period).mean().shift(1)
    df["vol_ratio"] = df["vol"] / avg_vol.replace(0, np.nan)
    return df


# ==================== ATR ====================

def atr(df: pd.DataFrame, period: int = 14) -> pd.DataFrame:
    """真实波动幅度"""
    high = df["high"]
    low = df["low"]
    close = df["close"]

    tr1 = high - low
    tr2 = abs(high - close.shift(1))
    tr3 = abs(low - close.shift(1))
    tr = pd.concat([tr1, tr2, tr3], axis=1).max(axis=1)

    df["tr"] = tr
    df["atr"] = tr.rolling(window=period).mean()
    return df


# ==================== 动量指标 ====================

def momentum(df: pd.DataFrame, periods: list = None) -> pd.DataFrame:
    """
    动量指标

    计算 N 日收益率作为动量
    """
    if periods is None:
        periods = [5, 10, 20, 60]

    for p in periods:
        df[f"mom_{p}"] = df["close"].pct_change(p) * 100
    return df


# ==================== 综合计算 ====================

def compute_all_indicators(df: pd.DataFrame) -> pd.DataFrame:
    """
    一次性计算所有常用技术指标

    Args:
        df: 至少包含 open, high, low, close, vol 列

    Returns:
        添加了所有指标列的 DataFrame
    """
    df = df.copy()

    # 移动平均线
    df = multiple_ma(df, [5, 10, 20, 30, 60, 120])

    # MACD
    df = macd(df)

    # RSI
    df = rsi(df)

    # KDJ
    df = kdj(df)

    # 布林带
    df = boll(df)

    # 成交量指标
    df = obv(df)
    df = volume_ratio(df)

    # ATR
    df = atr(df)

    # 动量
    df = momentum(df)

    # 涨跌幅
    df["pct_chg"] = df["close"].pct_change() * 100

    # 波动率 (20日)
    df["volatility_20"] = df["pct_chg"].rolling(20).std()

    return df


# ==================== 信号辅助 ====================

def is_golden_cross(df: pd.DataFrame, fast_col: str = "ma5",
                    slow_col: str = "ma20") -> pd.Series:
    """均线金叉信号"""
    prev_fast = df[fast_col].shift(1)
    prev_slow = df[slow_col].shift(1)
    return (prev_fast <= prev_slow) & (df[fast_col] > df[slow_col])


def is_death_cross(df: pd.DataFrame, fast_col: str = "ma5",
                   slow_col: str = "ma20") -> pd.Series:
    """均线死叉信号"""
    prev_fast = df[fast_col].shift(1)
    prev_slow = df[slow_col].shift(1)
    return (prev_fast >= prev_slow) & (df[fast_col] < df[slow_col])


def is_macd_golden(df: pd.DataFrame) -> pd.Series:
    """MACD 金叉"""
    return is_golden_cross(df, "macd_dif", "macd_dea")


def is_rsi_oversold(df: pd.DataFrame, period: int = 6,
                    threshold: float = 20) -> pd.Series:
    """RSI 超卖"""
    col = f"rsi{period}"
    return df[col] < threshold if col in df.columns else pd.Series(False, index=df.index)


def is_rsi_overbought(df: pd.DataFrame, period: int = 6,
                      threshold: float = 80) -> pd.Series:
    """RSI 超买"""
    col = f"rsi{period}"
    return df[col] > threshold if col in df.columns else pd.Series(False, index=df.index)


def is_volume_breakout(df: pd.DataFrame, ratio: float = 2.0) -> pd.Series:
    """放量突破（成交量超过前5日均量的 ratio 倍）"""
    col = "vol_ratio"
    return df[col] > ratio if col in df.columns else pd.Series(False, index=df.index)


def is_price_above_ma(df: pd.DataFrame, ma_col: str = "ma20") -> pd.Series:
    """价格站上均线"""
    return df["close"] > df[ma_col] if ma_col in df.columns else pd.Series(False, index=df.index)


def is_price_support(df: pd.DataFrame, ma_col: str = "ma60") -> pd.Series:
    """均线支撑（最低价触及均线附近）"""
    if ma_col not in df.columns:
        return pd.Series(False, index=df.index)
    tolerance = df[ma_col] * 0.01  # 1% 容差
    return (df["low"] <= df[ma_col] + tolerance) & (df["close"] >= df[ma_col])

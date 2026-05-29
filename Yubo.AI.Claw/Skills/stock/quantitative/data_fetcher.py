"""
数据获取模块
============

集成 Tushare Pro API 和腾讯实时行情接口，
提供统一的股票数据获取接口，支持历史数据和实时行情。

Tushare Pro 接口文档:
- 日线行情: https://tushare.pro/document/2?doc_id=27
- 指数行情: https://tushare.pro/document/2?doc_id=106
- 复权因子: https://tushare.pro/document/2?doc_id=146
- 每日指标: https://tushare.pro/document/2?doc_id=362
"""

import time
import json
import logging
import requests
import pandas as pd
import numpy as np
from typing import Optional, List, Dict, Any, Union
from datetime import datetime, timedelta
from functools import lru_cache
from pathlib import Path

from .config import get_config

logger = logging.getLogger(__name__)


class TushareAPI:
    """
    Tushare Pro API 封装
    
    文档: https://tushare.pro/document/2
    日线行情(doc_id=27): daily, ts_code, trade_date, open, high, low, close, pre_close, change, pct_chg, vol, amount
    指数日线(doc_id=106): index_daily, ts_code, trade_date, open, high, low, close, pre_close, change, pct_chg, vol, amount
    每日指标(doc_id=362): daily_basic, ts_code, trade_date, close, turnover_rate, turnover_rate_f, volume_ratio, pe, pe_ttm, pb, ps, ps_ttm, dv_ratio, dv_ttm, total_share, float_share, free_share, total_mv, circ_mv
    """

    def __init__(self, token: str = ""):
        config = get_config()
        self.token = token or config.tushare.token
        self.api_url = config.tushare.api_url
        self.retry_count = config.tushare.retry_count
        self.retry_interval = config.tushare.retry_interval
        self._last_request_time = 0
        self._request_interval = 60.0 / config.tushare.rate_limit

    def _request(self, api_name: str, params: Dict[str, Any] = None,
                 fields: str = "") -> pd.DataFrame:
        """
        发送 Tushare API 请求

        Args:
            api_name: 接口名称 (如 daily, index_daily, daily_basic)
            params: 请求参数
            fields: 返回字段

        Returns:
            DataFrame
        """
        # 频率控制
        elapsed = time.time() - self._last_request_time
        if elapsed < self._request_interval:
            time.sleep(self._request_interval - elapsed)

        payload = {
            "api_name": api_name,
            "token": self.token,
            "params": params or {},
        }
        if fields:
            payload["fields"] = fields

        for attempt in range(self.retry_count):
            try:
                resp = requests.post(self.api_url, json=payload, timeout=30)
                self._last_request_time = time.time()
                data = resp.json()

                if data.get("code") != 0:
                    logger.warning(f"Tushare API error: {data.get('msg', 'Unknown')}")
                    if attempt < self.retry_count - 1:
                        time.sleep(self.retry_interval * (attempt + 1))
                        continue
                    return pd.DataFrame()

                df = pd.DataFrame(data.get("data", {}).get("items", []),
                                  columns=data.get("data", {}).get("fields", []))
                return df

            except Exception as e:
                logger.error(f"Tushare request failed (attempt {attempt + 1}): {e}")
                if attempt < self.retry_count - 1:
                    time.sleep(self.retry_interval * (attempt + 1))
                else:
                    raise

        return pd.DataFrame()

    # ==================== 指数数据 ====================

    def get_index_daily(self, ts_code: str = "000001.SH",
                        start_date: str = "", end_date: str = "",
                        period: int = 0) -> pd.DataFrame:
        """
        获取指数日线行情 (doc_id=106)
        
        Args:
            ts_code: 指数代码 (如 000001.SH 为上证指数)
            start_date: 开始日期 YYYYMMDD
            end_date: 结束日期 YYYYMMDD
            period: 如果大于0，自动计算 start_date

        Returns:
            DataFrame with columns: ts_code, trade_date, open, high, low, close,
                                     pre_close, change, pct_chg, vol, amount
        """
        if period > 0 and not start_date:
            end = end_date or datetime.now().strftime("%Y%m%d")
            start_dt = datetime.strptime(end, "%Y%m%d") - timedelta(days=period * 2)
            start_date = start_dt.strftime("%Y%m%d")

        params = {"ts_code": ts_code}
        if start_date:
            params["start_date"] = start_date
        if end_date:
            params["end_date"] = end_date

        df = self._request("index_daily", params)
        if df.empty:
            return df

        # 类型转换
        numeric_cols = ["open", "high", "low", "close", "pre_close", "change",
                         "pct_chg", "vol", "amount"]
        for col in numeric_cols:
            if col in df.columns:
                df[col] = pd.to_numeric(df[col], errors="coerce")

        df["trade_date"] = pd.to_datetime(df["trade_date"], format="%Y%m%d")
        df = df.sort_values("trade_date").reset_index(drop=True)

        return df

    def get_index_realtime(self, codes: List[str] = None) -> pd.DataFrame:
        """
        通过腾讯接口获取指数实时行情

        Args:
            codes: 指数代码列表 (如 ["sh000001", "sz399001"])

        Returns:
            DataFrame with realtime data
        """
        if codes is None:
            codes = ["sh000001", "sz399001", "sz399006", "sh000300"]

        symbols = ",".join(codes)
        url = f"https://qt.gtimg.cn/q={symbols}"

        try:
            resp = requests.get(url, timeout=10)
            text = resp.text.strip()

            results = []
            for line in text.split(";"):
                line = line.strip()
                if not line or "=" not in line:
                    continue
                try:
                    parts = line.split("~")
                    if len(parts) < 40:
                        continue
                    results.append({
                        "code": parts[2] if len(parts) > 2 else "",
                        "name": parts[1],
                        "price": float(parts[3]) if parts[3] else 0,
                        "last_close": float(parts[4]) if parts[4] else 0,
                        "open": float(parts[5]) if parts[5] else 0,
                        "high": float(parts[33]) if parts[33] else 0,
                        "low": float(parts[34]) if parts[34] else 0,
                        "change": float(parts[31]) if parts[31] else 0,
                        "pct_chg": float(parts[32]) if parts[32] else 0,
                        "volume": float(parts[6]) if parts[6] else 0,
                        "amount": float(parts[37]) if parts[37] else 0,
                    })
                except (ValueError, IndexError):
                    continue

            return pd.DataFrame(results)
        except Exception as e:
            logger.error(f"获取实时指数行情失败: {e}")
            return pd.DataFrame()

    # ==================== 个股数据 ====================

    def get_stock_daily(self, ts_code: str = "",
                        trade_date: str = "",
                        start_date: str = "",
                        end_date: str = "",
                        period: int = 0) -> pd.DataFrame:
        """
        获取个股日线行情 (doc_id=27)
        
        Args:
            ts_code: 股票代码 (如 600519.SH)
            trade_date: 交易日期
            start_date: 开始日期
            end_date: 结束日期
            period: 自动计算 start_date (交易日数近似)

        Returns:
            DataFrame with: ts_code, trade_date, open, high, low, close,
                            pre_close, change, pct_chg, vol, amount
        """
        if period > 0 and not start_date:
            end = end_date or datetime.now().strftime("%Y%m%d")
            start_dt = datetime.strptime(end, "%Y%m%d") - timedelta(days=period * 2)
            start_date = start_dt.strftime("%Y%m%d")

        params = {}
        if ts_code:
            params["ts_code"] = ts_code
        if trade_date:
            params["trade_date"] = trade_date
        if start_date:
            params["start_date"] = start_date
        if end_date:
            params["end_date"] = end_date

        df = self._request("daily", params)
        if df.empty:
            return df

        numeric_cols = ["open", "high", "low", "close", "pre_close", "change",
                         "pct_chg", "vol", "amount"]
        for col in numeric_cols:
            if col in df.columns:
                df[col] = pd.to_numeric(df[col], errors="coerce")

        df["trade_date"] = pd.to_datetime(df["trade_date"], format="%Y%m%d")
        df = df.sort_values("trade_date").reset_index(drop=True)

        return df

    def get_stock_realtime(self, symbols: List[str]) -> pd.DataFrame:
        """
        通过腾讯接口获取个股实时行情

        Args:
            symbols: 股票代码列表 (如 ["sh600519", "sz000001"])

        Returns:
            DataFrame with realtime data
        """
        codes_str = ",".join(symbols)
        url = f"https://qt.gtimg.cn/q={codes_str}"

        try:
            resp = requests.get(url, timeout=10)
            text = resp.text.strip()

            results = []
            for line in text.split(";"):
                line = line.strip()
                if not line or "=" not in line:
                    continue
                try:
                    parts = line.split("~")
                    if len(parts) < 40:
                        continue
                    results.append({
                        "code": parts[2] if len(parts) > 2 else "",
                        "name": parts[1],
                        "price": float(parts[3]) if parts[3] else 0,
                        "last_close": float(parts[4]) if parts[4] else 0,
                        "open": float(parts[5]) if parts[5] else 0,
                        "high": float(parts[33]) if parts[33] else 0,
                        "low": float(parts[34]) if parts[34] else 0,
                        "change": float(parts[31]) if parts[31] else 0,
                        "pct_chg": float(parts[32]) if parts[32] else 0,
                        "volume": float(parts[6]) if parts[6] else 0,  # 手
                        "amount": float(parts[37]) if parts[37] else 0,  # 万
                        "turnover": float(parts[38]) if parts[38] else 0,
                        "pe": float(parts[39]) if parts[39] else 0,
                    })
                except (ValueError, IndexError):
                    continue

            return pd.DataFrame(results)
        except Exception as e:
            logger.error(f"获取实时个股行情失败: {e}")
            return pd.DataFrame()

    def get_daily_basic(self, ts_code: str = "", trade_date: str = "",
                        start_date: str = "", end_date: str = "",
                        fields: str = "") -> pd.DataFrame:
        """
        获取每日指标数据 (doc_id=362)
        
        包含: turnover_rate, pe, pe_ttm, pb, ps, ps_ttm, 
              dv_ratio, total_share, float_share, free_share,
              total_mv, circ_mv, volume_ratio 等

        Args:
            ts_code: 股票代码
            trade_date: 交易日期 (YYYYMMDD)
            start_date: 开始日期
            end_date: 结束日期
            fields: 指定字段

        Returns:
            DataFrame
        """
        params = {}
        if ts_code:
            params["ts_code"] = ts_code
        if trade_date:
            params["trade_date"] = trade_date
        if start_date:
            params["start_date"] = start_date
        if end_date:
            params["end_date"] = end_date

        df = self._request("daily_basic", params, fields=fields)
        if df.empty:
            return df

        # 类型转换
        numeric_cols = ["close", "turnover_rate", "turnover_rate_f", "volume_ratio",
                         "pe", "pe_ttm", "pb", "ps", "ps_ttm", "dv_ratio", "dv_ttm",
                         "total_share", "float_share", "free_share", "total_mv", "circ_mv"]
        for col in numeric_cols:
            if col in df.columns:
                df[col] = pd.to_numeric(df[col], errors="coerce")

        df["trade_date"] = pd.to_datetime(df["trade_date"], format="%Y%m%d")
        return df

    # ==================== 基础数据 ====================

    def get_stock_basic(self, status: str = "L") -> pd.DataFrame:
        """
        获取股票基础信息

        Args:
            status: 上市状态 L-上市 D-退市 P-暂停上市

        Returns:
            DataFrame with: ts_code, symbol, name, area, industry, market, list_date
        """
        params = {"status": status}
        df = self._request("stock_basic", params,
                           fields="ts_code,symbol,name,area,industry,market,list_date")
        return df

    def get_trade_cal(self, exchange: str = "SSE",
                      start_date: str = "",
                      end_date: str = "") -> pd.DataFrame:
        """
        获取交易日历

        Returns:
            DataFrame with: exchange, cal_date, is_open, pretrade_date
        """
        params = {"exchange": exchange}
        if start_date:
            params["start_date"] = start_date
        if end_date:
            params["end_date"] = end_date

        df = self._request("trade_cal", params)
        if not df.empty and "is_open" in df.columns:
            df = df[df["is_open"] == 1].reset_index(drop=True)
        return df

    def get_concept(self, src: str = "ts") -> pd.DataFrame:
        """获取概念板块列表"""
        return self._request("concept", {"src": src})

    def get_concept_detail(self, id: str = "") -> pd.DataFrame:
        """获取概念板块成分"""
        params = {}
        if id:
            params["id"] = id
        return self._request("concept_detail", params)

    # ==================== 辅助方法 ====================

    @staticmethod
    def code_to_tushare(code: str) -> str:
        """
        将纯数字代码转为 Tushare 格式
        600519 -> 600519.SH, 000001 -> 000001.SZ, 300001 -> 300001.SZ
        """
        code = code.strip()
        if "." in code:
            return code
        if code.startswith("6"):
            return f"{code}.SH"
        elif code.startswith("0") or code.startswith("3"):
            return f"{code}.SZ"
        elif code.startswith("4") or code.startswith("8"):
            return f"{code}.BJ"
        return code

    @staticmethod
    def code_to_tencent(code: str) -> str:
        """
        将纯数字代码转为腾讯接口格式
        600519 -> sh600519, 000001 -> sz000001
        """
        code = code.strip().replace(".SH", "").replace(".SZ", "").replace(".BJ", "")
        if code.startswith("6"):
            return f"sh{code}"
        elif code.startswith("0") or code.startswith("3"):
            return f"sz{code}"
        elif code.startswith("4") or code.startswith("8"):
            return f"bj{code}"
        return code

    def get_recent_trade_date(self, n: int = 1) -> str:
        """获取最近第 n 个交易日期 (YYYYMMDD)"""
        today = datetime.now()
        end = today.strftime("%Y%m%d")
        start = (today - timedelta(days=n * 5)).strftime("%Y%m%d")

        df = self.get_trade_cal(start_date=start, end_date=end)
        if df.empty:
            return end

        dates = df["cal_date"].tolist()
        if len(dates) >= n:
            return dates[-n]
        return dates[-1] if dates else end


class DataCache:
    """简单的文件缓存"""

    def __init__(self, cache_dir: str = ""):
        config = get_config()
        self.cache_dir = Path(cache_dir or config.cache_dir)
        self.cache_dir.mkdir(parents=True, exist_ok=True)

    def _key_to_path(self, key: str) -> Path:
        safe_key = key.replace("/", "_").replace("\\", "_").replace(":", "_")
        return self.cache_dir / f"{safe_key}.parquet"

    def get(self, key: str, max_age_hours: float = 4) -> Optional[pd.DataFrame]:
        path = self._key_to_path(key)
        if not path.exists():
            return None
        age = (datetime.now().timestamp() - path.stat().st_mtime) / 3600
        if age > max_age_hours:
            return None
        try:
            return pd.read_parquet(path)
        except Exception:
            return None

    def set(self, key: str, df: pd.DataFrame):
        try:
            df.to_parquet(self._key_to_path(key), index=False)
        except Exception as e:
            logger.warning(f"Cache write failed: {e}")


class DataFetcher:
    """
    数据获取统一接口
    
    封装 TushareAPI 和 DataCache，提供便捷的数据获取方法。
    """

    def __init__(self, token: str = ""):
        self.api = TushareAPI(token)
        self.cache = DataCache()

    def get_market_data(self, index_code: str = "000001.SH",
                        days: int = 120) -> pd.DataFrame:
        """
        获取大盘指数数据

        Args:
            index_code: 指数代码
            days: 获取天数

        Returns:
            DataFrame with OHLCV data
        """
        cache_key = f"index_daily_{index_code}_{days}"
        cached = self.cache.get(cache_key, max_age_hours=2)
        if cached is not None:
            return cached

        df = self.api.get_index_daily(index_code, period=days)
        if not df.empty:
            self.cache.set(cache_key, df)
        return df

    def get_stock_data(self, ts_code: str, days: int = 120) -> pd.DataFrame:
        """获取个股历史数据"""
        cache_key = f"stock_daily_{ts_code}_{days}"
        cached = self.cache.get(cache_key, max_age_hours=4)
        if cached is not None:
            return cached

        df = self.api.get_stock_daily(ts_code=ts_code, period=days)
        if not df.empty:
            self.cache.set(cache_key, df)
        return df

    def get_all_today_basic(self, trade_date: str = "") -> pd.DataFrame:
        """
        获取全市场每日指标 (doc_id=362)
        
        这是选股的核心数据源，包含 PE/PB/市值/换手率等
        """
        if not trade_date:
            trade_date = self.api.get_recent_trade_date()

        cache_key = f"daily_basic_{trade_date}"
        cached = self.cache.get(cache_key, max_age_hours=8)
        if cached is not None:
            return cached

        df = self.api.get_daily_basic(trade_date=trade_date)
        if not df.empty:
            self.cache.set(cache_key, df)
        return df

    def get_stock_list(self) -> pd.DataFrame:
        """获取全部上市股票列表"""
        cache_key = "stock_basic_L"
        cached = self.cache.get(cache_key, max_age_hours=24)
        if cached is not None:
            return cached

        df = self.api.get_stock_basic()
        if not df.empty:
            self.cache.set(cache_key, df)
        return df

    def get_batch_stock_data(self, ts_codes: List[str],
                              days: int = 60) -> Dict[str, pd.DataFrame]:
        """
        批量获取多只股票的历史数据
        
        注意: 如果列表太长，使用 trade_date 方式获取全市场数据更高效
        """
        results = {}
        for code in ts_codes:
            df = self.get_stock_data(code, days=days)
            if not df.empty:
                results[code] = df
        return results

"""
系统配置模块
============

管理 Tushare API Token、数据路径、策略参数等全局配置。
支持从环境变量、配置文件加载配置。
"""

import os
import json
from dataclasses import dataclass, field
from typing import Optional, Dict, List
from pathlib import Path


@dataclass
class TushareConfig:
    """Tushare 数据源配置"""
    token: str = ""  # Tushare Pro API Token，需用户自行申请
    api_url: str = "https://api.tushare.pro"
    # 接口频率限制（每分钟请求次数）
    rate_limit: int = 200
    # 重试次数
    retry_count: int = 3
    # 重试间隔（秒）
    retry_interval: float = 0.5


@dataclass
class MarketConfig:
    """大盘监控配置"""
    # 主要指数代码
    index_codes: Dict[str, str] = field(default_factory=lambda: {
        "上证指数": "000001.SH",
        "深证成指": "399001.SZ",
        "创业板指": "399006.SZ",
        "科创50": "000688.SH",
        "沪深300": "000300.SH",
        "中证500": "000905.SH",
        "中证1000": "000852.SH",
    })
    # 大盘趋势判断周期（交易日）
    trend_period: int = 20
    # 短期均线周期
    short_ma: int = 5
    # 中期均线周期
    mid_ma: int = 20
    # 长期均线周期
    long_ma: int = 60
    # 牛熊分界线周期
    bull_bear_ma: int = 120


@dataclass
class ScreenerConfig:
    """股票筛选配置"""
    # 市值范围（亿元）
    min_market_cap: float = 20.0
    max_market_cap: float = 10000.0
    # 最小日成交额（万元）
    min_amount: float = 5000.0
    # 涨跌幅范围
    min_pct_change: float = -8.0
    max_pct_change: float = 8.0
    # 换手率范围
    min_turnover: float = 1.0
    max_turnover: float = 30.0
    # 市盈率范围
    min_pe: float = 0.0
    max_pe: float = 100.0
    # 市净率范围
    min_pb: float = 0.5
    max_pb: float = 20.0
    # ROE 最低要求
    min_roe: float = 8.0
    # 排除 ST 股
    exclude_st: bool = True
    # 排除新股（上市不足 N 天）
    min_list_days: int = 60
    # 排除北交所
    exclude_bse: bool = True


@dataclass
class StrategyConfig:
    """策略配置"""
    # 动量策略参数
    momentum_period: int = 20
    momentum_top_n: int = 50
    # 反转策略参数
    reversal_period: int = 5
    reversal_oversold_rsi: float = 30.0
    # 突破策略参数
    breakout_period: int = 20
    breakout_volume_ratio: float = 1.5
    # 多因子权重
    factor_weights: Dict[str, float] = field(default_factory=lambda: {
        "momentum": 0.25,
        "value": 0.20,
        "quality": 0.20,
        "growth": 0.15,
        "technical": 0.20,
    })


@dataclass
class RiskConfig:
    """风控配置"""
    # 单只股票最大仓位比例
    max_position_pct: float = 0.15
    # 单日最大止损比例
    daily_stop_loss: float = -0.05
    # 总仓位最大止损比例
    total_stop_loss: float = -0.08
    # 最大持仓数量
    max_holdings: int = 10
    # 行业集中度限制（单行业最大占比）
    max_industry_pct: float = 0.30
    # 连续亏损天数触发暂停
    max_consecutive_loss_days: int = 3
    # 大盘弱势时最大仓位
    weak_market_max_position: float = 0.30


@dataclass
class BacktestConfig:
    """回测配置"""
    # 初始资金（元）
    initial_capital: float = 1_000_000.0
    # 手续费率
    commission_rate: float = 0.0003
    # 印花税率（卖出）
    stamp_tax_rate: float = 0.001
    # 滑点（元）
    slippage: float = 0.01
    # 基准指数
    benchmark: str = "000300.SH"


@dataclass
class SystemConfig:
    """系统总配置"""
    tushare: TushareConfig = field(default_factory=TushareConfig)
    market: MarketConfig = field(default_factory=MarketConfig)
    screener: ScreenerConfig = field(default_factory=ScreenerConfig)
    strategy: StrategyConfig = field(default_factory=StrategyConfig)
    risk: RiskConfig = field(default_factory=RiskConfig)
    backtest: BacktestConfig = field(default_factory=BacktestConfig)
    # 数据缓存目录
    cache_dir: str = str(Path.home() / ".quant_cache")
    # 日志级别
    log_level: str = "INFO"

    def save(self, filepath: str):
        """保存配置到 JSON 文件"""
        import dataclasses
        with open(filepath, "w", encoding="utf-8") as f:
            json.dump(dataclasses.asdict(self), f, ensure_ascii=False, indent=2)

    @classmethod
    def load(cls, filepath: str) -> "SystemConfig":
        """从 JSON 文件加载配置"""
        with open(filepath, "r", encoding="utf-8") as f:
            data = json.load(f)
        config = cls()
        if "tushare" in data:
            config.tushare = TushareConfig(**data["tushare"])
        if "market" in data:
            config.market = MarketConfig(**data["market"])
        if "screener" in data:
            config.screener = ScreenerConfig(**data["screener"])
        if "strategy" in data:
            config.strategy = StrategyConfig(**data["strategy"])
        if "risk" in data:
            config.risk = RiskConfig(**data["risk"])
        if "backtest" in data:
            config.backtest = BacktestConfig(**data["backtest"])
        return config

    @classmethod
    def from_env(cls) -> "SystemConfig":
        """从环境变量创建配置"""
        config = cls()
        config.tushare.token = os.environ.get("TUSHARE_TOKEN", "")
        config.cache_dir = os.environ.get("QUANT_CACHE_DIR", config.cache_dir)
        config.log_level = os.environ.get("QUANT_LOG_LEVEL", "INFO")
        return config


# 全局配置单例
_config: Optional[SystemConfig] = None


def get_config() -> SystemConfig:
    """获取全局配置"""
    global _config
    if _config is None:
        _config = SystemConfig.from_env()
    return _config


def set_config(config: SystemConfig):
    """设置全局配置"""
    global _config
    _config = config


def init_config(token: str = "", config_file: str = "") -> SystemConfig:
    """
    初始化配置
    
    Args:
        token: Tushare API Token
        config_file: 配置文件路径（可选）
    
    Returns:
        SystemConfig 实例
    """
    if config_file and Path(config_file).exists():
        config = SystemConfig.load(config_file)
    else:
        config = SystemConfig.from_env()

    if token:
        config.tushare.token = token

    # 确保缓存目录存在
    Path(config.cache_dir).mkdir(parents=True, exist_ok=True)

    set_config(config)
    return config

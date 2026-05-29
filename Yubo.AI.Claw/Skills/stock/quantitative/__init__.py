"""
智能量化交易系统 (Smart Quantitative Trading System)
====================================================

基于大盘走势的智能选股系统，集成 Tushare Pro 数据源，
支持技术分析、基本面分析、多因子选股、风控管理和策略回测。

模块说明:
- config: 系统配置管理
- data_fetcher: 数据获取层（Tushare + 腾讯实时接口）
- indicators: 技术指标计算引擎
- market_analyzer: 大盘走势分析与趋势判断
- stock_screener: 多条件股票筛选引擎
- strategies: 交易策略库
- quant_engine: 量化引擎核心调度
- risk_manager: 风险管理模块
- backtest: 策略回测框架
"""

__version__ = "1.0.0"
__author__ = "Yubo.AI"

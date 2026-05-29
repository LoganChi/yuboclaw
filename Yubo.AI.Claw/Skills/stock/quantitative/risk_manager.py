"""
风险管理模块
============

提供仓位管理、止损止盈、回撤控制等风控功能。

核心功能:
- 单只股票仓位控制
- 总仓位控制（与大盘环境联动）
- 止损止盈管理
- 行业集中度控制
- 最大回撤控制
- 交易频率限制
"""

import pandas as pd
import numpy as np
from typing import Dict, List, Optional, Tuple
from dataclasses import dataclass, field
from datetime import datetime, date

from .config import get_config, RiskConfig
from .market_analyzer import MarketAnalyzer, MarketTrend

import logging

logger = logging.getLogger(__name__)


@dataclass
class Position:
    """持仓信息"""
    ts_code: str
    name: str = ""
    shares: int = 0
    cost_price: float = 0.0
    current_price: float = 0.0
    buy_date: str = ""
    industry: str = ""
    stop_loss_price: float = 0.0
    take_profit_price: float = 0.0

    @property
    def market_value(self) -> float:
        return self.shares * self.current_price

    @property
    def cost_value(self) -> float:
        return self.shares * self.cost_price

    @property
    def profit(self) -> float:
        return self.market_value - self.cost_value

    @property
    def profit_pct(self) -> float:
        if self.cost_price == 0:
            return 0
        return (self.current_price - self.cost_price) / self.cost_price * 100


@dataclass
class TradeRecord:
    """交易记录"""
    ts_code: str
    direction: str  # buy / sell
    price: float
    shares: int
    amount: float
    date: str
    reason: str = ""
    profit: float = 0.0


class Portfolio:
    """投资组合"""

    def __init__(self, initial_capital: float = 1_000_000):
        self.initial_capital = initial_capital
        self.cash = initial_capital
        self.positions: Dict[str, Position] = {}
        self.trade_history: List[TradeRecord] = []
        self.daily_values: List[Dict] = []

    @property
    def total_value(self) -> float:
        """总资产"""
        pos_value = sum(p.market_value for p in self.positions.values())
        return self.cash + pos_value

    @property
    def position_value(self) -> float:
        """持仓市值"""
        return sum(p.market_value for p in self.positions.values())

    @property
    def position_ratio(self) -> float:
        """仓位比例"""
        return self.position_value / self.total_value if self.total_value > 0 else 0

    @property
    def total_profit(self) -> float:
        """总盈亏"""
        return self.total_value - self.initial_capital

    @property
    def total_profit_pct(self) -> float:
        """总收益率"""
        if self.initial_capital == 0:
            return 0
        return self.total_profit / self.initial_capital * 100

    def add_position(self, ts_code: str, name: str, shares: int,
                     price: float, industry: str = "") -> bool:
        """添加持仓"""
        amount = shares * price

        if amount > self.cash:
            logger.warning(f"资金不足: 需要 {amount:.0f}，可用 {self.cash:.0f}")
            return False

        if ts_code in self.positions:
            # 加仓
            pos = self.positions[ts_code]
            total_cost = pos.cost_value + amount
            total_shares = pos.shares + shares
            pos.cost_price = total_cost / total_shares
            pos.shares = total_shares
        else:
            self.positions[ts_code] = Position(
                ts_code=ts_code,
                name=name,
                shares=shares,
                cost_price=price,
                current_price=price,
                buy_date=datetime.now().strftime("%Y-%m-%d"),
                industry=industry,
            )

        self.cash -= amount

        self.trade_history.append(TradeRecord(
            ts_code=ts_code,
            direction="buy",
            price=price,
            shares=shares,
            amount=amount,
            date=datetime.now().strftime("%Y-%m-%d"),
            reason="买入建仓",
        ))

        return True

    def remove_position(self, ts_code: str, price: float,
                        reason: str = "") -> Optional[float]:
        """
        清仓卖出

        Returns:
            盈亏金额
        """
        if ts_code not in self.positions:
            return None

        pos = self.positions[ts_code]
        pos.current_price = price
        amount = pos.market_value
        profit = pos.profit

        self.cash += amount

        self.trade_history.append(TradeRecord(
            ts_code=ts_code,
            direction="sell",
            price=price,
            shares=pos.shares,
            amount=amount,
            date=datetime.now().strftime("%Y-%m-%d"),
            reason=reason,
            profit=profit,
        ))

        del self.positions[ts_code]
        return profit

    def update_prices(self, prices: Dict[str, float]):
        """更新持仓价格"""
        for code, price in prices.items():
            if code in self.positions:
                self.positions[code].current_price = price

    def get_industry_distribution(self) -> Dict[str, float]:
        """行业分布"""
        total = self.position_value
        if total == 0:
            return {}

        dist = {}
        for pos in self.positions.values():
            industry = pos.industry or "未知"
            dist[industry] = dist.get(industry, 0) + pos.market_value

        return {k: v / total for k, v in dist.items()}

    def snapshot(self) -> Dict:
        """当前快照"""
        return {
            "date": datetime.now().strftime("%Y-%m-%d"),
            "total_value": self.total_value,
            "cash": self.cash,
            "position_value": self.position_value,
            "position_ratio": self.position_ratio,
            "total_profit": self.total_profit,
            "total_profit_pct": round(self.total_profit_pct, 2),
            "holding_count": len(self.positions),
            "holdings": [
                {
                    "code": p.ts_code,
                    "name": p.name,
                    "shares": p.shares,
                    "cost": p.cost_price,
                    "current": p.current_price,
                    "profit_pct": round(p.profit_pct, 2),
                    "market_value": p.market_value,
                }
                for p in self.positions.values()
            ],
        }


class RiskManager:
    """
    风险管理器

    根据风控规则对交易进行审核和控制
    """

    def __init__(self, config: RiskConfig = None):
        self.config = config or get_config().risk
        self.consecutive_losses = 0
        self.max_drawdown = 0.0
        self.peak_value = 0.0
        self._suspended = False
        self._suspend_reason = ""

    def check_buy(self, portfolio: Portfolio, ts_code: str,
                  price: float, shares: int,
                  industry: str = "",
                  market_trend: str = "") -> Tuple[bool, str]:
        """
        买入风控检查

        Returns:
            (是否允许, 原因)
        """
        # 检查是否暂停交易
        if self._suspended:
            return False, f"交易已暂停: {self._suspend_reason}"

        amount = price * shares
        total_after = portfolio.total_value  # 近似

        # 1. 资金检查
        if amount > portfolio.cash:
            return False, f"资金不足 (需要 {amount:.0f}，可用 {portfolio.cash:.0f})"

        # 2. 单只股票仓位限制
        max_position = portfolio.total_value * self.config.max_position_pct
        if amount > max_position:
            return False, f"超出单只股票仓位限制 ({self.config.max_position_pct:.0%})"

        # 3. 持仓数量限制
        if ts_code not in portfolio.positions and len(portfolio.positions) >= self.config.max_holdings:
            return False, f"持仓数量已达上限 ({self.config.max_holdings})"

        # 4. 行业集中度检查
        if industry:
            ind_dist = portfolio.get_industry_distribution()
            current_pct = ind_dist.get(industry, 0)
            new_pct = current_pct + amount / portfolio.total_value
            if new_pct > self.config.max_industry_pct:
                return False, f"行业 '{industry}' 集中度超标 ({new_pct:.1%} > {self.config.max_industry_pct:.0%})"

        # 5. 大盘弱势时仓位限制
        if market_trend in ("熊市", "强势熊市"):
            max_pos_ratio = self.config.weak_market_max_position
            if portfolio.position_ratio + amount / portfolio.total_value > max_pos_ratio:
                return False, f"弱势市场仓位限制 ({max_pos_ratio:.0%})"

        # 6. 连续亏损暂停
        if self.consecutive_losses >= self.config.max_consecutive_loss_days:
            self._suspended = True
            self._suspend_reason = f"连续亏损 {self.consecutive_losses} 天，暂停交易"
            return False, self._suspend_reason

        return True, "风控通过"

    def check_sell(self, portfolio: Portfolio, ts_code: str,
                   price: float) -> Tuple[bool, str, str]:
        """
        卖出风控检查

        Returns:
            (是否需要卖出, 原因, 动作)
        """
        if ts_code not in portfolio.positions:
            return False, "未持有", ""

        pos = portfolio.positions[ts_code]
        pos.current_price = price
        profit_pct = pos.profit_pct

        # 1. 止损
        if profit_pct <= self.config.daily_stop_loss * 100:
            return True, f"触发止损 (亏损 {profit_pct:.1f}%)", "止损"

        # 2. 检查是否触及止损价
        if pos.stop_loss_price > 0 and price <= pos.stop_loss_price:
            return True, f"触及止损价 {pos.stop_loss_price:.2f}", "止损"

        # 3. 检查止盈
        if pos.take_profit_price > 0 and price >= pos.take_profit_price:
            return True, f"触及止盈价 {pos.take_profit_price:.2f}", "止盈"

        return False, "未触发卖出条件", ""

    def calculate_stop_loss(self, buy_price: float,
                             atr: float = 0) -> float:
        """
        计算止损价

        Args:
            buy_price: 买入价
            atr: 平均真实波动幅度（可选）

        Returns:
            止损价
        """
        if atr > 0:
            # 基于 ATR 的止损（2倍ATR）
            return buy_price - 2 * atr
        else:
            # 固定比例止损
            return buy_price * (1 - abs(self.config.daily_stop_loss))

    def calculate_take_profit(self, buy_price: float,
                               risk_reward_ratio: float = 2.0,
                               stop_loss_price: float = 0) -> float:
        """
        计算止盈价

        Args:
            buy_price: 买入价
            risk_reward_ratio: 盈亏比
            stop_loss_price: 止损价

        Returns:
            止盈价
        """
        if stop_loss_price <= 0:
            stop_loss_price = self.calculate_stop_loss(buy_price)

        risk = buy_price - stop_loss_price
        return buy_price + risk * risk_reward_ratio

    def update_drawdown(self, current_value: float):
        """更新回撤数据"""
        if current_value > self.peak_value:
            self.peak_value = current_value

        if self.peak_value > 0:
            dd = (current_value - self.peak_value) / self.peak_value
            self.max_drawdown = min(self.max_drawdown, dd)

    def reset_suspension(self):
        """重置交易暂停状态"""
        self._suspended = False
        self._suspend_reason = ""
        self.consecutive_losses = 0

    def get_risk_report(self, portfolio: Portfolio) -> Dict:
        """风险报告"""
        total = portfolio.total_value

        # 个股风险
        stock_risks = []
        for pos in portfolio.positions.values():
            risk = "低"
            if pos.profit_pct < -5:
                risk = "高"
            elif pos.profit_pct < -2:
                risk = "中"

            stock_risks.append({
                "code": pos.ts_code,
                "name": pos.name,
                "profit_pct": round(pos.profit_pct, 2),
                "position_pct": round(pos.market_value / total * 100, 1),
                "risk": risk,
            })

        # 行业集中度
        ind_dist = portfolio.get_industry_distribution()
        concentrated = [k for k, v in ind_dist.items()
                        if v > self.config.max_industry_pct * 0.8]

        return {
            "total_value": total,
            "position_ratio": f"{portfolio.position_ratio:.1%}",
            "holding_count": len(portfolio.positions),
            "max_drawdown": f"{self.max_drawdown:.2%}",
            "suspended": self._suspended,
            "suspend_reason": self._suspend_reason,
            "concentrated_industries": concentrated,
            "stock_risks": sorted(stock_risks, key=lambda x: x["profit_pct"]),
        }

    def suggest_position_size(self, portfolio: Portfolio,
                               price: float,
                               market_score: float = 50) -> int:
        """
        建议买入数量

        根据总资金、单股限制、大盘环境综合计算
        """
        total = portfolio.total_value

        # 基础仓位
        base_pct = self.config.max_position_pct

        # 大盘调节
        if market_score < 40:
            base_pct *= 0.5
        elif market_score < 55:
            base_pct *= 0.75

        # 已持仓调节
        if portfolio.position_ratio > 0.7:
            base_pct *= 0.5

        max_amount = total * base_pct
        shares = int(max_amount / price / 100) * 100  # 按手数取整

        return max(shares, 0)

# 风险分析

系统性风险度量方法论：VaR/CVaR 计算、Monte Carlo 模拟、压力测试、尾部风险分析。

## 风险度量方法

### 1. VaR（Value at Risk）

定义：在给定置信水平和时间范围下的最大预期损失。

| 方法 | 实现 | 优点 | 缺点 |
|------|------|------|------|
| 历史模拟 | 排序历史收益率取分位数 | 无分布假设 | 依赖历史样本 |
| 参数法（正态） | `VaR = μ - z_α × σ` | 计算简单 | 假设正态分布，低估风险 |
| Monte Carlo | 模拟 N 条路径取分位数 | 灵活 | 计算量大 |

```python
import numpy as np
import pandas as pd

def historical_var(returns: pd.Series, confidence: float = 0.95, horizon: int = 1) -> float:
    """
    历史模拟法 VaR
    Args:
        returns: 日收益率序列
        confidence: 置信水平，常用 0.95 或 0.99
        horizon: 持有天数，默认 1
    Returns:
        VaR 值（正数表示损失）
    """
    sorted_returns = returns.sort_values()
    index = int((1 - confidence) * len(sorted_returns))
    var_1d = -sorted_returns.iloc[index]
    return var_1d * np.sqrt(horizon)
```

```python
from scipy.stats import norm

def parametric_var(returns: pd.Series, confidence: float = 0.95, horizon: int = 1) -> float:
    """参数法 VaR"""
    mu = returns.mean()
    sigma = returns.std()
    z = norm.ppf(1 - confidence)
    var_1d = -(mu + z * sigma)
    return var_1d * np.sqrt(horizon)
```

### 2. CVaR / ES（条件风险价值）

CVaR 是超过 VaR 阈值部分的平均损失，比 VaR 更保守，满足次可加性。

```python
def historical_cvar(returns: pd.Series, confidence: float = 0.95) -> float:
    """CVaR = 超过 VaR 的所有损失的平均值"""
    var = historical_var(returns, confidence)
    tail_losses = returns[returns < -var]
    return -tail_losses.mean() if len(tail_losses) > 0 else var
```

| 指标 | VaR(95%) | CVaR(95%) | 说明 |
|------|----------|-----------|------|
| 典型值 | -2.1% | -3.4% | CVaR 通常是 VaR 的 1.3-1.8 倍 |
| 次可加性 | 不满足 | 满足 | CVaR 可用于组合风险分解 |
| 监管趋势 | Basel II | Basel III | 监管正在向 CVaR 转向 |

### 3. 最大回撤分析

```python
def max_drawdown_analysis(equity: pd.Series) -> dict:
    """最大回撤详细分析，含恢复期"""
    peak = equity.cummax()
    drawdown = (equity - peak) / peak
    max_dd = drawdown.min()
    trough_idx = drawdown.idxmin()
    peak_idx = equity[:trough_idx].idxmax()
    recovery = equity[trough_idx:][equity[trough_idx:] >= equity[peak_idx]]
    recovery_date = recovery.index[0] if len(recovery) > 0 else None

    return {
        'max_drawdown': max_dd,
        'peak_date': peak_idx,
        'trough_date': trough_idx,
        'recovery_date': recovery_date,
        'underwater_days': (trough_idx - peak_idx).days,
        'recovery_days': (recovery_date - trough_idx).days if recovery_date else None
    }
```

### 4. Monte Carlo 模拟

```python
def monte_carlo_gbm(S0: float, mu: float, sigma: float,
                     T: int = 252, n_paths: int = 10000) -> np.ndarray:
    """
    几何布朗运动模拟
    Args:
        S0: 初始价格
        mu: 年化收益率
        sigma: 年化波动率
        T: 模拟天数
        n_paths: 路径数
    """
    dt = 1 / 252
    Z = np.random.standard_normal((n_paths, T))
    log_returns = (mu - 0.5 * sigma**2) * dt + sigma * np.sqrt(dt) * Z
    prices = S0 * np.exp(np.cumsum(log_returns, axis=1))
    return prices


def analyze_mc_results(paths: np.ndarray, confidence: float = 0.95) -> dict:
    """Monte Carlo 结果分析"""
    final_prices = paths[:, -1]
    returns = final_prices / paths[:, 0] - 1

    return {
        'mean_return': np.mean(returns),
        'median_return': np.median(returns),
        'std_return': np.std(returns),
        'var': -np.percentile(returns, (1 - confidence) * 100),
        'cvar': -np.mean(returns[returns < -np.percentile(returns, (1-confidence)*100)]),
        'prob_loss': np.mean(returns < 0),
        'worst_5pct': np.percentile(returns, 5),
        'best_5pct': np.percentile(returns, 95),
    }
```

## 压力测试

### 历史场景

| 场景 | 时间段 | A 股回撤 | 美股回撤 | BTC 回撤 |
|------|--------|---------|---------|---------|
| 2008 金融危机 | 2008.01-2008.10 | -65% | -50% | N/A |
| 2015 股灾 | 2015.06-2015.08 | -45% | -10% | -20% |
| 2018 贸易战 | 2018.01-2018.12 | -25% | -20% | -80% |
| 2020 COVID | 2020.01-2020.03 | -15% | -35% | -50% |
| 2022 加息周期 | 2022.01-2022.10 | -20% | -25% | -65% |

### 假设场景

```python
STRESS_SCENARIOS = {
    'rate_shock_up_100bp': {      # 利率冲击
        'equity': -0.10, 'bond_10y': -0.08, 'gold': +0.05, 'btc': -0.15
    },
    'credit_crisis': {             # 信用危机
        'equity': -0.25, 'bond_10y': +0.05, 'credit_bond': -0.15, 'btc': -0.30
    },
    'liquidity_dry_up': {          # 流动性枯竭
        'equity': -0.20, 'bond_10y': -0.05, 'gold': -0.05, 'btc': -0.40
    },
    'geopolitical_conflict': {     # 地缘冲突
        'equity': -0.15, 'bond_10y': +0.03, 'gold': +0.15, 'oil': +0.30, 'btc': -0.20
    },
}
```

### 压力测试步骤

1. 选择场景（历史或假设）
2. 应用冲击：`portfolio_loss = Σ(weight_i × shock_i × position_i)`
3. 计算组合损失
4. 对比风险预算，判断是否触发止损

## 尾部风险分析

### POT 方法（超阈值峰值）

```python
from scipy.stats import genpareto

def fit_gpd_tail(returns: pd.Series, threshold_pct: float = 5.0) -> dict:
    """用广义 Pareto 分布拟合尾部"""
    threshold = np.percentile(returns, threshold_pct)
    exceedances = threshold - returns[returns < threshold]  # 取正数
    shape, loc, scale = genpareto.fit(exceedances)

    return {
        'threshold': threshold,
        'n_exceedances': len(exceedances),
        'shape_xi': shape,       # ξ>0 胖尾（危险），ξ=0 指数尾，ξ<0 有界尾
        'scale_sigma': scale,
        'tail_type': 'fat tail (dangerous)' if shape > 0 else 'thin tail (safer)',
    }
```

### 尾部指标

| 指标 | 计算 | 含义 |
|------|------|------|
| 峰度 | `returns.kurtosis()` | >3 为胖尾，A 股通常在 4-8 |
| 偏度 | `returns.skew()` | <0 左偏（大跌比大涨更常见） |
| Tail ratio | 最差 5% / 最好 5% | >1 表示下行风险更大 |

## 市场规则差异

| 市场 | 交易规则 | 对风险的影响 |
|------|---------|-------------|
| A 股 | T+1、涨跌停 10%/20%、不能做空、100 股一手 | 流动性风险集中、无法日内止损 |
| 美股 | T+0、无涨跌停、可做空 | 流动性好但波动可能更大 |
| 港股 | T+0、无涨跌停 | 与 A 股相关性高但规则不同 |
| Crypto | 7×24、funding fee、杠杆 | 尾部风险极大，爆仓风险 |

## 重要提醒

1. **VaR 不是最大损失**：VaR 只说"95% 概率损失不超过 X"，剩下 5% 可能远比 X 糟
2. **正态假设是危险的**：金融收益率几乎都是胖尾的，参数法 VaR 会低估风险
3. **历史不代表未来**：历史模拟在结构性断裂时会失效
4. **相关性不稳定**：正常市场的相关性矩阵在危机时会崩溃（相关性趋向 1）
5. **Monte Carlo 种子**：设置随机种子保证可复现，至少 10,000 条路径
6. **持有期缩放**：平方根时间规则仅在 i.i.d. 假设下成立，有自相关时不准确

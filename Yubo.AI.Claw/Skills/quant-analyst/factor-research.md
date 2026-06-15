# 因子研究

因子是横截面排序预测力的度量。IC/IR 好 ≠ 能赚钱，但 IC/IR 不好 = 因子没有预测力。

## 可用工具

### 因子分析器（factor_analyzer.py）

计算 IC/IR 和分层回测：

```bash
python Skills/stock/quantitative/factor_analyzer.py \
  --factor factor.csv \
  --return return.csv \
  --output ./factor_output \
  --n-groups 5
```

**输入文件格式**（wide panel，index=日期, columns=标的代码）：
- `factor.csv`: 因子值
- `return.csv`: T+1 收益率（forward return）

**输出**：
- `ic_series.csv`: 每日 IC 时序
- `ic_summary.json`: IC 均值/标准差/IR/IC>0 比例
- `group_equity.csv`: 5 组累计净值

### 回测执行器（signal_engine_runner.py）

从文件加载 SignalEngine 并执行回测：

```bash
python Skills/stock/quantitative/signal_engine_runner.py \
  --config config.json \
  --signal-engine signal_engine.py \
  --output ./run_dir
```

**输出**：
- `metrics.json`: 回测指标
- `equity.csv`: 每日净值
- `trades.csv`: 交易记录
- `run_card.json`: 运行卡片

## 因子研究最小闭环

```
1. 定义因子公式
2. 准备数据：获取 OHLCV，计算因子值（wide panel 格式）
3. 计算 forward return（T+1 收益率）
4. 运行 factor_analyzer.py 得到 IC/IR
5. 如果 IC/IR 合格，将因子包装为 SignalEngine
6. 运行 signal_engine_runner.py 做完整回测
7. 读 metrics.json，按 Hard Gates 判断
```

## 准备因子数据（wide panel）

因子分析器需要 wide panel 格式的 CSV。以下是一个生成示例：

```python
import pandas as pd
import numpy as np

# 获取多只股票的数据（假设已有 OHLCV DataFrames）
# data_map: code -> DataFrame

# 计算因子：例如 20 日动量
factor_data = {}
return_data = {}
for code, df in data_map.items():
    factor_data[code] = df["close"].pct_change(20)  # 20 日收益率
    return_data[code] = df["close"].pct_change(1).shift(-1)  # T+1 收益率

# 转为 wide panel
factor_df = pd.DataFrame(factor_data)
return_df = pd.DataFrame(return_data)

# 保存
factor_df.to_csv("factor.csv")
return_df.to_csv("return.csv")
```

## IC/IR 判断标准

| 指标 | 阈值 | 含义 |
|------|------|------|
| IC mean < 0.02 | 噪声，无预测力 | 丢弃或重新设计 |
| IC mean 0.02 ~ 0.03 | 弱预测力 | 需要更多验证 |
| IC mean 0.03 ~ 0.05 | 有基本预测力 | 值得继续研究 |
| IC mean 0.05 ~ 0.10 | 有强预测力 | 重点关注 |
| IC mean > 0.10 | 异常高 | 检查未来函数！ |
| IR < 0.3 | 因子不稳定 | 不适合单独使用 |
| IR 0.3 ~ 0.5 | 尚可 | 可用于多因子组合 |
| IR > 0.5 | 因子稳定有效 | 优秀 |
| IR > 1.0 | 极强 | 非常罕见，再次检查 |
| IC > 0 比例 < 50% | 因子方向不稳定 | 检查逻辑 |
| IC > 0 比例 > 55% | 基本稳定 | 可用 |
| IC > 0 比例 > 60% | 稳定 | 优秀 |

## 操作符安全规则

编写因子计算代码时必须遵守：

- `delta(df, d)` 强制 `d >= 1`，禁止未来函数
- 无负 shift API（不允许 `df.shift(-1)` 参与信号）
- NaN 传播：不静默 `fillna(0)`，让 NaN 显式传播
- 输出检查：验证 shape、inf 比例、NaN 比例
- 因子值不做截断：让分组排序自动处理极端值

## 常见陷阱

### 未来函数（Look-ahead Bias）

最致命的错误。典型场景：
- 用 `df.shift(-1)` 引入未来数据
- 用全样本均值/标准差做标准化（应该用滚动窗口）
- 用 `pct_change(20).shift(-20)` 计算未来收益（这是 return，不是因子）
- 用 `rank()` 时包含未来数据

检测方法：IC mean 异常高（> 0.10）几乎一定有未来函数。

### 因子分布偏斜

如果因子分布严重偏斜（如右偏的市值因子），分组结果会被极端值主导。

解决：用 `rank()` 或 `zscore()` 转换后再分析。

### 行业集中

如果因子选出的标的集中在少数行业，表面 IC 可能好但实际不可用。

解决：行业中性化（先行业内 rank，再合并）。

### 样本不足

少于 5 只有效标的的横截面无法计算有意义的 IC。

解决：扩大 universe 或调整因子定义。

### 幸存者偏差

只包含当前存续的标的，忽略了已退市的。

解决：回测时包含已退市标的。

### 因子拥挤

同一因子被太多策略使用时，实际收益会远低于回测。

检测：定期检查 IC 时序衰减。

## 尖锐提醒

1. **IC/IR 好 ≠ 能赚钱**。因子研究只能说明"横截面排序可能有信息"，还必须经过：
   - 交易成本（手续费 + 滑点 + 冲击成本）
   - 容量（能承载多少资金）
   - 换手率（高频调仓成本可能吃掉 alpha）
   - 样本外（out-of-sample 验证）
   - 市场状态切分（牛/熊/震荡分别表现）

2. **因子评估不只看收益**。完整的因子评估至少要看：
   - IC/IR（横截面预测力）
   - 换手率（调仓频率）
   - 容量（最大可管理规模）
   - 样本外表现
   - 与已有因子的相关性（是否提供增量信息）

3. **单因子 → 多因子的关键步骤**。找到好因子只是第一步，还需要：
   - 因子间相关性分析（避免重复）
   - 因子合成（等权/IC 加权/优化）
   - 组合约束（行业/市值中性化）

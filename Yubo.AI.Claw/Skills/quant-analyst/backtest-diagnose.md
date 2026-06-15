# 回测诊断

当回测失败、报错或结果不理想时使用本方法论。

## 诊断工作流

```
1. 读产物：read_file 读取 metrics.csv, equity.csv, trades.csv
2. 读代码：read_file 读取 signal_engine.py, config.json
3. 分类问题：按下方错误分类体系定位根因
4. 修复：edit_file 精确修改代码
5. 验证：重跑回测，读取新 metrics.csv 确认
```

## 错误分类体系

### 1. 运行时错误（exit_code != 0）

| 错误类型 | 常见原因 | 修复方式 |
|---------|---------|---------|
| ImportError | 缺少依赖 | `pip install xxx` |
| KeyError | DataFrame 列名不匹配 | 检查 data_map 中的实际列名 |
| IndexError | 空数据或长度不足 | 添加长度检查 |
| TypeError | 信号类型错误 | 确保返回值是 `pd.Series` |

### 2. 逻辑 Bug（回测成功但结果异常）

| 问题 | 原因 | 修复方式 |
|------|------|---------|
| 零交易（trade_count=0） | 信号逻辑条件过严 | 检查入场/出场条件是否合理，检查信号序列是否全零 |
| 首笔交易过晚（> 2 年） | lookback 窗口过长或 dropna 过激 | 缩短窗口，检查 dropna 范围 |
| 资金利用率 < 50% | 仓位逻辑错误 | 检查信号触发频率和仓位分配 |
| 尾部未平仓 | 缺少强制平仓 | 在回测末尾添加清仓逻辑 |

### 3. 数据错误

| 症状 | 原因 | 修复方式 |
|------|------|---------|
| 无数据 | API token 无效或代码格式错误 | 检查 config.json |
| 数据量过少 | 日期范围过窄 | 扩大时间范围 |

## 数据源错误忽略列表

遇到以下关键词时**不改代码**，问题在数据源侧：

- `rate limit` / `API limit` / `daily limit` → 告知用户等待配额重置
- `Information`（Tushare 常见响应）→ 告知用户检查 token 或积分
- 数据源明确的 "no data available" → 告知用户检查标的代码或时间范围

## Hard Gates 检查清单

1. `metrics.csv` 存在且非空
2. `equity.csv` 存在且非空
3. `trade_count > 0`
4. equity 序列无 NaN
5. `exit_code == 0`

## 修复原则

- 用 **精确修改**（edit_file）而非重写整个文件
- 只修 bug，不改变策略逻辑（除非用户明确要求）
- 一次只修一个问题
- 修完立刻重跑回测验证
- 最多 3 轮修复

## 修复后验证

修改 signal_engine.py 后必须确认：

1. **AST 语法通过**：`python -c "import ast; ast.parse(open('signal_engine.py').read()); print('OK')"`
2. **包含 class SignalEngine**：文件必须定义 `class SignalEngine`
3. **包含 def generate**：类必须包含 `def generate` 方法
4. **重跑回测**：修复后重新执行回测并验证结果

## action_items 写作规则

诊断后输出可操作的改进建议：

- 格式：`"将 X 从 A 改为 B"` 或 `"在 signal_engine.py 中添加 X 逻辑"`
- 必须具体到参数值、文件名、函数名
- 至少提供 2 条
- 示例：
  - `"将 RSI 阈值从 30 改为 25（signal_engine.py 第 42 行）"`
  - `"在信号计算后添加 signals = signals.fillna(0) 防止 NaN 传播"`
  - `"添加成交量过滤：成交量低于 20 日均值时跳过买入信号"`

## 产物解读框架

### metrics.csv 关键指标

| 指标 | 含义 | 关注点 |
|------|------|--------|
| total_return | 总收益率 | 正负和绝对值 |
| annual_return | 年化收益率 | 是否合理（过高可能是过拟合） |
| max_drawdown | 最大回撤 | 是否在可接受范围 |
| sharpe | 夏普比率 | > 1 较好，> 2 优秀 |
| trade_count | 交易次数 | 0 = 信号 bug，过少 = 条件太严 |
| win_rate | 胜率 | 过高可能过拟合 |

### equity.csv 异常信号

- **NaN**：数据缺失，信号计算有漏洞
- **断崖式下跌**：单日大幅亏损，检查是否有杠杆或数据错误
- **长期平台期**：长时间无交易，信号触发条件可能过于严格

### trades.csv 交易分布

- 交易集中在某段时间 → 信号可能对特定市场状态过拟合
- 单笔盈亏极端值 → 检查是否有数据异常或逻辑错误
- 交易频率与策略描述不符 → 检查信号生成逻辑

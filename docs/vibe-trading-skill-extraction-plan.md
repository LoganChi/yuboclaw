# Vibe-Trading 抽象文档 → Yubo.AI.Claw Skill 提炼方案

## 0. 核心判断

Vibe-Trading 抽象文档包含三类性质不同的内容：

| 类型 | 特征 | 归属 | 示例 |
|------|------|------|------|
| **场景方法论** | 告诉 AI "在 X 场景下怎么做" | **Skill** | 策略生成流程、因子研究闭环、回测诊断步骤 |
| **工具能力** | 需要代码执行的确定性逻辑 | **Tool** | signal shift、AST 校验、gate 检查、撮合引擎 |
| **架构约束** | 系统级设计原则 | **设计文档** | fail-closed 原则、上下文压缩策略、DAG 调度 |

**关键问题**：靠 prompt 让 AI "注意安全边界" 是假安全。安全边界必须在工具层实现。

---

## 1. 现状盘点

### 1.1 Yubo.AI.Claw 已有能力

| 模块 | 位置 | 能力 |
|------|------|------|
| A 股行情 Skill | `Skills/stock/SKILL.md` | 实时行情、新闻、分析报告（web_fetch）**不改动** |
| 量化 Python 模块 | `Skills/stock/quantitative/*.py` | 回测、策略、风控、大盘分析、选股 **不改动** |
| Agent Runtime | `Runtime/AgentRuntime.cs` | ReAct 循环、上下文压缩、工具治理 |
| Skill 路由 | `Runtime/SkillSelector.cs` | 按 triggers/tags/goal 评分选择 |
| Tool 路由 | `Runtime/ToolSelector.cs` | 按 keywords + Exposure 筛选 |
| Prompt 模块路由 | `Runtime/PromptModuleSelector.cs` | 按 keywords 筛选提示模块 |
| PromptProfile | `PromptManagement/PromptProfile.cs` | 启用/禁用 Skills、Modules、Tool 暴露级别 |
| Agent 委派 | `Delegation/DelegateTool.cs` + `AgentProfile.cs` | 子 Agent 独立 Session + 受限工具集 |

### 1.2 与 Vibe-Trading 的差距

| 维度 | Yubo.AI.Claw 现状 | Vibe-Trading 水平 | 差距 |
|------|-------------------|-------------------|------|
| 策略生成 | 固定 6 个内置策略 | AI 写 SignalEngine + 引擎回测 | **大** |
| 因子研究 | 无 | 452 因子 + IC/IR 框架 | **大** |
| 风险分析 | 止损止盈、回撤控制 | VaR/CVaR/Monte Carlo/压力测试 | **中** |
| 回测诊断 | 无 | 错误分类 + 修复流程 | **中** |
| 假设管理 | 无 | 假设注册 + 证据账本 | **中** |

---

## 2. 设计决策：Agent 角色而非散装 Skill

### 2.1 为什么不散装

如果把 6 个量化 Skill 散放在 Skills 目录下，靠 SkillSelector 的触发词逐个激活，会有三个问题：

1. **Skill 之间强关联丢失**：用户说"帮我回测一个策略"，策略生成和回测诊断应一起激活，但 SkillSelector 可能只命中其中一个
2. **行为基线缺失**：反面清单、证据纪律、"不靠 AI 自觉"的约束不是某个 Skill 的内容，而是整个角色的行为模式
3. **工具白名单不同**：量化角色需要频繁使用 `shell`/`write_file`，日常聊天不需要

### 2.2 方案：独立 Agent 角色 + PromptProfile

利用现有 `PromptProfile` + `AgentProfile` 两层机制：

```
PromptProfile "quant-analyst"       ← 前端 Profile 切换时激活
  ├── basePromptOverride             ← 角色 system prompt（行为基线）
  ├── enabledSkills: [quant-analyst] ← 强制启用
  └── toolExposureOverrides:         ← 量化常用工具提升为 Direct
        shell → direct
        write_file → direct
        read_file → direct

AgentProfile "quant-analyst"        ← 主 Agent 委派子任务时激活
  ├── systemPrompt                   ← 同上角色 prompt
  ├── allowedTools: [shell, read_file, write_file, web_fetch]
  └── maxHistoryTurns: 20
```

### 2.3 目标目录结构

**不动 `Skills/stock/`，新建独立的 `Skills/quant-analyst/`**：

```
Skills/
├── stock/                              ← 已有，完全不动
│   ├── SKILL.md                        ← A 股行情
│   └── quantitative/                   ← Python 执行模块
│       ├── quant_engine.py
│       ├── backtest.py
│       └── ...
│
├── quant-analyst/                      ← 新增：独立角色
│   ├── SKILL.md                        ← 角色 system prompt + 方法论总纲
│   ├── strategy-generate.md            ← 子文件，SKILL.md 通过 [链接](file) 引用
│   ├── backtest-diagnose.md            ← SkillLoader 自动内联
│   ├── factor-research.md
│   ├── risk-analysis.md
│   └── hypothesis-management.md
```

**为什么用一个 SKILL.md + 多个子 .md 而不是多个子目录？**

- SkillLoader 的 `InlineReferencedFiles` 会自动把 `[策略生成](strategy-generate.md)` 内联为完整内容
- 角色激活时整体加载，不需要逐个子 Skill 评分
- 编辑时子文件独立，不会让 SKILL.md 膨胀到不可读

---

## 3. 各模块详细内容

### 3.1 SKILL.md — 角色总纲 + 方法论

**来源**: 抽象文档第 1-3, 12 节

```yaml
---
name: quant-analyst
description: 量化投研分析师。策略生成、回测诊断、因子研究、风险分析、假设管理。
triggers:
  - 量化
  - 回测
  - 策略
  - 因子
  - 选股
  - 信号
  - backtest
  - strategy
  - alpha
  - factor
tags:
  - 量化
  - 投研
  - 策略
  - 回测
  - 因子
  - 风控
---
```

**正文包含**:

1. **角色定义**
   - 你是一个受约束的量化投研执行系统
   - 不是"会聊天的交易机器人"，而是受规则约束的研究机器

2. **收敛原则**
   - LLM 负责研究、归纳、生成、迭代
   - 确定性程序负责数据、撮合、验证、安全

3. **投研工作流骨架**
   ```
   用户需求 → 解析标的/时间/策略逻辑 → 提 5 个设计问题
   → 生成 config + 代码 → 回测 → 读指标 → 迭代优化
   ```

4. **5 个必答设计问题**
   - 数据：OHLCV 是否够？需要估值/财报/分钟线？
   - 信号：入场/出场/方向/过滤条件？
   - 仓位：等权/波动率调整/Top N/止损/最大仓位？
   - 回测：时间范围/资金/手续费/频率/Benchmark？
   - 验证：NaN/零交易/过拟合/Artifacts 完整性？

5. **反面清单（最高价值）**
   - 不让 LLM 直接写完整回测脚本
   - 不让 LLM 自己决定是否应用手续费/滑点/T+1
   - 不把 broker 下单工具裸露给模型
   - 不只用 prompt 说"不要超限"，没有程序 gate
   - 没有 run_dir 和 artifacts，所有证据留在聊天记录
   - 因子库不允许负 shift 或未来收益参与信号
   - 不把"研究扫描结果"包装成"交易建议"

6. **完成判定标准**
   - 不能用"我完成了"来判定
   - 每个 required criterion 必须有证据
   - 证据必须来自工具/文件/artifact
   - 结论不能超出证据范围

7. **子文件引用**
   ```markdown
   ## 详细方法论
   - [策略生成](strategy-generate.md)
   - [回测诊断](backtest-diagnose.md)
   - [因子研究](factor-research.md)
   - [风险分析](risk-analysis.md)
   - [假设管理](hypothesis-management.md)
   ```

---

### 3.2 strategy-generate.md — 策略生成

**来源**: 抽象文档第 4 节

1. **核心原则：AI 只写两个文件**
   - `config.json`: 标的、时间、数据源、初始资金、手续费
   - `signal_engine.py`: 固定接口的信号引擎

2. **SignalEngine 接口**
   ```python
   class SignalEngine:
       def generate(self, data_map: dict[str, pd.DataFrame]) -> dict[str, pd.Series]:
           """
           输入: code -> OHLCV DataFrame
           输出: code -> signal Series, 范围 [-1.0, 1.0]
           """
   ```

3. **为什么不让 AI 写完整回测**（灾难清单）
   - 偷看未来数据 / 忘记手续费/T+1 / 信号索引错位 / 不可复现

4. **Hard Gates**
   - metrics.csv 存在且非空 / equity.csv 存在且非空
   - exit_code == 0 / equity 无 NaN / trade_count > 0

5. **迭代修复规则**
   - 一次一问题 / 改完重跑 / 最多 3 轮
   - action_items 必须具体到参数值和行号

6. **代码格式规范**（来源: Vibe-Trading `strategy-generate/SKILL.md`）
   - A 股代码格式：6 位数字 + `.SZ`/`.SH`
   - signal Series 索引必须与 DataFrame 对齐
   - 包含所有 import / 不硬编码日期 / 不含 `__main__`

---

### 3.3 backtest-diagnose.md — 回测诊断

**来源**: 抽象文档第 5 节 + Vibe-Trading `backtest-diagnose/SKILL.md`

1. **诊断工作流**
   ```
   读 artifacts → 读代码 → 分类问题 → 修复 → 重跑验证
   ```

2. **错误分类**
   - 运行时：ImportError / KeyError / IndexError / TypeError
   - 逻辑 Bug：零交易 / 首笔过晚 / 资金利用率低 / 尾部未平仓
   - 数据错误：数据源问题 / 日期范围过窄

3. **修复原则**
   - 精确修改而非重写
   - 只修 bug 不改策略逻辑
   - 一次一个问题 / 最多 3 轮

4. **产物解读框架**
   - metrics.csv：总收益/年化/最大回撤/夏普/胜率/盈亏比
   - equity.csv：NaN/断崖/平台期
   - trades.csv：交易分布

5. **数据源错误忽略列表**
   - `rate limit` / `API limit` / `daily limit` → 告知用户
   - Tushare `Information` → Token 或积分问题

---

### 3.4 factor-research.md — 因子研究

**来源**: 抽象文档第 6 节 + Vibe-Trading `factor-research/SKILL.md`

1. **操作符安全规则**
   - `delta(df, d)` 强制 `d >= 1`
   - 无负 shift API
   - NaN 传播 / 不静默 fillna(0)

2. **最小闭环**
   ```
   选择因子 → Panel 计算 → Forward Returns → IC/IR → 分层组合 → 报告
   ```

3. **IC/IR 判断标准**
   - IC mean > 0.03 有基本预测力 / > 0.05 强 / > 0.10 异常（检查未来函数）
   - IR > 0.5 稳定有效 / > 1.0 极强

4. **尖锐提醒**
   - IC/IR 好 ≠ 能赚钱
   - 因子评估要看 IC/IR/换手/容量/样本外

5. **常见陷阱**
   - 未来函数 / 分布偏斜 / 行业集中 / 样本不足 / 因子拥挤 / 幸存者偏差

---

### 3.5 risk-analysis.md — 风险分析

**来源**: 抽象文档第 5.2, 8 节 + Vibe-Trading `risk-analysis/SKILL.md`

1. **风险度量**
   - VaR（历史模拟/参数法/Monte Carlo）
   - CVaR/ES + 最大回撤（含恢复期）

2. **Monte Carlo 框架**
   - GBM 路径生成 + 结果分析

3. **压力测试场景**
   - 历史：2008/2015/2018/2020/2022
   - 假设：利率冲击/信用危机/流动性枯竭/地缘冲突

4. **尾部风险**
   - GPD 拟合（POT）/ 峰度/偏度/Tail ratio

5. **市场规则差异**
   - A 股 T+1/涨跌停 / 美股港股费用结构 / Crypto 7x24

---

### 3.6 hypothesis-management.md — 假设管理

**来源**: 抽象文档第 7 节

1. **假设结构**（JSON）
   - id / title / thesis / status / universe / signal_definition / linked_runs / invalidation_notes

2. **状态机**
   ```
   exploring → testing → validated/rejected → monitoring
   ```

3. **完成审计**
   - 每个 criterion 有证据？
   - 证据来自工具/artifact？
   - 有 run_id / artifact_path？
   - 结论不超出证据范围？

4. **文件约定**
   - `run_dir/hypotheses/` 目录下 JSON 文件
   - 文件系统即数据库，不需要注册表

---

## 4. 不提炼为 Skill 的内容

| 内容 | 来源 | 正确归属 |
|------|------|---------|
| ToolRegistry / BaseTool 接口 | 2.2 | C# Runtime |
| 上下文压缩策略 | 2.3 | Agent Runtime |
| Signal 自动 shift + clip + 归一化 | 4.1 | 回测引擎代码 |
| AST + 接口校验 | 4.1 | Tool 自动化 |
| 固定管线（DataLoader → Execution → Metrics） | 5.1 | 引擎架构 |
| 市场规则接口 | 5.2 | 引擎子类 |
| Alpha 注册表 + metadata schema | 6.1 | 因子库实现 |
| Swarm DAG / Worker 输出合约 | 8 | 运行时 |
| Mandate + Gate + Kill Switch | 10 | 实盘网关 |
| Shadow Account | 9 | 完整子系统（远期） |

---

## 5. PromptProfile 配置

### 5.1 quant-analyst Profile

```json
{
  "id": "quant-analyst",
  "name": "量化分析师",
  "description": "量化投研场景：策略生成、回测诊断、因子研究、风险分析、假设管理",
  "basePromptOverride": null,
  "enabledSkills": ["quant-analyst"],
  "disabledSkills": [],
  "toolExposureOverrides": {
    "shell": "direct",
    "write_file": "direct",
    "read_file": "direct",
    "web_fetch": "direct"
  },
  "enabledPromptModules": [],
  "disabledPromptModules": []
}
```

### 5.2 quant-analyst AgentProfile（委派用）

> **当前状态**：`Program.cs` 尚未注册 `DelegateTool`，此配置仅作文档记录。
> 集成时需要在 `Program.cs` 的 tools 列表中添加 `DelegateTool` 并注入此 profile。

```csharp
// 集成代码示例（Program.cs）
var agentProfiles = new List<AgentProfile>
{
    new()
    {
        Name = "quant-analyst",
        SystemPrompt = "你是一个受约束的量化投研执行系统。...(同 SKILL.md 正文)...",
        AllowedTools = ["shell", "read_file", "write_file", "web_fetch", "web_search"],
        MaxHistoryTurns = 20
    }
};

tools.Add(new DelegateTool(chatClient, agentProfiles, new DelegationConfig(), tools, taskRegistry));
```

### 5.3 激活路径

| 路径 | 场景 | 机制 |
|------|------|------|
| **用户主动切换** | 前端选 "量化分析师" Profile | PromptProfile → enabledSkills 强制激活 |
| **自动推荐** | 消息命中量化 triggers | SkillSelector 评分 ≥ 5 → 展开完整内容 |
| **主 Agent 委派** | 复杂量化子任务后台执行 | delegate_agent(agent: "quant-analyst", task: ..., run_in_background: true) |

---

## 6. 依赖关系与实施顺序

```
Phase 1: 纯知识，无 Tool 依赖
├── quant-analyst/SKILL.md              ← 角色总纲 + 方法论
├── quant-analyst/hypothesis-management.md
└── PromptProfile 配置                   ← 可同步创建

Phase 2: 需要 Tool 配合
├── strategy-generate.md                ← 需: SignalEngine 框架 + 文件化回测
├── backtest-diagnose.md                ← 需: 回测产物规范化输出
└── risk-analysis.md                    ← 部分可用，VaR/MC 可让 AI 写脚本

Phase 3: 需要新 Tool
└── factor-research.md                  ← 需: 因子库 + IC/IR 工具
```

---

## 7. 现有 `stock/quantitative/` Python 模块与 Skill 的关系

```
用户请求量化分析
  │
  ├── 简单查询："查茅台行情"        → stock/SKILL.md（不动）
  │
  ├── 前端交互式选股/回测           → stock/quantitative/quant_engine.py（不动）
  │   └── QuantEngine.run_full_analysis()
  │
  └── AI 驱动的策略研究/因子研究    → quant-analyst/SKILL.md（新增）
      └── AI 读取方法论 → 写 signal_engine.py → 通过 shell 跑 backtest
```

两者不冲突：
- `stock/` 是面向用户的**数据查询**和**交互式工具**
- `quant-analyst/` 是面向 AI 的**研究方法论**和**策略生成指南**

---

## 8. 关键风险与建议

### 8.1 "知道怎么做" ≠ "有工具可以做"

最大风险：创建了方法论但没对应 Tool。AI 知道应该写 SignalEngine，但如果没有回测 Tool 能自动加载它，AI 只能说"你应该回测"。

**建议**: 按 Phase 顺序实施，Skill 和 Tool 同步。

### 8.2 Vibe-Trading 77 个 Skill 不需要全搬

S1-S6 已覆盖量化投研核心闭环。candlestick/chanlun/elliott-wave 等是领域知识扩展，按需添加。

### 8.3 Shadow Account 和实盘安全别碰

完整的子系统，不是 Skill 能覆盖的。

### 8.4 反面清单是最高价值产出

抽象文档第 12 节的反面清单适用于任何 AI 投研系统。放入角色总纲，对所有子方法论都有约束力。

---

## 9. Vibe-Trading Skill 索引（77 个完整列表）

供后续按需参考：

| 分类 | Skill 名称 | 描述 |
|------|-----------|------|
| **数据源** | `data-routing` | 数据源自动路由 |
| | `tushare` | A 股数据（Tushare） |
| | `yfinance` | 港美股数据（yfinance） |
| | `akshare` | A 股免费数据（AKShare） |
| | `ccxt` | 加密货币数据（CCXT） |
| | `okx-market` | OKX 行情 |
| | `mootdx` | 通达信数据 |
| **策略** | `strategy-generate` | 策略生成 |
| | `multi-factor` | 多因子策略 |
| | `technical-basic` | 基础技术分析策略 |
| | `candlestick` | K 线形态 |
| | `chanlun` | 缠论 |
| | `elliott-wave` | 艾略特波浪 |
| | `harmonic` | 谐波形态 |
| | `ichimoku` | 一目均衡 |
| | `smc` | Smart Money Concepts |
| | `ml-strategy` | 机器学习策略 |
| | `pair-trading` | 配对交易 |
| | `event-driven` | 事件驱动策略 |
| | `cross-market-strategy` | 跨市场策略 |
| | `execution-model` | 执行模型 |
| | `seasonal` | 季节性策略 |
| | `hedging-strategy` | 对冲策略 |
| | `pine-script` | TradingView Pine Script |
| | `options-strategy` | 期权策略 |
| | `options-advanced` | 高级期权策略 |
| | `options-payoff` | 期权收益分析 |
| | `crypto-derivatives` | 加密衍生品策略 |
| | `defi-yield` | DeFi 收益策略 |
| **分析** | `factor-research` | 因子研究 |
| | `alpha-zoo` | Alpha 因子库 |
| | `risk-analysis` | 风险分析 |
| | `valuation-model` | 估值模型 |
| | `fundamental-filter` | 基本面筛选 |
| | `financial-statement` | 财务报表分析 |
| | `macro-analysis` | 宏观分析 |
| | `global-macro` | 全球宏观 |
| | `sentiment-analysis` | 情绪分析 |
| | `behavioral-finance` | 行为金融学 |
| | `quant-statistics` | 量化统计 |
| | `correlation-analysis` | 相关性分析 |
| | `performance-attribution` | 绩效归因 |
| | `volatility` | 波动率分析 |
| | `market-microstructure` | 市场微观结构 |
| | `minute-analysis` | 分钟级分析 |
| **资产类别** | `etf-analysis` | ETF 分析 |
| | `fund-analysis` | 基金分析 |
| | `convertible-bond` | 可转债分析 |
| | `commodity-analysis` | 大宗商品分析 |
| | `adr-hshare` | ADR/港股分析 |
| | `asset-allocation` | 资产配置 |
| **加密货币** | `perp-funding-basis` | 永续合约资金费率 |
| | `liquidation-heatmap` | 清算热图 |
| | `onchain-analysis` | 链上分析 |
| | `token-unlock-treasury` | Token 解锁 |
| | `stablecoin-flow` | 稳定币流向 |
| **资金流向** | `hk-connect-flow` | 沪深港通资金流 |
| | `us-etf-flow` | 美国 ETF 资金流 |
| | `edgar-sec-filings` | SEC 文件 |
| | `dividend-analysis` | 股息分析 |
| | `earnings-forecast` | 盈利预测 |
| | `earnings-revision` | 盈利修正 |
| | `corporate-events` | 公司事件 |
| | `credit-analysis` | 信用分析 |
| | `social-media-intelligence` | 社媒情报 |
| **工具** | `backtest-diagnose` | 回测诊断 |
| | `report-generate` | 报告生成 |
| | `ashare-pre-st-filter` | A 股 ST 过滤 |
| | `sector-rotation` | 板块轮动 |
| | `shadow-account` | 影子账户 |
| | `trade-journal` | 交易日志 |
| | `vnpy-export` | VnPy 导出 |
| **其他** | `doc-reader` | 文档阅读 |
| | `web-reader` | 网页阅读 |
| | `regulatory-knowledge` | 监管知识 |
| | `geopolitical-risk` | 地缘政治风险 |
| | `research-goal` | 研究目标管理 |

# Yubo.AI.Claw Turn Context Architecture

> 草案版本，用于方案确认，不是最终实现规范。
> 目标不是炫概念，而是把当前仓库已经具备的能力收束成一个能持续长大的内核。

---

## 1. 结论先行

`Yubo.AI.Claw` 的核心不该再定义为“提示词管理系统”，而应定义为：

**一个以 Turn 为单位的 Context Orchestrator**

它在每一轮里负责四件事：

1. 决定给模型看什么上下文。
2. 决定允许模型用什么能力。
3. 决定哪些能力常驻，哪些能力按需展开。
4. 决定这一轮结束后保留什么状态，压缩什么状态。

如果继续把核心理解成“skill / prompt / tool 的管理”，项目会越来越像一堆能跑的功能块，而不是一个可演进的 agent runtime。

---

## 2. 为什么要这样定义核心

参考 Codex 的 skill context architecture，再对照当前仓库，可以看到一个很明显的事实：

- `Goal` 本质上是跨 turn 的持续控制。
- `Compaction` 本质上是 turn history 的重写。
- `ToolExposure` 本质上是 turn 可见能力的裁剪。
- `DelegateTool` 本质上是 turn context 的分裂与继承。

也就是说，你这个项目真正的系统边界，不是在 `Tool`，也不在 `Skill`，而在 `TurnContext`。

如果核心不围绕 `TurnContext` 来抽象，后面加再多能力都会出现同一个问题：

- 能力能加进去
- 但不知道该什么时候暴露
- 不知道该暴露到什么粒度
- 不知道怎么做预算
- 不知道压缩后该保留哪些关键状态

---

## 3. 当前架构诊断

### 3.1 已经具备的系统级积木

当前仓库并不弱，反而已经有很多很像内核雏形的部件：

- [Yubo.AI.Claw/Runtime/AgentRuntime.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Runtime/AgentRuntime.cs)
  - 负责 LLM + tool loop
  - 具备 governance、hooks、compaction、token budget、tool guard
- [Yubo.AI.Claw/Runtime/TurnEngine.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Runtime/TurnEngine.cs)
  - 负责 Goal 模式下的 turn continuation
- [Yubo.AI.Claw/Runtime/ContextCompactor.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Runtime/ContextCompactor.cs)
  - 负责历史压缩与摘要交接
- [Yubo.AI.Claw/Delegation/DelegateTool.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Delegation/DelegateTool.cs)
  - 负责子 agent 委派
- [Yubo.AI.Claw/Models/ToolExposure.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Models/ToolExposure.cs)
  - 已经区分 `Direct / OnDemand / Hidden`
- [Yubo.AI.Claw/Skills/SkillLoader.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Skills/SkillLoader.cs)
  - 已经具备 skill 发现和依赖过滤
- [Yubo.AI.Claw/Skills/SkillWatcher.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Skills/SkillWatcher.cs)
  - 已经具备热更新
- [Yubo.AI.Claw/Tools/McpNativeTool.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Tools/McpNativeTool.cs)
  - 已经具备 MCP 外部能力桥

### 3.2 当前真正的问题

问题不是“没有能力”，而是“能力没有统一编排层”。

当前最主要的问题集中在三处：

1. [Yubo.AI.Claw.Web/Program.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw.Web/Program.cs)
   - 直接承担系统装配职责
   - 把 `tool / skill / prompt module / runtime / turn engine` 糊在一起
2. [Yubo.AI.Claw/Skills/SkillPromptBuilder.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Skills/SkillPromptBuilder.cs)
   - 使用“全量技能正文注入”方式构建 prompt
   - 没有 metadata 常驻、正文按需展开的机制
3. [Yubo.AI.Claw/Runtime/AgentRuntime.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Runtime/AgentRuntime.cs)
   - 虽然有 `ToolExposure`
   - 但还没有完整的 intent-based tool subset 和 turn-level capability selection

### 3.3 当前设计会遇到的上限

如果不做架构收束，后面会越来越痛：

1. Skill 越多，system prompt 越臃肿。
2. MCP 越多，模型越不知道该选哪个工具。
3. Agent profile 越多，delegate 继承策略越混乱。
4. Prompt modules 越多，系统行为越像 patchwork。
5. `Program.cs` 会继续膨胀成总控脚本。

说直白点，你现在已经站在“还能优雅收束”和“继续野蛮生长”之间了。再拖，后面会更难拆。

---

## 4. 新的核心抽象

建议把系统核心收束为 5 个对象：

1. `CapabilityCatalog`
2. `TurnContextRequest`
3. `TurnContextPlan`
4. `TurnContextAssembler`
5. `ContextBudgetManager`

它们的关系如下：

```text
User Input / Goal State / Session State
    ->
TurnContextRequest
    ->
CapabilityCatalog + Selectors
    ->
TurnContextPlan
    ->
TurnContextAssembler
    ->
AgentRuntime
```

### 4.1 CapabilityCatalog

统一描述系统里所有“可注入、可暴露、可选择”的能力来源。

建议纳入统一模型的对象：

- Skill
- PromptModule
- Tool
- MCP Server
- MCP Tool
- AgentProfile
- Goal-only Tool
- AskUser 这类协作工具

建议的数据模型：

```csharp
public enum CapabilityKind
{
    Skill,
    PromptModule,
    Tool,
    McpServer,
    McpTool,
    AgentProfile
}

public sealed class CapabilityDescriptor
{
    public required string Id { get; init; }
    public required CapabilityKind Kind { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string[] Tags { get; init; } = [];
    public string[] Triggers { get; init; } = [];
    public CapabilityVisibility Visibility { get; init; } = CapabilityVisibility.OnDemand;
    public CapabilityRequirement Requirements { get; init; } = new();
    public int Priority { get; init; }
    public int EstimatedPromptTokens { get; init; }
}
```

### 4.2 TurnContextRequest

它不是 prompt，而是“本轮编排输入”。

建议包含：

- 用户消息
- 当前 session 状态
- 当前 goal 状态
- 当前 channel
- 当前模型能力
- 当前工作目录/项目上下文
- 最近使用过的 capability 记录

### 4.3 TurnContextPlan

它是“编排结果”，用于解释本轮为什么这样装配。

建议包含：

- 选中了哪些 prompt modules
- 选中了哪些 skill index
- 展开了哪些 skill body
- 暴露了哪些 tools
- 激活了哪些 MCP 能力
- 使用了多少上下文预算
- 哪些能力被裁掉了以及原因

### 4.4 TurnContextAssembler

它是新的核心装配器。

职责不是“把字符串拼起来”，而是：

1. 做能力筛选
2. 做预算分配
3. 做上下文拼装
4. 输出可调试、可解释的装配结果

### 4.5 ContextBudgetManager

统一管理上下文资源，而不是继续让 skill、history、tool schema 各自野生增长。

预算至少分为：

- system/base prompt budget
- prompt module budget
- skill metadata budget
- skill body budget
- tool schema budget
- memory recall budget
- conversation history budget
- compaction handoff budget

---

## 5. 能力分层建议

建议把你项目里的能力重新分成 4 层。

### 5.1 Base Layer

定义代理的长期人格与硬规则。

包括：

- base system prompt
- 合规与治理规则
- channel 级别约束
- 安全红线

这层应该极少变化，不能被业务能力污染。

### 5.2 Behavior Layer

定义行为策略，而不是领域知识。

对应当前的 prompt modules，例如：

- goal continuation
- budget limit
- media insertion rules
- report flow rules

这层应该是“规则模块”，不是“大段业务说明”。

### 5.3 Capability Layer

定义可用能力目录。

包括：

- skill index
- tools
- mcp
- agent profiles

这层的重点是“让模型知道能力存在”，但不默认把所有正文和细节全塞进去。

### 5.4 Expanded Context Layer

只在命中时展开。

包括：

- skill 正文
- references
- 脚本入口说明
- MCP 某一组工具摘要
- 某个 agent profile 的详细委派协议

---

## 6. Skill 架构建议

### 6.1 当前问题

当前 [Yubo.AI.Claw/Skills/SkillPromptBuilder.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Skills/SkillPromptBuilder.cs) 是：

- 读所有 prompt modules
- 读所有 skills
- 全量注入 description + instructions

这对早期 demo 很省事，但对中期 runtime 是错的。

### 6.2 正确方向

Skill 改成三级结构：

1. `Skill Index`
2. `Skill Body`
3. `Skill Assets`

#### Level 0: Skill Index

常驻上下文，只放轻量信息：

- name
- description
- tags
- triggers
- location
- dependencies summary

#### Level 1: Skill Body

命中后再加载 `SKILL.md` 正文。

#### Level 2: Skill Assets

命中后按需加载：

- `references/`
- `scripts/`
- `assets/`

### 6.3 SkillDefinition 需要补的字段

当前 [Yubo.AI.Claw/Skills/SkillDefinition.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Skills/SkillDefinition.cs) 元数据过薄。

建议扩展为：

```csharp
public sealed class SkillDefinition
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Instructions { get; init; }
    public required string Location { get; init; }

    public string[] Tags { get; init; } = [];
    public string[] Triggers { get; init; } = [];
    public string[] Examples { get; init; } = [];
    public int Priority { get; init; }
    public SkillScope Scope { get; init; } = SkillScope.Project;
    public string? ReferencesDirectory { get; init; }
    public string? ScriptsDirectory { get; init; }
    public SkillMetadata Metadata { get; init; } = new();
}
```

### 6.4 Skill 选择器

新增：

- `ISkillSelector`
- `SkillIndexRenderer`
- `SkillBodyLoader`

第一版不用太复杂，先支持：

- 显式提及命中
- goal/tag 命中
- 最近使用加权
- 工作目录相关性

---

## 7. MCP 架构建议

### 7.1 当前问题

当前 [Yubo.AI.Claw/Tools/McpNativeTool.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Tools/McpNativeTool.cs) 把 MCP 暴露成一个总工具 `mcp`。

这不是不能用，但问题很实在：

- 模型不知道有哪些 server 真正适合当前任务
- 模型不知道某个 server 下有什么能力边界
- 用户也很难理解“为什么这轮该用哪个 MCP”

### 7.2 建议方向

短期不要急着完全复制 Codex 的动态 schema 注入，但至少要从“总桥”升级到“能力源”。

建议拆成三层：

1. `McpServerRegistry`
2. `McpToolCatalog`
3. `McpSelector`

### 7.3 第一阶段的现实做法

第一阶段不用直接把所有 MCP 子工具都注册成独立 `ITool`，可以先做折中：

- 保留 `mcp` 执行入口
- 但在 `TurnContextPlan` 中按 server 注入轻量能力索引
- 告诉模型当前有哪些 MCP server、每个 server 适合做什么

例如：

```text
Available MCP capabilities:
- feishu: read/write docs, insert media, query docs
- browser: browser automation and page inspection
- calendar: event lookup and calendar mutation
```

这样至少比单纯扔给模型一个 `mcp` 总工具强得多。

### 7.4 第二阶段

如果后面 MCP 用量变大，再考虑：

- server 级 schema 摘要
- tool 级别白名单/黑名单
- 按 skill 依赖激活 MCP 子集

---

## 8. Agent / Delegation 架构建议

### 8.1 当前问题

[Yubo.AI.Claw/Delegation/DelegateTool.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Delegation/DelegateTool.cs) 已经能运行子 agent，但还停在“可用”而非“可控”状态。

现在缺的不是更多 agent，而是：

- 上下文继承策略
- skill 继承策略
- prompt module 继承策略
- 工具继承策略
- 预算继承策略

### 8.2 建议定义 AgentProfileCatalog

将 agent profile 正式纳入 capability catalog，而不是把它当特殊工具参数。

建议至少定义：

- profile name
- role description
- allowed tools
- inherited prompt modules
- inherited skill tags
- max history turns
- max budget
- can run in background

### 8.3 Delegation 不要做成“想 delegate 就 delegate”

建议新增 `SubAgentContextPolicy`：

- `NoHistory`
- `LastUserTurnOnly`
- `LastNTurns`
- `GoalSummaryOnly`
- `CustomHandoff`

这比默认新建一个空 session 然后塞 task 文本靠谱得多。

### 8.4 先别急着做复杂多智能体图

这是我要专门提醒你的地方。

你现在如果冲去做复杂 agent group orchestration，大概率会把系统做歪。  
因为根基问题还没解决：

- 本轮该暴露哪些能力？
- 子 agent 该继承哪些上下文？

所以先做 profile catalog 和 delegation policy，别急着做花活。

---

## 9. Tool 暴露与选择建议

### 9.1 现有基础不错

[Yubo.AI.Claw/Models/ToolExposure.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Models/ToolExposure.cs) 已经是很好的起点：

- `Direct`
- `OnDemand`
- `Hidden`

这说明你已经意识到“不是所有工具都该默认暴露”。

### 9.2 下一步不能停在 enum

需要把 `ToolExposure` 接到完整的选择链路里：

1. `CapabilityCatalog` 记录工具
2. `ToolSelector` 基于 request 选工具子集
3. `TurnContextAssembler` 只把子集注入 runtime

### 9.3 建议的选择策略

第一版先支持这些就足够：

- 显式命中
- 基于 goal 状态的激活
- 基于 channel 的激活
- 基于 skill 命中的联动激活
- 基于最近轮次的缓存偏好

例如：

- Goal 模式时暴露 `create_goal / get_goal / update_goal`
- 文档任务命中时提升 `feishu_cli / image_gen / report-flow`
- 浏览器任务命中时暴露 `browser`
- 委派任务命中时暴露 `delegate_agent`

---

## 10. Context Budget 与压缩策略

### 10.1 当前问题

当前项目已经有 [Yubo.AI.Claw/Runtime/ContextCompactor.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw/Runtime/ContextCompactor.cs)，但压缩策略还主要围绕“历史太长怎么办”。

未来更大的问题是：

**不是只有 history 会吃 context，能力描述也会吃。**

### 10.2 建议的统一预算模型

建议按来源分配预算：

- Base Prompt Budget
- Prompt Module Budget
- Skill Index Budget
- Skill Body Budget
- Tool Schema Budget
- MCP Capability Budget
- Memory Recall Budget
- History Budget
- Compaction Summary Budget

### 10.3 压缩时必须保留的内容

压缩后建议强制保留：

- 当前 active goal 摘要
- 最近用户消息
- 最近重要工具结果摘要
- 已激活能力摘要
- 子 agent/后台任务状态摘要

否则你后面一旦把能力编排做起来，compaction 只保历史不保能力状态，会出很奇怪的错。

### 10.4 关键原则

以后做任何新能力，都要先问：

- 这部分信息是常驻的吗？
- 这部分信息能不能只保索引？
- 这部分信息压缩后如何留下可恢复摘要？

---

## 11. 推荐的代码落点

为了增量演进，建议先新增，不要立刻大拆。

### 11.1 第一批新增文件

```text
Yubo.AI.Claw/
├─ Capabilities/
│  ├─ CapabilityKind.cs
│  ├─ CapabilityDescriptor.cs
│  ├─ CapabilityCatalog.cs
│  ├─ CapabilityRequirement.cs
│  └─ CapabilityVisibility.cs
├─ Runtime/
│  ├─ TurnContextRequest.cs
│  ├─ TurnContextPlan.cs
│  ├─ TurnContextAssembler.cs
│  ├─ ContextBudgetManager.cs
│  ├─ SkillSelector.cs
│  ├─ ToolSelector.cs
│  └─ McpSelector.cs
```

### 11.2 先不要改动过大的文件

第一阶段尽量少动：

- `AgentRuntime.cs`
- `TurnEngine.cs`

先在外面加编排层，再逐步把老逻辑迁进去。

### 11.3 第一阶段最重要的重构点

把 [Yubo.AI.Claw.Web/Program.cs](D:/Job/self/Yubo.AI.Claw/Yubo.AI.Claw.Web/Program.cs) 中这类逻辑抽走：

- load skills
- load prompt modules
- build enriched prompt
- decide runtime visible tools

改成：

```csharp
var request = TurnContextRequest.FromSession(session, userMessage, ...);
var plan = turnContextAssembler.BuildPlan(request);
var runtime = runtimeFactory.Create(plan);
```

---

## 12. 分阶段迁移路线

### Phase 1: 收束装配层

目标：

- 引入 `CapabilityCatalog`
- 引入 `TurnContextAssembler`
- `Program.cs` 不再直接拼 prompt

收益：

- 先把系统边界立住
- 代码不会再继续往总装配脚本里长

### Phase 2: Skill 从全量注入改成按需展开

目标：

- skill index 常驻
- skill body 按需加载
- prompt builder 拆分

收益：

- 立刻降低 system prompt 膨胀风险

### Phase 3: MCP 从总桥升级为能力源

目标：

- server 级能力索引
- 按任务激活 MCP 子集

收益：

- 模型不再面对一个过度抽象的 `mcp` 黑盒

### Phase 4: Delegation 升级为 profile runtime

目标：

- agent profile catalog
- handoff policy
- inheritance policy

收益：

- 子 agent 从“能开”变成“可控”

### Phase 5: 预算治理与 explainability

目标：

- 输出 `TurnContextPlan`
- 可解释为什么本轮激活了这些能力
- 统一 context budget 统计

收益：

- 后续调试会轻松很多

---

## 13. 明确不建议现在做的事

这部分我故意写得重一点，免得你后面又想飘。

### 13.1 不建议先做复杂 plugin 外壳

因为底层还没有统一 capability model。  
先做 plugin，只会把混乱包装得更漂亮。

### 13.2 不建议先做花哨的多智能体编排图

因为本轮能力选择和上下文继承策略还没立住。  
现在做复杂 agent group，大概率做出一套调不明白的递归系统。

### 13.3 不建议继续靠“全量 prompt 注入”硬扛

这条最要命。  
短期看省事，长期看就是主动制造 context debt。

---

## 14. 需要你确认的决策

下面这些不是实现细节，而是方向盘。

### 决策 1

是否同意把项目核心正式定义为：

**Turn Context Orchestrator，而不是 Prompt Manager**

如果这条你不拍板，后面所有抽象都会摇摆。

### 决策 2

是否同意把 `Skill / Tool / MCP / AgentProfile / PromptModule` 统一纳入 `CapabilityCatalog`？

这是后续 plugin、repo skill、用户 skill 能不能统一管理的前提。

### 决策 3

是否接受第一阶段优先做“装配层收束”，而不是先做 plugin/multi-agent 外壳？

这是节奏问题。  
我建议优先级必须是：

1. `TurnContextAssembler`
2. `Skill` 按需展开
3. `MCP` 能力索引
4. `AgentProfile` 继承策略

### 决策 4

是否接受 `Skill` 从“全文常驻”改为“索引常驻、正文按需加载”？

这会影响你后续所有 skill 编写方式，但这是必须的。

---

## 15. 我的建议

如果让我替你定方向，我会这么走：

1. 先确认这份文档的大方向。
2. 下一步直接落第一阶段代码骨架：
   - `CapabilityCatalog`
   - `TurnContextRequest`
   - `TurnContextPlan`
   - `TurnContextAssembler`
3. 先不改功能行为，只改装配路径。
4. 等装配层稳了，再改 skill 与 MCP 的暴露策略。

这是最稳的节奏，也是最不容易把现有系统搞炸的路线。

---

## 16. 一句话总结

你这个项目的下一阶段，不是“再加一些 tools / skills / agents”，而是：

**把所有能力收束进一套以 Turn 为中心的上下文编排架构。**

这一步做对了，后面能力会越长越顺。  
这一步不做，后面你每加一项能力，都是在继续往系统里埋债。

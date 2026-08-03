# Yubo.AI.Claw vs OpenCowork —— 后端抽象全面对比

> 对比对象：
> - **Claw**：`D:\Job\self\Yubo.AI.Claw`（.NET 10 + ASP.NET，强类型 Agent 编排器）
> - **OpenCowork**：`D:\Users\12914\WebstormProjects\OpenCowork\src`（Electron + TypeScript，桌面多 Agent 协作平台）
>
> 视角：后端抽象（Agent Runtime / 工具系统 / 流式协议 / 多 Agent / Goal / Memory / Channel / 持久化 / 治理 / LLM 适配）。

---

## 0. 一句话结论

两个项目表面都是 AI Agent 框架，**抽象哲学完全不同**：

- **OpenCowork** = 事件流 + 多 Agent 协作平台（产品野心大，代码"乱而野"）
- **Claw** = 强类型 Runtime + 单主 Agent 编排器（工程优雅，问题域更窄）

**最大的风险**：Claw 当前抽象介于"轻量强类型编排器"和"全功能协作平台"之间，**两头不到岸**。

---

## 1. 项目基本信息

| 项 | Claw | OpenCowork |
|---|---|---|
| 技术栈 | .NET 10 / ASP.NET / SQLite | Electron / TypeScript / better-sqlite3 |
| LLM 抽象 | `Microsoft.Extensions.AI` (`IChatClient`) | 手写适配层（OpenAI/Anthropic/Gemini） |
| 工具协议 | ModelContextProtocol 1.3.0 | MCP（stdio / sse / streamable-http + 自动降级） |
| 浏览器自动化 | Microsoft.Playwright 1.60.0 | 自研 browser-emulation |
| 进程模型 | 单服务进程 | 主进程 + 隔离渲染进程（沙箱） |
| csproj/pkg 依赖数 | 6 个 PackageReference | shared 类型定义文件 15 个 |

---

## 2. 核心范式差异（最根本分歧）

| 维度 | OpenCowork | Claw |
|---|---|---|
| **运行时建模** | **事件流优先**：`InteractiveAgentEvent`（34+ 种事件），`AgentStreamEnvelope`（v + seq + events 批量），聚合型/非聚合型分类 | **方法调用优先**：`IAgentRuntime.RunAsync / RunStreamingAsync` 两个并列入口，依赖 `IChatClient` |
| **多 Agent** | **Team Runtime 一等公民**：lead + workers，消息路由（点对点/广播），`dependsOn` 任务依赖图，`isolated-renderer` 沙箱后端 | **星型委派**：`DelegateTool`（前台/后台），主 Agent 单向派发，agent 之间不能对话 |
| **Goal 强度** | Session 级强约束：`token_budget` / `time_used_seconds` / `buildContinuationBlockers` 自动阻塞判定 | Turn 级续期：`TurnEngine` 注入 `ContinuationPrompt` 跑下一轮 |

### 审视

- `TurnEngine` 本质是 OpenCowork `goal-runtime.ts` 的 `prepareRun/observeEvent/finalizeRun` 的**简化版**。
- 但抽象层级不同：Claw 的 Goal 是"**长任务执行器**"，OpenCowork 的 Goal 是"**会话生命周期治理**"（预算 + 阻塞 + 自动继续）。
- 这不是实现细节差异，是抽象野心的差距。

---

## 3. 十个模块的详细对比

### 3.1 流式协议

| | OpenCowork | Claw |
|---|---|---|
| 协议版本化 | `AGENT_STREAM_PROTOCOL_VERSION = 1` | 无 |
| 顺序保证 | `seq` 序列号 | 无 |
| 批量封装 | `AgentStreamEnvelope.events: AgentStreamEvent[]` | 单事件 SSE |
| 事件分类 | 聚合型（`text_delta`/`thinking_delta`/`tool_use_args_delta`）与非聚合型 | 无分类 |
| 子 Agent 事件树 | `sub_agent_queued/dequeued/start/iteration/text_delta/.../end`（带 `SubAgentResultWire`） | 无（最近才补 `goal_started/goal_completed`） |
| 调试信息 | `RequestDebugInfoWire`（url/headers/body/systemHash/toolsHash/cacheReadRatio） | 无 |

**关键文件**：
- OpenCowork: `src/shared/agent-stream-protocol.ts`
- Claw: 依赖 ASP.NET SSE，无独立协议层

**这是 Claw 最大的抽象债**。最近 commit `feat(streaming): Goal 任务下发 goal_started/goal_completed SSE 事件` 在补事件，但补的是**事件**不是**协议**。没有 envelope + seq + 版本号，未来客户端做乱序纠正、回放、版本兼容会很难。

---

### 3.2 工具系统

| | OpenCowork | Claw |
|---|---|---|
| 工具状态 | 单一 `ToolCallState` 状态机（streaming/pending_approval/running/completed/error） | `ITool` / `IStreamingTool` / `IToolWithContext` / `IToolHook` 四接口分层 |
| 工具发现 | MCP 优先 | `CapabilityCatalog` 统一描述 Tool/Skill/PromptModule/MCP |
| MCP 传输 | stdio / sse / streamable-http **带自动降级**（streamable-http 失败 → sse） | 通过 `ModelContextProtocol` NuGet 包 |
| MCP 分页 | 支持 `nextCursor` 分页拉取 | 未确认 |

**关键文件**：
- OpenCowork: `src/main/mcp/mcp-client.ts:60-77`（降级逻辑）
- Claw: `Abstractions/ITool.cs` / `Capabilities/CapabilityCatalog.cs`

**审视**：Claw 工具抽象**层次过深**。`ITool → IStreamingTool → IToolWithContext` 是用继承表达**能力维度**（streaming / context），反模式。OpenCowork 用一个状态机 + 一个 streaming flag 解决。

`CapabilityDescriptor` 把 Tool/Skill/PromptModule/MCP 统一描述——**统一的价值是什么？** 如果只是"列出能干的事"，一个 `ICapability` 足够；如果要做能力**编排和选择**，需要的是 planner，不是 catalog。当前实现像"为了统一而统一"。

---

### 3.3 频道 / Channel

| | OpenCowork | Claw |
|---|---|---|
| 平台数 | 钉钉 / 企微 / 飞书 / QQ / 微信 / WhatsApp / Telegram / Discord | 仅飞书 |
| 注册模式 | `ChannelManager` 工厂注册 | `IChannelAdapter` 接口 |
| 功能开关 | `ChannelFeatures`：autoReply / streamingReply / autoStart | 无 |
| 权限沙箱 | `ChannelPermissions`：allowReadHome / readablePathPrefixes / allowWriteOutside / allowShell / allowSubAgents | 无 |

**关键文件**：
- OpenCowork: `src/main/channels/channel-types.ts` / `channel-manager.ts`
- Claw: `Abstractions/IChannelAdapter.cs` / `Channels/FeishuChannel.cs`

**差距悬殊**：
- Claw 的 Channel = "飞书的适配器"
- OpenCowork 的 Channel = "插件化的消息平台抽象 + 权限沙箱"

如果定位是单一平台够用，就别叫 `IChannelAdapter`，直接 `FeishuAdapter`；如果要做成平台，至少把 `ChannelFeatures` 和 `ChannelPermissions` 抽出来——**agent 自动回复、流式回复、是否允许子 agent 这种安全开关，才是"平台"和"适配器"的分界线**。

---

### 3.4 多 Agent 协作

| | OpenCowork | Claw |
|---|---|---|
| 模型 | 消息总线（点对点 + 广播） | 调用-返回（函数语义） |
| 持久化 | `TeamRuntimeManifest`（lead + workers + tasks + messages） | `TaskRegistry`（统一任务注册中心） |
| 消息类型 | message / broadcast / shutdown_request / permission_request / plan_approval_request | 无（子 agent 跑完返回报告） |
| 隔离 | `isolated-renderer` 渲染进程沙箱 | 无（同进程） |
| 后台任务 | 支持 | `DelegateTool` 后台模式 + `IActiveTaskTracker` |

**关键文件**：
- OpenCowork: `src/shared/team-runtime-types.ts`
- Claw: `Delegation/DelegateTool.cs` / `IActiveTaskTracker.cs`

**审视**：
- "调用-返回"适合**确定性子任务**（如 ReportOrchestrator 的 4 Phase：搜索→文档→插图→总结）。
- "消息总线"适合**开放式协作**（两个 agent 来回讨论 10 轮）。
- Claw 的 `ReportOrchestrator` 是硬编码确定性流程，调用-返回够用；但**做不了 agent 对话**。

---

### 3.5 Memory

| | OpenCowork | Claw |
|---|---|---|
| 自动化程度 | LLM 驱动**主动提取 + 多阶段精炼** | **被动存储 + 空闲时整理** |
| 作用域 | `main/channel/shared/cron/sub_agent` × `global/project` | Session 级 |
| Pipeline | Stage1（原始提取）→ Phase2（精炼）→ Daily Rollup（每日汇总） | `SessionSummarizer`（摘要） |
| 过滤 | `filterReason`：low_confidence / secret / private_identity / duplicate / temporary_chatter / unsafe_target | 无 |
| 去重 | `fingerprint` 指纹 | 无 |
| 存储 | SQLite（`memory_roots/stage1_outputs/jobs/automation_entries`） | `IMemoryStore` + SQLite/File |

**关键文件**：
- OpenCowork: `src/shared/memory-automation-types.ts`
- Claw: `Abstractions/IMemoryStore.cs` / `Organizer/SessionSummarizer.cs`

**差距不是"有没有"，是"自动化程度"**。OpenCowork 解决了"记忆噪音"问题（low_confidence/temporary_chatter 过滤），比"记更多"重要 10 倍。

---

### 3.6 治理 / 安全

| | OpenCowork | Claw |
|---|---|---|
| 粒度 | 插件级（Channel 维度） | **工具动作级**（更细） |
| 决策 | `ChannelPermissions`（粗粒度开关） | `ToolActionPolicyResolver`：Block / RequireApproval / Allow 风险分级 |
| 审批 | 内嵌于消息类型 | `ToolApprovalService`（TCS 异步审批 + 超时拒绝） |
| 脱敏 | 无显式实现 | `RedactionPipeline`（正则替换） |

**关键文件**：
- OpenCowork: `src/main/channels/channel-types.ts`（`ChannelPermissions`）
- Claw: `Governance/ToolActionPolicyResolver.cs` / `Pipeline/ToolApprovalService.cs` / `Security/RedactionPipeline.cs`

**这块 Claw 比 OpenCowork 做得细**。但 `RedactionPipeline` 是正则替换，对结构化输出（JSON、代码）会误伤——技术债。

---

### 3.7 LLM Provider 适配

| | OpenCowork | Claw |
|---|---|---|
| 策略 | 手写适配层 | 依赖 `Microsoft.Extensions.AI` 抽象 |
| 流式 + 工具调用混合 | `extractOpenAIChatToolCallFragments` 双来源合并（delta + message） | 由微软抽象处理 |
| Anthropic tool_use replay | `normalizeMessagesForAnthropicToolReplay`（强制每个 tool_use 后跟 tool_result） | 由微软抽象处理 |
| 图像支持差异 | `supportsOpenAIImageParts` + 非 user 角色图像降级为文本 | 由微软抽象处理 |
| Provider 特性 | Gemini `thought_signature` / OpenAI Responses `computer_use` / WebSocket 增量 | 抽象层抹平 |

**关键文件**：
- OpenCowork: `src/shared/openai-chat-completions.ts` / `anthropic-tool-replay.ts`
- Claw: `Microsoft.Extensions.AI.OpenAI` 10.6.0

**审视**：把 LLM 适配外包给微软抽象层短期省事，长期有 3 个坑：
1. **流式 + 工具调用混合**：某些 OpenAI 兼容网关把完整 `tool_calls` 塞进 delta，微软抽象是否处理？
2. **Anthropic tool_use replay 规则**：多 turn 历史压缩时容易踩坑。
3. **Provider 特有特性**（Gemini thought_signature、computer_use、WebSocket）：抽象层会抹平，失去精细化控制。

---

### 3.8 Souls / Profile

| | OpenCowork | Claw |
|---|---|---|
| 概念 | `BuiltinSoulTemplate`：用户可选的 agent 人格 | `AgentProfile`：子 agent 配置 |
| 数量 | 6 种（balanced-collaborator / senior-engineering-partner / daily-life-assistant / emotionally-attuned-companion / research-writing-strategist / product-strategy-operator） | 配置型，无内置模板 |
| 形式 | 每个 soul 一个 `.md` 文件 | system prompt + 工具白名单 |

**完全不同的东西**。OpenCowork 的 Soul 是"用户可选风格"，Claw 的 Profile 是"子 agent 配置"。**Claw 没有 Soul 抽象**——如果产品定位需要人格化（C 端、陪伴、写作），这是缺失项；如果是 B 端工程执行，可有可无。

---

### 3.9 持久化

| | OpenCowork | Claw |
|---|---|---|
| 表数量 | 25+ 张（sessions/messages/agent_change_sets/agent_file_changes/session_goals/session_goal_events/plans/tasks/memory_*/cron_*/ssh_*/projects/usage_events/usage_activity_daily/sync_*） | SQLite + JSON 混合 |
| 配置 | WAL + `synchronous=NORMAL` + 32MB cache | 未优化 |
| 变更审计 | `agent_change_sets` + `agent_file_changes` 精确到文件级 | `RolloutWriter` 偏调试 |
| 同步 | `sync_record_state` + `sync_tombstones`（WebDAV 跨设备） | 无 |

**Claw 持久化抽象比较散**：Goal 走 JSON、Memory 走 SQLite、Task 走 Registry、Rollout 走事件流——**4 套机制**。OpenCowork 是统一 schema + 统一查询入口。

差距在**可观测性和回放能力**：OpenCowork 能做"这次 run 改了哪些文件"的精确审计。

---

### 3.10 Cron / Scheduling

| | OpenCowork | Claw |
|---|---|---|
| 抽象层级 | **自动运行的子 agent**（agent-as-a-service） | 定时触发器（job scheduler） |
| 持久化 | `cron_jobs/cron_runs/cron_run_messages/cron_run_logs` 四表 | `ScheduledTask` 模型 |
| 工具白名单 | `SUPPORTED_BACKGROUND_TOOLS`（10 个：Read/Write/Edit/LS/Glob/Grep/Bash/Notify/PluginSendMessage/SubmitReport） | 未明确 |
| 运行可见性 | 完整消息 + 日志 + usage | 基础 |

**关键文件**：
- OpenCowork: `src/main/cron/cron-agent-background.ts`
- Claw: `Scheduling/ScheduledTask.cs`

---

## 4. 模块对照速查表

| 概念 | OpenCowork 位置 | Claw 位置 | 谁更厚 |
|---|---|---|---|
| Agent Runtime | `src/main/ipc/js-agent-runtime.ts` | `Runtime/AgentRuntime.cs` | OpenCowork |
| Goal 治理 | `src/main/goals/goal-runtime.ts` | `Runtime/TurnEngine.cs` + `Goals/GoalStore.cs` | OpenCowork |
| 流式协议 | `src/shared/agent-stream-protocol.ts` | （无独立层） | OpenCowork |
| 多 Agent | `src/shared/team-runtime-types.ts` | `Delegation/DelegateTool.cs` | OpenCowork |
| 工具系统 | `src/main/mcp/*` | `Abstractions/ITool.cs` + `Capabilities/*` | 平局 |
| Channel | `src/main/channels/*` | `Channels/FeishuChannel.cs` | OpenCowork |
| Memory | `src/shared/memory-automation-types.ts` | `Memory/*` + `Organizer/*` | OpenCowork |
| 治理 | `ChannelPermissions` | `Governance/*` + `Security/*` | **Claw** |
| LLM 适配 | `src/shared/openai-*.ts` + `anthropic-tool-replay.ts` | `Microsoft.Extensions.AI` | OpenCowork（更细） |
| 持久化 | `src/main/db/database.ts` | 散落 | OpenCowork |
| Cron | `src/main/cron/*` | `Scheduling/*` | OpenCowork |
| 报告编排 | 无 | `Runtime/ReportOrchestrator.cs` | **Claw** |
| 技能系统 | 无显式 | `Skills/*` + `Capabilities/*` | **Claw** |

---

## 5. 思考框架之外的观察

### 5.1 你可能在用"工程优雅"换"产品野心"

- Claw 代码**抽象更干净**（强类型、接口分层、复用 `Microsoft.Extensions.AI`）
- OpenCowork **更乱但更野**（手写 LLM 适配、25 张表、6 种 soul）
- 但 OpenCowork 的"乱"背后是**产品边界在扩张**：多 agent 协作 + 多平台接入 + 跨设备同步 + 记忆自动化 + 定时 agent 的完整桌面工作平台

Claw 抽象干净，是因为**你在的问题域更窄**。问题：这是主动选择（聚焦 Report/PPT 编排这种确定性流程），还是被动结果（没顾上做）？

### 5.2 三个值得抄过来的抽象（按 ROI 排序）

1. **`AgentStreamEnvelope`（v + seq + events 批量）** —— 成本最低，收益最大。现在补 SSE 事件正是时候，顺手把 envelope 加上。
2. **`filterReason` 记忆过滤** —— 比"记更多"重要 10 倍。`low_confidence/secret/private_identity/duplicate/temporary_chatter` 这套枚举直接抄。
3. **`ChannelPermissions`** —— 未来要做多平台时，先把权限模型定下来，比再加一个 Channel 实现重要。

### 5.3 三个不要抄的

1. **`isolated-renderer` 多进程 agent 后端** —— Claw 是 .NET 服务端，没有 Electron 渲染进程，抄不了也没必要。
2. **6 种 Soul 模板** —— 除非确认产品要做 C 端人格化，否则是噪音。
3. **手写 LLM 适配层** —— 先压榨 `Microsoft.Extensions.AI`，遇到具体坑再写适配，别预防性重写。

### 5.4 两边都没解决的根本问题

**LLM 调用是"RPC"还是"流"？**

- OpenCowork 的答案：**流是第一性**，RPC 是流的退化形式。
- Claw 的 `RunAsync` 和 `RunStreamingAsync` 是**两个并列入口**，说明心里还是把它们当两件事。

长期看，`RunAsync` 应该退化成 `RunStreamingAsync` + `ToBlockingAsync()`，否则所有的事件协议、子 agent 事件树、调试信息都要维护两套。

---

## 6. 最尖锐的一句

Claw 两个 csproj 加起来只有 **6 个 PackageReference**（`Microsoft.Extensions.AI` + `Playwright` + `MCP` + `Sqlite` + `Calendar` + `OpenAI`），OpenCowork 的 `shared/` 单单类型定义文件就 **15 个**。

**依赖少不一定是抽象薄，但也可能是**。

先想清楚：要做**"轻量强类型 agent 编排器"**还是**"全功能 agent 协作平台"**？这两个产品的代码组织方式应该是完全不同的。现在的 Claw 介于两者之间，**两头不到岸才是最大的风险**。

---

## 附录：关键文件索引

### OpenCowork
- `src/shared/agent-loop-types.ts` —— 单 Agent 循环事件
- `src/shared/agent-stream-protocol.ts` —— 流式协议（envelope + 事件）
- `src/shared/team-runtime-types.ts` —— 多 Agent Team 抽象
- `src/shared/memory-automation-types.ts` —— 多层级 Memory Pipeline
- `src/shared/openai-chat-completions.ts` / `anthropic-tool-replay.ts` —— LLM 适配
- `src/shared/builtin-souls.ts` —— 人格模板
- `src/main/goals/goal-runtime.ts` —— Goal 治理（自动继续/阻塞/预算）
- `src/main/channels/channel-types.ts` / `channel-manager.ts` —— 频道抽象
- `src/main/mcp/mcp-client.ts` / `mcp-manager.ts` —— MCP 集成
- `src/main/db/database.ts` —— 25+ 表 schema
- `src/main/cron/cron-agent-background.ts` —— 后台 agent 循环

### Claw
- `Abstractions/IAgentRuntime.cs` —— Runtime 抽象
- `Abstractions/ITool.cs` / `IStreamingTool.cs` / `IToolWithContext.cs` / `IToolHook.cs` —— 工具接口分层
- `Abstractions/IChannelAdapter.cs` / `IMemoryStore.cs` —— Channel / Memory 抽象
- `Runtime/AgentRuntime.cs` —— 主 Runtime（同步/流式两入口）
- `Runtime/TurnEngine.cs` —— Goal 续期引擎
- `Runtime/ReportOrchestrator.cs` —— 4 Phase 报告编排
- `Capabilities/CapabilityCatalog.cs` —— 能力统一发现
- `Delegation/DelegateTool.cs` —— 子 Agent 委派
- `Tasks/TaskRegistry.cs` —— 统一任务注册
- `Governance/ToolActionPolicyResolver.cs` —— 工具风险分级
- `Pipeline/MessagePipeline.cs` / `ToolApprovalService.cs` —— 消息管道 + 审批
- `Security/RedactionPipeline.cs` —— 脱敏
- `Memory/SqliteMemoryStore.cs` / `FileMemoryStore.cs` —— 记忆存储
- `Organizer/SessionSummarizer.cs` —— 会话摘要
- `Rollout/RolloutWriter.cs` —— 事件写入
- `Scheduling/ScheduledTask.cs` —— 定时任务
- `IActiveTaskTracker.cs` —— 全局长任务跟踪

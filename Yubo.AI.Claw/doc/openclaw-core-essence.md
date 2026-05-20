# OpenClaw 核心功能提炼

> 本文档提炼 OpenClaw.NET 的核心功能架构，作为重写参考。
> 只关注**核心运行时机制**，不涉及外围基础设施（支付、管理后台、自动化等）。

---

## 1. 核心抽象（6 个接口）

### 1.1 ITool — 万物皆工具

```csharp
public interface ITool
{
    string Name { get; }
    string Description { get; }
    string ParameterSchema { get; }       // JSON Schema
    ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct);
}
```

**关键设计**：一切能力（文件读写、Shell、Web搜索、子代理）都实现 `ITool`。LLM 只看到工具列表，不区分"工具"和"代理"。

### 1.2 IToolHook — 工具执行拦截器

```csharp
public interface IToolHook
{
    string Name { get; }
    ValueTask<bool> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct);
    ValueTask AfterExecuteAsync(string toolName, string arguments, string result,
        TimeSpan duration, bool failed, CancellationToken ct);
}
```

**关键设计**：AOP 模式。`Before` 返回 false 可以阻止执行。用于审计、日志、速率限制等横切关注点。

### 1.3 IToolGovernanceService — 工具治理（安全网关）

```csharp
public interface IToolGovernanceService
{
    ValueTask<GovernanceDecision> AuthorizeAsync(ToolGovernanceContext context, CancellationToken ct);
    ValueTask RecordResultAsync(ToolGovernanceContext context, GovernanceDecision decision,
        ToolGovernanceExecutionResult result, CancellationToken ct);
}
```

**关键设计**：每个工具调用前经过治理决策。`GovernanceDecision` 包含：
- `Action`: allow / block / require_approval
- `Reason`: 决策原因
- `TrustScore`: 信任评分（0-1）
- `PolicyId`: 匹配的策略 ID

工具风险分级：Low / Medium / High / Critical。

### 1.4 IAgentRuntime — 代理运行时

```csharp
public delegate ValueTask<bool> ToolApprovalCallback(string toolName, string arguments, CancellationToken ct);

public interface IAgentRuntime
{
    CircuitState CircuitBreakerState { get; }

    Task<string> RunAsync(Session session, string userMessage, CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null, JsonElement? responseSchema = null);

    IAsyncEnumerable<AgentStreamEvent> RunStreamingAsync(Session session, string userMessage,
        CancellationToken ct, ToolApprovalCallback? approvalCallback = null);
}
```

**关键设计**：
- 同步返回最终文本 vs 流式返回增量事件
- `approvalCallback` 用于高危工具的人工审批
- 熔断器状态暴露给健康检查

### 1.5 IMemoryStore — 记忆持久化

```csharp
public interface IMemoryStore
{
    ValueTask<Session?> GetSessionAsync(string sessionId, CancellationToken ct);
    ValueTask SaveSessionAsync(Session session, CancellationToken ct);
    ValueTask<string?> LoadNoteAsync(string key, CancellationToken ct);
    ValueTask SaveNoteAsync(string key, string content, CancellationToken ct);
    ValueTask DeleteNoteAsync(string key, CancellationToken ct);
    ValueTask<IReadOnlyList<string>> ListNotesWithPrefixAsync(string prefix, CancellationToken ct);
    // 会话分支（可选）
    ValueTask SaveBranchAsync(SessionBranch branch, CancellationToken ct);
    ValueTask<SessionBranch?> LoadBranchAsync(string branchId, CancellationToken ct);
    ValueTask<IReadOnlyList<SessionBranch>> ListBranchesAsync(string sessionId, CancellationToken ct);
}
```

**关键设计**：两部分存储 — Session（对话状态）+ Notes（长期记忆）。默认文件系统实现，local-first。

### 1.6 IChannelAdapter — 通道适配器

```csharp
public interface IChannelAdapter : IAsyncDisposable
{
    string ChannelId { get; }
    Task StartAsync(CancellationToken ct);
    ValueTask SendAsync(OutboundMessage message, CancellationToken ct);
    event Func<InboundMessage, CancellationToken, ValueTask> OnMessageReceived;
}
```

**关键设计**：统一的入站/出站消息模型，通道间差异被封装在适配器内部。

---

## 2. 核心数据模型

### 2.1 Session — 会话状态锚点

```
Session
├── Id, ChannelId, SenderId          — 身份三元组
├── History: List<ChatTurn>          — 对话历史
├── State: Active/Paused/Expired     — 生命周期
├── TotalInputTokens / TotalOutputTokens  — Token 计数（Interlocked 线程安全）
├── ContractPolicy?                  — 执行预算约束
├── Delegation?                      — 子代理委派元数据
├── ExecutionCheckpoint?             — 断点续传检查点
├── ModelOverride?                   — 会话级模型覆盖
├── SystemPromptOverride?            — 路由级系统提示覆盖
├── ReasoningEffort?                 — 推理强度（extended thinking）
└── ResponseMode                     — 响应风格
```

### 2.2 ChatTurn — 对话轮次

```
ChatTurn
├── Role: "user" | "assistant" | "system"
├── Content: string
├── Timestamp
└── ToolCalls?: List<ToolInvocation>  — 助手轮次的工具调用记录
```

### 2.3 ToolInvocation — 工具调用记录

```
ToolInvocation
├── CallId, ToolName, Arguments
├── Result, Duration
├── ResultStatus, FailureCode, FailureMessage, NextStep
└── Governance*: 治理决策详情（Allowed, Action, Reason, TrustScore...）
```

### 2.4 InboundMessage / OutboundMessage

```
InboundMessage                          OutboundMessage
├── ChannelId, SenderId                 ├── ChannelId, RecipientId
├── Text (required)                     ├── Text (required)
├── MessageId, ReplyToMessageId         ├── ReplyToMessageId
├── IsGroup, GroupId, GroupName         ├── SessionId
├── MediaType/MediaUrl/MediaMimeType    └── Subject
├── Event, ValueJson                    (简洁！通道适配器负责复杂逻辑)
├── ApprovalId, Approved
└── RequestCancellation
```

### 2.5 流式事件 AgentStreamEvent

```csharp
readonly record struct AgentStreamEvent
{
    string Type;           // text_delta | tool_started | tool_delta | tool_completed | error | complete
    string? Text;
    string? ToolName;
    string? ResultStatus;
    // 工厂方法：
    // AgentStreamEvent.TextDelta(text)
    // AgentStreamEvent.ToolStarted(name, args)
    // AgentStreamEvent.ToolDelta(name, chunk)
    // AgentStreamEvent.ToolCompleted(name, result, ...)
    // AgentStreamEvent.ErrorOccurred(message, code)
    // AgentStreamEvent.Complete()
}
```

---

## 3. Agent 主循环算法

这是整个系统的心脏。伪代码如下：

```
function RunAsync(session, userMessage):
    // 1. 预算检查
    if contractBudgetExceeded(session): return "budget exceeded"

    // 2. 记录用户轮次
    session.History.add(ChatTurn(role="user", content=userMessage))

    // 3. 历史管理
    if enableCompaction and history.length > threshold:
        summarizeOldTurnsViaLLM(session)    // 用 LLM 压缩旧历史
    else:
        trimToMaxTurns(session)             // 简单截断

    // 4. 构建消息列表
    messages = buildMessages(session)       // system prompt + history + memory recall + profile

    // 5. 迭代循环（最多 N 次）
    for i in 0..maxIterations:

        // 5a. 预算检查
        if tokenBudgetExceeded(session): return "token limit"

        // 5b. 调用 LLM（带熔断器 + 重试 + 回退模型）
        response = callLLMWithResilience(messages)

        // 5c. 记录 token 用量
        session.addTokenUsage(response.inputTokens, response.outputTokens)

        // 5d. 提取工具调用
        toolCalls = extractToolCalls(response)
        if toolCalls.isEmpty():
            // 最终文本响应 → 结束
            session.History.add(ChatTurn(role="assistant", content=response.text))
            return response.text

        // 5e. 执行工具调用（并行或顺序）
        for each toolCall in toolCalls:
            // 治理检查 → hooks.Before → 审批 → sentinel替换 → 执行 → hooks.After → 审计
            result = executeTool(toolCall, session)

        // 5f. 将工具调用+结果反馈到消息列表
        messages.add(assistantMessage(toolCalls))
        messages.add(toolResultsMessage(results))
        session.History.add(ChatTurn(role="assistant", content="[tool_use]", toolCalls=invocations))

        // 5g. 持久化断点（用于崩溃恢复）
        saveCheckpoint(session)

    return "max iterations exceeded"
```

### 3.1 工具执行流水线（单次工具调用）

```
executeTool(toolCall, session):
    1. 治理检查: governance.AuthorizeAsync(context) → decision
       - 如果 decision.Action == "block" → 直接返回拒绝
       - 如果 decision.Action == "require_approval" → 调用 approvalCallback

    2. 前置钩子: hooks.BeforeExecuteAsync(toolName, args)
       - 任何 hook 返回 false → 拒绝执行

    3. 敏感替换: sentinelSubstitution.Substitute(args)
       - 将参数中的敏感信息替换为占位符

    4. 执行路由: executionRouter.Route(toolName) → 选择执行后端
       - Local / Docker / SSH / Sandbox

    5. 执行: tool.ExecuteAsync(args, ct)
       - 带超时（toolTimeoutSeconds）

    6. 后置钩子: hooks.AfterExecuteAsync(toolName, args, result, duration, failed)

    7. 治理记录: governance.RecordResultAsync(context, decision, result)

    8. 审计日志: auditLog.Record(...)
```

### 3.2 子代理模式 (DelegateTool)

```
DelegateTool.ExecuteAsync(args):
    1. 解析参数: task, profile, allowedTools, depth
    2. 深度检查: if depth > maxDepth → 拒绝（防止无限递归）
    3. 过滤工具: 只保留 allowedTools 白名单中的工具
    4. 创建子 Session:
       - parentId = 当前 session.Id
       - 治理限制继承
    5. 创建子 AgentRuntime（用过滤后的工具列表）
    6. 运行: subRuntime.RunAsync(childSession, task)
    7. 聚合工具使用统计到父 session
    8. 返回子代理的最终响应
```

**关键洞察**：子代理伪装成 `ITool`，LLM 不知道它在调用的是另一个代理。这就是 "万物皆工具" 的威力。

---

## 4. LLM 调用的弹性策略

### 4.1 熔断器 (Circuit Breaker)

```
状态机: Closed → Open → HalfOpen → Closed
- Closed: 正常，计数失败次数
- Open: 熔断，直接拒绝请求，等待冷却期
- HalfOpen: 尝试恢复，放行一个请求
  - 成功 → 回到 Closed
  - 失败 → 回到 Open
```

### 4.2 重试 + 回退模型

```
1. 主模型失败 → 指数退避重试（1s, 2s, 4s...）最多 retryCount 次
2. 只重试瞬态错误: HTTP 429/5xx, IOException, SocketException, 超时
3. 全部重试失败 → 尝试 fallbackModels 数组中的备选模型
4. 熔断器 Open → 直接抛 CircuitOpenException，不重试
```

### 4.3 预算控制

三层预算检查：
1. **Session Token Budget**: 总 token 用量上限
2. **Contract Policy**: 合约级限制（token 预算 + 运行时预算）
3. **预估准入控制**: 在调用 LLM 前估算 prompt 大小，提前拒绝

---

## 5. 消息管道

```
                        ┌──────────────┐
  Channel Adapter ───→ │ InboundMessage │ ──→ MessagePipeline ──→ AgentRuntime
                        └──────────────┘        (Channel<T>)
                                                   │
                        ┌───────────────┐          │
  Channel Adapter ←── │ OutboundMessage │ ←───────┘
                        └───────────────┘
```

`MessagePipeline` 用 `System.Threading.Channels.BoundedChannel` 实现背压。入站和出站各一个 Channel。

---

## 6. Channel 适配器模式

### 6.1 基本模式

```
TelegramChannel 实现:
- StartAsync() → 空（被动接收 webhook）
- SendAsync() → 调用 Telegram Bot API
- OnMessageReceived → 由外部 WebhookHandler 触发
```

### 6.2 长连接模式

```
WebSocketChannel 实现:
- StartAsync() → 空（Kestrel 管理 WebSocket 监听）
- HandleConnectionAsync(ws, clientId) → 持续接收消息
- SendAsync() → 按 clientId 查找连接并发送
- 额外支持: SendEnvelopeAsync(), SendStreamEventAsync()
```

### 6.3 媒体标记协议

所有通道统一使用 `[MEDIA_TYPE:URL]` 格式标记媒体内容：
```
[IMAGE:https://example.com/photo.jpg]
[VIDEO:https://example.com/clip.mp4]
[FILE:https://example.com/doc.pdf]
```

通道适配器负责解析这些标记并转换为平台特定格式。

---

## 7. 关键设计决策总结

### 7.1 治理前置

工具治理在执行流水线的**最早阶段**介入。不是事后审计，而是事前拦截。

### 7.2 DelegateTool = 子代理

子代理通过 `ITool` 接口伪装成工具。好处：
- LLM 无需理解"代理"概念，只需选择工具
- 工具白名单天然实现权限隔离
- 深度检查防止无限递归

### 7.3 Session 是单一状态源

Session 对象承载了**所有**运行时状态：
- 对话历史
- Token 计数（线程安全）
- 合约预算
- 断点信息
- 委派元数据

整个系统围绕 Session 传递状态，而非使用全局变量或 ThreadLocal。

### 7.4 断点续传

每次工具批次执行后保存 checkpoint：
- checkpoint 包含工具调用结果摘要
- 崩溃后重试时自动恢复
- 注入 resume instruction 告诉 LLM "哪些工具已经执行过了"

### 7.5 Microsoft.Extensions.AI

使用 M.E.AI 抽象 LLM 访问，而非直接依赖 OpenAI SDK：
- `IChatClient` 接口统一不同 LLM 提供商
- `ChatMessage` / `ChatOptions` / `FunctionCallContent` 等标准类型
- 支持流式和同步调用

---

## 8. 不需要复制的内容

以下是 OpenClaw.NET 中存在但对于核心框架**不必要**的部分：

| 模块 | 原因 |
|------|------|
| 9 个 Channel 实现 | 按需实现，飞书/钉钉优先 |
| Node.js 插件桥接 | 重量级，非核心 |
| 支付系统 (Stripe/Machine) | 商业功能，非框架核心 |
| 自动化引擎 (Cron/Automation) | 锦上添花，非必须 |
| 管理后台 API (50+ 端点) | 运维功能，非运行时 |
| 本地模型管理 (LLM 安装/卸载) | 基础设施 |
| Admin Dashboard | UI 层 |
| MCP 服务 | 可以后续加 |
| Pulse/Heartbeat | 定时检查，非核心 |
| 学习系统 (Learning) | 高级特性 |

---

## 9. 建议的最小实现结构

```
MyAgent.Core/                  # 零依赖，纯接口+模型
├── Abstractions/
│   ├── ITool.cs               # 工具接口
│   ├── IToolHook.cs           # 工具钩子
│   ├── IToolGovernanceService.cs  # 治理服务
│   ├── IAgentRuntime.cs       # 代理运行时
│   ├── IMemoryStore.cs        # 记忆存储
│   └── IChannelAdapter.cs     # 通道适配器
├── Models/
│   ├── Session.cs             # 会话状态
│   ├── Messages.cs            # InboundMessage/OutboundMessage
│   ├── ToolGovernanceModels.cs  # 治理模型
│   ├── StreamingTypes.cs      # 流式事件
│   └── ContractModels.cs      # 合约策略
└── Pipeline/
    └── MessagePipeline.cs     # Channel-based 管道

MyAgent.Runtime/               # 依赖 M.E.AI + Core
├── AgentRuntime.cs            # 主循环
├── ToolExecutor.cs            # 工具执行流水线
├── CircuitBreaker.cs          # 熔断器
└── Tools/
    └── DelegateTool.cs        # 子代理工具

MyAgent.Channels/              # 依赖 Core + 各平台 SDK
├── FeishuChannel.cs           # 飞书（FeishuNetSdk）
├── DingTalkChannel.cs         # 钉钉（未来）
└── ...

MyAgent.Tests/                 # TDD 测试项目
├── AgentRuntimeTests.cs
├── ToolExecutorTests.cs
├── CircuitBreakerTests.cs
├── SessionTests.cs
└── ...
```

3 个项目就够启动，不需要 20 个。

---

## 10. TDD 起步顺序

建议从内向外，逐层测试：

### 第一轮：Core 层（零依赖）

1. **Session** — Token 计数线程安全、历史截断、状态转换
2. **InboundMessage/OutboundMessage** — 序列化/反序列化
3. **MessagePipeline** — 背压、消息传递、shutdown drain
4. **GovernanceDecision** — 决策模型构造

### 第二轮：Runtime 层

5. **CircuitBreaker** — 三态转换、超时恢复
6. **ToolExecutor** — mock ITool + mock IToolHook，验证流水线顺序
7. **AgentRuntime.RunAsync** — mock IChatClient，验证：
   - 纯文本响应（无工具调用）
   - 单次工具调用 → 结果反馈 → 最终响应
   - 多次迭代（LLM 连续返回工具调用）
   - 达到 maxIterations 终止
   - Token 预算耗尽
   - 合约预算耗尽
   - 熔断器打开
8. **AgentRuntime.RunStreamingAsync** — 验证流式事件序列
9. **DelegateTool** — 子代理递归、工具白名单过滤

### 第三轮：Channel 层

10. **FeishuChannel** — mock FeishuNetSdk，验证消息转换、卡片回调
11. **MessagePipeline 集成** — Channel ↔ Pipeline ↔ Runtime 端到端

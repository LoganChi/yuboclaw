# Yubo.AI.Claw 优化方案：新增 Goal 模式

> 基于 `docs/goal` 中的 Codex Turn 续期 + Goal 状态机设计参考
> 生成时间：2026-05-22

---

## 一、背景：两种运行模式

Yubo.AI.Claw 当前的运行模式是**普通模式**，本文档描述新增的 **Goal 模式**。
两者并存，由用户/场景决定使用哪种模式，不是替代关系。

| | 普通模式（现有） | Goal 模式（新增） |
|---|---|---|
| **适用场景** | 简单问答、单步工具调用、短对话 | 复杂多步任务、长期目标、需要跨 Turn 持续推进的工作 |
| **运行方式** | 固定 `maxIterations` 轮后停止 | Turn 自动续期，直到 Goal Complete / Blocked / BudgetLimited |
| **状态管理** | 无状态机 | 6 状态状态机 |
| **预算控制** | 简单 Token 上限 `maxTotalTokens` | 双层会计：Turn 级增量 + Wall Clock |
| **收尾方式** | 返回 `"[token budget exceeded]"` 或 `"[max iterations exceeded]"` | 注入 BudgetLimitPrompt，AI 优雅收尾并总结进度 |
| **阻塞处理** | 无 | 连续 N 次相同阻塞 → Blocked，可恢复 |
| **对 AI 的行为约束** | 无额外指令 | Continuation Prompt 驱动：不缩减目标、必须完成全部要求 |

**触发方式**：AI 或用户调用 `create_goal` 工具时，自动切换到 Goal 模式。未调用则保持普通模式，行为完全不变。

---

## 二、Goal 模式设计

### 2.1 Goal 状态机

```
Active  ⇄  Paused       （用户手动暂停/恢复）
  ↓
Blocked               （连续 N 次相同阻塞条件，N 可配置）
  ↓
BudgetLimited         （Token 预算耗尽）
  ↓
Complete              （AI 主动调用 update_goal 声明完成）
```

状态转换规则：

| 从 | 到 | 触发条件 |
|----|----|---------|
| (初始) | Active | `create_goal` 被调用 |
| Active | Paused | 用户调用 `update_goal(status=paused)` |
| Paused | Active | 用户调用 `update_goal(status=active)` |
| Active | Blocked | 连续 N 次相同 Tool 执行失败签名 |
| Active | BudgetLimited | Token 预算耗尽 |
| Active | Complete | AI 调用 `update_goal(status=complete)` |
| Blocked | Active | 用户调用 `update_goal(status=active)` |

### 2.2 Goal 核心模型

```csharp
// Models/GoalState.cs — 6 状态枚举
public enum GoalState
{
    Active,
    Paused,
    Blocked,
    BudgetLimited,
    Complete
}

// Models/Goal.cs — Goal 模型
public sealed class Goal
{
    public string Id { get; init; }
    public string SessionId { get; init; }
    public string Description { get; set; }
    public GoalState State { get; set; } = GoalState.Active;
    public GoalBudget Budget { get; init; }
    public string? Summary { get; set; }            // AI 的进度总结
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }

    // 阻塞检测状态
    public List<string> RecentFailureSignatures { get; } = [];
}

// Models/GoalBudget.cs — Token 预算追踪
public sealed class GoalBudget
{
    public int? TotalBudgetTokens { get; init; }       // null = 无限制
    public int ConsumedTokens { get; set; }             // non_cached_input + output
    public DateTimeOffset StartedAt { get; init; }
    public int TurnCount { get; set; }
    public TimeSpan? WallClockLimit { get; init; }      // 可选

    public bool IsBudgetExceeded =>
        TotalBudgetTokens.HasValue && ConsumedTokens >= TotalBudgetTokens.Value;

    public void RecordTurn(int deltaTokens)
    {
        ConsumedTokens += deltaTokens;
        TurnCount++;
    }
}
```

### 2.3 Goal 工具（AI 调用的接口）

三个工具对应 Codex 的 Extension 架构，但在本项目中直接实现为 Tool：

#### create_goal

```json
{
    "name": "create_goal",
    "description": "Create a long-running goal. Activates Goal mode for this session.",
    "parameters": {
        "type": "object",
        "properties": {
            "description": {
                "type": "string",
                "description": "What needs to be accomplished"
            },
            "budget_tokens": {
                "type": "integer",
                "description": "Optional token budget limit"
            }
        },
        "required": ["description"]
    }
}
```

每个 Session 同时只能有一个 Goal。重复调用时返回当前 Goal 状态。

#### get_goal

```json
{
    "name": "get_goal",
    "description": "Get the current goal status and progress.",
    "parameters": {
        "type": "object",
        "properties": {}
    }
}
```

#### update_goal

```json
{
    "name": "update_goal",
    "description": "Update the goal status. AI uses this to report completion or issues.",
    "parameters": {
        "type": "object",
        "properties": {
            "status": {
                "type": "string",
                "enum": ["complete", "blocked"],
                "description": "New status (complete = goal done, blocked = stuck)"
            },
            "summary": {
                "type": "string",
                "description": "Progress summary or reason for status change"
            }
        },
        "required": ["status"]
    }
}
```

注意：`paused`/`active` 状态转换由用户（外部 API）触发，不由 AI 调用 update_goal 触发。

### 2.4 Goal 持久化

复用现有 `IMemoryStore` 的 Note 系统：

- Key: `goal:{sessionId}`
- Value: Goal JSON 序列化
- Goal 状态变更时自动保存

### 2.5 Goal 配置

```csharp
// Models/GoalConfig.cs
public sealed class GoalConfig
{
    public int MaxTurns { get; set; } = 100;              // 硬性 Turn 上限（安全网）
    public int BlockedThreshold { get; set; } = 3;        // 连续多少次相同阻塞触发 Blocked
    public int? DefaultBudgetTokens { get; set; }          // 默认 Token 预算（可被 create_goal 覆盖）
    public int ProgressReportInterval { get; set; } = 5;   // 每 N Turn 强制报告进度
}
```

---

## 三、Turn 续期引擎

### 3.1 核心机制

Goal 模式的本质是 **Turn 自动续期**：

```
Turn 1 结束 → 检查 Goal == Active → 注入 ContinuationPrompt → Turn 2 开始
Turn 2 结束 → 检查 Goal == Active → 注入 ContinuationPrompt → Turn 3 开始
...
Turn N 结束 → AI 调用了 update_goal(complete) → 返回最终结果
```

用户看到的是"AI 一直在跑"，实际上是多个 Turn 在自动串联。

### 3.2 新增文件

```
Runtime/TurnEngine.cs                — Turn 生命周期管理（Goal 模式入口）
Runtime/TurnResult.cs                — 单个 Turn 的结果
Prompts/ContinuationPrompt.cs        — 续期 prompt（每个 Turn 开始时注入）
Prompts/BudgetLimitPrompt.cs         — 预算耗尽 prompt（最后一次 Turn 注入）
Prompts/ObjectiveUpdatedPrompt.cs    — 目标更新 prompt（用户修改目标时注入）
```

### 3.3 TurnResult

```csharp
public enum TurnResult
{
    Completed,           // AI 返回最终文本或调用了 update_goal(complete)
    NeedsContinuation,   // Goal 仍 Active，需要继续
    BudgetExceeded,      // Token 预算耗尽
    Blocked,             // 连续阻塞
    MaxTurnsReached      // 达到硬性 Turn 上限
}
```

### 3.4 TurnEngine 核心逻辑

```
TurnEngine.RunAsync(session, userMessage, goal, ct):
  // 首次进入：执行第一个 Turn
  result = ExecuteOneTurn(session, userMessage, goal, ct)

  loop:
    switch result:
      case Completed:
        return 最终结果

      case NeedsContinuation:
        // 注入续期 prompt，自动开始新 Turn
        continuationPrompt = ContinuationPrompt.Render(goal)
        result = ExecuteOneTurn(session, continuationPrompt, goal, ct)

      case BudgetExceeded:
        // 注入收尾 prompt，执行最后一次 Turn
        budgetPrompt = BudgetLimitPrompt.Render(goal.Budget)
        result = ExecuteOneTurn(session, budgetPrompt, goal, ct)
        return 结果（带进度总结）

      case Blocked:
        return 结果（带阻塞报告）

      case MaxTurnsReached:
        return 结果（带已执行 Turn 数和进度摘要）

ExecuteOneTurn(session, message, goal, ct):
  // 复用现有 AgentRuntime 的单次迭代逻辑
  response = AgentRuntime.RunAsync(session, message, ct, maxIterations: 1)

  // 记录 Token 消耗到 GoalBudget
  goal.Budget.RecordTurn(deltaTokens)

  // 阻塞检测
  if (有 Tool 执行失败)
    signature = toolName + ":" + errorCode
    if (连续 N 次相同签名) → return TurnResult.Blocked

  // 检查 Goal 状态
  if (AI 调用了 update_goal(complete)) → return TurnResult.Completed
  if (goal.Budget.IsBudgetExceeded)      → return TurnResult.BudgetExceeded
  if (goal.Budget.TurnCount >= maxTurns) → return TurnResult.MaxTurnsReached
  if (goal.State == GoalState.Active)    → return TurnResult.NeedsContinuation
```

### 3.5 Prompt 模板

#### ContinuationPrompt（每个 Turn 自动注入）

```
<goal_context>
你正在执行一个长期目标。当前是第 {TurnCount} 个 Turn。

目标：{Description}

要求：
- 目标跨 Turn 持续存在，不要缩减目标范围
- 粗糙的中间状态可以接受，但最终必须完成全部要求
- 必须基于当前实际文件状态工作，不要依赖记忆
- 完成后必须调用 update_goal(status=complete) 声明完成
- 完成审计要求极度严格：必须逐一验证每个需求点
</goal_context>
```

#### BudgetLimitPrompt（预算耗尽时注入）

```
<goal_context>
Token 预算即将耗尽。已消耗 {ConsumedTokens}/{TotalBudgetTokens} tokens。

要求：
- 不要开始新工作
- 尽快收尾当前进行中的任务
- 总结当前进度，给用户留出清晰的下一步操作指引
- 调用 update_goal(status=complete, summary=进度总结)
</goal_context>
```

#### ObjectiveUpdatedPrompt（用户修改目标时注入）

```
<goal_context>
用户更新了目标。新目标取代旧目标。

新目标：{NewDescription}

要求：
- 放弃只服务于旧目标的工作
- 以新目标为准继续执行
</goal_context>
```

### 3.6 Prompt 注入方式

**不采用 Codex 的"伪装为 user 消息"方案**。原因：

- `Microsoft.Extensions.AI` 的 `IChatClient` 是多模型抽象层
- 伪装 user 消息在不同模型上行为不一致
- 某些模型的 system prompt 有严格指令忽略非显式用户输入

**采用方案**：追加到 system prompt 末尾。

```csharp
// 在 TurnEngine 中：
var effectiveSystemPrompt = originalSystemPrompt;
if (goal != null && goal.State == GoalState.Active)
{
    effectiveSystemPrompt += "\n\n" + ContinuationPrompt.Render(goal);
}
```

### 3.7 与 AgentRuntime 的集成

TurnEngine **包装** AgentRuntime，不修改其内部：

```
                          ┌─── 普通模式（无 Goal）
用户消息 → AgentRuntime ──┤
                          └─── Goal 模式（有 Goal）
                                │
                                ↓
                          TurnEngine 包装层
                                │
                          ExecuteOneTurn() ← 复用 AgentRuntime 的单次迭代
                                │
                          检查结果 → 注入 ContinuationPrompt → 继续
```

集成点在 Web 层（`Program.cs`）：

```csharp
// 请求进来时，检查 session 是否有活跃 Goal
var goal = await goalStore.LoadAsync(session.Id, ct);
if (goal != null && goal.State == GoalState.Active)
{
    // Goal 模式：走 TurnEngine
    return await turnEngine.RunAsync(session, userMessage, goal, ct);
}
else
{
    // 普通模式：走现有 AgentRuntime
    return await runtime.RunAsync(session, userMessage, ct);
}
```

---

## 四、现有代码的小修（不涉及架构改动）

以下问题不依赖 Goal 模式，建议顺手修掉：

### 4.1 DelegateTool 的 fire-and-forget

`DelegateTool.cs:108`：`_ = Task.Run(...)` 有三个问题：

- 异常被吞掉
- `CancellationToken.None` 无法取消
- 无法追踪生命周期

建议新增 `BackgroundTaskRunner` 统一管理：

```csharp
public sealed class BackgroundTaskRunner
{
    private readonly TaskRegistry _registry;
    private readonly ILogger? _logger;

    public string Start(
        string label,
        Func<CancellationToken, Task<string>> action,
        CancellationToken ct = default)
    {
        var taskId = $"bg_{Guid.NewGuid():N}";
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        _registry.Register(new AgentTaskState
        {
            Id = taskId,
            Type = TaskType.Delegation,
            Status = TaskStatus.Running,
            Label = label
        }, killCallback: async (id, killCt) =>
        {
            cts.Cancel();
            return true;
        });

        _ = RunManagedAsync(taskId, action, cts.Token);
        return taskId;
    }

    private async Task RunManagedAsync(
        string taskId,
        Func<CancellationToken, Task<string>> action,
        CancellationToken ct)
    {
        try
        {
            var result = await action(ct);
            _registry.SetOutput(taskId, result);
            _registry.UpdateStatus(taskId, TaskStatus.Completed);
        }
        catch (OperationCanceledException)
        {
            _registry.UpdateStatus(taskId, TaskStatus.Killed);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Background task {TaskId} failed", taskId);
            _registry.SetOutput(taskId, $"Error: {ex.Message}");
            _registry.UpdateStatus(taskId, TaskStatus.Failed);
        }
    }
}
```

### 4.2 Session History 线程安全

`Session.cs` 的 `_history` 用 `List<ChatTurn>`，但 `AddHistory` / `TrimHistory` 可能被并发调用。建议加锁：

```csharp
private readonly List<ChatTurn> _history;
private readonly object _historyLock = new();

public void AddHistory(ChatTurn turn)
{
    lock (_historyLock)
    {
        _history.Add(turn);
    }
}

public void TrimHistory(int maxTurns)
{
    lock (_historyLock)
    {
        if (_history.Count > maxTurns)
            _history.RemoveRange(0, _history.Count - maxTurns);
    }
}
```

---

## 五、可观测性（后续增强）

Goal 模式下用户最怕的是"AI 跑了很久不知道进展"。可选的进度反馈机制：

### 5.1 事件模型

```csharp
public abstract record AgentEvent(string SessionId, DateTimeOffset Timestamp);

public record GoalCreatedEvent(string SessionId, DateTimeOffset Timestamp, string Description) : AgentEvent;
public record GoalStateChangedEvent(string SessionId, DateTimeOffset Timestamp, GoalState From, GoalState To, string? Summary) : AgentEvent;
public record TurnCompletedEvent(string SessionId, DateTimeOffset Timestamp, int TurnNumber, int TokensConsumed) : AgentEvent;
public record GoalProgressEvent(string SessionId, DateTimeOffset Timestamp, int TurnCount, int TokensConsumed, int? BudgetRemaining) : AgentEvent;
```

### 5.2 进度反馈机制

1. **强制进度报告**：每 `ProgressReportInterval` 个 Turn 注入额外 prompt，要求 AI 报告进度
2. **SSE 推送**：`GoalProgressEvent` 实时推送到前端
3. **Goal 状态变更通知**：`GoalStateChangedEvent` 推送

---

## 六、实施顺序

```
Step 1: Goal 模型 + 3 个工具（create/get/update）
  ↓ 验证：AI 能创建 Goal、查询状态、更新状态
Step 2: TurnEngine + ContinuationPrompt
  ↓ 验证：AI 能跨 Turn 自动续期，Goal 模式与普通模式共存
Step 3: 阻塞检测 + BudgetLimitPrompt
  ↓ 验证：连续阻塞时正确触发 Blocked，预算耗尽时优雅收尾
Step 4: 现有代码小修（DelegateTool + Session 线程安全）
  ↓ 验证：现有测试全部通过
Step 5: 可观测性（事件 + 进度反馈）
  ↓ 验证：前端能实时看到 Goal 进度
```

先增量添加，不动现有架构。验证 Goal 模式可行后，再考虑是否重构 AgentRuntime。

---

## 七、新增文件清单

```
Yubo.AI.Claw/
├── Models/
│   ├── Goal.cs                     # Goal 状态机模型
│   ├── GoalState.cs                # 6 状态枚举
│   ├── GoalBudget.cs               # Token 预算追踪
│   └── GoalConfig.cs               # Goal 配置
├── Tools/
│   ├── CreateGoalTool.cs           # create_goal 工具
│   ├── GetGoalTool.cs              # get_goal 工具
│   └── UpdateGoalTool.cs           # update_goal 工具
├── Runtime/
│   ├── TurnEngine.cs               # Turn 续期引擎（Goal 模式入口）
│   ├── TurnResult.cs               # Turn 结果枚举
│   └── BackgroundTaskRunner.cs     # 后台任务管理（修复 DelegateTool）
└── Prompts/
    ├── ContinuationPrompt.cs       # 续期 prompt
    ├── BudgetLimitPrompt.cs        # 预算耗尽 prompt
    └── ObjectiveUpdatedPrompt.cs   # 目标更新 prompt
```

---

## 八、与 Goal 文档的对照

| Goal 文档要点 | 本方案对应 | 备注 |
|-------------|-----------|------|
| Turn 自动续期 | TurnEngine | 核心机制，Goal 模式专属 |
| 3 种 Prompt 模板 | Prompts/ | 改用 system prompt 注入而非伪装 user |
| 6 状态状态机 | GoalState | Blocked 阈值可配置 |
| 双层会计 | GoalBudget | 缓存 Token 不计入预算 |
| Extension 架构 | 3 个 Tool | 直接作为 Tool，不做 Extension 抽象 |
| 防误判设计 | 阻塞检测 | 签名比对 + 可配置阈值 |
| 进度反馈 | 可观测性 | Goal 文档认为这是缺失，本方案补上 |

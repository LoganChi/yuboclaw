# 定时任务（Scheduled Task）功能方案

## 1. 需求概述

在 Yubo.AI.Claw.Web 中添加定时任务能力，支持：

- **对话创建**：用户在聊天中说"每天早上9点查股票"，AI 自动创建定时任务
- **API 创建**：通过 REST API 直接创建/管理定时任务
- **飞书云文档输出**：每个任务关联一个飞书云文档，每次执行结果（过程、产出、截图链接）追加到文档中
- **自动调度**：后台服务轮询到期任务，自动触发 AI 执行

## 2. 不用 Cron —— 用直觉时间表达

用户不需要学习 Cron 表达式。调度配置用结构化字段：

| 字段 | 说明 | 示例 |
|------|------|------|
| `type` | 调度类型 | `interval` / `daily` / `weekly` |
| `intervalMinutes` | 间隔分钟数（interval 模式） | `30` = 每30分钟 |
| `timeOfDay` | 每天几点（daily/weekly 模式） | `"09:00"` = 早上9点 |
| `dayOfWeek` | 星期几（weekly 模式） | `"Monday"` |

**用户说 → AI 自动翻译的示例：**

| 用户说 | type | timeOfDay | intervalMinutes | dayOfWeek |
|--------|------|-----------|-----------------|-----------|
| "每天早上9点查股票" | daily | 09:00 | - | - |
| "每30分钟检查一次" | interval | - | 30 | - |
| "每周一早上8点写周报" | weekly | 08:00 | - | Monday |
| "每隔2小时同步数据" | interval | - | 120 | - |

## 3. 整体架构

```
┌──────────────────────────────────────────────────────────────┐
│  触发入口                                                     │
│  ├── 用户对话 → AI 调用 manage_scheduled_task 工具            │
│  └── REST API → /api/schedule/*                              │
├──────────────────────────────────────────────────────────────┤
│  持久层 (Yubo.AI.Claw/Scheduling/)                           │
│  ├── ScheduledTask.cs       任务模型                          │
│  ├── ScheduleConfig.cs      调度配置                          │
│  └── ScheduledTaskStore.cs  持久化（复用 IMemoryStore）        │
├──────────────────────────────────────────────────────────────┤
│  调度层 (Yubo.AI.Claw/Scheduling/)                           │
│  └── SchedulerService.cs    BackgroundService，每10秒轮询     │
│      ├── 扫描到期任务                                         │
│      ├── TurnContextRuntimeFactory → AgentRuntime.RunAsync()  │
│      ├── 收集执行结果                                         │
│      └── FeishuCliTool.update_doc() → 追加到飞书文档          │
├──────────────────────────────────────────────────────────────┤
│  工具层                                                      │
│  └── ScheduleTaskTool.cs    IToolWithContext，AI 可调用        │
├──────────────────────────────────────────────────────────────┤
│  API 层                                                      │
│  └── ScheduledTaskApi.cs    REST 端点                         │
└──────────────────────────────────────────────────────────────┘
```

## 4. 核心模型设计

### 4.1 ScheduleConfig

```csharp
// 文件: Yubo.AI.Claw/Scheduling/ScheduleConfig.cs
public enum ScheduleType { Interval, Daily, Weekly }

public sealed record ScheduleConfig
{
    public required ScheduleType Type { get; init; }

    /// <summary>Interval 模式：间隔分钟数</summary>
    public int? IntervalMinutes { get; init; }

    /// <summary>Daily/Weekly 模式：HH:mm 格式（如 "09:00"）</summary>
    public string? TimeOfDay { get; init; }

    /// <summary>Weekly 模式：星期几</summary>
    public DayOfWeek? DayOfWeek { get; init; }

    /// <summary>根据当前时间计算下次执行时间</summary>
    public DateTimeOffset CalculateNextRun(DateTimeOffset? after = null);
}
```

`CalculateNextRun` 逻辑：
- **Interval**：`after + IntervalMinutes`
- **Daily**：今天 timeOfDay，如果已过则明天 timeOfDay
- **Weekly**：本周 dayOfWeek+timeOfDay，如果已过则下周

### 4.2 ScheduledTask

```csharp
// 文件: Yubo.AI.Claw/Scheduling/ScheduledTask.cs
public sealed class ScheduledTask
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";                    // 任务名称
    public string Prompt { get; set; } = "";                  // AI 每次执行的指令
    public ScheduleConfig Schedule { get; set; } = null!;     // 调度配置
    public string SessionId { get; init; } = "";              // 关联 Session（保持上下文连续性）
    public string? FeishuDocId { get; set; }                  // 关联飞书文档 ID
    public bool Enabled { get; set; } = true;
    public string CreatedBy { get; init; } = "";              // 创建者标识
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
    public int RunCount { get; set; }
    public string? LastOutput { get; set; }                   // 最近一次执行摘要
    public string? LastError { get; set; }                    // 最近一次错误

    // JSON 序列化（同 Goal 模式）
    internal string ToJson() => JsonSerializer.Serialize(this, SchedulingJsonOptions.Instance);
    internal static ScheduledTask? FromJson(string json) => ...;
}
```

### 4.3 ScheduledTaskStore

```csharp
// 文件: Yubo.AI.Claw/Scheduling/ScheduledTaskStore.cs
public sealed class ScheduledTaskStore
{
    private readonly IMemoryStore _store;
    private readonly ConcurrentDictionary<string, ScheduledTask> _cache = new();

    // Key 格式: schedule:{taskId}
    // 复用 IMemoryStore 的 Note 系统（与 GoalStore 完全同模式）

    public async ValueTask SaveAsync(ScheduledTask task, CancellationToken ct);
    public async ValueTask<ScheduledTask?> LoadAsync(string taskId, CancellationToken ct);
    public async ValueTask DeleteAsync(string taskId, CancellationToken ct);
    public async ValueTask<IReadOnlyList<ScheduledTask>> ListAllAsync(CancellationToken ct);
    public async ValueTask<IReadOnlyList<ScheduledTask>> ListEnabledAsync(CancellationToken ct);
}
```

## 5. 调度器设计

### 5.1 SchedulerService (BackgroundService)

```csharp
// 文件: Yubo.AI.Claw/Scheduling/SchedulerService.cs
public sealed class SchedulerService : BackgroundService
{
    private readonly ScheduledTaskStore _store;
    private readonly SessionManager _sessionManager;
    private readonly TurnContextRuntimeFactory _runtimeFactory;
    private readonly FeishuCliTool _feishuCli;     // 用于更新飞书文档
    private readonly TaskRegistry _taskRegistry;    // 跟踪执行中的任务
    private readonly SemaphoreSlim _concurrencyGate; // 限制并发

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 启动时加载所有任务，恢复 NextRunAt
        await RecoverTasksAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var tasks = await _store.ListEnabledAsync(stoppingToken);
            var now = DateTimeOffset.UtcNow;
            var dueTasks = tasks.Where(t => t.NextRunAt <= now).ToList();

            foreach (var task in dueTasks)
            {
                // 检查是否已经在运行（跳过重叠）
                if (IsRunning(task.Id)) continue;

                await _concurrencyGate.WaitAsync(stoppingToken);
                _ = ExecuteTaskAsync(task, stoppingToken);
                // 注意：不等 ExecuteTaskAsync 完成，并行触发多个到期任务
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    private async Task ExecuteTaskAsync(ScheduledTask task, CancellationToken ct)
    {
        try
        {
            // 1. 注册到 TaskRegistry（用户可在 UI 看到执行状态）
            var runId = $"sched_{task.Id}_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            _taskRegistry.Register(new AgentTaskState
            {
                Id = runId, Type = TaskType.Scheduled, Status = TaskStatus.Running,
                OwnerId = task.SessionId, Label = task.Name
            });

            // 2. 获取/创建 Session（每个任务独立 Session，保持上下文）
            var session = await _sessionManager.GetOrCreateAsync(
                task.SessionId, "scheduled", task.CreatedBy, ct);

            // 3. 构造执行消息（带上下文提示）
            var executionMessage = BuildExecutionMessage(task);

            // 4. 创建 Runtime 并执行
            var execution = await _runtimeFactory.CreateAsync(session, executionMessage, null, ct);
            var result = await execution.Runtime.RunAsync(
                session, executionMessage, ct,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true));

            // 5. 追加结果到飞书文档
            if (task.FeishuDocId is not null)
            {
                var docContent = FormatRunResult(task, result);
                await _feishuCli.ExecuteAsync(
                    JsonSerializer.Serialize(new {
                        action = "update_doc",
                        document_id = task.FeishuDocId,
                        content = docContent
                    }), ct);
            }

            // 6. 更新任务状态
            task.LastRunAt = DateTimeOffset.UtcNow;
            task.LastOutput = Truncate(result, 2000);
            task.LastError = null;
            task.RunCount++;
            task.NextRunAt = task.Schedule.CalculateNextRun(task.LastRunAt);
            await _store.SaveAsync(task, ct);
            await _sessionManager.SaveAsync(session, ct);

            _taskRegistry.UpdateStatus(runId, TaskStatus.Completed);
            _taskRegistry.SetOutput(runId, Truncate(result, 1000));
        }
        catch (Exception ex)
        {
            task.LastError = ex.Message;
            task.NextRunAt = task.Schedule.CalculateNextRun(DateTimeOffset.UtcNow);
            await _store.SaveAsync(task, ct);
            // TaskRegistry 状态更新为 Failed
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }
}
```

### 5.2 飞书文档格式

每次执行后追加 Markdown 到文档：

```markdown
---

## 2026-06-05 09:00 第3次执行

**状态**: 成功 | **耗时**: 45s

### 执行过程
[AI 的分析推理过程]

### 结果摘要
[具体输出内容]

### 相关资源
[截图链接、数据来源等]

---
```

### 5.3 执行消息构造

```csharp
private static string BuildExecutionMessage(ScheduledTask task)
{
    var sb = new StringBuilder();
    sb.AppendLine($"[定时任务: {task.Name}]");
    sb.AppendLine($"执行指令: {task.Prompt}");
    if (task.RunCount > 0)
        sb.AppendLine($"这是第 {task.RunCount + 1} 次执行。上次执行时间: {task.LastRunAt:yyyy-MM-dd HH:mm}。");
    sb.AppendLine();
    sb.AppendLine("请执行上述指令，完成后输出执行结果摘要。");
    if (task.FeishuDocId is not null)
        sb.AppendLine("结果将自动写入关联的飞书云文档，无需手动操作文档。");
    return sb.ToString();
}
```

## 6. AI 工具设计

### 6.1 ScheduleTaskTool

```csharp
// 文件: Yubo.AI.Claw/Tools/ScheduleTaskTool.cs
// 实现 IToolWithContext（需要 Session 上下文）

public sealed class ScheduleTaskTool : IToolWithContext
{
    public string Name => "manage_scheduled_task";
    public string Description =>
        "Create and manage scheduled/recurring tasks. " +
        "Actions: create, list, delete, toggle, trigger. ...";
}
```

### 6.2 工具参数 Schema

```json
{
    "type": "object",
    "properties": {
        "action": {
            "type": "string",
            "enum": ["create", "list", "delete", "toggle", "trigger"],
            "description": "Operation to perform"
        },
        "name": {
            "type": "string",
            "description": "Task name (for create)"
        },
        "schedule_type": {
            "type": "string",
            "enum": ["interval", "daily", "weekly"],
            "description": "Schedule type"
        },
        "time_of_day": {
            "type": "string",
            "description": "HH:mm format, e.g. '09:00' (for daily/weekly)"
        },
        "interval_minutes": {
            "type": "integer",
            "description": "Interval in minutes (for interval type)"
        },
        "day_of_week": {
            "type": "string",
            "description": "Day of week (for weekly): Monday-Sunday"
        },
        "prompt": {
            "type": "string",
            "description": "The instruction for AI to execute each time"
        },
        "task_id": {
            "type": "string",
            "description": "Task ID (for delete/toggle/trigger)"
        }
    },
    "required": ["action"]
}
```

### 6.3 create 动作流程

```
1. 从参数解析 name, schedule_type, time_of_day, interval_minutes, prompt
2. 构建 ScheduleConfig
3. 计算 NextRunAt
4. 调用 FeishuCliTool.create_doc 创建关联云文档
   - title: "定时任务: {name}"
   - content: "# {name}\n\n调度: ... \n指令: ...\n\n---\n"
5. 构建 ScheduledTask 并保存到 ScheduledTaskStore
6. 返回任务信息 + 飞书文档链接
```

## 7. REST API 设计

### 端点

| 方法 | 路径 | 说明 |
|------|------|------|
| POST | `/api/schedule` | 创建定时任务 |
| GET | `/api/schedule` | 列出所有任务 |
| GET | `/api/schedule/{id}` | 查询单个任务 |
| PUT | `/api/schedule/{id}` | 更新任务配置 |
| DELETE | `/api/schedule/{id}` | 删除任务 |
| POST | `/api/schedule/{id}/toggle` | 启用/禁用切换 |
| POST | `/api/schedule/{id}/trigger` | 手动触发一次执行 |

### 创建请求体示例

```json
{
    "name": "A股日报",
    "scheduleType": "daily",
    "timeOfDay": "09:00",
    "prompt": "查询A股主要指数（上证、深成指、创业板）当日行情数据，分析涨跌原因，生成简要报告",
    "createFeishuDoc": true
}
```

### 响应示例

```json
{
    "id": "a1b2c3d4",
    "name": "A股日报",
    "schedule": { "type": "daily", "timeOfDay": "09:00" },
    "prompt": "查询A股主要指数...",
    "enabled": true,
    "feishuDocId": "doxcnxxxxx",
    "feishuDocUrl": "https://bytedance.feishu.cn/docx/doxcnxxxxx",
    "nextRunAt": "2026-06-06T09:00:00+08:00",
    "runCount": 0,
    "createdAt": "2026-06-05T15:30:00+08:00"
}
```

## 8. 配置

在 `appsettings.json` 中添加：

```json
{
    "Scheduling": {
        "Enabled": true,
        "PollIntervalSeconds": 10,
        "MaxConcurrentTasks": 3
    }
}
```

## 9. 文件清单与改动范围

### 新增文件（6个）

| # | 文件路径 | 说明 |
|---|---------|------|
| 1 | `Yubo.AI.Claw/Scheduling/ScheduleConfig.cs` | 调度配置模型 + CalculateNextRun |
| 2 | `Yubo.AI.Claw/Scheduling/ScheduledTask.cs` | 任务模型 |
| 3 | `Yubo.AI.Claw/Scheduling/ScheduledTaskStore.cs` | 持久化存储 |
| 4 | `Yubo.AI.Claw/Scheduling/SchedulerService.cs` | BackgroundService 调度器 |
| 5 | `Yubo.AI.Claw/Tools/ScheduleTaskTool.cs` | AI 工具（对话创建/管理） |
| 6 | `Yubo.AI.Claw.Web/Endpoints/ScheduledTaskApi.cs` | REST API 端点 |

### 修改文件（2个）

| # | 文件路径 | 改动说明 |
|---|---------|---------|
| 1 | `Yubo.AI.Claw/Tasks/TaskType.cs` | 添加 `Scheduled` 枚举值 |
| 2 | `Yubo.AI.Claw.Web/Program.cs` | 注册 ScheduledTaskStore、ScheduleTaskTool、SchedulerService，映射 API |

### Program.cs 具体改动点

```csharp
// 1. 新增 using
// using Yubo.AI.Claw.Web.Endpoints; // 已有

// 2. 创建 ScheduledTaskStore（在 taskRegistry 之后）
var scheduledTaskStore = new ScheduledTaskStore(memoryStore);

// 3. 注册 ScheduleTaskTool 到 tools 列表
tools.Add(new ScheduleTaskTool(scheduledTaskStore, taskRegistry));

// 4. 注册 SchedulerService 为 HostedService
if (bool.TryParse(config["Scheduling:Enabled"], out var schedulingEnabled) && schedulingEnabled)
{
    var maxConcurrent = int.TryParse(config["Scheduling:MaxConcurrentTasks"], out var mc) ? mc : 3;
    builder.Services.AddHostedService(_ => new SchedulerService(
        scheduledTaskStore, sessionManager, runtimeFactory,
        tools.OfType<FeishuCliTool>().FirstOrDefault(),
        taskRegistry, maxConcurrent));
}

// 5. 映射 API 端点
app.MapScheduledTaskApi(scheduledTaskStore, sessionManager, runtimeFactory, taskRegistry);
```

## 10. 执行时序

```
SchedulerService (每10秒)
    │
    ├── ListEnabledAsync() → 获取所有已启用任务
    │
    ├── 过滤 NextRunAt <= Now
    │
    └── foreach 到期任务 (并发门控)
        │
        ├── TaskRegistry.Register(running)        ← UI 可见执行状态
        │
        ├── SessionManager.GetOrCreateAsync()     ← 复用任务 Session
        │
        ├── RuntimeFactory.CreateAsync()           ← 构建 AI Runtime
        │
        ├── Runtime.RunAsync()                     ← AI 自主执行（查数据、分析、截图...）
        │   └── 过程中调用 feishu_cli / web_search / image_gen 等工具
        │
        ├── FeishuCliTool.update_doc()             ← 追加结果到飞书文档
        │
        ├── 更新 task.LastRunAt / NextRunAt
        │
        ├── Store.SaveAsync(task)                  ← 持久化
        │
        └── TaskRegistry.UpdateStatus(completed)
```

## 11. 关键设计决策

### 11.1 每个任务一个独立 Session

- 任务之间的对话上下文互不干扰
- 同一任务的多次执行共享历史，AI 能"记住"上次结果
- SessionId 格式：`sched_{taskId}`

### 11.2 重启恢复

- 任务配置持久化在 IMemoryStore（文件/SQLite）
- 重启时 SchedulerService 加载所有 Enabled 任务
- 如果 NextRunAt 已过期，立即触发执行
- 如果正在执行中（TaskRegistry 有 Running 状态），不会重复触发

### 11.3 错过执行策略

- 如果上次执行还没结束 → 跳过本轮（不堆积）
- 如果重启后发现 NextRunAt 已过 → 立即执行一次，然后恢复正常调度

### 11.4 并发控制

- SemaphoreSlim 限制最多同时执行 N 个任务（默认3）
- 超出的到期任务等下一轮轮询再检查

### 11.5 飞书文档创建时机

- 创建任务时立即创建飞书文档（通过 FeishuCliTool.create_doc）
- 文档标题：`定时任务: {name}`
- 初始内容包含任务描述和调度信息
- 文档 ID 绑定到任务的 FeishuDocId 字段

## 12. 不在本期范围

以下功能记录但不在本次实现：

- [ ] 执行失败后自动重试（可后续添加到 SchedulerService）
- [ ] 飞书消息通知（执行完成后推送飞书消息卡片）
- [ ] 前端 UI 管理界面（目前通过 API 和对话管理）
- [ ] 任务执行历史列表查询（目前靠飞书文档记录）
- [ ] Cron 表达式支持（如后续需要更灵活的调度）

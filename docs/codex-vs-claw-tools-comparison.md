# Codex vs Yubo.AI.Claw — 工具系统架构对比分析

> 基于 `codex-tools-architecture.md` 与 Yubo.AI.Claw 源码深度阅读
> 生成时间: 2026-05-25

---

## 目录

1. [架构总览对比](#1-架构总览对比)
2. [类型系统对比](#2-类型系统对比)
3. [工具注册与发现](#3-工具注册与发现)
4. [执行管道对比](#4-执行管道对比)
5. [工具清单全景对比](#5-工具清单全景对比)
6. [安全与权限](#6-安全与权限)
7. [扩展系统](#7-扩展系统)
8. [钩子系统](#8-钩子系统)
9. [多代理协作](#9-多代理协作)
10. [差距分析与优化建议](#10-差距分析与优化建议)

---

## 1. 架构总览对比

### Codex — 三层架构 (Rust)

```
协议层 (protocol)
  ToolName — 带命名空间的标识符
  序列化为 OpenAI Responses API 格式

定义层 (tools crate)
  ToolSpec — 枚举 (Function/Namespace/ToolSearch/ImageGeneration/WebSearch/Freeform)
  ToolPayload — 调用载荷 (Function/ToolSearch/Custom)
  ToolExecutor<I> — 异步执行器 trait

核心层 (core)
  ToolRouter — 模型响应 → ToolCall
  ToolRegistry — HashMap<ToolName, Arc<dyn CoreToolRuntime>>
  ToolInvocation — 调用上下文 (session, turn, tracker, payload)
  Handlers — 各工具 handle() 实现
```

### Yubo.AI.Claw — 两层架构 (C#)

```
抽象层 (Abstractions)
  ITool — 基础工具接口 (Name/Description/ParameterSchema/ExecuteAsync)
  IToolWithContext — 带上下文的工具 (获得 Session)
  IStreamingTool — 流式工具 (IAsyncEnumerable<string>)
  IToolHook — 钩子接口 (Before/After)

执行层 (Runtime + Tools)
  AgentRuntime — 包含工具循环 + 内联执行逻辑
  ToolRegistry — Dictionary<string, ITool> 简单存储
  ToolExecutionContext — 调用上下文 (Session/ToolName/ArgumentsJson)
  各 ITool 实现 — 分散在 Tools/ 目录
```

### 架构差异总结

| 维度 | Codex | Yubo.AI.Claw |
|------|-------|-------------|
| 语言 | Rust | C# |
| 分层 | 三层（协议/定义/核心） | 两层（抽象/执行） |
| 注册中心 | `ToolRegistry` (HashMap + Arc) | `ToolRegistry` (Dictionary) |
| 响应解析 | `ToolRouter` 独立组件 | `AgentRuntime` 内联解析 |
| 工具规格 | `ToolSpec` 枚举 6 种变体 | `ITool` 统一接口 + JSON 字符串 |
| 参数传递 | `ToolPayload` 枚举 3 种类型 | 统一 `string argumentsJson` |
| 输出类型 | 多态 `Box<dyn ToolOutput>` | 统一 `string` |

---

## 2. 类型系统对比

### 2.1 工具标识符

| | Codex | Yubo.AI.Claw |
|---|-------|-------------|
| 类型 | `ToolName { name, namespace }` | `string Name` |
| 命名空间 | 支持 (`memory::read`) | 无 |
| 格式化 | `namespace__name` (双下划线) | 扁平字符串 |
| MCP 命名 | `mcp__server__tool` | `mcp_{server}_{tool}` (McpNativeTool 自行处理) |

### 2.2 工具规格

| | Codex | Yubo.AI.Claw |
|---|-------|-------------|
| 规格 | `ToolSpec` 枚举 (Function/Namespace/ToolSearch/ImageGeneration/WebSearch/Freeform) | `ITool` 接口 (Name/Description/ParameterSchema) |
| Schema 定义 | Rust 结构体 + `schemars` 自动生成 | 手写 JSON 字符串 |
| 输出 Schema | `output_schema` 可选 | 无 |
| 延迟加载 | `defer_loading: bool` | 无 |
| 暴露级别 | 4 级 (Direct/Deferred/DirectModelOnly/Hidden) | 无（全部暴露） |

### 2.3 参数传递

| | Codex | Yubo.AI.Claw |
|---|-------|-------------|
| 类型 | `ToolPayload` 枚举 | 统一 `string argumentsJson` |
| 反序列化 | 每个 Handler 自行解析 | 每个 Tool 自行解析 |
| 验证 | `schemars` 运行时验证 | 手动验证 |

### 2.4 执行器

| | Codex | Yubo.AI.Claw |
|---|-------|-------------|
| Trait/接口 | `ToolExecutor<I>` (泛型) | `ITool` / `IToolWithContext` / `IStreamingTool` |
| 上下文 | `ToolInvocation` (session, turn, tracker, payload, call_id) | `ToolExecutionContext` (session, toolName, argumentsJson) |
| 并行支持 | `supports_parallel_tool_calls()` | 无 |
| 返回类型 | `Box<dyn ToolOutput>` 多态 | 统一 `string` |

---

## 3. 工具注册与发现

### 3.1 注册流程

**Codex:**
```
build_tool_router(context)
  └─ build_tool_specs_and_registry(context)
       └─ add_tool_sources(context, planned)
            ├─ add_shell_tools()          // Shell/Exec/WriteStdin
            ├─ add_mcp_resource_tools()   // MCP 资源
            ├─ add_core_utility_tools()   // patch/image/goal/plan
            ├─ add_collaboration_tools()  // 多代理
            ├─ add_mcp_runtime_tools()    // MCP 动态
            ├─ add_dynamic_tools()        // 动态工具
            ├─ add_extension_tools()      // 插件
            └─ hosted_model_tool_specs()  // 服务端 (web_search, image_gen)
```

**Yubo.AI.Claw:**
```csharp
// Program.cs — 手动构造 List<ITool>
var tools = new List<ITool>
{
    new FileReadTool(toolingConfig),
    new WebFetchTool(toolingConfig),
    new MemoryNoteTool(memoryStore),
    // ... 逐个 new
    new DelegateTool(chatClient, profiles, delegationConfig, tools, taskRegistry),
};
```

### 3.2 工具发现

| | Codex | Yubo.AI.Claw |
|---|-------|-------------|
| 发现机制 | `tool_search` (BM25 搜索引擎) | 无 — 全部直接暴露 |
| 延迟加载 | `ToolExposure::Deferred` + `defer_loading` | 无 |
| 工具数量限制 | 通过搜索动态裁剪 | 受模型上下文窗口限制 |
| 命名空间归并 | `coalesce_loadable_tool_specs()` | 无 |

---

## 4. 执行管道对比

### Codex 执行管道

```
模型响应 → ToolRouter.build_tool_call()
  → ToolCall { tool_name, call_id, payload }
  → ToolRegistry.dispatch_any_with_terminal_outcome(invocation)
    ├─ 1. 工具查找
    ├─ 2. Payload 类型检查
    ├─ 3. Pre-hooks (可阻止/可重写输入)
    ├─ 4. handle_any_tool() 实际执行
    ├─ 5. Post-hooks (可修改输出/可停止)
    └─ 6. 返回 AnyToolResult
```

### Yubo.AI.Claw 执行管道

```
模型响应 → AgentRuntime 内部循环
  → 解析 FunctionCall (ChatResponseUpdates)
  → 查找 ITool (按名字)
  → 类型检查 (IToolWithContext / IStreamingTool / ITool)
  → ToolApprovalCallback 审批
  → IToolHook.BeforeExecuteAsync()
  → tool.ExecuteAsync() 实际执行
  → IToolHook.AfterExecuteAsync()
  → 结果注入历史
```

### 关键差异

| | Codex | Yubo.AI.Claw |
|---|-------|-------------|
| Hook 输入重写 | 支持 (`updated_input`) | 不支持 |
| Hook 输出修改 | 支持 | 不支持 |
| Payload 类型检查 | 有 | 无 |
| 工具查找失败 | 返回错误消息给模型 | 返回错误消息给模型 |
| 并行工具调用 | 支持（按工具声明） | 不支持（顺序执行） |

---

## 5. 工具清单全景对比

### 功能覆盖矩阵

| 功能领域 | Codex 工具 | Yubo.AI.Claw 工具 | 状态 |
|----------|-----------|-------------------|------|
| **Shell 执行** | `exec_command`, `shell_command`, `write_stdin` | `ShellTool`, `ProcessTool` | Claw 更简单但够用 |
| **文件读取** | `memory::read` | `FileReadTool`, `PdfReadTool` | 相当 |
| **文件写入** | `apply_patch` (Lark 语法) | `FileWriteTool`, `EditFileTool`, `ApplyPatchTool` | Claw 更多样 |
| **图片查看** | `view_image` | 无 | 缺失 |
| **图片生成** | `image_generation` (服务端) | `ImageGenTool` (SenseNova) | 相当，Claw 自建 |
| **网络搜索** | `web_search` (服务端) | `WebSearchTool` (自建) | 相当 |
| **网络抓取** | 无独立工具 | `WebFetchTool` | Claw 有优势 |
| **记忆** | `memory::read/list/search` | `MemoryNoteTool`, `MemorySearchTool`, `MemoryGetTool`, `ProjectMemoryTool` | 相当 |
| **Goal** | `create/get/update_goal` | `CreateGoalTool`, `GetGoalTool`, `UpdateGoalTool` | 相当 |
| **计划** | `plan`, `update_plan` | 无 | 缺失 |
| **用户交互** | `request_user_input` (结构化选择) | 无（ToolApprovalCallback 只做审批） | 缺失 |
| **权限请求** | `request_permissions` | `ToolApprovalCallback` 回调 | 设计不同 |
| **工具搜索** | `tool_search` (BM25) | 无 | 缺失（无发现需求） |
| **多代理** | `spawn/send_message/wait/close/list/followup` | `DelegateTool` (单层委派) | Codex 远超 |
| **批量代理** | `spawn_agents_on_csv` | 无 | 缺失 |
| **MCP** | MCP 工具 + 资源工具 | `McpNativeTool` | 相当 |
| **插件** | `request_plugin_install` | 无 | 缺失 |
| **动态工具** | `dynamic` (运行时 JSON Schema) | `ExternalCliTool` (外部 CLI 注册) | 设计不同 |
| **Git** | 无独立工具 | `GitTool` | Claw 有优势 |
| **浏览器** | 无独立工具 | `BrowserTool` | Claw 有优势 |
| **飞书** | 无 | `FeishuTool`, `FeishuCliTool` | Claw 独有 |
| **日历** | 无 | `CalendarTool` | Claw 独有 |
| **Todo/Task** | 无 | `TodoTool`, `TaskListTool`, `TaskOutputTool`, `TaskStopTool` | Claw 有优势 |
| **会话管理** | 无独立工具 | `SessionsTool`, `MessageTool` | Claw 独有 |

---

## 6. 安全与权限

| 维度 | Codex | Yubo.AI.Claw |
|------|-------|-------------|
| 沙箱 | 多平台 (Linux landlock, Windows, macOS) | 无沙箱 |
| 文件权限 | `AllowedReadRoots` / `AllowedWriteRoots` (ToolPathPolicy) | `AllowedReadRoots` / `AllowedWriteRoots` (ToolingConfig) |
| Shell 权限 | `sandbox_permissions` + `additional_permissions` + `justification` | `AllowShell` 开关 |
| 权限审批 | `request_permissions` 工具 → 策略引擎 | `ToolApprovalCallback` 委托 → 调用方决定 |
| 网络策略 | 可配置 network 访问 | 无网络策略 |
| Governance | 无独立服务 | `IToolGovernanceService` (规则引擎) |
| 审计 | Hook 集成 | `ToolAuditLog` |

### Codex 独有安全特性

- **apply_patch 权限继承**: 自动计算父目录权限，流式解析时实时检查
- **权限升级理由**: `justification` 字段让 AI 解释为什么需要额外权限
- **环境隔离**: `environment_id` 支持多环境执行

### Yubo.AI.Claw 独有安全特性

- **IToolGovernanceService**: 独立的治理层，可以按规则拒绝工具调用
- **RequireApproval**: 按工具粒度控制是否需要人工审批
- **ToolAuditLog**: 工具调用审计日志

---

## 7. 扩展系统

| 维度 | Codex | Yubo.AI.Claw |
|------|-------|-------------|
| MCP | 内置 (命名规则 `mcp__server__tool`) | `McpNativeTool` |
| MCP 资源 | `list/read/list_templates` 三个工具 | 无 |
| 插件 | `request_plugin_install` + 仓库搜索 | 无 |
| 动态工具 | 运行时 JSON Schema 定义 | `ExternalCliTool` (CLI 命令包装为工具) |
| 命名空间 | 一等公民 (`ToolName.namespace`) | 无 |
| 工具名冲突 | 检测并跳过 (warning) | 后注册覆盖 (`_tools[tool.Name] = tool`) |

---

## 8. 钩子系统

| 维度 | Codex | Yubo.AI.Claw |
|------|-------|-------------|
| Pre-hook | 可阻止 + 可重写输入 | `BeforeExecuteAsync` (只可阻止) |
| Post-hook | 可修改输出 + 可停止流程 | `AfterExecuteAsync` (只可观察) |
| 多钩子 | 支持多个 Pre/Post hooks | 支持多个 hooks |
| 输入重写 | `updated_input` | 不支持 |
| 输出修改 | 直接修改 ToolOutput | 不支持 |

---

## 9. 多代理协作

| 维度 | Codex V2 | Yubo.AI.Claw |
|------|----------|-------------|
| 模型 | `spawn/send_message/wait/close/list/followup_task` | `delegate_agent` |
| 消息传递 | watch channel 异步等待 | 无（同步/后台两种模式） |
| 历史继承 | FullHistory / LastNTurns(n) / None | 无继承 |
| 深度控制 | 树形层级管理 | `DelegationConfig.MaxDepth` |
| 批量任务 | `spawn_agents_on_csv` | 无 |
| 代理发现 | `list_agents` + `path_prefix` | 无 |
| 模型覆盖 | 支持 model/reasoning_effort | 不支持 |

---

## 10. 差距分析与优化建议

### P0: 工具暴露级别控制

**问题**: 所有工具全部暴露给模型。当工具数量增长到 30+ 时，工具 Schema 本身就占用大量 token。

**Codex 方案**: `ToolExposure` 四级暴露 + `tool_search` BM25 搜索。

**建议方案**:
```csharp
// 在 ITool 接口增加
ToolExposure Exposure => ToolExposure.Direct;

public enum ToolExposure
{
    Direct,      // 默认，完全暴露
    OnDemand,    // 需要时才注入（如 Goal 工具只在 Goal 模式激活）
    Hidden       // 内部使用，不暴露给模型
}
```

对于你的场景，OnDemand 比搜索更实用：Goal 工具只在 Goal 模式时注入，CalendarTool 只在配置了日历时注入。

### P1: 并行工具调用

**问题**: `AgentRuntime` 顺序执行所有工具调用。模型发出 3 个 `file_read` 时，只能串行执行。

**Codex 方案**: `supports_parallel_tool_calls() → true` 标记 + `join_all` 并行。

**建议方案**:
```csharp
// AgentRuntime 中的工具执行改为
var parallelTasks = functionCalls.Select(async fc => {
    var tool = _tools.FirstOrDefault(t => t.Name == fc.Name);
    return await ExecuteToolAsync(tool, fc.Arguments, ...);
}).ToArray();
var results = await Task.WhenAll(parallelTasks);
```

风险：需要确保工具本身是线程安全的。你的 `InMemoryStore` 用了 `ConcurrentDictionary`，大部分工具是无状态的，应该可以。

### P2: Hook 输入重写能力

**问题**: `IToolHook.BeforeExecuteAsync` 只返回 `bool`（是否允许），不能修改输入参数。

**Codex 方案**: Pre-hook 返回 `updated_input`，可以重写工具参数。

**建议方案**:
```csharp
public interface IToolHook
{
    ValueTask<HookResult> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct);
    ValueTask AfterExecuteAsync(string toolName, string arguments, string result, TimeSpan duration, bool failed, CancellationToken ct);
}

public readonly record struct HookResult
{
    public bool Allowed { get; init; }
    public string? ModifiedArguments { get; init; }
    public static HookResult Allow() => new() { Allowed = true };
    public static HookResult Deny(string reason) => new() { Allowed = false };
    public static HookResult Rewrite(string newArgs) => new() { Allowed = true, ModifiedArguments = newArgs };
}
```

### P3: 工具输出类型化

**问题**: 所有工具返回 `string`，丢失了结构化信息。比如 `ShellTool` 的退出码、执行时间被序列化成 JSON 字符串再被 LLM 重新解析。

**Codex 方案**: `ExecCommandToolOutput` 带结构化字段（exit_code, wall_time, output, truncated）。

**建议方案**: 给 `IToolWithContext.ExecuteAsync` 增加一个可选的 `ToolResult` 返回类型，同时保持向后兼容：

```csharp
public readonly record struct ToolResult
{
    public string Output { get; init; }          // 给 LLM 的文本
    public bool IsError { get; init; }           // 是否为错误
    public Dictionary<string, object>? Metadata { get; init; }  // 结构化元数据
}
```

### P4: request_user_input 结构化交互

**问题**: 当前 `ToolApprovalCallback` 只能做是/否审批。模型无法向用户提问并获取结构化回答。

**Codex 方案**: `request_user_input` 工具 — 模型构造选择题，用户选择后继续。

**建议方案**: 增加 `AskUserTool`：

```csharp
public sealed class AskUserTool : ITool
{
    public string Name => "ask_user";
    public string Description => "Ask the user a question and wait for their response.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "question": { "type": "string" },
                "options": {
                    "type": "array",
                    "items": { "type": "object", "properties": { "label": { "type": "string" }, "description": { "type": "string" } } }
                }
            },
            "required": ["question"]
        }
        """;
}
```

这需要 Web 层的 SSE 支持 — 模型发出 `ask_user` → 后端推送事件给前端 → 用户选择 → 结果回注。

### P5: 工具参数验证自动化

**问题**: 每个工具手动解析 JSON、手动验证必填参数，代码重复度高。

**Codex 方案**: `schemars` 自动生成 Schema + 运行时验证。

**建议方案**: 利用 `System.Text.Json` 的 Source Generator：

```csharp
// 工具声明参数类型
public record ShellArguments(string Command, string? Workdir = null, int? TimeoutMs = null);

// AgentRuntime 自动反序列化 + 验证
var args = JsonSerializer.Deserialize<ShellArguments>(argumentsJson, ToolJson.Options);
if (args is null || string.IsNullOrEmpty(args.Command))
    return ToolJson.Error("'command' is required.");
```

比当前每个工具手写 `JsonDocument.Parse` + `GetString` 更安全也更简洁。

---

## 附录: 工具数量对比

| 类别 | Codex | Yubo.AI.Claw |
|------|-------|-------------|
| Shell/执行 | 3 | 2 |
| 文件操作 | 3 | 4 |
| 网络 | 2 (服务端) | 2 (自建) |
| 图片 | 2 (view + gen) | 1 (gen) |
| 记忆 | 3 | 4 |
| Goal | 3 | 3 |
| 多代理 | 7+ | 1 |
| 用户交互 | 2 | 0 |
| MCP | 4 | 1 |
| 扩展/插件 | 3 | 1 |
| 业务特定 | 0 | 6 (飞书/日历/Git/浏览器/Todo/会话) |
| **总计** | **~32** | **~25** |

---

*本文档基于 Codex 源码架构文档与 Yubo.AI.Claw 项目源码对比生成。*

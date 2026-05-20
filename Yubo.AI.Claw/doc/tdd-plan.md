# Yubo.AI.Claw — TDD 推进计划

> 所有测试基于真实 GLM API，不使用 Mock。
> 每个 Phase 是一个可交付的增量，完成后进入下一个 Phase。

---

## 已完成

### Phase 0: 项目初始化 ✅
- 清理 boilerplate，配置 NuGet 依赖（M.E.AI 10.6.0, xUnit v3）
- 创建 `appsettings.json`（GLM endpoint/key/model），加入 `.gitignore`

### Phase 1: AgentRuntime 基础对话 ✅
- **测试**: 用户发消息 → GLM 回复文本 → 返回结果
- **测试**: Session history 正确记录 user + assistant 轮次
- **测试**: Token 统计（InputTokenCount / OutputTokenCount）
- **实现**: `AgentRuntime.RunAsync` + `Session` + `ChatTurn`
- **文件**: `Runtime/AgentRuntime.cs`, `Models/Session.cs`, `Models/ChatTurn.cs`

### Phase 2: 工具调用 ✅
- **测试**: AI 主动调用 `calculator_add` 工具 → 返回正确结果
- **测试**: AI 调用工具后给出自然语言总结
- **实现**: `ToolWrapper`(ITool→AIFunction 适配), 工具注册到 `ChatOptions.Tools`
- **文件**: `Abstractions/ITool.cs`

### Phase 3: 多轮对话上下文 ✅
- **测试**: 第一轮告诉 AI 名字，第二轮问名字，AI 能记住
- **实现**: `BuildMessages` 把完整 history 传给 LLM

---

## 待实现（按优先级排序）

### Phase 4: System Prompt
> AI 的行为边界和角色定义

**测试清单**:
1. `RunAsync_WithSystemPrompt_AI遵循角色约束` — 设置 "你只用英语回答"，验证 AI 确实用英语回复
2. `RunAsync_SystemPromptPersistAcrossTurns` — 多轮对话中 system prompt 始终有效

**需要改动**:
- `AgentRuntime` 构造函数增加 `systemPrompt` 参数
- `BuildMessages` 在 history 最前面插入 system message

**涉及文件**: `Runtime/AgentRuntime.cs`

---

### Phase 5: 流式输出 (RunStreamingAsync)
> 实时返回 AI 响应，支持 UI 逐字显示

**测试清单**:
1. `RunStreamingAsync_简单对话_返回TextDelta事件流` — 验证收到多个 `text_delta` 事件
2. `RunStreamingAsync_最终收到Complete事件` — 验证流以 `complete` 事件结束
3. `RunStreamingAsync_工具调用_返回ToolStarted和ToolCompleted事件`

**需要改动**:
- 实现 `IAsyncEnumerable<AgentStreamEvent> RunStreamingAsync`
- 调用 `IChatClient.GetStreamingResponseAsync`
- 实时 yield `AgentStreamEvent.TextDelta` / `ToolStarted` / `ToolCompleted` / `Complete`

**涉及文件**: `Runtime/AgentRuntime.cs`, `Models/AgentStreamEvent.cs`(已有)

---

### Phase 6: Tool Hooks（工具执行拦截器）
> AOP 模式：审计、日志、限流、参数脱敏

**测试清单**:
1. `RunAsync_ToolHook_BeforeReturnsFalse_阻止工具执行` — hook 返回 false → 工具不被调用 → AI 收到拒绝信息
2. `RunAsync_ToolHook_After记录执行时间和结果` — hook.After 被调用且 duration > 0
3. `RunAsync_MultipleHooks_按顺序执行` — 多个 hook 按注册顺序依次执行

**需要改动**:
- `AgentRuntime` 构造函数增加 `IReadOnlyList<IToolHook> hooks`
- 在 `ExecuteToolAsync` 前后调用 hooks
- hook 返回 false 时跳过工具执行，返回拒绝信息

**涉及文件**: `Runtime/AgentRuntime.cs`, `Abstractions/IToolHook.cs`(已有)

---

### Phase 7: Tool Governance（工具治理网关）
> 安全控制：Allow / Block / RequireApproval

**测试清单**:
1. `RunAsync_GovernanceAllow_工具正常执行` — 治理允许，工具执行成功
2. `RunAsync_GovernanceBlock_工具被拒绝` — 治理拒绝，AI 收到 "工具被治理策略阻止" 并给出替代回答
3. `RunAsync_GovernanceRequireApproval_调用审批回调` — 治理要求人工审批，`approvalCallback` 被调用
4. `RunAsync_GovernanceRequireApproval_用户拒绝_工具不执行`

**需要改动**:
- `AgentRuntime` 接受 `IToolGovernanceService`
- 在 hook 之前调用 `governance.AuthorizeAsync`
- 根据 `GovernanceAction` 决定是否执行
- 执行后调用 `governance.RecordResultAsync`

**涉及文件**: `Runtime/AgentRuntime.cs`, `Models/ToolGovernanceModels.cs`(已有), `Abstractions/IAgentRuntime.cs`(已有)

---

### Phase 8: History 管理
> 对话历史压缩/截断，防止 token 超限

**测试清单**:
1. `RunAsync_History超过MaxTurns_自动截断旧历史` — 设置 maxTurns=4，连续发 5 轮，验证第一轮被截掉
2. `RunAsync_截断后AI仍能回答` — 截断后验证 AI 还能正常对话（证明消息列表构建正确）

**需要改动**:
- `AgentRuntime` 构造函数增加 `maxHistoryTurns` 参数
- 在 `RunAsync` 主循环开始前调用 `session.TrimHistory(maxTurns)`

**涉及文件**: `Runtime/AgentRuntime.cs`, `Models/Session.cs`(已有 TrimHistory)

---

### Phase 9: Circuit Breaker（熔断器）
> LLM 调用失败时的弹性保护

**测试清单**:
1. `CircuitBreaker_连续失败_N次后熔断` — 连续触发失败 → 状态变为 Open
2. `CircuitBreaker_冷却期后允许试探请求` — 冷却后状态变 HalfOpen
3. `CircuitBreaker_试探成功恢复Closed` — HalfOpen 下成功 → 回到 Closed

**需要改动**:
- 新建 `Runtime/CircuitBreaker.cs`
- 状态机：Closed → Open → HalfOpen → Closed
- `AgentRuntime.RunAsync` 中通过熔断器包装 LLM 调用

**涉及文件**: `Runtime/CircuitBreaker.cs`(新建), `Runtime/AgentRuntime.cs`

---

### Phase 10: 预算与 Token 上限
> 防止 token 消耗失控

**测试清单**:
1. `RunAsync_Token超过预算_提前终止` — 设置 maxTokens，超过后返回 "token budget exceeded"
2. `RunAsync_工具调用中途超预算_停止循环`

**需要改动**:
- `AgentRuntime` 构造函数增加 `maxTotalTokens` 参数
- 主循环每次 LLM 调用后检查 `session.TotalInputTokens + TotalOutputTokens`

**涉及文件**: `Runtime/AgentRuntime.cs`

---

### Phase 11: 多工具并行调用
> LLM 一次返回多个 FunctionCall，Runtime 并行执行

**测试清单**:
1. `RunAsync_LLM返回多个工具调用_并行执行所有工具` — AI 同时调用两个工具，两个都被执行
2. `RunAsync_并行工具调用_结果全部反馈给LLM`

**需要改动**:
- `ExecuteToolAsync` 改为 `Task.WhenAll` 并行执行

**涉及文件**: `Runtime/AgentRuntime.cs`

---

## 接口 & 模型现状

| 文件 | 状态 |
|------|------|
| `Abstractions/ITool.cs` | ✅ 已实现并在集成测试中验证 |
| `Abstractions/IToolHook.cs` | ✅ 接口定义，未接入 Runtime |
| `Abstractions/IAgentRuntime.cs` | ✅ 接口定义，已有实现 |
| `Abstractions/IMemoryStore.cs` | ✅ 接口定义，未接入 Runtime |
| `Abstractions/IChannelAdapter.cs` | ✅ 接口定义，未接入 Runtime |
| `Models/Session.cs` | ✅ 已验证 |
| `Models/ChatTurn.cs` | ✅ 已验证 |
| `Models/Messages.cs` | ✅ 定义完成 |
| `Models/AgentStreamEvent.cs` | ✅ 定义完成 |
| `Models/ToolGovernanceModels.cs` | ✅ 定义完成 |
| `Runtime/AgentRuntime.cs` | ✅ Phase 1-3 已实现 |

---

## 原则

1. **真实 AI 测试**：所有断言基于 GLM 的真实回答，不 Mock
2. **渐进式**：每个 Phase 1-3 个测试，快速 Red → Green → Refactor
3. **不重复造轮子**：优先用 M.E.AI 提供的能力
4. **小步提交**：每个 Phase 完成后可以 commit

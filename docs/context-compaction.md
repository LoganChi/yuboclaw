# Codex 上下文压缩（Context Compaction）机制详解

## 目录

1. [整体设计思路](#1-整体设计思路)
2. [核心文件清单](#2-核心文件清单)
3. [压缩触发机制](#3-压缩触发机制)
4. [压缩执行流程](#4-压缩执行流程)
5. [用户消息保留策略](#5-用户消息保留策略)
6. [初始上下文注入](#6-初始上下文注入)
7. [自动压缩窗口管理](#7-自动压缩窗口管理)
8. [容错与重试](#8-容错与重试)
9. [Hook 机制](#9-hook-机制)
10. [分析追踪](#10-分析追踪)
11. [端到端流程图](#11-端到端流程图)

---

## 1. 整体设计思路

Codex 在长对话中面临上下文窗口耗尽的问题。解决方案是 **Compaction（压缩）**：让 LLM 自身对历史对话生成摘要，然后用摘要 + 保留的关键消息替换掉完整历史。

核心策略叫 **Memento**——保留关键历史快照（最近的用户消息 + 摘要），丢弃中间的详细过程。

设计哲学：
- **LLM 自己总结自己**：用模型生成摘要，而非简单的截断或关键词提取
- **最近优先**：最近的用户消息保留更多，老消息先丢
- **透明交接**：摘要作为"工作交接文档"呈现给后续模型，附带 prefix 说明

---

## 2. 核心文件清单

| 文件 | 职责 |
|---|---|
| `codex-rs/core/src/compact.rs` | **核心压缩逻辑**：触发判断、执行流程、历史重建 |
| `codex-rs/core/src/compact_remote.rs` | 远程压缩实现（服务端执行） |
| `codex-rs/core/src/compact_remote_v2.rs` | 远程压缩 v2 实现 |
| `codex-rs/core/src/tasks/compact.rs` | 压缩任务调度 |
| `codex-rs/core/src/state/auto_compact_window.rs` | 自动压缩窗口 token 追踪 |
| `codex-rs/core/src/context_manager/history.rs` | 历史记录管理，token 估算 |
| `codex-rs/core/src/thread_rollout_truncation.rs` | 基于用户回合边界的历史截断 |
| `codex-rs/core/templates/compact/prompt.md` | 压缩 prompt 模板 |
| `codex-rs/core/templates/compact/summary_prefix.md` | 摘要前缀模板 |

---

## 3. 压缩触发机制

### 3.1 触发方式

```
CompactionTrigger
├── Auto          — 系统自动触发（token 接近/超过上下文窗口）
├── Manual        — 用户手动触发
└── (ContextWindowExceeded 通过错误路径触发)
```

### 3.2 触发原因

```
CompactionReason
├── UserRequested         — 用户请求
├── PreTurnBudgetExceeded — 回合前预算超限
├── MidTurn               — 回合中途上下文溢出
└── ...
```

### 3.3 执行阶段

```
CompactionPhase
├── PreTurn        — 新回合开始前，检测到历史过长，先压缩再开始
├── MidTurn        — 回合执行中上下文超限，中断压缩
└── StandaloneTurn — 手动触发，作为独立回合执行
```

### 3.4 判断是否使用远程压缩

```rust
// compact.rs:65
pub(crate) fn should_use_remote_compact_task(provider: &ModelProviderInfo) -> bool {
    provider.supports_remote_compaction()
}
```

支持远程压缩的模型会在服务端完成压缩，否则在本地（客户端）完成。

---

## 4. 压缩执行流程

### 4.1 入口函数

- **自动压缩**：`run_inline_auto_compact_task()` → `compact.rs:69`
- **手动压缩**：`run_compact_task()` → `compact.rs:96`
- 两者都调用 `run_compact_task_inner()` → `compact.rs:121`，再调用 `run_compact_task_inner_impl()` → `compact.rs:170`

### 4.2 核心步骤

```
run_compact_task_inner_impl() — compact.rs:170
│
├── 1. 创建 ContextCompaction TurnItem，通知 UI 压缩开始
│
├── 2. 克隆当前历史，将压缩 prompt 作为用户输入追加
│
├── 3. 调用 LLM 生成摘要（drain_to_completed）
│       ├── 构造 Prompt（历史 + base_instructions + personality）
│       ├── 流式调用模型
│       ├── 收集输出到历史
│       └── 收到 Completed 事件结束
│
├── 4. 从模型输出中提取摘要文本
│       let summary_suffix = get_last_assistant_message_from_turn(history_items)
│
├── 5. 构建压缩后的新历史
│       let summary_text = format!("{SUMMARY_PREFIX}\n{summary_suffix}")
│       let user_messages = collect_user_messages(history_items)  // 提取用户消息
│       let new_history = build_compacted_history(Vec::new(), &user_messages, &summary_text)
│
├── 6. (可选) 注入初始上下文（MidTurn 场景）
│       if InitialContextInjection::BeforeLastUserMessage {
│           insert_initial_context_before_last_real_user_or_summary(...)
│       }
│
├── 7. 替换 Session 中的历史
│       sess.replace_compacted_history(new_history, ...)
│       sess.recompute_token_usage(...)
│
└── 8. 通知 UI 压缩完成，发送 Warning 提示
```

### 4.3 压缩 Prompt 模板

文件 `templates/compact/prompt.md`：

```
You are performing a CONTEXT CHECKPOINT COMPACTION.
Create a handoff summary for another LLM that will resume the task.

Include:
- Current progress and key decisions made
- Important context, constraints, or user preferences
- What remains to be done (clear next steps)
- Any critical data, examples, or references needed to continue

Be concise, structured, and focused on helping the next LLM seamlessly continue the work.
```

### 4.4 摘要前缀模板

文件 `templates/compact/summary_prefix.md`：

```
Another language model started to solve this problem and produced a summary
of its thinking process. You also have access to the state of the tools that
were used by that language model. Use this to build on the work that has
already been done and avoid duplicating work. Here is the summary produced
by the other language model, use the information in this summary to assist
with your own analysis:
```

摘要注入到新历史时格式为：`"{SUMMARY_PREFIX}\n{模型输出的摘要}"`

---

## 5. 用户消息保留策略

函数 `build_compacted_history_with_limit()` — `compact.rs:478`

### 5.1 Token 预算

```rust
const COMPACT_USER_MESSAGE_MAX_TOKENS: usize = 20_000;
```

### 5.2 选取算法

```
用户消息列表: [msg_1(老), msg_2, msg_3, ..., msg_N(新)]
剩余预算: 20,000 tokens

1. 从最新消息 msg_N 开始，倒序遍历
2. 如果 msg 的 token 数 ≤ 剩余预算 → 整条保留
3. 如果 msg 的 token 数 > 剩余预算 → 截断该消息，停止
4. 选完后反转回正序
```

**关键特点：最近的消息优先保留，老消息先被丢弃。**

### 5.3 最终历史结构

```
压缩后的历史:
┌──────────────────────────┐
│ (可选) 初始上下文          │
├──────────────────────────┤
│ 保留的用户消息 1           │  ← 20k token 预算内
│ 保留的用户消息 2           │
│ ...                      │
├──────────────────────────┤
│ 摘要 (带 summary_prefix)  │  ← 以 user message 形式注入
└──────────────────────────┘
```

---

## 6. 初始上下文注入

`InitialContextInjection` 枚举控制压缩后是否将系统 prompt、工具定义等初始上下文注入到新历史中。

```rust
pub(crate) enum InitialContextInjection {
    BeforeLastUserMessage,  // 在最后一个用户消息前注入
    DoNotInject,            // 不注入
}
```

### 使用场景

| 场景 | 注入策略 | 原因 |
|---|---|---|
| **PreTurn 压缩** | `DoNotInject` | 压缩后清除 reference_context_item，下一常规回合会完整重新注入 |
| **手动压缩** | `DoNotInject` | 同上 |
| **MidTurn 压缩** | `BeforeLastUserMessage` | 模型被训练为期望压缩摘要是历史最后一项，所以初始上下文插在最后一条真实用户消息之前 |

### 注入位置优先级

`insert_initial_context_before_last_real_user_or_summary()` — `compact.rs:418`

1. **优先**：在最后一个真实用户消息之前
2. **次选**：在最后一个 summary/compaction 消息之前
3. **兜底**：追加到末尾

---

## 7. 自动压缩窗口管理

`auto_compact_window.rs` 实现 token 增长追踪。

### 7.1 核心结构

```rust
struct AutoCompactWindow {
    ordinal: u64,                          // 窗口序号，每次压缩 +1
    prefill_input_tokens: Option<AutoCompactWindowPrefill>,  // 基线 token 数
}

enum AutoCompactWindowPrefill {
    ServerObserved(i64),  // 服务端返回的真实 token 数（优先）
    Estimated(i64),       // 本地估算的 token 数
}
```

### 7.2 工作机制

```
压缩完成
  │
  ├── start_next(): ordinal++, 清空 prefill
  │
  ├── 后续请求时：
  │     实际增长 = 当前总 token - prefill_input_tokens
  │
  ├── 第一次收到服务端 token usage 时：
  │     ensure_server_observed_prefill_from_usage() → 记录真实基线
  │
  └── ServerObserved 永远不会被 Estimated 覆盖（保证准确性）
```

### 7.3 上下文窗口计算

```rust
// turn_context.rs
fn model_context_window(&self) -> Option<i64> {
    self.model_info.resolved_context_window().map(|w| {
        w.saturating_mul(effective_context_window_percent) / 100
    })
}
```

实际可用窗口 = 模型上下文窗口 × `effective_context_window_percent / 100`

---

## 8. 容错与重试

### 8.1 主循环重试

`compact.rs:194` 的 loop 中处理三种情况：

| 错误类型 | 处理方式 |
|---|---|
| **成功** | break 退出循环 |
| **Interrupted** | 直接返回中断错误 |
| **ContextWindowExceeded** | 移除历史中最老的一条消息，重试（不计入重试次数） |
| **其他错误** | 指数退避重试，最多 `stream_max_retries` 次 |

### 8.2 压缩完成后的 Warning

```rust
// compact.rs:289
EventMsg::Warning(WarningEvent {
    message: "Heads up: Long threads and multiple compactions can cause \
              the model to be less accurate. Start a new thread when \
              possible to keep threads small and targeted.".to_string(),
})
```

---

## 9. Hook 机制

压缩前后各有一个 Hook 点，允许外部逻辑干预压缩行为。

### 9.1 Pre-Compact Hook

```rust
// compact.rs:139
let pre_compact_outcome = run_pre_compact_hooks(&sess, &turn_context, trigger).await;

match pre_compact_outcome {
    PreCompactHookOutcome::Continue => {}      // 继续压缩
    PreCompactHookOutcome::Stopped { reason } => {
        // 阻止压缩，返回 TurnAborted 错误
    }
}
```

### 9.2 Post-Compact Hook

```rust
// compact.rs:160
let post_compact_outcome = run_post_compact_hooks(&sess, &turn_context, trigger).await;

if let PostCompactHookOutcome::Stopped = post_compact_outcome {
    // 压缩已完成，但后续流程被阻止
    return Err(CodexErr::TurnAborted);
}
```

---

## 10. 分析追踪

每次压缩都会生成 `CodexCompactionEvent`，记录完整的压缩生命周期：

```rust
struct CodexCompactionEvent {
    thread_id: String,
    turn_id: String,
    trigger: CompactionTrigger,          // Auto / Manual
    reason: CompactionReason,            // 触发原因
    implementation: CompactionImplementation,  // Responses / Remote
    phase: CompactionPhase,              // PreTurn / MidTurn / StandaloneTurn
    strategy: CompactionStrategy,        // 固定为 Memento
    status: CompactionStatus,            // Completed / Failed / Interrupted
    error: Option<String>,
    active_context_tokens_before: i64,   // 压缩前 token 数
    active_context_tokens_after: i64,    // 压缩后 token 数
    started_at: u64,
    completed_at: u64,
    duration_ms: Option<u64>,
}
```

---

## 11. 端到端流程图

### PreTurn 自动压缩

```
新用户输入到达
  │
  ├── 检查 token 用量 vs 上下文窗口
  │     └── 超过预算 → 触发自动压缩
  │
  ├── run_inline_auto_compact_task()
  │     ├── trigger = Auto, phase = PreTurn
  │     ├── injection = DoNotInject
  │     │
  │     ├── run_compact_task_inner()
  │     │     ├── run_pre_compact_hooks()
  │     │     ├── run_compact_task_inner_impl()
  │     │     │     ├── 构造压缩 Prompt
  │     │     │     ├── LLM 流式生成摘要
  │     │     │     ├── 提取摘要 + 保留用户消息(20k预算)
  │     │     │     ├── build_compacted_history()
  │     │     │     └── sess.replace_compacted_history()
  │     │     └── run_post_compact_hooks()
  │     │
  │     └── 发送 Warning
  │
  └── 开始正常用户回合（基于压缩后的历史）
```

### MidTurn 中途压缩

```
回合执行中 → 模型返回 ContextWindowExceeded
  │
  ├── run_inline_auto_compact_task()
  │     ├── trigger = Auto, phase = MidTurn
  │     ├── injection = BeforeLastUserMessage
  │     │
  │     ├── LLM 生成摘要
  │     ├── 保留用户消息(20k预算)
  │     ├── 注入初始上下文到最后一条用户消息之前
  │     └── 替换历史，重新计算 token
  │
  └── 回合继续（基于压缩后的历史）
```

### 手动压缩

```
用户触发 /compact 命令
  │
  ├── run_compact_task()
  │     ├── trigger = Manual, phase = StandaloneTurn
  │     ├── injection = DoNotInject
  │     ├── 发送 TurnStarted 事件
  │     │
  │     ├── run_compact_task_inner()
  │     │     ├── run_pre_compact_hooks()
  │     │     ├── run_compact_task_inner_impl()
  │     │     │     ├── 用户提供的内容作为输入（非固定 prompt）
  │     │     │     ├── LLM 生成摘要
  │     │     │     ├── 保留用户消息(20k预算)
  │     │     │     ├── 不注入初始上下文
  │     │     │     └── 替换历史
  │     │     └── run_post_compact_hooks()
  │     │
  │     └── 发送 Warning
  │
  └── 等待用户下一次输入
```

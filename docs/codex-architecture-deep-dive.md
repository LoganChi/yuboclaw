# Codex 架构深度分析：Goal 系统 + 任务启动 + 插件加载

## 目录

1. [Goal 系统：让 AI 长时间运行的机制](#1-goal-系统让-ai-长时间运行的机制)
2. [任务启动全链路](#2-任务启动全链路)
3. [Plugin / Skill / Extension 加载机制](#3-plugin--skill--extension-加载机制)
4. [三者关系总结](#4-三者关系总结)

---

## 1. Goal 系统：让 AI 长时间运行的机制

### 1.1 核心机制：自动续期的 Turn 循环

Goal 系统的本质不是让"一次调用"跑很久，而是通过 **Turn 自动续期** 机制，让 AI 在多个回合之间无缝衔接工作。

关键代码在 `goals.rs:1294-1379` 的 `maybe_start_goal_continuation_turn`：

```
Turn 结束 → 检查 Goal 是否 Active 且空闲 → 自动创建新 Turn → 注入 continuation prompt → AI 继续工作
```

流程是：

1. 一个 Turn（一轮对话）自然结束
2. 系统检测到还有 `Active` 状态的 Goal
3. 检查没有其他待处理任务、没有排队输入
4. **自动创建一个全新的 Turn**，注入隐藏的 continuation prompt
5. AI 在新 Turn 里继续工作
6. 重复，直到 Goal 被标记为 `Complete` / `Blocked` / `BudgetLimited`

用户看到的是 AI 一直在跑，实际上是**很多个 Turn 在自动串联**。

### 1.2 三个核心 Prompt 模板

这些模板通过 `<goal_context>` XML 标签注入，对用户不可见，但对模型来说是一个伪装成 `user` 消息的隐藏指令（见 `goal_context.rs:34` — role 是 `"user"`）。

#### `continuation.md` — 续期指令

告诉 AI：

- 目标跨 Turn 持续存在，**不要缩减目标范围**
- 粗糙的中间状态可以接受，但最终必须完成全部要求
- 必须基于**当前实际文件状态**工作，不要依赖记忆
- 完成审计（Completion Audit）要求极度严格：必须逐一验证每个需求点
- 进度报告是强制性的（MUST），每个 Turn 结束前必须输出三段式进度报告：
  - **Done this turn**: 本轮做了什么
  - **Current status**: 离完成还有多远
  - **Next step**: 下一步做什么

#### `budget_limit.md` — 预算耗尽时的收尾指令

告诉 AI：

- 预算到了，**不要开始新工作**
- 尽快收尾，输出结构化总结：
  - **Completed**: 已完成的工作，引用具体文件/测试/artifact
  - **Remaining**: 还差什么
  - **Next step**: 用户应该做什么

#### `objective_updated.md` — 用户修改目标后的指令

告诉 AI：

- 新目标取代旧目标
- 放弃只服务于旧目标的工作

### 1.3 状态机：6 种状态的流转

```
Active ⇄ Paused（用户手动暂停/恢复）
  ↓
Blocked（连续 3 次相同阻塞才触发，不同阻塞条件重置计数器）
  ↓
UsageLimited（系统 usage 限制）
  ↓
BudgetLimited（token 预算耗尽）
  ↓
Complete（目标完成）
```

**关键的防误判设计**：Blocked 状态要求**连续 3 次相同阻塞条件**才触发，并且要求在每个 blocked turn 尝试至少一种替代方案。防止 AI 遇到一点困难就放弃。

状态定义在 `state/src/model/thread_goal.rs:12-19`：

```rust
pub enum ThreadGoalStatus {
    Active,
    Paused,
    Blocked,
    UsageLimited,
    BudgetLimited,
    Complete,
}
```

### 1.4 双层会计系统（Accounting）

这是让长运行可控的核心，定义在 `goals.rs:196-327`：

| 层面 | 追踪内容 | 作用 |
|------|---------|------|
| **Turn 层** | 每次 Turn 的 token 使用量增量 | 精确计算每个 Turn 消耗 |
| **Wall Clock 层** | 实际经过的秒数 | 防止空闲时间也被计费 |

Token 计算公式（`goals.rs:1684-1688`）：

```
delta = non_cached_input_tokens + output_tokens
```

缓存输入**不计入预算**，这是为了鼓励长上下文复用。

通过 `Semaphore`（信号量）保证并发安全 — 同一时刻只有一个会计操作在进行。

### 1.5 Extension 架构（解耦设计）

Goal 不是硬编码在核心里的，而是通过 **Extension 系统** 注册的三个工具：

| 工具 | 功能 |
|------|------|
| `create_goal` | 创建目标（每个 thread 只能有一个） |
| `get_goal` | 获取当前目标状态 |
| `update_goal` | 更新状态（complete/blocked） |

这些工具通过 `codex-goal-extension` crate 实现，通过 Extension API 与核心交互。这意味着第三方也能写类似的持久任务扩展。

### 1.6 让它"跑很久"的三个层面

1. **物理层面**：自动 Turn 续期 — Turn 结束后自动开新的，不需要用户干预
2. **行为层面**：continuation prompt 要求 AI **不缩减目标**、不偷懒，必须完成全部要求
3. **控制层面**：token 预算 + 状态机保证不会无限跑，budget_limit 时优雅收尾

### 1.7 关键源文件索引

| 文件 | 内容 |
|------|------|
| `core/src/goals.rs` | Goal 核心逻辑：状态管理、续期、会计 |
| `core/src/context/goal_context.rs` | Goal 隐藏 prompt 注入机制 |
| `core/templates/goals/continuation.md` | 续期 prompt 模板 |
| `core/templates/goals/budget_limit.md` | 预算耗尽 prompt 模板 |
| `core/templates/goals/objective_updated.md` | 目标修改 prompt 模板 |
| `state/src/model/thread_goal.rs` | Goal 数据模型（SQLite 持久化） |
| `ext/goal/` | Goal Extension 实现 |
| `ext/goal/tests/goal_extension_backend.rs` | Goal Extension 测试 |

---

## 2. 任务启动全链路

### 2.1 总览

整个链路分为 **5 层**：

```
用户输入 (TUI/App-Server)
  → handlers.rs: user_input_or_turn_inner()
    → session.new_turn_with_sub_id()
      → spawn_task() / start_task()
        → RegularTask.run()
          → run_turn()  [agent loop]
```

### 2.2 第 1 层：用户输入进入

`handlers.rs:186` — `user_input_or_turn_inner()` 是入口。它做三件事：

1. 调用 `sess.new_turn_with_sub_id(sub_id, updates)` 创建 `TurnContext`
2. 调用 `sess.steer_input(items)` 决定是注入到现有 Turn 还是创建新 Turn
3. 如果没有活跃 Turn → 调用 `sess.spawn_task(current_context, items, RegularTask::new())`

### 2.3 第 2 层：TurnContext 构建

`turn_context.rs:542` — `new_turn_with_sub_id()` 做的事：

1. 从配置层栈（`ConfigLayerStack`）解析 session 设置
2. 调用 `new_turn_from_configuration()`（`turn_context.rs:651`）：
   - 解析 model info
   - **加载 plugins**：`plugins_manager.plugins_for_config()`
   - **加载 skills**：`skills_manager.skills_for_config()`，基于 plugin 返回的 skill roots
   - 构建 `TurnContext`（一个巨大的结构体，包含本次 Turn 需要的所有上下文）

`TurnContext` 的关键字段（`turn_context.rs:51-99`）：

```rust
pub struct TurnContext {
    pub sub_id: String,                           // Turn 唯一 ID
    pub config: Arc<Config>,                      // 当前配置
    pub model_info: ModelInfo,                    // 模型信息
    pub collaboration_mode: CollaborationMode,    // 协作模式
    pub permission_profile: PermissionProfile,    // 权限配置
    pub environments: ResolvedTurnEnvironments,   // 执行环境
    pub turn_skills: TurnSkillsContext,            // 本次加载的 skills
    pub goal_tools_supported: bool,               // 是否支持 goal 工具
    pub features: ManagedFeatures,                // 功能开关
    pub dynamic_tools: Vec<DynamicToolSpec>,      // 动态工具列表
    // ... 还有更多字段
}
```

### 2.4 第 3 层：Task 启动

`tasks/mod.rs:312-351` — `start_task()`：

1. 创建 `CancellationToken`（用于中断）
2. 触发 `GoalRuntimeEvent::TurnStarted`（Goal 会计从这里开始）
3. 从 `input_queue` 取出排队的 response items
4. 把 task 注册到 `ActiveTurn`
5. **tokio::spawn** 启动异步任务

`ActiveTurn` 的结构（`state/turn.rs:30`）：

```rust
struct ActiveTurn {
    tasks: IndexMap<String, RunningTask>,  // task_id → RunningTask
    turn_state: Arc<Mutex<TurnState>>,
}
```

Session 约束：**同一时刻最多只有 1 个 ActiveTurn，里面可以有多个 RunningTask**。

`spawn_task()`（`tasks/mod.rs:301`）会先调用 `abort_all_tasks()` 中断当前所有任务，再启动新任务。

### 2.5 第 4 层：RegularTask 的内部循环

`tasks/regular.rs:40-88` — 这是关键：

```rust
async fn run(...) -> Option<String> {
    // 发送 TurnStarted 事件
    sess.send_event(ctx.as_ref(), EventMsg::TurnStarted(...)).await;

    // 消费预热的 model client session（加速首次调用）
    let prewarmed_client_session = sess.consume_startup_prewarm_for_regular_turn(...).await;

    let mut next_input = input;
    let mut prewarmed_client_session = prewarmed_client_session;

    loop {
        let last_agent_message = run_turn(
            Arc::clone(&sess),
            Arc::clone(&ctx),
            Arc::clone(&turn_extension_data),
            next_input,
            prewarmed_client_session.take(),
            cancellation_token.child_token(),
        ).await;

        if !sess.input_queue.has_pending_input(&sess.active_turn).await {
            return last_agent_message;  // 没有待处理输入 → 结束
        }
        next_input = Vec::new();  // 有排队输入 → 继续循环
    }
}
```

这里有一个**内部循环**：`run_turn` 结束后如果 `input_queue` 有排队输入（比如工具执行结果、goal continuation 注入的消息），就会立即开始下一轮 `run_turn`，不需要用户干预。

### 2.6 第 5 层：run_turn — 真正的 Agent Loop

`session/turn.rs:131` — `run_turn()` 是核心 agent 循环，做以下事情：

1. **Pre-sampling compaction** — 如果上下文太长就压缩
2. **构建 skill 和 plugin 注入** — `build_skills_and_plugins()`
3. **Hook 处理** — `inspect_pending_input()` 检查 hook 是否拦截
4. **构造 Prompt** — 把 system instructions + skill injections + plugin injections + user input 拼装
5. **发送给模型** — 流式接收响应
6. **处理模型输出**：
   - 如果是 function call → 执行工具 → 结果送回模型 → 回到步骤 5
   - 如果是 assistant message → 记录对话 → Turn 结束

文档注释（`turn.rs:117-130`）说明了模型在每个 sampling request 中返回的内容：

```
- 请求的函数调用 (function calls)
- 或助手消息 (assistant message)

实践中每次采样请求通常返回一个 item：
- 函数调用 → 执行工具 → 输出送回下一次采样请求
- 助手消息 → 记录到对话历史 → Turn 完成
```

### 2.7 关键源文件索引

| 文件 | 内容 |
|------|------|
| `core/src/session/handlers.rs` | 用户输入处理入口 |
| `core/src/session/session.rs` | Session 结构体定义 |
| `core/src/session/turn_context.rs` | TurnContext 构建逻辑 |
| `core/src/session/turn.rs` | Agent loop（run_turn） |
| `core/src/tasks/mod.rs` | Task 启动/中断/生命周期 |
| `core/src/tasks/regular.rs` | RegularTask 实现 |
| `core/src/tasks/lifecycle.rs` | Extension 生命周期事件发射 |
| `core/src/state/turn.rs` | ActiveTurn / TurnState 定义 |

---

## 3. Plugin / Skill / Extension 加载机制

这是三个不同层次的概念，但有清晰的层次关系：

```
Plugin (插件)
  ├── Skills (技能)    ← 用户可调用的 "/" 命令
  ├── MCP Servers     ← 外部工具服务器
  ├── Hooks           ← 生命周期钩子
  └── Apps            ← 应用连接器

Extension (扩展)     ← 运行时生命周期组件（如 Goal）
```

### 3.1 Plugin 加载链

```
PluginManifest.json (磁盘)
  → load_plugin_manifest()         [manifest.rs]
  → load_plugins_from_layer_stack() [loader.rs:110]
  → PluginsManager.plugins_for_config() [manager.rs]
  → PluginLoadOutcome              [返回给 session]
```

#### Plugin 的磁盘结构

Plugin manifest（`manifest.rs:12-35`）是一个 JSON 文件：

```json
{
  "name": "my-plugin",
  "version": "1.0",
  "skills": "./skills",           // 指向 skill 目录
  "mcpServers": "./.mcp.json",    // 指向 MCP 配置
  "apps": "./.app.json",          // 指向 app 配置
  "hooks": { ... }                // 内联 hook 定义或指向 hooks 配置
}
```

默认路径约定（`loader.rs:47-51`）：

```rust
const DEFAULT_SKILLS_DIR_NAME: &str = "skills";
const DEFAULT_HOOKS_CONFIG_FILE: &str = "hooks/hooks.json";
const DEFAULT_MCP_CONFIG_FILE: &str = ".mcp.json";
const DEFAULT_APP_CONFIG_FILE: &str = ".app.json";
```

#### Plugin 的来源

- **配置层栈**（`ConfigLayerStack`）— 从 `codex.toml` 读取用户配置的 plugin
- **Marketplace** — 从 OpenAI 的 curated marketplace 安装的 plugin
- **Git 远程仓库** — 通过 git URL 安装
- **远程同步** — 团队共享的 plugin 配置

#### 加载过程

`load_plugins_from_layer_stack()`（`loader.rs:110`）做的事：

1. 从配置层栈收集 `PluginConfig` 列表
2. 对每个 plugin 读取 manifest
3. 加载其 skills、MCP servers、hooks、apps
4. 处理 marketplace plugin 的缓存和版本管理
5. 返回 `PluginLoadOutcome`（包含所有成功/失败的 plugin）

### 3.2 Skill 加载链

```
Plugin.skill_roots (从 plugin manifest 获取)
  → skills_load_input_from_config() [skills.rs:36]
  → SkillsManager.skills_for_config() [core-skills]
  → SkillLoadOutcome → TurnSkillsContext
```

#### 加载时机

Skill 在**每次构建 TurnContext 时都会重新加载**（`turn_context.rs:678-692`）：

```rust
let plugin_outcome = plugins_manager.plugins_for_config(...).await;
let effective_skill_roots = plugin_outcome.effective_plugin_skill_roots();
let skills_input = skills_load_input_from_config(&per_turn_config, effective_skill_roots);
let skills_outcome = Arc::new(
    skills_manager.skills_for_config(&skills_input, fs).await,
);
```

这是因为 skill 可能依赖于 CWD（项目级 `.codex/skills/`），不同项目有不同的 skill。

#### Skill 的四种 Scope

```rust
pub enum SkillScope {
    User,   // 用户全局 ~/.codex/skills/
    Repo,   // 项目级 .codex/skills/
    System, // 系统内置
    Admin,  // 管理员级别
}
```

#### Skill 的调用方式

**显式调用** — 用户输入 `/skill_name`：

1. `collect_explicit_skill_mentions()` 检测到 `/` 前缀
2. 匹配已加载的 skill
3. 将 skill 内容注入到 prompt 中

**隐式调用** — 模型执行的 shell 命令匹配 skill 触发规则：

1. `detect_implicit_skill_invocation_for_command()` 检查命令
2. 如果匹配某个 skill 的触发规则
3. 通过 `maybe_emit_implicit_skill_invocation()` 记录遥测事件
4. Skill 内容已经在上一次 Turn 注入到 prompt 中

#### Skill 的本质

Skill 是**纯 prompt 工程** — 它本质是一段 markdown 文本被注入到模型的 system prompt 里，告诉模型在特定条件下执行特定行为。

### 3.3 Extension 加载链

Extension 不同于 Plugin，它是**编译时注册**的 Rust 组件：

```
ExtensionRegistryBuilder
  → install_with_backend() [如 goal extension]
  → ExtensionRegistry.build()
  → SessionServices.extensions
```

#### 生命周期 Hook

Extension 通过以下生命周期 hook 参与运行：

| Hook | 时机 |
|------|------|
| `on_thread_start` / `on_thread_stop` | Thread 生命周期 |
| `on_turn_start` / `on_turn_stop` | Turn 生命周期（`lifecycle.rs`） |
| `on_turn_abort` | Turn 被中断 |
| `on_tool_finish` | 工具执行完成 |
| `on_token_usage` | Token 使用量更新 |

#### 工具注册

Extension 可以直接注册 `ToolExecutor`：

```rust
pub trait ToolExecutor<T> {
    fn tool_name(&self) -> ToolName;
    fn handle(&self, call: T) -> BoxFuture<Result<ToolCallOutput>>;
}
```

Goal 扩展就是这样注册了 `create_goal`、`get_goal`、`update_goal` 三个工具。

#### Extension 能力

Extension 可以做 Plugin 做不到的事：

- 操作 SQLite 数据库
- 注入 response items（隐藏消息到模型输入）
- 触发新的 Turn
- 监听 token usage 变化
- 发送自定义事件到客户端

---

## 4. 三者关系总结

### 4.1 对比表

| 维度 | Plugin | Skill | Extension |
|------|--------|-------|-----------|
| **加载时机** | Session 初始化时 | **每次 Turn 构建** | 编译时 |
| **来源** | 磁盘 manifest / marketplace / git | Plugin 的 `skills/` 目录 | Rust crate |
| **作用** | 打包分发 Skills/MCP/Hooks | 用户可调用的 `/` 命令 | 运行时生命周期组件 |
| **工具注册** | 通过 MCP servers 注册工具 | 注入到 prompt | 直接注册 `ToolExecutor` |
| **持久化** | `codex.toml` 配置 + 本地安装 | 磁盘 markdown 文件 | 硬编码在二进制中 |
| **运行方式** | 启动外部进程（MCP server） | 纯文本注入 | Rust 代码直接执行 |
| **可扩展性** | 高（任何人可创建） | 高（markdown 即 skill） | 低（需要修改源码编译） |

### 4.2 关键源文件索引

| 文件 | 内容 |
|------|------|
| `core-plugins/src/manifest.rs` | Plugin manifest 解析 |
| `core-plugins/src/loader.rs` | Plugin 加载逻辑 |
| `core-plugins/src/manager.rs` | Plugin 管理器（生命周期、marketplace） |
| `core/src/skills.rs` | Skill 加载入口 + 隐式调用检测 |
| `core/src/plugins/discoverable.rs` | 可发现 plugin 的列举 |
| `ext/extension-api/src/registry.rs` | Extension 注册 API |
| `ext/goal/` | Goal Extension 实现示例 |
| `core-skills/` | Skill 加载器、渲染器、管理器 |

### 4.3 核心洞察

1. **Skill 是 prompt 工程**：它本质是一段 markdown 文本被注入到模型的 system prompt 里，告诉模型在特定条件下执行特定行为。不需要写任何代码。

2. **Extension 是真正的代码**：它注册 Rust 实现的 `ToolExecutor`，可以操作数据库、注入消息、触发新 Turn。这是 Goal 系统能工作的基础。

3. **Plugin 是分发载体**：它把 Skills、MCP Servers、Hooks、Apps 打包在一起，通过 marketplace 分发。Plugin 本身不执行任何逻辑，它只是一个目录结构 + manifest。

4. **每次 Turn 都会重新加载 Skill**：因为不同项目、不同 CWD 可能有不同的 Skill 集合。这是一个有意的设计选择，保证了 Skill 的上下文相关性。

5. **Session 保证了 Task 的串行性**：同一时刻只有 1 个 ActiveTurn，新 Task 会中断旧 Task。Goal 的自动续期利用了这一点 — 当前 Turn 结束后，系统检查是否有 Active Goal，如果有就自动启动新的 Turn。

---

## 5. Goal 与目标收敛的严格性机制总结

Codex 在多个层面构建了一套**递进式的收敛保障体系**，防止 AI 偷工减料、过早宣称完成、或在困难面前轻易放弃。这套体系从 5 个维度施加约束：

### 5.1 五层收敛控制体系

```
┌─────────────────────────────────────────────────────┐
│  Layer 5: Guardian（安全守卫）                        │  ← 代码级，不可绕过
│  拦截危险操作，独立模型审核每个 tool call               │
├─────────────────────────────────────────────────────┤
│  Layer 4: Goal Accounting（资源会计）                  │  ← 代码级，精确计量
│  Token 预算 + Wall Clock 计时，预算耗尽自动触发收尾     │
├─────────────────────────────────────────────────────┤
│  Layer 3: State Machine（状态机约束）                  │  ← 代码级，强制流转
│  6 种状态，Blocked 需连续 3 次同因，不可随意放弃        │
├─────────────────────────────────────────────────────┤
│  Layer 2: Prompt Engineering（行为引导）               │  ← Prompt 级，可被模型忽略
│  Completion Audit + Fidelity + Work from Evidence    │
├─────────────────────────────────────────────────────┤
│  Layer 1: User Visibility（用户可见性）                │  ← 社会约束
│  强制进度报告 + 结构化收尾，用户可随时中断              │
└─────────────────────────────────────────────────────┘
```

越靠上层越硬性（代码强制，模型无法绕过），越靠下层越柔性（依赖 prompt 引导，模型理论上可以忽略，但配合上层的硬约束形成了闭环）。

### 5.2 Layer 5: Guardian — 安全守卫

**源文件**: `core/src/guardian/`

Guardian 是一个**独立的审核模型**，对 AI 的每个操作进行安全审查：

- **独立的 transcript 审核**：Guardian 维护自己的对话记录（`GuardianTranscriptCursor`），不与主模型共享上下文
- **增量审核**：支持 `Full` 和 `Delta` 两种模式（`guardian/prompt.rs:76`），只审核增量变化以降低延迟
- **风险评估**：每个操作产生 `GuardianAssessment`，包含风险等级评估
- **Circuit Breaker**：`guardian_rejection_circuit_breaker`（`tasks/mod.rs:334`）防止短时间内反复触发相同拒绝
- **Follow-up Review Reminder**：审核完成后注入提醒（`context/guardian_followup_review_reminder.rs`），要求模型"将之前的 review 作为上下文，而非约束性先例"

收敛意义：Guardian 阻止 AI 通过危险操作"走捷径"完成任务。比如 AI 可能想 `chmod 777` 解决权限问题，Guardian 会拦截并要求更安全的方案。

### 5.3 Layer 4: Goal Accounting — 资源会计

**源文件**: `core/src/goals.rs:196-327`

这是一个**代码级的硬约束**，模型无法绕过：

**双层计量系统**：

| 维度 | 机制 | 模型能干预吗 |
|------|------|-------------|
| Token 消耗 | `goal_token_delta_for_usage()`: `non_cached_input + output_tokens` | 不能 |
| 墙钟时间 | `GoalWallClockAccountingSnapshot`: `Instant::now()` 差值 | 不能 |
| 并发安全 | `Semaphore` 保证原子性 | 不能 |

**预算耗尽时的行为**：

1. 会计系统检测到 `tokens_used >= token_budget`
2. 自动将 Goal 状态改为 `BudgetLimited`（代码强制，不是模型决定）
3. 注入 `budget_limit.md` steering prompt（`goals.rs:1094-1099`），要求模型**立即收尾**
4. 注入只触发一次（`budget_limit_reported_goal_id` 防止重复注入）
5. 即使模型想继续，`account_thread_goal_usage()` 已经把状态标记为 `BudgetLimited`，`maybe_start_goal_continuation_turn()` 检测到非 `Active` 状态就不会启动新 Turn

收敛意义：这是一个**物理硬限制**。不管模型怎么想，token 预算到了就是到了。

### 5.4 Layer 3: State Machine — 状态机约束

**源文件**: `core/src/goals.rs`, `state/src/model/thread_goal.rs`

6 种状态的设计本身就是收敛控制：

```
Active ────→ Complete       只有两个合法的终止路径
  │              ↑
  │              │          Completion Audit 必须通过
  │              │
  ├──→ Blocked ──┘          至少 3 次同因阻塞，且每次必须尝试替代方案
  │
  └──→ BudgetLimited        Token 预算耗尽（代码强制）
       UsageLimited         系统 usage 限制（代码强制）
       Paused               用户手动暂停
```

**Blocked 状态的严格性**（来自 `continuation.md` 的 Prompt 约束）：

| 规则 | 目的 |
|------|------|
| 首次阻塞不允许标记 blocked | 防止一遇困难就放弃 |
| 需连续 3 次相同阻塞条件 | 防止不同问题交替出现被误判 |
| 不同阻塞条件重置计数器 | 确保是"同一个根本原因" |
| 每次 blocked turn 必须尝试替代方案 | 确保真的穷尽了选项 |
| 用户恢复后计数器清零 | 给用户介入后一次新的机会 |

收敛意义：Blocked 的设计确保了 AI **至少会尝试 3 轮不同方案**才会放弃。这是一个"逼你坚持"的机制。

### 5.5 Layer 2: Prompt Engineering — 行为引导

**源文件**: `core/templates/goals/continuation.md`

这是最复杂的收敛控制层，通过 prompt 工程引导模型行为。虽然模型理论上可以忽略，但配合 Layer 3/4 的硬约束，模型在实践中必须遵守。

**Completion Audit（完成审计）** — `continuation.md:30-41`：

```
完成审计规则：
1. 从目标推导具体需求
2. 保留原始范围，不重新定义成功标准
3. 对每个明确需求，找到权威证据
4. 确定证据是"证明完成"、"反驳完成"、"不完整"、"太弱"还是"缺失"
5. 验证范围必须匹配需求范围（不能用窄检查支持宽声明）
6. 测试/清单/搜索结果只有在确认覆盖相关需求后才算证据
7. 不确定的证据视为"未完成"
8. 审计必须证明完成，而不仅仅是"没找到明显剩余工作"
```

**Fidelity（保真度）** — `continuation.md:25-28`：

```
保真规则：
- 每次 Turn 都要向请求的最终状态推进，而不是最小可行子集
- 不能用更窄、更安全、更小、更兼容或更易测试的方案替代
- 只有使请求的最终状态更真实的编辑才是"对齐的"
- 看起来有用但维持不同最终状态的行为是"不对齐的"
```

**Work from Evidence（基于证据工作）** — `continuation.md:19-20`：

```
证据规则：
- 把当前工作树和外部状态视为权威
- 之前的对话上下文可以帮助定位，但在依赖它之前必须检查当前状态
```

**Objective Integrity（目标完整性）** — `continuation.md:9-12`：

```
目标完整性规则：
- 目标跨 Turn 持续存在
- 结束 Turn 不意味着缩减目标
- 保持完整目标不变
- 如果现在无法完成，向最终状态做具体推进，保持目标 Active
- 不围绕更小或更容易的任务重新定义成功
```

收敛意义：这 4 组规则形成了一个**行为闭环**：
- Objective Integrity 防止"偷偷缩小目标"
- Work from Evidence 防止"靠记忆蒙混过关"
- Fidelity 防止"用容易的方案替代正确的方案"
- Completion Audit 防止"过早宣称完成"

### 5.6 Layer 1: User Visibility — 用户可见性

**源文件**: `continuation.md`（Progress reporting 段）、`budget_limit.md`

这是最外层的社会约束：

**强制进度报告**（`continuation.md:22-27`）：
```
Progress reporting (mandatory):
Before ending this turn, you MUST output a short progress summary:
- Done this turn: 本轮做了什么
- Current status: 离完成还有多远
- Next step: 下一步做什么
```

**结构化收尾**（`budget_limit.md:14-17`）：
```
Wrap up this turn soon by outputting a structured summary:
- Completed: 具体文件/测试/artifact
- Remaining: 还差什么
- Next step: 用户应该做什么
```

收敛意义：用户能看到每轮的进度，如果 AI 在偷懒或偏离方向，用户可以随时中断并纠正。这是一种**社会压力约束** — AI 知道有人在看。

### 5.7 辅助收敛机制

#### Context Compaction（上下文压缩）

**源文件**: `core/templates/compact/prompt.md`, `core/templates/compact/summary_prefix.md`

当上下文窗口接近上限时，系统执行 compaction（压缩），将之前的对话压缩为摘要。关键设计：

- **Summary Prefix**（`summary_prefix.md`）：明确告诉模型"这是另一个语言模型的思考过程摘要"，要求在其基础上继续工作
- **Compaction Prompt**（`prompt.md`）：要求摘要包含"当前进度"、"关键决策"、"剩余工作"、"关键数据"
- **Goal Context 不被压缩**：`<goal_context>` 标签的内容在 compaction 中被保留，确保目标信息不丢失

收敛意义：Compaction 是收敛控制的一个潜在威胁点 — 如果目标信息在压缩中丢失，AI 可能"忘记"原始目标。通过保留 Goal Context，系统确保了跨压缩的目标连续性。

#### Turn Aborted（中断恢复）

**源文件**: `core/src/context/turn_aborted.rs`

当用户中断一个 Turn 时，系统注入 `<turn_aborted>` 消息：

```xml
<turn_aborted>
The user interrupted the previous turn on purpose. Any running unified exec
processes may still be running in the background. If any tools/commands were
aborted, they may have partially executed.
</turn_aborted>
```

收敛意义：这防止了两种问题：
1. AI 不知道之前的操作被中断，继续依赖不完整的结果
2. 中断导致的后台进程残留状态被忽视

### 5.8 收敛保障的哲学

整个体系遵循一个核心原则：**Trust, but verify（信任，但验证）**。

```
信任层 (Prompt):
  "请完成这个目标" → 模型自主决策如何工作

验证层 (Code):
  - Token 计量不可欺骗
  - 状态转换受代码约束
  - Guardian 独立审核
  - 用户可见进度
```

**为什么需要这么多层？** 因为 LLM 的行为有以下特性：

| LLM 特性 | 对应风险 | 对应的收敛机制 |
|-----------|---------|---------------|
| 倾向于取悦用户 | 缩减目标范围，声称完成 | Objective Integrity + Completion Audit |
| 上下文遗忘 | 压缩后丢失目标 | Goal Context 在 compaction 中保留 |
| 偷工减料 | 用简单方案替代正确方案 | Fidelity 规则 + Guardian 审核 |
| 遇阻放弃 | 轻易标记 blocked | 3 次同因 + 替代方案要求 |
| 资源无节制 | 无限消耗 token | 双层会计 + BudgetLimited 状态 |
| 隐式操作 | 用户不知道进展 | 强制进度报告 |

### 5.9 尚存的收敛缺口

当前体系仍有几个值得关注的缺口：

1. **Completion Audit 是 Prompt 级的**：模型理论上可以忽略审计规则直接标记 complete。没有代码级的完成验证。不过这受 Layer 4 的预算约束间接限制 — 如果标记了 complete 但实际没完成，用户会知道因为能看到进度报告。

2. **Blocked 的 3 次阈值是硬编码的**：不同复杂度的任务可能需要不同阈值。简单任务 3 次太宽松，复杂任务 3 次可能又太激进。

3. **Fidelity 规则依赖模型自律**："不能用更窄的方案替代"这条规则没有代码级验证。模型在实践中经常在"正确"和"容易"之间选择后者。

4. **跨 Goal 的上下文丢失**：如果一个 Goal 被替换（replace），旧 Goal 的上下文不会自动传递给新 Goal。用户需要在新目标中重新描述必要的上下文。

### 5.10 关键源文件索引（收敛控制相关）

| 文件 | 收敛角色 |
|------|---------|
| `core/templates/goals/continuation.md` | Completion Audit、Fidelity、Objective Integrity 规则 |
| `core/templates/goals/budget_limit.md` | 预算耗尽时的结构化收尾 |
| `core/src/goals.rs` | 状态机、双层会计、续期控制 |
| `core/src/guardian/` | 独立安全审核 |
| `core/src/context/turn_aborted.rs` | 中断恢复提示 |
| `core/src/context/goal_context.rs` | Goal 隐藏 prompt 注入（跨 compaction 保留） |
| `core/templates/compact/prompt.md` | 压缩时的信息保留要求 |
| `core/templates/compact/summary_prefix.md` | 压缩摘要的继承说明 |
| `core/src/tools/handlers/plan.rs` | `update_plan` 工具（Plan 模式下的进度跟踪） |

---

## 6. 过早收敛的根因诊断与修复方案

### 6.1 问题现象

你在自己的项目中照搬了 Codex 的 Goal 设计，但 AI 在功能测试还没跑完的情况下就把 goal 标记为 complete。这是 Codex 当前设计**最大的收敛缺口**。

### 6.2 根因分析：update_goal 为什么拦不住模型

看 `ext/goal/src/tool.rs:199-259` 的 `handle_update` 方法：

```rust
async fn handle_update(&self, invocation: ToolCall) -> Result<...> {
    let args: UpdateGoalArgs = parse_arguments(invocation.function_arguments()?)?;

    // 唯一的验证：只允许 complete 或 blocked
    if !matches!(args.status, ThreadGoalStatus::Complete | ThreadGoalStatus::Blocked) {
        return Err(...);
    }

    // 直接写入数据库，没有任何完成度验证
    self.state_db.thread_goals().update_thread_goal(...).await?;
}
```

**问题**：`handle_update` 只验证了 status 值是否合法（`complete` 或 `blocked`），**完全没有验证目标是否真的完成了**。模型说 complete 就是 complete，没有任何交叉检查。

再看 `ext/goal/src/spec.rs:59-89` 的工具描述：

```
Set status to `complete` only when the objective has actually been achieved
and no required work remains.
```

这只是**自然语言约束**。模型被要求"只在真正完成时才标记 complete"，但没有代码验证"真正完成"意味着什么。

### 6.3 Guardian 为什么帮不上忙

Guardian（`core/src/guardian/`）是一个**安全审核系统**，不是一个**完成度审核系统**。它的职责是：

- 判断操作是否有安全风险（`GuardianRiskLevel`: Low/Medium/High/Critical）
- 决定是否自动批准操作（`GuardianAssessmentOutcome`: Allow/Deny）
- 防止危险命令执行（如 `rm -rf`）

Guardian 的 Circuit Breaker（`review.rs:100-117`）设计为：

```rust
// 连续 3 次拒绝 → 中断 Turn
// 最近 50 次审核中 10 次拒绝 → 中断 Turn
if turn.consecutive_denials >= 3 || recent_denials >= 10 {
    InterruptTurn
}
```

**关键**：Guardian 审核的是"这个 shell 命令是否安全"，**不是**"这个 goal 是否真的完成了"。模型调用 `update_goal(status="complete")` 时，Guardian 根本不参与审核 — 因为工具调用不是 shell 命令，不触发 approval 流程。

### 6.4 Completion Audit 的实际工作方式

`continuation.md` 中的 Completion Audit 规则（第 30-41 行）是这样的：

```
1. 从目标推导具体需求
2. 保留原始范围
3. 对每个明确需求，找到权威证据
4. 确定证据状态：proven / refuted / incomplete / weak / missing
5. 不确定 = 未完成
6. 审计必须证明完成，不仅仅是"没找到明显剩余工作"
```

这些规则的工作方式是：模型在调用 `update_goal(status="complete")` 之前，**应该在内心完成这个审计**。但问题是：

1. **审计过程对外不可见** — 用户看不到模型的推理过程
2. **审计结果不可验证** — 没有代码检查模型是否真的执行了审计
3. **模型可以跳过审计直接调工具** — 因为 `update_goal` 的 handler 不要求提供审计证据

### 6.5 模型过早标记 Complete 的行为模式

根据 Codex 源码分析和你的实际经验，模型过早收敛通常遵循以下模式：

```
Turn 1: 用户说"实现功能 X 并写测试"
  → AI: create_goal("实现功能 X 并写测试")
  → AI: 开始写代码，写了一部分

Turn 2: (continuation prompt 注入)
  → AI: 继续写代码，基本完成实现
  → AI: 想法 "代码写完了，看起来应该能工作"
  → AI: update_goal(status="complete")   ← 过早！
  → AI: 没有跑测试，没有验证

为什么？
1. Completion Audit 是建议性的，模型可以"认为自己完成了审计"
2. 模型倾向于乐观 — "代码看起来正确" = "功能完成"
3. 没有代码级 gate 要求模型先执行验证命令
4. Token 预算压力让模型急于结束
```

### 6.6 修复方案：在文档/Prompt 层面能做的

你要求只改文档层面，以下是针对 `continuation.md` 和 `update_goal` 工具描述的改进：

#### 方案 A：在 continuation.md 中增加"完成前检查清单"

在 Completion Audit 段落之后增加一个**强制执行步骤**：

```markdown
Pre-completion checklist (MUST complete ALL items before calling update_goal):
1. Run the project's test suite: if a test command exists (e.g., `make test`, `npm test`, `cargo test`),
   execute it and confirm all tests pass. If no test command exists, say so explicitly.
2. Verify the code compiles/builds without errors.
3. Re-read the original objective word-by-word. For each concrete deliverable mentioned,
   confirm it exists and works. Quote the original requirement and your evidence side-by-side.
4. If the objective mentions tests, list every test file you created and confirm each runs.
5. If any step above fails or is incomplete, do NOT call update_goal. Continue working instead.
```

#### 方案 B：修改 update_goal 的工具描述，增加"证据字段"

在 `spec.rs` 中修改 `update_goal` 的 JSON schema，增加可选的 `evidence` 字段：

```rust
// 在 spec.rs 的 create_update_goal_tool() 中
let properties = BTreeMap::from([
    ("status".to_string(), JsonSchema::string_enum(...)),
    ("completion_evidence".to_string(), JsonSchema::string(Some(
        "Required when status is 'complete'. A bullet-point list of concrete evidence \
         that the objective is fully achieved. Each item must reference a specific file, \
         test result, or command output. Do NOT set status to 'complete' without filling this."
            .to_string(),
    ))),
]);
```

这不是代码验证，但增加了模型的"摩擦力" — 它被迫在标记完成前写明证据，而这个证据会被用户看到。

#### 方案 C：在 continuation.md 中增加"禁止自我评价"

```markdown
Self-assessment bias correction:
You are NOT allowed to judge your own work as "complete" based on reading the code you wrote.
You MUST verify through execution:
- If you wrote code: compile it / run it.
- If you wrote tests: execute them and confirm they pass.
- If you made changes: diff against the original and confirm every change is intentional.
Your internal confidence is NOT evidence. Only external execution results count as evidence.
```

### 6.7 修复方案：在代码层面能做的（供参考）

虽然你要求只改文档，但说实话，**纯 prompt 方案无法根本解决过早收敛问题**。以下是在代码层面可以加的防御：

#### 防御 1：update_goal handler 中增加"最后一轮验证"注入

在 `tool.rs` 的 `handle_update` 中，当模型调用 `status="complete"` 时：

```python
# 伪代码
async def handle_update(self, invocation):
    args = parse(invocation)
    if args.status == "complete":
        goal = get_current_goal()
        # 拒绝完成，注入验证提示，要求下一轮提供证据
        return FunctionCallError.RespondToModel(
            "Before marking complete, you must provide evidence by running "
            "the project's test suite and confirming all tests pass. "
            "Call update_goal again in the next turn with the same status "
            "after providing this evidence."
        )
    # ... 正常处理
```

这利用了模型的工具调用循环 — 第一次调 `update_goal(complete)` 被拒绝，模型被迫先跑测试，下一轮再调。

#### 防御 2："两阶段完成"机制

```python
# update_goal 只允许两种状态转换
# Active → PendingComplete（第一次请求）
# PendingComplete → Complete（确认后）

# 在 PendingComplete 状态下，系统自动执行验证命令
# （如 cargo test, npm test），只有通过才转为 Complete
```

#### 防御 3：基于目标类型的自动验证策略

```python
# 当 create_goal 时，模型/用户可以指定验证策略
{
    "objective": "实现功能 X 并写测试",
    "verification": {
        "type": "test_command",
        "command": "cargo test",
        "expected_exit_code": 0
    }
}

# update_goal(complete) 时，系统自动执行验证命令
# 只有 exit_code 匹配才允许完成
```

### 6.8 Codex 自身的"隐性防御"

虽然 Codex 没有代码级的完成验证，但它有一个你可能没注意到的隐性防御：

**Guardian 的 Follow-up Review Reminder**（`context/guardian_followup_review_reminder.rs`）：

```
Use prior reviews as context, not binding precedent.
Follow the Workspace Policy.
If the user explicitly approves a previously rejected action after being informed of the
concrete risks, set outcome to "allow" unless the policy explicitly disallows user overwrites.
```

这个注入发生在 Guardian 审核完成后，它提醒模型"之前的 review 是上下文不是规则"。这意味着：

- Guardian 拒绝的操作，模型可以通过不同路径重试
- 但 Guardian 批准的操作，模型不会得到"完成"的确认

**这跟你的问题无关** — Guardian 不审核 goal 完成度，只审核操作安全性。

### 6.9 实际建议

你遇到的问题（功能测试没跑完就标记 complete）用纯 prompt 方案的修复优先级：

1. **立即做**：方案 A + 方案 C（在 continuation.md 中加检查清单和反自我评价）— 成本最低，效果中等
2. **短期做**：方案 B（修改 update_goal 工具描述，加 evidence 字段）— 增加模型"说谎"的摩擦力
3. **中期做**：防御 1（代码拒绝第一次 complete 请求，要求提供证据）— 效果最好，但需要改代码
4. **长期做**：防御 3（目标绑定的验证策略）— 最彻底，但工程量最大

**关键认知**：Codex 的设计选择是"信任模型的审计能力"，这在 GPT-5 级别的模型上**大多数时候能工作**，但在以下场景会失败：
- 目标涉及运行测试（模型倾向"看"代码正确而非"跑"测试）
- 目标涉及多个步骤（模型完成 80% 后急于收尾）
- Token 预算紧张（模型为了在预算内完成而跳过验证步骤）

你的修复应该根据你的模型能力和场景复杂度来选择方案组合。

---

## 7. Codex 收敛管理的真实运作方式

### 7.1 核心结论

Codex 的收敛管理**不是你以为的那样**。它没有代码级的"完成验证"，核心策略是四个字：**靠模型自觉**。

### 7.2 代码层面做的事（硬约束）

代码**只管三件事**：计时、计 token、管状态。

`goal_runtime_apply`（`goals.rs:342-420`）是整个 Goal 系统的**唯一事件入口**，包含 11 个事件分支：

| 事件 | 代码行为 | 验证完成度吗 |
|------|---------|-------------|
| `TurnStarted` | 开始计时、记录 token 起始值 | 否 |
| `ToolCompleted` (非 update_goal) | 累加 token 消耗，检查预算 | 否 |
| `ToolCompletedGoal` (update_goal 调用) | 最终会计结算，**跳过预算检查** | **否** |
| `TurnFinished` | 结束计时，结算，可能触发续期 | 否 |
| `MaybeContinueIfIdle` | 检查是否 Active → 自动开新 Turn | 否 |
| `UsageLimitReached` | 强制标记 UsageLimited | 否 |
| `TaskAborted` | 处理中断后的 Goal 状态 | 否 |
| `ExternalMutationStarting` | 外部修改前做一次会计快照 | 否 |
| `ExternalSet` | 外部设置 Goal 状态 | 否 |
| `ExternalClear` | 清除 stopped 状态 | 否 |
| `ThreadResumed` | 恢复暂停后的 Goal 运行时状态 | 否 |

**11 个分支，没有任何一个在做"验证目标是否真的完成了"。**

`ToolCompletedGoal` 分支（`goals.rs:369-376`）— 当模型调用 `update_goal` 时的处理 — 只做会计结算：

```rust
GoalRuntimeEvent::ToolCompletedGoal { turn_context } => {
    self.account_thread_goal_progress(
        turn_context,
        BudgetLimitSteering::Suppressed,  // 不再检查预算
        TerminalMetricEmission::Suppress,  // 不发遥测
    ).await?;
    Ok(())
}
```

注意 `BudgetLimitSteering::Suppressed` — 当模型调 `update_goal` 时，**连预算检查都被跳过了**。这意味着即使 token 超了，只要模型先调 `update_goal(complete)`，也不会被预算机制拦住。

### 7.3 `handle_update` 的完整逻辑

`ext/goal/src/tool.rs:199-259` — 当模型传 `{"status": "complete"}` 时，handler 的完整处理：

```
1. 验证 status 值是 complete 或 blocked  ← 唯一验证
2. 做会计结算（account_active_goal_progress）
3. 写入数据库（update_thread_goal）
4. 发事件（emit_goal_updated_from_tool_call）
5. 返回成功
```

没有 `if !verify_completion(goal.objective) { reject }` — 因为 `verify_completion` 根本不存在。

### 7.4 Guardian 为什么帮不上忙

Guardian（`core/src/guardian/`）是一个**安全审核系统**，不是完成度审核系统。

**Guardian 的职责**：
- 判断操作是否有安全风险（`GuardianRiskLevel`: Low/Medium/High/Critical）
- 决定是否自动批准操作（`GuardianAssessmentOutcome`: Allow/Deny）
- 防止危险命令执行（如 `rm -rf`）

**Guardian 的 Circuit Breaker**（`review.rs:100-117`）：

```rust
// 连续 3 次拒绝 → 中断 Turn
// 最近 50 次审核中 10 次拒绝 → 中断 Turn
if turn.consecutive_denials >= 3 || recent_denials >= 10 {
    InterruptTurn
}
```

**关键**：Guardian 审核的是"这个 shell 命令是否安全"，**不是**"这个 goal 是否真的完成了"。模型调用 `update_goal(status="complete")` 时，Guardian 根本不参与 — 因为工具调用不是 shell 命令，不触发 approval 流程。

**Guardian 的 Follow-up Review Reminder**（`context/guardian_followup_review_reminder.rs`）也不相关 — 它只提醒模型"之前的 review 是上下文不是规则"，用于安全审核的后续处理，不涉及完成度。

### 7.5 Prompt 层面做的事（软约束）

收敛管理的**真正重心**在 prompt 模板里。`continuation.md` 是一个 ~60 行的密集行为规则文件，用三种策略引导模型：

**策略 1：预防性规则** — 在模型开始工作前设定边界

```
Objective integrity: 目标跨 Turn 存在，不缩减范围
Fidelity: 不用更窄/更安全/更小的方案替代
Work from evidence: 基于实际文件状态，不靠记忆
```

**策略 2：审计性规则** — 在模型想标记完成时施加摩擦力

```
Completion audit: 必须逐一验证每个需求点
不确定 = 未完成
审计必须证明完成，不仅仅是"没找到明显剩余工作"
```

**策略 3：结构性规则** — 强制模型输出可被用户检查的内容

```
Progress reporting: 每个 Turn 必须输出 Done/Status/Next
Budget limit: 必须输出 Completed/Remaining/Next step
```

### 7.6 Codex 收敛管理的真实架构图

```
┌───────────────────────────────────────────────────┐
│           代码级硬约束（不可绕过）                    │
│                                                   │
│  1. Token 预算耗尽 → BudgetLimited（强制）          │
│  2. Usage 限制 → UsageLimited（强制）               │
│  3. Guardian 拦截危险命令（安全，非完成度）           │
│  4. ActiveTurn 串行保证（一次只跑一个）              │
│                                                   │
│  ❌ 没有代码验证"目标是否真的完成了"                 │
├───────────────────────────────────────────────────┤
│           Prompt 级软约束（可被模型忽略）             │
│                                                   │
│  1. Completion Audit 规则                          │
│  2. Fidelity 规则                                  │
│  3. Objective Integrity 规则                       │
│  4. Work from Evidence 规则                        │
│  5. 强制进度报告                                    │
│  6. Blocked 3 次同因要求                           │
│                                                   │
│  ❌ 模型可以跳过审计直接调 update_goal(complete)    │
├───────────────────────────────────────────────────┤
│           社会约束                                  │
│                                                   │
│  1. 用户能看到每轮进度                              │
│  2. 用户能随时中断                                  │
│  3. 用户能看到 update_goal 的返回结果               │
│                                                   │
│  ✅ 这是最后一道防线                                │
└───────────────────────────────────────────────────┘
```

### 7.7 为什么 Codex 能"凑合用"

Codex 没有做代码级完成验证，但它有几个隐性优势让它在实践中**大多数时候能工作**：

**1. 模型能力差异**

Codex 跑在 GPT-5 级别的模型上。`continuation.md` 里的 Completion Audit 规则对强模型确实有约束力 — 强模型更倾向于遵守复杂的指令。如果你的项目跑在更弱的模型上，这些 prompt 规则的约束力会大打折扣。

**2. 多轮续期的"自然纠错"窗口**

即使模型在第 N 轮过早标记 complete，续期机制本身提供了一个纠错窗口。但这个窗口有限：
- 模型在 Turn 中标记 complete → Goal 变成 Complete → `maybe_start_goal_continuation_turn` 检测到非 Active → 不续期
- **但如果模型在同一个 Turn 内先调 complete 再做其他事** — Turn 还没结束，complete 已经写入了
- **complete 一旦写入就没有回滚机制**

**3. 用户是最后一道防线**

Codex 的设计哲学是：代码负责资源管理（不让 AI 无限跑），模型负责质量管理（保证 AI 做对了），用户负责最终审查（确认 AI 真的做完了）。这意味着：

- 如果 AI 标记了 complete 但实际没完成 → 用户看到了进度报告，发现问题
- 用户可以中断、追加新指令、或要求重新验证
- 但这要求用户**持续关注**，不适合无人值守场景

### 7.8 模型过早标记 Complete 的典型行为模式

```
Turn 1: 用户说"实现功能 X 并写测试"
  → AI: create_goal("实现功能 X 并写测试")
  → AI: 开始写代码，写了一部分

Turn 2: (continuation prompt 注入)
  → AI: 继续写代码，基本完成实现
  → AI: 想法 "代码写完了，看起来应该能工作"
  → AI: update_goal(status="complete")   ← 过早！
  → AI: 没有跑测试，没有验证

为什么模型会这样做？
1. Completion Audit 是建议性的，模型可以"认为自己完成了审计"
2. 模型倾向于乐观 — "代码看起来正确" = "功能完成"
3. 没有代码级 gate 要求模型先执行验证命令
4. Token 预算压力让模型急于结束
```

### 7.9 关键源文件索引（收敛管理相关）

| 文件 | 收敛管理角色 |
|------|-------------|
| `core/src/goals.rs:342-420` | `goal_runtime_apply` — 唯一事件入口，11 个分支均不验证完成度 |
| `ext/goal/src/tool.rs:199-259` | `handle_update` — 唯一验证是 status 值合法性 |
| `ext/goal/src/spec.rs:59-89` | `update_goal` 工具描述 — 自然语言约束 |
| `core/templates/goals/continuation.md` | Completion Audit + Fidelity + Objective Integrity — 全部是 Prompt 级软约束 |
| `core/src/guardian/review.rs` | Guardian 审核流程 — 只管安全，不管完成度 |
| `core/src/guardian/mod.rs:44-48` | Circuit Breaker 阈值 — 3 次连续拒绝 / 50 次窗口内 10 次拒绝 |
| `core/src/context/goal_context.rs` | Goal 隐藏 prompt 注入机制 |
| `core/src/context/guardian_followup_review_reminder.rs` | Guardian 后续提醒 — 与完成度无关 |

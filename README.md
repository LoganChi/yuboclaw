# Yubo.AI.Claw

基于 .NET 10 的 AI Agent 运行时框架，支持多轮工具调用、Goal 长期目标管理、飞书 Channel 集成、自动生成带配图的云文档报告。

## 核心架构

```
用户消息 → Channel（飞书/Web SSE）→ AgentRuntime → LLM + Tool 循环 → 回复
                                         ↕
                                    TurnEngine（Goal 模式自动续期）
```

### 两种运行模式

| | 普通模式（默认） | Goal 模式（create_goal 后激活） |
|---|---|---|
| 触发 | 无 Goal | AI 调用 create_goal 或已有 Active Goal |
| 运行 | AgentRuntime 直接运行 | TurnEngine 包装，自动续期 |
| 停止 | maxIterations 用完 | Complete / Blocked / BudgetLimited / MaxTurns |
| Token 追踪 | Session 级简单累加 | GoalBudget 精细追踪 |

### Goal 状态机

```
Active  ⇄  Paused   （用户手动暂停/恢复）
  ↓
Blocked      （连续 N 次相同阻塞）
  ↓
BudgetLimited  （Token 预算耗尽）
  ↓
Complete     （AI 调用 update_goal 声明）
```

## 项目结构

```
Yubo.AI.Claw/
├── Abstractions/          # ITool, IToolWithContext, IStreamingTool, IMemoryStore...
├── Channels/              # FeishuChannel — 飞书 Webhook 适配
├── Delegation/            # DelegateTool — 子代理委派（前台/后台）
├── Goals/                 # GoalStore — Goal 持久化（基于 IMemoryStore）
├── Governance/            # 工具治理（审批、风险评级）
├── Memory/                # InMemoryStore / FileMemoryStore
├── Models/                # Session, ChatTurn, Goal, GoalBudget, AgentStreamEvent...
├── Pipeline/              # 中间件管道
├── Prompts/               # ContinuationPrompt, BudgetLimitPrompt, ObjectiveUpdatedPrompt
├── Runtime/               # AgentRuntime, TurnEngine, CircuitBreaker, CompactionPolicy
├── Security/              # ToolPathPolicy
├── Skills/                # SkillLoader, SkillWatcher（热重载）, SkillPromptBuilder
├── Tasks/                 # TaskRegistry, AgentTaskState（统一任务管理）
└── Tools/                 # 所有内置工具

Yubo.AI.Claw.Web/          # ASP.NET Core Web 服务
├── Program.cs             # 服务组装、SSE/飞书端点、Goal API
└── appsettings.json       # 配置

Yubo.AI.Claw.Test/         # 单元测试
samples/
├── GoalDemo/              # Goal 模式演示
└── ReportGenerator/       # 报告生成器示例
```

## 内置工具

### 信息获取
| 工具 | 说明 |
|------|------|
| `web_search` | Tavily 网络搜索 |
| `web_fetch` | 抓取网页内容 |
| `file_read` | 读取本地文件 |

### 内容创作
| 工具 | 说明 |
|------|------|
| `image_gen` | SenseNova U1 图片生成（支持 negative_prompt，接入 TaskRegistry 追踪） |
| `feishu_cli` | 飞书云文档操作（create_doc, insert_media with selection 定位, read_doc...） |

### 知识管理
| 工具 | 说明 |
|------|------|
| `memory_note` | 写入笔记 |
| `memory_search` | 搜索笔记 |
| `memory_get` | 获取笔记 |
| `project_memory` | 项目级知识库 |

### 任务管理
| 工具 | 说明 |
|------|------|
| `todo` | 待办事项 |
| `task_list` | 查询任务（支持按类型/状态过滤） |
| `task_output` | 获取任务输出 |
| `task_stop` | 终止任务 |
| `delegate_agent` | 子代理委派 |

### Goal 模式
| 工具 | 说明 |
|------|------|
| `create_goal` | 创建长期目标 |
| `get_goal` | 查询目标状态、进度、预算 |
| `update_goal` | AI 声明 complete / blocked |

### 其他
| 工具 | 说明 |
|------|------|
| `shell` | Shell 命令执行（需配置 AllowShell） |
| `process` | 后台进程管理 |
| `browser` | Playwright 浏览器自动化 |
| `git` | Git 操作 |
| `calendar` | Google Calendar 集成 |
| `pdf_read` | PDF 文件读取 |
| `mcp_native` | MCP 原生协议集成 |

## 关键特性

### 1. LLM 429 自动重试

AgentRuntime 内置 5 次指数退避重试（1s → 2s → 4s → 8s → 16s + 随机抖动），识别 429/5xx/超时等瞬态错误。通过反射检测 `ClientResultException`，无硬依赖。

### 2. Feishu 中断自动续期

飞书 Webhook 处理失败时，自动发送「继续完成」消息重试 3 次。Session 历史保留完整上下文（已完成的搜索、图片生成、文档创建等），AI 从中断处继续。

### 3. 图片生成 + Task 追踪

`ImageGenTool` 实现 `IToolWithContext`，每次生图注册为 Task。支持 `negative_prompt` 排除不想要的元素。遵循 SenseNova U1 文字渲染最佳实践：显式提供文字内容、指定字体样式和视觉增强、描述位置大小。

### 4. 技能系统（热重载）

`SkillLoader` 从目录加载技能定义，`SkillWatcher` 监听文件变更自动热重载，`SkillPromptBuilder` 将技能说明注入 System Prompt。

### 5. 上下文压缩

`CompactionPolicy` 配置触发阈值（默认 160K token），`ContextCompactor` 在超出时自动压缩历史对话，避免 Token 溢出。

### 6. Goal 自动续期

`TurnEngine` 通过 while 循环自动串联多个 Turn，每个 Turn 注入 `ContinuationPrompt`。支持 Token 预算控制、阻塞检测（连续 N 次相同签名触发 Blocked）、优雅收尾（`BudgetLimitPrompt`）。

## 配置示例

```json
{
  "Port": "15731",
  "LLM": {
    "Endpoint": "https://open.bigmodel.cn/api/coding/paas/v4",
    "ApiKey": "your-api-key",
    "Model": "glm-5.1"
  },
  "SystemPrompt": "你是一个有用的AI助手...",
  "Memory": {
    "Provider": "file",
    "StoragePath": "./memory"
  },
  "ImageGen": {
    "ApiKey": "your-sensenova-key",
    "Model": "sensenova-u1-fast",
    "Size": "1920x1080"
  },
  "WebSearch": {
    "Provider": "tavily",
    "ApiKey": "your-tavily-key"
  },
  "Feishu": {
    "AppId": "your-app-id",
    "AppSecret": "your-app-secret"
  },
  "FeishuCli": { "Enabled": true },
  "Goal": {
    "MaxTurns": 100,
    "DefaultBudgetTokens": null
  },
  "Compaction": {
    "TriggerTokenThreshold": 160000,
    "Enabled": true
  }
}
```

## 快速开始

```bash
# 1. 前置条件
# - .NET 10 SDK
# - Node.js（飞书 CLI 需要 npx @larksuite/cli）
# - 运行 lark-cli config init && lark-cli auth login 完成飞书认证

# 2. 配置 appsettings.json（填入 API Key）

# 3. 启动服务
dotnet run --project Yubo.AI.Claw.Web

# 4. 飞书配置 Webhook URL
#    http://your-host:15731/api/feishu/webhook
```

## API 端点

| 端点 | 说明 |
|------|------|
| `POST /api/feishu/webhook` | 飞书 Webhook（消息接收 + Challenge 验证） |
| `POST /api/chat/stream` | SSE 流式聊天（支持普通模式 + Goal 模式自动衔接） |
| `GET /api/sessions` | 列出所有会话 |
| `DELETE /api/sessions/{id}` | 删除会话 |
| `GET /api/sessions/{id}/stats` | 会话统计（Token 使用量） |
| `GET /api/tools` | 列出所有工具 |
| `GET /api/goal/{sessionId}` | 查询 Goal 状态 |
| `POST /api/goal/{sessionId}/pause` | 暂停 Goal |
| `POST /api/goal/{sessionId}/resume` | 恢复 Goal |

## SSE 事件类型

| 事件 | 说明 |
|------|------|
| `text_delta` | AI 文本输出片段 |
| `tool_started` | 工具调用开始 |
| `tool_delta` | 流式工具输出片段 |
| `tool_completed` | 工具调用完成 |
| `complete` | 一轮结束 |
| `limit_reached` | 达到 max iterations 或 token budget |
| `goal_turn_completed` | Goal 模式全部 Turn 完成 |

## 技术栈

- .NET 10 / ASP.NET Core
- Microsoft.Extensions.AI（LLM 抽象层）
- OpenAI SDK（兼容智谱、商汤等 OpenAI 兼容 API）
- Tavily（网络搜索）
- SenseNova U1（图片生成）
- @larksuite/cli（飞书云文档操作）
- Playwright（浏览器自动化）
- ModelContextProtocol（MCP 协议）

## License

MIT

# Yubo.AI.Claw 待补齐工具清单

> 来源: openclaw.net `src/OpenClaw.Agent/Tools`
> 目标: Yubo.AI.Claw `Tools/`

---

## 1. DelegateTool — 子代理委托

| 项目 | 内容 |
|------|------|
| 源文件 | `DelegateTool.cs` |
| 主类 | `DelegateTool` |
| 功能 | 将子任务委派给专门的子代理执行，内置防无限递归机制，返回最终响应 |
| 依赖 | 子代理运行时基础设施 |

---

## 2. McpNativeTool — MCP 协议桥接

| 项目 | 内容 |
|------|------|
| 源文件 | `McpNativeTool.cs` |
| 主类 | `McpNativeTool` |
| 功能 | Model Context Protocol 工具包装器，桥接外部 MCP 服务器提供的工具 |
| 依赖 | MCP SDK / 协议实现 |

---

## 3. MemoryGetTool — 按键检索记忆

| 项目 | 内容 |
|------|------|
| 源文件 | `MemoryGetTool.cs` |
| 主类 | `MemoryGetTool` |
| 功能 | 通过键检索特定的记忆笔记，与已有的 `MemoryNoteTool`、`MemorySearchTool` 配套 |
| 依赖 | 已有的 Memory 存储层 |

---

## 4. CalendarTool — Google 日历集成

| 项目 | 内容 |
|------|------|
| 源文件 | `CalendarTool.cs` |
| 主类 | `CalendarTool` |
| 功能 | Google Calendar 集成，支持列出、创建、更新、删除日历事件，使用服务账号认证 |
| 依赖 | Google Calendar API SDK，服务账号凭据配置 |

---

## 5. BrowserTool — 无头浏览器

| 项目 | 内容 |
|------|------|
| 源文件 | `BrowserTool.cs` |
| 主类 | `BrowserTool` |
| 功能 | 基于 Playwright 的无头浏览器，支持导航、点击、表单填写、截图、动态网页内容提取 |
| 依赖 | Playwright 浏览器运行时 |

---

## 6. ExternalCliTool — 治理化外部 CLI

| 项目 | 内容 |
|------|------|
| 源文件 | `ExternalCliTool.cs` |
| 主类 | `ExternalCliTool` |
| 功能 | 运行受治理允许列表中的外部 CLI 命令（如 gh、az、kubectl、stripe），非自由 shell |
| 依赖 | ToolGovernance 治理策略系统 |

---

## 7. MessageTool — 跨通道消息

| 项目 | 内容 |
|------|------|
| 源文件 | `MessageTool.cs` |
| 主类 | `MessageTool` |
| 功能 | 向特定通道和收件人发送跨通道消息 |
| 依赖 | 消息通道基础设施 |

---

## 8. ProjectMemoryTool — 项目级持久记忆

| 项目 | 内容 |
|------|------|
| 源文件 | `ProjectMemoryTool.cs` |
| 主类 | `ProjectMemoryTool` |
| 功能 | 跨会话保存和回忆项目上下文（架构决策、约定、技术债等），项目级粒度 |
| 依赖 | 项目级存储后端 |

---

## 9. SessionsTool — 会话管理

| 项目 | 内容 |
|------|------|
| 源文件 | `SessionsTool.cs` |
| 主类 | `SessionsTool` |
| 功能 | 列出活动会话、读取会话历史、发送跨会话消息 |
| 依赖 | 会话管理运行时 |

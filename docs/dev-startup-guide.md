# Yubo AI Claw Desktop — 开发启动指南

## 环境要求

- Node.js (项目使用 ESM 模式)
- Rust toolchain (Tauri v2 需要)
- .NET SDK (后端 Yubo.AI.Claw.Web)

## 启动命令

| 命令 | 用途 |
|------|------|
| `npm run dev` | 启动 Tauri 完整开发模式（Vite + Cargo + 窗口） |
| `npm run dev:vite` | 仅启动 Vite 前端 dev server（`http://localhost:5173`） |
| `npm run build` | 生产构建（Tauri 打包） |
| `npm run build:vite` | 仅构建前端（tsc + vite build） |

## 启动流程

`npm run dev` 实际执行链路：

```
tauri dev
  → beforeDevCommand: npm run dev:vite   (启动 Vite dev server, 端口 5173)
  → devCommand: cargo run                 (编译并运行 Rust 二进制)
  → 打开 Tauri 窗口, 加载 http://localhost:5173
```

## 常见问题

### 1. 后端 exe 未找到

启动日志中出现：

```
Failed to auto-start backend: Backend not found at "...Yubo.AI.Claw.Web.exe"
```

前端界面不受影响，但后端 API 不可用。需要单独构建后端项目：

```bash
cd D:\Job\self\Yubo.AI.Claw
dotnet build Yubo.AI.Claw.Web
# 将编译产物复制到 src-tauri/target/debug/backend/ 目录
```

### 2. 浏览器无法访问 localhost:5173

`npm run dev` (tauri dev) 模式下，Vite 服务器可能被 Tauri 进程独占。如果想在系统浏览器中调试：

- **方法 A**：单独启动 `npm run dev:vite`（注意：与 `tauri dev` 共存时端口 5173 会冲突）
- **方法 B**：在 Tauri 窗口中使用 `Ctrl+Shift+I` 打开 DevTools（需 dev 模式）

> 注意：`vite.config.ts` 中 `strictPort: true`，端口冲突时第二个进程会启动失败。

### 3. 热重载 (HMR) 失效

大面积 CSS 变量重构后，Vite HMR 可能不触发更新。解决方法：

```bash
# 在终端中 Ctrl+C 停掉进程，重新启动
npm run dev
```

### 4. Tauri 窗口中无法打开 DevTools

Tauri v2 dev 模式下默认应支持 `Ctrl+Shift+I`，但某些情况不生效。替代方案：

- 在代码中添加临时调试元素（固定定位的 div）观察状态
- 单独运行 `npm run dev:vite` 后用系统浏览器访问

### 5. 端口占用

```bash
# Windows 查找占用 5173 端口的进程
netstat -ano | findstr 5173
# 终止进程
taskkill /PID <PID> /F
```

## 技术栈参考

| 层级 | 技术 | 版本 |
|------|------|------|
| 桌面框架 | Tauri | v2 |
| 前端框架 | React | 19 |
| 构建工具 | Vite | 8 |
| CSS 框架 | Tailwind CSS | 4 (v4 使用 `@import "tailwindcss"`) |
| 状态管理 | Zustand | 5 (带 persist 中间件) |
| 后端 | .NET (ASP.NET Core) | — |

## 主题系统说明

主题切换通过 CSS 自定义属性 + `data-theme` 属性实现：

1. Zustand store (`settings.theme`) 存储当前主题值
2. `App.tsx` 的 `useEffect` 将 theme 写入 `document.documentElement.setAttribute('data-theme', theme)`
3. `index.css` 定义 `:root`（浅色）、`[data-theme="blue"]`、`[data-theme="dark"]` 三套变量
4. 所有组件使用 `var(--xxx)` 引用变量，切换主题时变量值自动变化

注意：Tailwind CSS v4 的 `@import "tailwindcss"` 会重排 CSS，`[data-theme]` 变量块需确保不被 Tailwind 生成的样式覆盖。

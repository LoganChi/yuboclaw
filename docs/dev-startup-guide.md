# Yubo AI Claw — 开发启动指南

## 项目结构

项目分为两个独立仓库，开发时需要分别启动：

| 仓库 | 路径 | 职责 |
|------|------|------|
| 后端 | `D:\Job\self\Yubo.AI.Claw` | .NET ASP.NET Core API，端口 `15731` |
| 桌面应用 | `D:\Job\self\Yubo.AI.Claw.Desktop` | Tauri v2 + React 前端 |

## 环境要求

- .NET SDK（后端）
- Node.js（前端，ESM 模式）
- Rust toolchain（Tauri v2 需要）

## 启动步骤（三个服务）

开发时需要依次启动：后端 → frpc 内网穿透 → 桌面应用。

### 1. 启动后端

```bash
cd D:\Job\self\Yubo.AI.Claw
dotnet run --project Yubo.AI.Claw.Web --no-launch-browser
```

启动成功后监听 `http://127.0.0.1:15731`。

### 2. 启动 frpc 内网穿透

frpc 将云服务器端口映射到本地后端，使飞书 webhook 回调能到达开发环境。

```bash
"D:\frp\frp_0.61.1_windows_amd64\frpc.exe" -c "D:\frp\frpc.toml"
```

配置文件（`D:\frp\frpc.toml`）：
- 服务端：`106.14.89.250:7000`
- 代理：`feishu-webhook`，将云服务器 `15731` 映射到本地 `127.0.0.1:15731`

启动成功日志：
```
login to server success, get run id [...]
proxy added: [feishu-webhook]
[feishu-webhook] start proxy success
```

### 3. 启动桌面应用

```bash
cd D:\Job\self\Yubo.AI.Claw.Desktop
npm run dev
```

执行链路：
```
tauri dev
  → beforeDevCommand: npm run dev:vite   (Vite dev server, 端口 5173)
  → devCommand: cargo run                 (编译并运行 Rust 二进制)
  → 打开 Tauri 窗口, 加载 http://localhost:5173
```

启动时会出现以下警告，**可以安全忽略**（因为后端已单独启动）：

```
Failed to auto-start backend: Backend not found at "...src-tauri\target\debug\backend\Yubo.AI.Claw.Web.exe"
```

## 完整服务状态

全部启动后的端口分布：

| 服务 | 地址 | 说明 |
|------|------|------|
| 后端 (.NET) | `http://127.0.0.1:15731` | API + 静态页面 |
| frpc | `106.14.89.250:15731` → 本地 `15731` | 飞书 webhook 回调通道 |
| Vite dev server | `http://localhost:5173` | Tauri 窗口内嵌前端 |
| Tauri 窗口 | 桌面窗口 | 加载 Vite 页面 |

## 其他命令

| 命令 | 用途 |
|------|------|
| `npm run dev:vite` | 仅启动 Vite dev server（不启动 Tauri 窗口） |
| `npm run build` | 生产构建（Tauri 打包） |
| `npm run build:vite` | 仅构建前端（tsc + vite build） |

> 以上命令均需在 `D:\Job\self\Yubo.AI.Claw.Desktop` 目录下执行。

## 常见问题

### 1. frpc 连接失败

```
connect to server error: EOF
login to the server failed: EOF
```

- 确认使用的是 `D:\frp\frpc.toml`（云服务器配置），**不是** `D:\frp\frp_0.61.1_windows_amd64\frpc.toml`（那个是本地测试配置，serverAddr 是 127.0.0.1）
- 确认云服务器上 frps 正在运行且 7000 端口开放

### 2. 后端 exe 未找到（Tauri 日志警告）

```
Failed to auto-start backend: Backend not found at "...Yubo.AI.Claw.Web.exe"
```

这是正常现象——开发模式下后端通过 `dotnet run` 单独启动，不需要将 exe 放入 Tauri 目录。如果将来需要一体化启动，可以把编译后的 `Yubo.AI.Claw.Web.exe` 复制到 `src-tauri/target/debug/backend/`。

### 3. 浏览器无法访问 localhost:5173

`npm run dev` (tauri dev) 模式下，Vite 服务器可能被 Tauri 进程独占。如果想在系统浏览器中调试：

- **方法 A**：单独启动 `npm run dev:vite`（注意：与 `tauri dev` 共存时端口 5173 会冲突）
- **方法 B**：在 Tauri 窗口中使用 `Ctrl+Shift+I` 打开 DevTools

> 注意：`vite.config.ts` 中 `strictPort: true`，端口冲突时第二个进程会启动失败。

### 4. 热重载 (HMR) 失效

```bash
# Ctrl+C 停掉 Tauri，重新启动
npm run dev
```

### 5. Tauri 窗口中无法打开 DevTools

Tauri v2 dev 模式下默认支持 `Ctrl+Shift+I`，某些情况不生效时可：
- 在代码中添加临时调试元素观察状态
- 单独运行 `npm run dev:vite` 后用系统浏览器访问

### 6. 端口占用

```bash
# Windows 查找占用端口的进程
netstat -ano | findstr :5173
netstat -ano | findstr :15731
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
| 内网穿透 | frpc | 0.61.1 |

## 主题系统说明

主题切换通过 CSS 自定义属性 + `data-theme` 属性实现：

1. Zustand store (`settings.theme`) 存储当前主题值
2. `App.tsx` 的 `useEffect` 将 theme 写入 `document.documentElement.setAttribute('data-theme', theme)`
3. `index.css` 定义 `:root`（浅色）、`[data-theme="blue"]`、`[data-theme="dark"]` 三套变量
4. 所有组件使用 `var(--xxx)` 引用变量，切换主题时变量值自动变化

注意：Tailwind CSS v4 的 `@import "tailwindcss"` 会重排 CSS，`[data-theme]` 变量块需确保不被 Tailwind 生成的样式覆盖。

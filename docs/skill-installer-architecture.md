# Skill-Installer 安装流程架构文档

## 1. 概述

Skill-Installer 是 Codex 内置的一个**系统级 Skill**，专门用于从 GitHub 仓库安装其他 Skill。它本身也是一个 Skill（以 `SKILL.md` 定义），通过 Python 脚本完成实际的下载和安装操作。

**核心定位**：
- 从 OpenAI 官方 curated 列表安装 Skill
- 从任意 GitHub 仓库安装 Skill（包括私有仓库）
- 安装目标：`$CODEX_HOME/skills/<skill-name>`

**源码位置**：`codex-rs/skills/src/assets/samples/skill-installer/`

---

## 2. 文件结构

```
skill-installer/
├── SKILL.md                          # 技能定义文件（YAML frontmatter + Markdown 指令）
├── LICENSE.txt                       # Apache 2.0 许可证
├── agents/
│   └── openai.yaml                   # UI 展示配置（显示名、图标）
├── assets/
│   ├── skill-installer-small.svg     # 小图标
│   └── skill-installer.png           # 大图标
└── scripts/
    ├── github_utils.py               # GitHub API 请求工具（共享模块）
    ├── list-skills.py                # 列出可安装的 Skill
    └── install-skill-from-github.py  # 核心安装脚本
```

---

## 3. SKILL.md 定义

```yaml
---
name: skill-installer
description: Install Codex skills into $CODEX_HOME/skills from a curated list or a GitHub repo path.
metadata:
  short-description: Install curated skills from openai/skills or other repos
---
```

SKILL.md 同时充当了**指令文档**，告诉 Codex LLM 如何使用这个 Skill：
- 何时调用 `list-skills.py` vs `install-skill-from-github.py`
- 如何向用户展示安装结果
- 安装完成后提示用户 "Restart Codex to pick up new skills"

---

## 4. 核心脚本详解

### 4.1 github_utils.py — 共享工具模块

最底层的 HTTP 请求工具，被其他两个脚本 import。

```python
def github_request(url: str, user_agent: str) -> bytes:
    headers = {"User-Agent": user_agent}
    token = os.environ.get("GITHUB_TOKEN") or os.environ.get("GH_TOKEN")
    if token:
        headers["Authorization"] = f"token {token}"
    req = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(req) as resp:
        return resp.read()

def github_api_contents_url(repo: str, path: str, ref: str) -> str:
    return f"https://api.github.com/repos/{repo}/contents/{path}?ref={ref}"
```

**关键行为**：
- 支持 `GITHUB_TOKEN` / `GH_TOKEN` 环境变量认证（用于私有仓库）
- 无第三方依赖，使用标准库 `urllib`

---

### 4.2 list-skills.py — 列出可安装的 Skill

#### 参数

| 参数 | 默认值 | 说明 |
|------|--------|------|
| `--repo` | `openai/skills` | GitHub 仓库 |
| `--path` | `skills/.curated` | 仓库内路径 |
| `--ref` | `main` | Git 引用 |
| `--format` | `text` | 输出格式 (`text` / `json`) |

#### 执行流程

```
┌──────────────────────────────────┐
│  1. 解析命令行参数                 │
└──────────────┬───────────────────┘
               ▼
┌──────────────────────────────────┐
│  2. 调用 GitHub Contents API      │
│     GET /repos/{repo}/contents/  │
│         {path}?ref={ref}         │
└──────────────┬───────────────────┘
               ▼
┌──────────────────────────────────┐
│  3. 解析 JSON 响应，提取 type=dir │
│     的目录名作为 Skill 列表        │
└──────────────┬───────────────────┘
               ▼
┌──────────────────────────────────┐
│  4. 扫描本地 $CODEX_HOME/skills/  │
│     获取已安装 Skill 集合          │
└──────────────┬───────────────────┘
               ▼
┌──────────────────────────────────┐
│  5. 格式化输出（标注已安装状态）    │
│     text: "1. skill-name (already installed)"
│     json: [{"name":..., "installed":...}]
└──────────────────────────────────┘
```

#### 核心代码逻辑

```python
def _list_skills(repo, path, ref):
    api_url = github_api_contents_url(repo, path, ref)
    payload = _request(api_url)
    data = json.loads(payload)
    skills = [item["name"] for item in data if item.get("type") == "dir"]
    return sorted(skills)

def _installed_skills():
    root = os.path.join(_codex_home(), "skills")
    # 扫描目录，返回所有子目录名
    return {name for name in os.listdir(root) if os.path.isdir(os.path.join(root, name))}
```

---

### 4.3 install-skill-from-github.py — 核心安装脚本

这是整个 Skill-Installer 最重要的文件。

#### 参数

| 参数 | 必填 | 说明 |
|------|------|------|
| `--repo` | 二选一 | `owner/repo` 格式的 GitHub 仓库 |
| `--url` | 二选一 | GitHub URL（支持 `tree/ref/path` 格式） |
| `--path` | 是 | 仓库内 Skill 路径（支持多个） |
| `--ref` | 否 | Git 引用，默认 `main` |
| `--dest` | 否 | 目标目录，默认 `$CODEX_HOME/skills` |
| `--name` | 否 | 安装后的 Skill 名称（默认取 path 的 basename） |
| `--method` | 否 | `auto` / `download` / `git`，默认 `auto` |

#### 数据模型

```python
@dataclass
class Source:
    owner: str           # 仓库 owner
    repo: str            # 仓库名
    ref: str             # Git 引用（分支/标签/SHA）
    paths: list[str]     # 仓库内的 Skill 路径列表
    repo_url: str | None # 可选的自定义仓库 URL

@dataclass
class Args:
    url: str | None
    repo: str | None
    path: list[str] | None
    ref: str
    dest: str | None
    name: str | None
    method: str  # auto | download | git
```

#### 完整安装流程

```
用户请求安装 Skill
        │
        ▼
┌───────────────────────────┐
│ Phase 1: 参数解析          │
│ _parse_args(argv)          │
│ _resolve_source(args)      │
│                            │
│ --url 模式:                │
│   解析 GitHub URL 为       │
│   (owner, repo, ref, path) │
│                            │
│ --repo 模式:               │
│   验证 owner/repo 格式     │
│   取 --path 参数           │
└────────────┬──────────────┘
             ▼
┌───────────────────────────┐
│ Phase 2: 安全验证          │
│                            │
│ _validate_relative_path()  │
│   → 防止路径遍历攻击       │
│   → 拒绝绝对路径和 ../     │
│                            │
│ _validate_skill_name()     │
│   → 必须是单一路径段       │
│   → 不能包含 / 或 \        │
│   → 不能是 . 或 ..         │
└────────────┬──────────────┘
             ▼
┌───────────────────────────┐
│ Phase 3: 仓库获取          │
│ _prepare_repo(source,      │
│              method,       │
│              tmp_dir)      │
│                            │
│ ┌───── auto/download ─────┐│
│ │ 尝试 ZIP 下载:           ││
│ │ codeload.github.com/     ││
│ │ {owner}/{repo}/zip/{ref} ││
│ │                          ││
│ │ 成功 → 解压到 tmp_dir    ││
│ │ 失败(HTTP 401/403/404) → ││
│ │   回退到 git sparse      ││
│ └──────────────────────────┘│
│                            │
│ ┌───── git/auto fallback ─┐│
│ │ 1. git clone --sparse    ││
│ │    --filter=blob:none    ││
│ │    --depth 1             ││
│ │    --single-branch       ││
│ │    HTTPS 优先             ││
│ │                          ││
│ │ 2. HTTPS 失败 → SSH 回退 ││
│ │    git@github.com:...    ││
│ │                          ││
│ │ 3. sparse-checkout set   ││
│ │    只检出指定 path        ││
│ └──────────────────────────┘│
└────────────┬──────────────┘
             ▼
┌───────────────────────────┐
│ Phase 4: Skill 验证        │
│ (对每个 path 循环)          │
│                            │
│ _validate_skill(path)      │
│   → 检查目录是否存在        │
│   → 检查 SKILL.md 是否存在  │
│                            │
│ 检查目标目录是否已存在       │
│   → 存在则报错中止          │
└────────────┬──────────────┘
             ▼
┌───────────────────────────┐
│ Phase 5: 复制安装          │
│ _copy_skill(src, dest)     │
│                            │
│ shutil.copytree()          │
│ src: tmp_dir/<path>        │
│ dest: $CODEX_HOME/skills/  │
│       <skill-name>         │
└────────────┬──────────────┘
             ▼
┌───────────────────────────┐
│ Phase 6: 清理              │
│                            │
│ shutil.rmtree(tmp_dir)     │
│ 删除临时下载目录            │
│                            │
│ 输出:                      │
│ "Installed <name> to       │
│  <dest_dir>"               │
└───────────────────────────┘
```

#### ZIP 下载模式详解

```python
def _download_repo_zip(owner, repo, ref, dest_dir):
    # 1. 构造下载 URL
    zip_url = f"https://codeload.github.com/{owner}/{repo}/zip/{ref}"

    # 2. 下载 ZIP
    payload = _request(zip_url)

    # 3. 安全解压（防 Zip Slip 攻击）
    #    验证所有文件路径都在目标目录内
    _safe_extract_zip(zip_file, dest_dir)

    # 4. 返回解压后的根目录
    return os.path.join(dest_dir, top_level_dir)
```

**安全措施 `_safe_extract_zip`**：防止 Zip Slip 攻击（恶意 ZIP 文件中包含 `../` 路径），验证每个解压路径都在目标目录内。

#### Git 稀疏检出模式详解

```python
def _git_sparse_checkout(repo_url, ref, paths, dest_dir):
    # Step 1: 浅克隆（指定分支）
    git clone --filter=blob:none --depth 1 --sparse --single-branch --branch <ref> <url>

    # Step 2: 如果指定分支失败，尝试不带分支的克隆
    git clone --filter=blob:none --depth 1 --sparse --single-branch <url>

    # Step 3: 稀疏检出指定路径
    git -C <dir> sparse-checkout set <path1> <path2> ...

    # Step 4: 切换到目标引用
    git -C <dir> checkout <ref>
```

**为什么用稀疏检出**：只下载需要的 Skill 目录，而不是整个仓库，大幅减少网络和磁盘开销。

---

## 5. 安装方法的自动选择策略

```
method="auto" (默认)
    │
    ├── 尝试 ZIP 下载
    │   ├── 成功 → 使用下载结果
    │   └── 失败
    │       └── HTTP 401/403/404?
    │           ├── 是 → 回退到 Git sparse checkout
    │           │        ├── 尝试 HTTPS
    │           │        └── 失败 → 尝试 SSH
    │           └── 否 → 直接报错
    │
method="download"
    │   └── 仅 ZIP 下载，失败即报错
    │
method="git"
        └── 仅 Git sparse checkout
             ├── 尝试 HTTPS
             └── 失败 → 尝试 SSH
```

**选择逻辑解读**：
- 公开仓库：ZIP 下载最快（一次 HTTP 请求）
- 私有仓库：ZIP 下载可能因权限失败 → 自动回退到 Git（利用本地 git 凭证）
- HTTPS 失败 → SSH 回退：应对企业网络限制

---

## 6. 安全机制

| 安全措施 | 实现函数 | 防御目标 |
|----------|----------|----------|
| 路径遍历检查 | `_validate_relative_path` | 防止 `../` 路径逃逸 |
| Skill 名称校验 | `_validate_skill_name` | 防止路径注入 |
| SKILL.md 存在性检查 | `_validate_skill` | 确保安装的是合法 Skill |
| 目标目录存在性检查 | `_copy_skill` | 防止覆盖已有 Skill |
| Zip Slip 防护 | `_safe_extract_zip` | 防止恶意 ZIP 覆盖系统文件 |
| 临时目录清理 | `finally: shutil.rmtree()` | 确保无残留 |

---

## 7. 安装后的系统集成

### 7.1 Skill 发现与加载

Skill 安装到 `$CODEX_HOME/skills/<name>/` 后，Codex 的 Rust 侧加载器（`codex-rs/core-skills/src/loader.rs`）会自动发现它。

**扫描优先级**：

| 优先级 | 范围 | 路径 |
|--------|------|------|
| 1 | System | `$CODEX_HOME/skills/.system/` |
| 2 | Admin | `$HOME/.codex/skills/` 或 `/etc/codex/skills/` |
| 3 | User | `$CODEX_HOME/skills/` |
| 4 | Repo | `<project>/.agents/skills/` |
| 5 | Plugin | `$CODEX_HOME/plugins/<id>/skills/` |

**扫描限制**：
- 最大深度：6 层目录
- 每个根目录最多：2000 个目录

**加载条件**：目录中必须包含 `SKILL.md` 文件。

### 7.2 Context 注入

加载后，Skill 的元数据被注入到 LLM 的上下文中，但受严格的预算控制：

```
Context 预算 = min(context_window_size * 2%, 8000 字符)
```

**三级降级策略**：

```
Level 1: 完整渲染
  → 所有 Skill 的 name + description + path
  → 如果总大小 < 预算

Level 2: 截短描述
  → 保留所有 Skill，截短 description
  → 如果完整渲染超预算

Level 3: 丢弃 Skill
  → 超预算的 Skill 被移除
  → 保证不超 context 上限
```

### 7.3 MCP 依赖自动安装

某些 Skill 依赖 MCP 服务器（外部工具）。安装 Skill 后，Codex 会自动检测并提示安装缺失的依赖：

```
Skill 被激活/提及
      │
      ▼
collect_missing_mcp_dependencies()
  → 对比 Skill 声明的依赖与已安装的 MCP 服务器
      │
      ▼
should_install_mcp_dependencies()
  → 向用户展示缺失的依赖列表
  → 请求用户确认
      │
      ▼
用户确认 → 更新配置文件 → 启动 MCP 服务器 → OAuth 认证（如需）
用户拒绝 → 不安装，Skill 可能无法正常使用
```

### 7.4 Skill 触发方式

安装完成并重启 Codex 后，Skill 可以通过两种方式触发：

**显式调用**：
- 用户输入 `/skill-name` 或 `$skill-name`
- Codex 检测到 Skill 名称，主动加载完整 SKILL.md 内容

**隐式调用**（`allow_implicit_invocation: true` 时）：
- 基于用户输入的自然语言意图与 Skill description 匹配
- 通过 `detect_implicit_skill_invocation_for_command()` 实现

---

## 8. 典型使用场景

### 场景 1：浏览并安装官方 Skill

```
用户: "有什么 Skill 可以安装？"
      │
      ▼
Codex 激活 skill-installer
      │
      ▼
执行: scripts/list-skills.py
      │
      ▼
输出:
  Skills from openai/skills:
  1. code-review
  2. test-generator
  3. doc-writer (already installed)
  4. ...

用户: "安装 code-review"
      │
      ▼
执行: scripts/install-skill-from-github.py \
        --repo openai/skills \
        --path skills/.curated/code-review
      │
      ▼
输出: "Installed code-review to ~/.codex/skills/code-review"
      │
      ▼
提示: "Restart Codex to pick up new skills."
```

### 场景 2：从私有仓库安装

```
用户: "从我的私有仓库安装 custom-skill"
      │
      ▼
执行: scripts/install-skill-from-github.py \
        --repo myorg/internal-tools \
        --path skills/custom-skill \
        --ref develop
      │
      ▼
尝试 ZIP 下载 → 403 Forbidden（私有仓库）
      │
      ▼
自动回退 Git sparse checkout
  → 使用本地 git 凭证认证
  → HTTPS 失败 → SSH 回退
      │
      ▼
输出: "Installed custom-skill to ~/.codex/skills/custom-skill"
```

### 场景 3：从 URL 安装

```
用户: "安装 https://github.com/owner/repo/tree/main/my-skill"
      │
      ▼
执行: scripts/install-skill-from-github.py \
        --url https://github.com/owner/repo/tree/main/my-skill
      │
      ▼
自动解析 URL 为:
  owner=owner, repo=repo, ref=main, path=my-skill
      │
      ▼
下载 → 验证 → 复制到 ~/.codex/skills/my-skill
```

---

## 9. 错误处理

| 错误场景 | 处理方式 |
|----------|----------|
| GitHub API 不可用 | 捕获 HTTPError，输出错误信息 |
| 仓库/路径不存在 | HTTP 404 → 报错 "Skills path not found" |
| 私有仓库无权限 | 自动从 ZIP 回退到 Git，利用本地凭证 |
| 目标目录已存在 | 报错中止，防止覆盖 |
| SKILL.md 缺失 | 报错 "SKILL.md not found" |
| 路径遍历攻击 | 验证拒绝 |
| ZIP 解压攻击 | 安全检查拒绝 |
| Git 命令失败 | 捕获 stderr 输出 |

---

## 10. 架构总结

```
┌─────────────────────────────────────────────────────┐
│                    用户请求                          │
│         "安装一个 code-review skill"                 │
└───────────────────────┬─────────────────────────────┘
                        │
                        ▼
┌─────────────────────────────────────────────────────┐
│              Codex LLM 决策层                        │
│  SKILL.md 指令告诉 LLM 何时调用哪个脚本              │
│  决定调用 install-skill-from-github.py               │
└───────────────────────┬─────────────────────────────┘
                        │
                        ▼
┌─────────────────────────────────────────────────────┐
│            Python 脚本执行层                         │
│                                                      │
│  github_utils.py ← install-skill-from-github.py      │
│         │                                            │
│         ├── 解析参数                                  │
│         ├── 安全验证                                  │
│         ├── ZIP 下载 / Git sparse checkout            │
│         ├── 验证 SKILL.md                             │
│         └── 复制到 $CODEX_HOME/skills/                │
└───────────────────────┬─────────────────────────────┘
                        │
                        ▼
┌─────────────────────────────────────────────────────┐
│           Rust 运行时集成层                          │
│                                                      │
│  loader.rs → 扫描 skills/ 目录                       │
│  render.rs → 注入到 LLM context（预算控制）          │
│  mcp_skill_dependencies.rs → 安装 MCP 依赖           │
│  invocation_utils.rs → 显式/隐式触发                 │
└─────────────────────────────────────────────────────┘
```

**设计亮点**：
1. **零依赖**：Python 脚本只用标准库，无需 pip install
2. **渐进式**：列表常驻 context → SKILL.md 按需读取 → references 按需加载
3. **安全优先**：路径验证、Zip Slip 防护、目标目录不覆盖
4. **灵活获取**：ZIP 快速下载 + Git sparse checkout 回退 + HTTPS/SSH 双协议
5. **自动化依赖**：MCP 服务器依赖自动检测和安装

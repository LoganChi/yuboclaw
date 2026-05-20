# Feishu / Lark Integration

OpenClaw.NET integrates with Feishu (Lark) through the **External CLI connector system**. It wraps the official `@larksuite/cli` command-line tool rather than calling Feishu APIs directly. The integration is **disabled by default** and must be explicitly enabled.

## Architecture Overview

```
OpenClaw Agent
    |
    v
ExternalCliTool  (security, audit, approval)
    |
    v
lark-cli process  (@larksuite/cli)
    |
    v
Feishu Open Platform APIs
```

The official Lark CLI is a Go binary maintained by ByteDance's Larksuite team. It covers 11 business domains with 200+ commands and 19 built-in AI Agent Skills. OpenClaw only exposes a curated subset through its governed connector.

## Files

| File | Role |
|------|------|
| `src/OpenClaw.Core/ExternalCli/ExternalCliPresetCatalog.cs` | Lark preset definition — 5 CLI command templates (L235-L293) |
| `src/OpenClaw.Agent/Tools/ExternalCliTool.cs` | External CLI tool executor — unified entry point with security validation, parameter allowlists, approval flow, and audit logging |
| `src/OpenClaw.Gateway/Tools/SessionsSendTool.cs` | Cross-session message tool — usable in Feishu collaboration scenarios |
| `src/OpenClaw.Tests/ExternalCliTests.cs` | Tests — verifies "lark" preset exists in the preset catalog (L350) |
| `docs/EXTERNAL_CLI_CONNECTORS.md` | General External CLI connector documentation including Lark section (L267-L283) |

## Command Templates

The Lark preset defines 5 commands:

| Command | CLI Template | Read-only | Risk | Approval | Parameters |
|---------|-------------|-----------|------|----------|------------|
| `auth_status` | `auth status` | Yes | - | No | (none) |
| `docs_search` | `docs search {{query}} --output json` | Yes | - | No | `query` (required, max 500) |
| `docs_read` | `docs read {{document_id}} --output json` | Yes | - | No | `document_id` (required, SimpleNamePattern) |
| `sheets_read` | `sheets read {{sheet_id}} {{range}} --output json` | Yes | - | No | `sheet_id` (required), `range` (required, max 200) |
| `message_send` | `messages send --chat {{chat_id}} --text {{text}} --output json` | **No** | Medium | **Yes** | `chat_id` (required), `text` (required, max 4000) |

## Prerequisites

Install the official Lark CLI:

```bash
npm install -g @larksuite/cli
```

Verify installation:

```bash
lark-cli --version
```

The CLI requires authentication. By default it reads credentials from environment variables:

- `LARKSUITE_CLI_APP_ID`
- `LARKSUITE_CLI_APP_SECRET`
- `LARKSUITE_CLI_USER_ACCESS_TOKEN`
- `LARKSUITE_CLI_TENANT_ACCESS_TOKEN`

Alternatively, use `lark-cli auth login` for interactive login or build a custom binary with the [Credential extension](https://open.feishu.cn/document/mcp_open_tools/feishu-cli/embed-feishu-cli-in-agent) for advanced credential sources (Vault, database, config center).

## Configuration

Enable the External CLI feature and the Lark preset:

```json
{
  "OpenClaw": {
    "ExternalCli": {
      "Enabled": true,
      "Presets": ["lark"],
      "Connectors": {
        "lark": {
          "Enabled": true,
          "Executable": "lark-cli",
          "DefaultOutputFormat": "Json"
        }
      }
    }
  }
}
```

If your internal CLI uses different subcommands, keep the preset disabled and override `Executable` or command templates in config.

## Usage Example

```json
{
  "action": "execute",
  "connector": "lark",
  "command": "docs_search",
  "parameters": {
    "query": "project documentation"
  }
}
```

For mutating commands (e.g. `message_send`), the runtime enforces approval flow before execution.

## Security

- **Parameter validation**: All parameters have pattern matching and length limits
- **Risk scoring**: Read-only commands are low-risk; `message_send` is Medium and requires approval
- **Audit logging**: All operations are recorded
- **Default disabled**: `Enabled = false` — no side effects unless explicitly enabled
- **No shell passthrough**: Arguments are expanded directly into `ProcessStartInfo.ArgumentList`

## Official Lark CLI Extension Points

The official Lark CLI supports two extension mechanisms for embedding in custom agents:

### Credential Extension

Customize where the CLI reads AppID, AppSecret, and tokens from. Build a Go package implementing `credential.Provider`, then compile a wrapper binary:

```go
package main

import (
    "os"
    "github.com/larksuite/cli/cmd"
    _ "my-cli/mycred"  // custom credential provider
)

func main() {
    os.Exit(cmd.Execute())
}
```

### Transport Extension

Intercept every HTTP request the CLI makes for monitoring, logging, or header injection. Implement `transport.Interceptor`:

```go
func (i *tracingInterceptor) PreRoundTrip(req *http.Request) func(*http.Response, error) {
    start := time.Now()
    log.Printf("request: %s %s", req.Method, req.URL)
    return func(resp *http.Response, err error) {
        log.Printf("response: status=%d elapsed=%v", resp.StatusCode, time.Since(start))
    }
}
```

See the [official embedding guide](https://open.feishu.cn/document/mcp_open_tools/feishu-cli/embed-feishu-cli-in-agent) for full details.

## Limitations

1. **Subset of capabilities**: Only 5 of 200+ commands are exposed. Calendar, approvals, knowledge base, bitable, video conferencing, and other domains are not covered by the current preset.
2. **No webhook/event subscription**: The integration is one-directional (OpenClaw -> Feishu). There is no handler for Feishu-side events (incoming messages, approval status changes, etc.).
3. **No OAuth flow in OpenClaw**: Token management relies entirely on the CLI's own mechanisms.
4. **No version pinning**: The preset does not enforce a specific CLI version. Breaking subcommand changes in future CLI releases could silently break existing templates.
5. **Credential lifecycle**: Token provisioning and rotation must be handled externally. OpenClaw does not manage Feishu credentials.

## References

- [Lark CLI GitHub Repository](https://github.com/larksuite/cli)
- [Feishu CLI Installation Guide](https://open.feishu.cn/document/no_class/mcp-archive/feishu-cli-installation-guide)
- [Embedding Feishu CLI in Agent](https://open.feishu.cn/document/mcp_open_tools/feishu-cli/embed-feishu-cli-in-agent)
- [Feishu CLI Overview](https://open.feishu.cn/document/mcp_open_tools/feishu-cli-let-ai-actually-do-your-work-in-feishu)
- [@larksuite/openclaw-lark NPM Package](https://www.npmjs.com/package/@larksuite/openclaw-lark)

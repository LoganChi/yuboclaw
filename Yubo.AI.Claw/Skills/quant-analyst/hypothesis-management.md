# 假设与证据管理

投研系统不能只靠聊天记录承载记忆。研究假设是中长期资产，必须有结构化的记录和追踪。

## 假设结构

每个假设用 JSON 文件记录：

```json
{
  "id": "hypothesis-001",
  "title": "低估值 + 高 ROE 的 A 股有超额收益",
  "thesis": "市场对盈利质量的定价不充分，PE 分位低于 20% 且 ROE > 15% 的股票组合在长期跑赢大盘",
  "status": "exploring",
  "universe": ["A股主板", "PE<15", "ROE>15%"],
  "signal_definition": "买入 PE 分位<20% 且 ROE>15% 的股票，等权持仓",
  "data_sources": ["tushare"],
  "skills_used": ["strategy-generate", "backtest-diagnose"],
  "linked_runs": ["run_20260101_abc123"],
  "invalidation_notes": "如果 IC 持续 < 0.02 或最大回撤 > 30% 则失效",
  "created_at": "2026-01-01",
  "updated_at": "2026-01-01"
}
```

## 状态机

```
exploring → testing → validated / rejected → monitoring
```

| 状态 | 含义 |
|------|------|
| `exploring` | 初步调研阶段，收集数据和文献 |
| `testing` | 已生成策略并开始回测验证 |
| `validated` | 回测通过 hard gates，证据充分 |
| `rejected` | 回测失败或假设被证伪 |
| `monitoring` | 策略已验证，持续跟踪实盘表现 |

## 完成审计清单

判定目标完成时，必须逐项检查：

- [ ] 每个 required criterion 是否有证据？
- [ ] 证据是否来自工具、文件、artifact（而非 AI 口述）？
- [ ] 是否有 run_id / artifact_path 可追溯？
- [ ] 结论是否超出证据范围？
- [ ] 是否标注了 caveats（免责和限制说明）？

## 文件约定

- 假设文件存放在 `run_dir/hypotheses/` 目录下
- 文件名格式：`hypothesis-{id}.json`
- 文件系统即数据库，不需要额外的注册表服务
- AI 通过 `write_file` 和 `read_file` 工具管理假设文件

## 实践原则

1. **假设先行**：先注册假设，再开始研究。避免"先跑数据再编故事"。
2. **证伪优先**：每个假设必须有明确的失效条件（invalidation_notes）。
3. **证据绑定**：每次回测结果必须绑定到具体假设，不能漂浮在上下文里。
4. **避免重复**：新建假设前先检查已有假设，避免重复研究同一个想法。
5. **状态及时更新**：回测完成后立即更新假设状态，不能留在 exploring。

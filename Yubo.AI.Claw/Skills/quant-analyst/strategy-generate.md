# 策略生成

## 核心原则

AI 只生成两个文件，不写完整回测系统：

- `config.json`：标的、时间、数据源、初始资金、手续费
- `signal_engine.py`：满足固定接口的信号引擎

回测由固定引擎执行，AI 不掌控回测逻辑。这样做是为了防止：
- 偷看未来数据
- 忘记手续费、滑点、T+1、涨跌停
- 信号和价格索引错位
- 直接用收盘价当日成交
- 生成不可复现的脚本

## 工作流

```
1. 需求解析：从用户描述中提取标的代码、时间范围、策略逻辑
2. 策略设计：思考 5 个设计问题（见总纲）
3. 编码：写 config.json → 写 signal_engine.py
4. 语法检查：python -c "import ast; ast.parse(...)"
5. 回测：调用回测工具执行
6. 评估：读 metrics.csv，按 hard gates 判断
7. 迭代：不合格 → 修改 → 重跑
```

**先写 config.json，再写代码。**

## SignalEngine 接口规范

```python
import numpy as np
import pandas as pd
from typing import Dict


class SignalEngine:
    def generate(self, data_map: Dict[str, pd.DataFrame]) -> Dict[str, pd.Series]:
        """
        Args:
            data_map: code -> DataFrame
                columns: open, high, low, close, volume, DatetimeIndex
                如果 config.json 指定了 extra_fields，还会包含 pe, pb, roe 等列
        Returns:
            code -> signal Series, 值范围 [-1.0, 1.0]
            1.0 = 满仓多头
            0.5 = 半仓
            0.0 = 空仓
            -1.0 = 满仓空头
            组合策略：选中的 N 只股票各 1/N 权重
        """
```

### 硬性约束

- signal Series 的 index 必须与输入 DataFrame 的 index 完全对齐
- 包含所有需要的 import（numpy, pandas, typing 等）
- 不硬编码日期或股票代码（从 config.json 读取）
- 不包含 `if __name__ == "__main__"` 块
- 纯 pandas / numpy 实现，不使用外部信号库
- 输出纯 Python 代码，不是 Markdown 代码块

## config.json 格式

```json
{
  "source": "auto",
  "codes": ["000001.SZ"],
  "start_date": "2016-01-01",
  "end_date": "2026-01-01",
  "interval": "1D",
  "initial_cash": 1000000,
  "commission": 0.001,
  "extra_fields": null,
  "fundamental_fields": null,
  "optimizer": null,
  "optimizer_params": {},
  "engine": "daily",
  "validation": null
}
```

### 字段说明

| 字段 | 说明 |
|------|------|
| `source` | `"auto"`（推荐，按代码格式自动路由）/ `"tushare"` / `"yfinance"` / `"okx"` / `"akshare"` |
| `codes` | 标的代码列表。支持混合市场，auto 自动路由 |
| `start_date` / `end_date` | 回测时间范围。未指定时默认从今天回溯 10 年 |
| `interval` | K 线周期，默认 `"1D"`。支持 `"1m"` / `"5m"` / `"15m"` / `"30m"` / `"1H"` / `"4H"` / `"1D"` |
| `initial_cash` | 初始资金，默认 1,000,000 |
| `commission` | 手续费率，默认 0.001（0.1%） |
| `extra_fields` | A 股扩展字段：`["pe", "pb", "roe"]` 等。其他市场为 null |
| `fundamental_fields` | A 股财报字段：`{"income": ["total_revenue"], "fina_indicator": ["roe"]}` |
| `optimizer` | 优化器：`"equal_volatility"` / `"risk_parity"` / `"mean_variance"` / null |
| `validation` | 统计验证：`{"monte_carlo": {"n_simulations": 1000}, "walk_forward": {"n_windows": 5}}` |

## 标的代码规范

| 市场 | 格式 | 示例 | source |
|------|------|------|--------|
| A 股 | 6 位数字 + `.SZ`/`.SH` | `000001.SZ`, `600519.SH` | tushare |
| 美股 | 大写字母 + `.US` | `AAPL.US` | yfinance |
| 港股 | 数字 + `.HK` | `700.HK` | yfinance |
| 加密货币 | `XXX-USDT`（连字符） | `BTC-USDT` | okx |

A 股代码后缀规则：`600/601/603` 开头 → `.SH`，其他 → `.SZ`

## 质量自查清单

写完 signal_engine.py 后逐项检查：

- [ ] 所有 import 都已包含
- [ ] 没有未定义变量
- [ ] 信号逻辑与策略描述一致
- [ ] 边界处理：空数据或 lookback 窗口不足时 fillna(0) 或跳过
- [ ] 组合策略：选中的 N 只各 1/N 权重，未选中的为 0
- [ ] 信号值在 [-1.0, 1.0] 范围内

## Hard Gates（任何一项失败即不合格）

1. `metrics.csv` 存在且非空
2. `equity.csv` 存在且非空
3. `exit_code == 0`（回测正常退出）
4. equity 列无 NaN
5. `trade_count > 0`（零交易 = 信号 bug）

## 迭代修复规则

- 一次只改一个问题
- 改完立刻重跑回测
- 最多 3 轮修复
- action_items 格式：`"将 X 从 A 改为 B"`，必须具体到参数值、文件名、函数名
- 至少提供 2 条改进建议

### 常见问题与修复

| 问题 | 原因 | 修复 |
|------|------|------|
| 零交易 | 条件过严 | 放宽入场/出场条件 |
| 首笔交易过晚（> 2 年） | lookback 过长或 dropna 过激 | 缩短窗口或减少 dropna |
| 资金利用率 < 50% | 持仓逻辑错误 | 检查仓位分配 |
| 尾部未平仓 | 缺少强制平仓逻辑 | 在回测末尾添加清仓逻辑 |

## 跨市场策略

当 config.json 包含不同市场的标的（如 `["000001.SZ", "BTC-USDT"]`）：
- `source` 设为 `"auto"`
- 使用波动率调整权重，避免高波动资产（crypto）主导风险预算
- A 股有 T+1 和涨跌停限制，crypto 没有

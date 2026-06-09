"""
因子 IC/IR 分析工具
==================

对因子值和未来收益率进行横截面分析，输出 IC/IR 指标和分层回测结果。

用法:
    python factor_analyzer.py --factor factor.csv --return return.csv --output ./output

输入文件格式 (wide panel):
    factor.csv:  index=date, columns=code, values=因子值
    return.csv:  index=date, columns=code, values=forward return (T+1 收益率)

输出文件:
    output/ic_series.csv   — 每日 IC 时序
    output/ic_summary.json — IC 均值/标准差/IR/IC>0 比例
    output/group_equity.csv — 分组累计净值
"""

import argparse
import json
import os
from pathlib import Path

import numpy as np
import pandas as pd


def compute_ic_series(factor_df: pd.DataFrame, return_df: pd.DataFrame) -> pd.Series:
    """
    计算每日横截面 IC（Spearman 秩相关）。

    对齐两个 DataFrame 的 index 和 columns，逐行计算因子值排名与收益率排名的相关系数。
    """
    common_idx = factor_df.index.intersection(return_df.index)
    common_cols = factor_df.columns.intersection(return_df.columns)

    if len(common_idx) == 0 or len(common_cols) == 0:
        raise ValueError("因子和收益率数据无交集。请检查 index 和 columns 是否对齐。")

    f = factor_df.loc[common_idx, common_cols]
    r = return_df.loc[common_idx, common_cols]

    ic_list = []
    dates = []

    for date in common_idx:
        fv = f.loc[date].dropna()
        rv = r.loc[date].dropna()

        valid = fv.index.intersection(rv.index)
        if len(valid) < 5:
            continue

        fv_valid = fv.loc[valid]
        rv_valid = rv.loc[valid]

        # Spearman 秩相关 = Pearson(排名)
        ic = fv_valid.rank().corr(rv_valid.rank())
        if np.isnan(ic):
            continue

        ic_list.append(ic)
        dates.append(date)

    return pd.Series(ic_list, index=dates, name="IC")


def compute_group_equity(
    factor_df: pd.DataFrame,
    return_df: pd.DataFrame,
    n_groups: int = 5,
) -> pd.DataFrame:
    """
    分层回测：每个交易日按因子值排序分为 n_groups 组，组内等权持仓。

    Returns:
        DataFrame: columns = Group_1 .. Group_N, index = date, values = 累计净值
    """
    common_idx = factor_df.index.intersection(return_df.index)
    common_cols = factor_df.columns.intersection(return_df.columns)

    f = factor_df.loc[common_idx, common_cols]
    r = return_df.loc[common_idx, common_cols]

    group_returns = {f"Group_{i+1}": [] for i in range(n_groups)}
    dates = []

    for date in common_idx:
        fv = f.loc[date].dropna()
        rv = r.loc[date].dropna()
        valid = fv.index.intersection(rv.index)

        if len(valid) < n_groups:
            continue

        fv_valid = fv.loc[valid]
        rv_valid = rv.loc[valid]

        # 按因子值排序，从小到大分组
        ranked = fv_valid.rank(method="first")
        group_size = len(valid) // n_groups

        for g in range(n_groups):
            start = g * group_size
            end = start + group_size if g < n_groups - 1 else len(valid)
            members = ranked[(ranked > start) & (ranked <= end)].index
            if len(members) > 0:
                group_ret = rv_valid.loc[members].mean()
            else:
                group_ret = 0.0
            group_returns[f"Group_{g+1}"].append(group_ret)

        dates.append(date)

    result = pd.DataFrame(group_returns, index=dates)
    # 累计净值
    result = (1 + result).cumprod()
    return result


def compute_ic_summary(ic_series: pd.Series) -> dict:
    """计算 IC 汇总指标。"""
    if len(ic_series) == 0:
        return {
            "ic_mean": None,
            "ic_std": None,
            "ir": None,
            "ic_positive_ratio": None,
            "n_periods": 0,
        }

    ic_mean = ic_series.mean()
    ic_std = ic_series.std()
    ir = ic_mean / ic_std if ic_std > 0 else 0.0

    return {
        "ic_mean": round(float(ic_mean), 6),
        "ic_std": round(float(ic_std), 6),
        "ir": round(float(ir), 4),
        "ic_positive_ratio": round(float((ic_series > 0).mean()), 4),
        "n_periods": len(ic_series),
    }


def run_analysis(factor_path: str, return_path: str, output_dir: str, n_groups: int = 5):
    """执行完整的因子分析。"""
    if not os.path.exists(factor_path):
        raise FileNotFoundError(f"因子文件不存在: {factor_path}")
    if not os.path.exists(return_path):
        raise FileNotFoundError(f"收益率文件不存在: {return_path}")
    if n_groups < 2:
        raise ValueError(f"分组数量必须 >= 2，当前: {n_groups}")

    factor_df = pd.read_csv(factor_path, index_col=0, parse_dates=True)
    return_df = pd.read_csv(return_path, index_col=0, parse_dates=True)

    if factor_df.empty:
        raise ValueError("因子数据为空")
    if return_df.empty:
        raise ValueError("收益率数据为空")
    if factor_df.shape[1] < 5:
        raise ValueError(f"标的数量过少 ({factor_df.shape[1]})，至少需要 5 只")
    if factor_df.shape[1] != return_df.shape[1]:
        print(f"警告: 因子列数 ({factor_df.shape[1]}) 与收益率列数 ({return_df.shape[1]}) 不一致")

    print(f"因子数据: {factor_df.shape[0]} 日 × {factor_df.shape[1]} 标的")
    print(f"收益率数据: {return_df.shape[0]} 日 × {return_df.shape[1]} 标的")

    # IC 分析
    ic_series = compute_ic_series(factor_df, return_df)
    ic_summary = compute_ic_summary(ic_series)

    print(f"\n=== IC 分析结果 ===")
    print(f"IC 均值: {ic_summary['ic_mean']}")
    print(f"IC 标准差: {ic_summary['ic_std']}")
    print(f"IR: {ic_summary['ir']}")
    print(f"IC > 0 比例: {ic_summary['ic_positive_ratio']}")
    print(f"有效期数: {ic_summary['n_periods']}")

    # 分层回测
    group_equity = compute_group_equity(factor_df, return_df, n_groups)

    if not group_equity.empty:
        long_short_spread = (
            group_equity[f"Group_{n_groups}"].iloc[-1]
            - group_equity["Group_1"].iloc[-1]
        )
        print(f"\n=== 分层回测 ({n_groups} 组) ===")
        for col in group_equity.columns:
            print(f"  {col}: 最终净值 {group_equity[col].iloc[-1]:.4f}")
        print(f"  多空价差 (G{n_groups} - G1): {long_short_spread:.4f}")

    # 写文件
    out = Path(output_dir)
    out.mkdir(parents=True, exist_ok=True)

    ic_series.to_csv(out / "ic_series.csv", header=["IC"])

    with open(out / "ic_summary.json", "w", encoding="utf-8") as f:
        json.dump(ic_summary, f, indent=2, ensure_ascii=False)

    if not group_equity.empty:
        group_equity.to_csv(out / "group_equity.csv")

    print(f"\n输出写入: {out.resolve()}")


def main():
    parser = argparse.ArgumentParser(description="因子 IC/IR 分析工具")
    parser.add_argument("--factor", required=True, help="因子值 CSV 路径 (index=date, columns=code)")
    parser.add_argument("--return", required=True, help="收益率 CSV 路径 (index=date, columns=code)")
    parser.add_argument("--output", default="./factor_output", help="输出目录 (默认 ./factor_output)")
    parser.add_argument("--n-groups", type=int, default=5, help="分组数量 (默认 5)")
    args = parser.parse_args()

    run_analysis(args.factor, getattr(args, "return"), args.output, args.n_groups)


if __name__ == "__main__":
    main()

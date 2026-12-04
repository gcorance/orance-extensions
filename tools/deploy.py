#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把 dist/*.dtx 部署到 Duotab 安装目录的 extensions\\。

目标目录来源（按优先级）：
    1. 命令行 --to "D:\\Duotab\\extensions"（可重复，支持多处同时部署）
    2. 环境变量 DUOTAB_EXT_DIRS（多个用 ; 分隔）
    3. 环境变量 DUOTAB_DIR 下的 extensions\\

用法：
    python tools/deploy.py
    python tools/deploy.py --to "D:\\Duotab\\extensions"
    python tools/deploy.py --to "D:\\Duotab\\extensions" --to "E:\\Sync\\Duotab\\extensions" --only QuickSelect.dtx
"""
import os
import shutil
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
DIST = os.path.join(ROOT, "dist")


def targets():
    out = []
    argv = sys.argv[1:]
    for i, a in enumerate(argv):
        if a == "--to" and i + 1 < len(argv):
            out.append(argv[i + 1])
    if not out and os.environ.get("DUOTAB_EXT_DIRS"):
        out = [p for p in os.environ["DUOTAB_EXT_DIRS"].split(";") if p.strip()]
    if not out and os.environ.get("DUOTAB_DIR"):
        out = [os.path.join(os.environ["DUOTAB_DIR"], "extensions")]
    return out


def main():
    dsts = targets()
    if not dsts:
        print("没有目标目录：请用 --to 指定，或设置 DUOTAB_DIR / DUOTAB_EXT_DIRS")
        return 2
    only = []
    argv = sys.argv[1:]
    for i, a in enumerate(argv):
        if a == "--only" and i + 1 < len(argv):
            only.append(argv[i + 1])
    files = [f for f in sorted(os.listdir(DIST))
             if f.lower().endswith(".dtx") and (not only or f in only)]
    if not files:
        print("dist/ 里没有可部署的 .dtx")
        return 1
    for d in dsts:
        os.makedirs(d, exist_ok=True)
    for f in files:
        src = os.path.join(DIST, f)
        done = 0
        for d in dsts:
            try:
                shutil.copy2(src, os.path.join(d, f))
                done += 1
            except Exception as e:
                print(f"  失败 {d}: {e}")
        print(f"{f:22} -> {done}/{len(dsts)} 处")
    print(f"\n部署 {len(files)} 个 .dtx 到 {len(dsts)} 个目录")
    return 0


if __name__ == "__main__":
    sys.exit(main())

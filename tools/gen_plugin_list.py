#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""生成 docs/插件清单.md（数据源 tools/plugins.json + dist/manifest.json）。"""
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)


def clean(s, n=60):
    s = (s or "").replace("\n", " ").replace("|", "\\|").strip()
    s = s.replace("`", "").replace("**", "")
    s = re.sub(r"^(?:[-*+]\s+|\d+\.\s+)", "", s)
    return s if len(s) <= n else s[:n].rstrip() + "…"


def main():
    plugins = json.load(open(os.path.join(HERE, "plugins.json"), encoding="utf-8"))
    manifests = os.path.join(ROOT, "dist", "manifest.json")
    pkgs = {}
    if os.path.exists(manifests):
        pkgs = {p["dtx"]: p for p in json.load(open(manifests, encoding="utf-8"))["packages"]}

    rows = []
    for i, (proj, info) in enumerate(sorted(plugins.items(), key=lambda kv: kv[1]["dtx"]), 1):
        dtx = info["dtx"]
        if not dtx:
            continue
        p = pkgs.get(dtx, {})
        asm = p.get("assembly") or info["assembly"]
        ver = p.get("assemblyVersion") or "-"
        size = f"{p.get('dllSize', 0) / 1024:.0f} KB" if p else "-"
        cmds = "、".join(f"`{c}`" for c in info["commands"][:3]) or "见设置页"
        rows.append(f"| {i} | {info['displayName']} | [`src/{proj}/`](../src/{proj}/) | `{dtx}` | "
                    f"`{asm}` @ {ver} | {size} | {cmds} | {clean(info['summary'])} |")

    doc = """# 插件清单

> 自动生成：`python tools/gen_plugin_list.py`（数据源 `tools/plugins.json` + `dist/manifest.json`）。
> 程序集版本取自 `dist/` 里 .dtx 解密后的实际值；「固定命令」是源码里可静态识别的命令名，
> 其余快捷命令在插件设置页里配置。

共 **{n}** 个插件，源码在 `src/`，打包产物在 `dist/`。

| # | 插件 | 源码工程 | 打包产物 | 程序集 @ 版本 | 大小 | 固定命令 | 说明 |
|---:|---|---|---|---|---:|---|---|
{rows}

## 未收入本仓库的 .dtx

| .dtx | 说明 |
|---|---|
| `MSteelBatchPlot.dtx` | 第三方商业插件（M-BatchPlot V20260808A），只有二进制、无源码；部署目录里保留原文件，本仓库的 `MBatchPlotExt` 是另写的实现，不是它。 |
| `DocumentTabs.dtx`、`DrawingComments.dtx` | 来自 XTab / 独立扩展商店那条线（宿主本体反编译重建版及其商店包），不属于本仓库的 .dtx 插件开发范围。 |
| `DtxContextMenu.dtx`、`DynamicRuler.dtx`、`EditBlockText.dtx`、`EditUntitledBlock.dtx`、`OpenReadOnlyFile.dtx` | XTab 测试包里的第三方商店扩展，无源码。 |

## 其他

- `src/legacy/Duotab.CommonTools/` 是旧版 `orancetools2026.lsp` 的「42 项常用功能 C# 化」尝试：
  从未打包、从未部署，且依赖已不存在的 `Entity.MoveEntities` 等 API，编译不过，仅作源码归档。
- `InputControl`、`Miaochuan` 来自独立商店（`orance.store / XTab`）那条线，TargetFramework 为 net472；
  其余插件为 net48。两者都能被 Duotab 直接加载。
""".format(n=len(rows), rows="\n".join(rows))

    out = os.path.join(ROOT, "docs", "插件清单.md")
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write(doc)
    print(f"写出 {out}（{len(rows)} 个插件）")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()

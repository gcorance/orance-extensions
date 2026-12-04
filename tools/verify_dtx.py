#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""校验 dist/ 里的 .dtx 与 tools/plugins.json 的映射是否一致，并可写出 manifest。

检查项：
  1. plugins.json 里每个 dtx 都存在，且 dist/ 里没有多余文件；
  2. 每个 .dtx 解密后是合法 PE，程序集名 == plugins.json 的 assembly；
  3. 记录 dtx / 内部 DLL 的 sha256 与大小（可写入 dist/manifest.json，作为发布指纹）。

用法：
    python tools/verify_dtx.py            # 只校验
    python tools/verify_dtx.py --write    # 校验并刷新 dist/manifest.json + dist/SHA256SUMS.txt
"""
import hashlib
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
DIST = os.path.join(ROOT, "dist")
sys.path.insert(0, HERE)
from pack_dtx import assembly_info, is_pe, KEYLEN  # noqa: E402


def load_plugins():
    with open(os.path.join(HERE, "plugins.json"), encoding="utf-8") as f:
        return json.load(f)


def inspect(path):
    with open(path, "rb") as f:
        blob = f.read()
    dec = bytes(b ^ blob[:KEYLEN][i % KEYLEN] for i, b in enumerate(blob[KEYLEN:]))
    tmp = os.path.join(os.environ.get("TEMP", "."), "_verify_" + os.path.basename(path) + ".dll")
    with open(tmp, "wb") as f:
        f.write(dec)
    name, ver = assembly_info(tmp)
    os.remove(tmp)
    return {
        "dtx": os.path.basename(path),
        "dtxSize": len(blob),
        "dtxSha256": hashlib.sha256(blob).hexdigest(),
        "dllSize": len(dec),
        "dllSha256": hashlib.sha256(dec).hexdigest(),
        "assembly": name,
        "assemblyVersion": ver,
        "pe": is_pe(dec),
    }


def main():
    plugins = load_plugins()
    write = "--write" in sys.argv
    errors = []
    entries = []
    expected = {}
    for proj, info in plugins.items():
        if info.get("dtx"):
            expected[info["dtx"]] = proj
    present = {f for f in os.listdir(DIST) if f.lower().endswith(".dtx")}

    for dtx, proj in sorted(expected.items()):
        path = os.path.join(DIST, dtx)
        if dtx not in present:
            errors.append(f"缺少 {dtx}（工程 {proj}）")
            continue
        got = inspect(path)
        want_asm = plugins[proj]["assembly"]
        if not got["pe"]:
            errors.append(f"{dtx}: 解密后不是 PE")
        if got["assembly"] and got["assembly"] != want_asm:
            errors.append(f"{dtx}: 内部程序集 {got['assembly']} != 期望 {want_asm}")
        got["project"] = proj
        entries.append(got)
        print(f"{dtx:22} {got['dllSize']:>7} B  {got['assembly']:22} "
              f"v{got['assemblyVersion']:<10} {'OK' if got['pe'] else 'BAD'}")

    for extra in sorted(present - set(expected)):
        errors.append(f"dist/ 里有多余文件 {extra}（plugins.json 未登记）")

    if write:
        with open(os.path.join(DIST, "manifest.json"), "w", encoding="utf-8") as f:
            json.dump({"packages": entries}, f, ensure_ascii=False, indent=2)
            f.write("\n")
        with open(os.path.join(DIST, "SHA256SUMS.txt"), "w", encoding="utf-8", newline="\n") as f:
            for e in entries:
                f.write(f"{e['dtxSha256']}  {e['dtx']}\n")
        print(f"\n已写出 dist/manifest.json（{len(entries)} 项）与 dist/SHA256SUMS.txt")

    if errors:
        print("\n问题：")
        for e in errors:
            print("  - " + e)
        return 1
    print(f"\n全部 {len(entries)} 个 .dtx 校验通过")
    return 0


if __name__ == "__main__":
    sys.exit(main())

#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""构建 + 打包 + 校验：把有源码的插件打成 dist/*.dtx。

用法：
    python tools/pack_all.py                 # 全部：build → pack → 校验
    python tools/pack_all.py --no-build      # 直接用现有 bin/Release/*.dll 打包
    python tools/pack_all.py QuickSelectExt  # 只处理指定工程
    python tools/pack_all.py --deploy        # 打包后顺便部署（等价于再跑 tools/deploy.py）

映射关系见 tools/plugins.json（project → dtx 文件名 / 程序集名）。
"""
import json
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
DIST = os.path.join(ROOT, "dist")
sys.path.insert(0, HERE)
from pack_dtx import pack  # noqa: E402

CONFIG = "Release"


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    no_build = "--no-build" in sys.argv
    plugins = json.load(open(os.path.join(HERE, "plugins.json"), encoding="utf-8"))
    names = args or [k for k, v in plugins.items() if v.get("dtx")]
    os.makedirs(DIST, exist_ok=True)

    ok, failed = 0, []
    for name in names:
        info = plugins.get(name)
        if not info or not info.get("dtx"):
            print(f"SKIP {name}: plugins.json 里没有映射")
            continue
        proj_dir = os.path.join(ROOT, "src", name)
        dll = os.path.join(proj_dir, "bin", CONFIG, info["assembly"] + ".dll")
        if not no_build:
            r = subprocess.run(
                ["dotnet", "build", os.path.join(proj_dir, name + ".csproj"), "-c", CONFIG, "-v:q", "-nologo"],
                capture_output=True, text=True, encoding="utf-8", errors="replace",
            )
            if r.returncode != 0:
                print(f"FAIL {name}: 构建失败")
                failed.append(name)
                continue
        if not os.path.exists(dll):
            print(f"FAIL {name}: 找不到 {dll}")
            failed.append(name)
            continue
        dtx = os.path.join(DIST, info["dtx"])
        pack(dll, dtx)
        ok += 1

    print(f"\n打包 {ok} 个；失败 {len(failed)} 个" + (f"：{', '.join(failed)}" if failed else ""))
    if ok and not failed:
        rc = subprocess.run([sys.executable, os.path.join(HERE, "verify_dtx.py"), "--write"]).returncode
        if "--deploy" in sys.argv:
            rc = subprocess.run([sys.executable, os.path.join(HERE, "deploy.py")]).returncode or rc
        return rc
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())

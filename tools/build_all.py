#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""逐个构建 src/ 下的插件工程（不含 legacy/、_template/），汇总通过/失败。

用法：
    python tools/build_all.py                # Release
    python tools/build_all.py --debug        # Debug
    python tools/build_all.py QuickSelectExt # 只构建指定工程
"""
import json
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
CONFIG = "Debug" if "--debug" in sys.argv else "Release"


def load_plugins():
    with open(os.path.join(HERE, "plugins.json"), encoding="utf-8") as f:
        return json.load(f)


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    plugins = load_plugins()
    names = args or list(plugins)
    failed = []
    for name in names:
        proj = os.path.join(ROOT, "src", name, name + ".csproj")
        if not os.path.exists(proj):
            print(f"SKIP {name}: 找不到 {proj}")
            continue
        r = subprocess.run(
            ["dotnet", "build", proj, "-c", CONFIG, "-v:q", "-nologo"],
            capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
        if r.returncode == 0:
            print(f"OK   {name}")
        else:
            print(f"FAIL {name}")
            errs = [l for l in (r.stdout + r.stderr).splitlines() if ": error " in l]
            for l in errs[:5]:
                print("     " + l.strip())
            failed.append(name)
    if failed:
        print(f"\n失败 {len(failed)}/{len(names)}：{', '.join(failed)}")
        return 1
    print(f"\n{len(names)} 个工程全部构建通过（{CONFIG}）")
    return 0


if __name__ == "__main__":
    sys.exit(main())

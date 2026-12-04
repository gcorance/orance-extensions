#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Duotab 扩展 .dtx 打包 / 解包 / 查看。

.dtx 格式（逆向自 Duotab 4.1.9801.18812 的 DExtensions.LoadDTFromFile）：
    前 16 字节 = 每次打包随机生成的 XOR 密钥
    其后       = 托管 DLL 的每个字节与密钥循环异或得到的密文

用法：
    python tools/pack_dtx.py pack   bin/Release/XxxExt.dll  Xxx.dtx
    python tools/pack_dtx.py unpack Xxx.dtx                 Xxx.dll
    python tools/pack_dtx.py info   Xxx.dtx

说明：同样的 DLL 每次 pack 出来的 .dtx 字节都不同（密钥随机），但解包后逐字节相同。
"""
import hashlib
import os
import subprocess
import sys

KEYLEN = 16


def pack(dll_path, dtx_path):
    key = os.urandom(KEYLEN)
    with open(dll_path, "rb") as f:
        data = f.read()
    enc = bytes(b ^ key[i % KEYLEN] for i, b in enumerate(data))
    with open(dtx_path, "wb") as f:
        f.write(key + enc)
    print(f"OK  {dtx_path}  ({os.path.getsize(dtx_path)} bytes)")


def unpack(dtx_path, dll_path):
    with open(dtx_path, "rb") as f:
        blob = f.read()
    if len(blob) <= KEYLEN:
        raise SystemExit(f"{dtx_path}: 文件太短，不是合法 .dtx")
    key, body = blob[:KEYLEN], blob[KEYLEN:]
    dec = bytes(b ^ key[i % KEYLEN] for i, b in enumerate(body))
    with open(dll_path, "wb") as f:
        f.write(dec)
    print(f"OK  {dll_path}  ({len(dec)} bytes)")
    return dec


def is_pe(data):
    if len(data) < 0x40 or data[:2] != b"MZ":
        return False
    off = int.from_bytes(data[0x3C:0x40], "little")
    return data[off:off + 4] == b"PE\0\0"


def assembly_info(dll_path):
    """用 .NET 反射读程序集名/版本（仅 Windows 可用，失败返回空）。"""
    ps = (
        "$a=[System.Reflection.AssemblyName]::GetAssemblyName('%s');"
        "Write-Output ($a.Name + '|' + $a.Version)"
    ) % dll_path.replace("'", "''")
    try:
        out = subprocess.run(
            ["powershell", "-NoProfile", "-NonInteractive", "-Command", ps],
            capture_output=True, text=True, timeout=60,
        )
        if out.returncode == 0 and "|" in out.stdout:
            name, ver = out.stdout.strip().split("|", 1)
            return name.strip(), ver.strip()
    except Exception:
        pass
    return "", ""


def info(dtx_path):
    with open(dtx_path, "rb") as f:
        blob = f.read()
    key, body = blob[:KEYLEN], blob[KEYLEN:]
    dec = bytes(b ^ key[i % KEYLEN] for i, b in enumerate(body))
    h = hashlib.sha256(dec).hexdigest()
    tmp = os.path.join(os.environ.get("TEMP", "."), "_dtx_info.dll")
    with open(tmp, "wb") as f:
        f.write(dec)
    name, ver = assembly_info(tmp)
    os.remove(tmp)
    ok = is_pe(dec)
    print(f"{os.path.basename(dtx_path)}")
    print(f"  dtx 大小     : {len(blob)} bytes")
    print(f"  内部 DLL     : {len(dec)} bytes, PE={'OK' if ok else 'BAD'}")
    print(f"  程序集       : {name}  版本 {ver}")
    print(f"  DLL sha256   : {h}")
    print(f"  dtx sha256   : {hashlib.sha256(blob).hexdigest()}")
    return ok and bool(name)


def main():
    args = sys.argv[1:]
    if len(args) >= 3 and args[0] in ("pack", "unpack"):
        pack(args[1], args[2]) if args[0] == "pack" else unpack(args[1], args[2])
    elif len(args) >= 2 and args[0] == "info":
        bad = 0
        for d in args[1:]:
            if not info(d):
                bad += 1
        return 1 if bad else 0
    elif len(args) >= 2:
        pack(args[0], args[1])
    else:
        print(__doc__)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())

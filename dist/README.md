# dist —— 打包后的 .dtx

这里放**已发布**的扩展包。每个 `.dtx` 都是「16 字节随机 XOR 密钥 + 循环异或的托管 DLL」，
放进 Duotab 安装目录的 `extensions\` 即可加载。

## 内容

| 文件 | 说明 |
|---|---|
| `*.dtx` | 31 个插件包 |
| `manifest.json` | 每个包的程序集名、程序集版本、内部 DLL / dtx 的 sha256、大小 |
| `SHA256SUMS.txt` | 与 `manifest.json` 对应的 `sha256sum` 清单 |

来源：30 个取自 Duotab `extensions\`（2026-12-01 / 12-04 部署批次），
`InputControl.dtx` 取自独立商店目录（本机工作区的 `dist\orance.store_独立版\extensions`）。
逐个解密验证过程序集身份，见 `docs/插件清单.md`。

## 校验

```bash
python tools/verify_dtx.py          # 结构 + 程序集身份
python tools/verify_dtx.py --write  # 并刷新 manifest.json / SHA256SUMS.txt
sha256sum -c SHA256SUMS.txt         # 纯文件完整性
```

## 注意

- **不要手改这些文件**，也不要用文本编辑器打开另存：密钥头一坏，Duotab 就报「不是有效的扩展」。
- `.dtx` 的哈希只在「这份文件」意义上有效；重新打包同一个 DLL 会得到完全不同的字节。
  要比版本请比 `manifest.json` 里的 `dllSha256`，或用 `python tools/pack_dtx.py info <dtx>`。
- 这些是历史发布包，不保证能用当前 `src/` 源码逐字节重建（编译器版本与源码微调都会变）。
  要发新版本，用 `python tools/pack_all.py` 覆盖本目录并刷新清单。

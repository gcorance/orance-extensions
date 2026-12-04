# Duotab .dtx 扩展合集

AutoCAD **Duotab 4.1.9801.18812** 的托管扩展（`.dtx`）源码、打包产物与开发约定的合集。

Duotab 的扩展是「加密后的托管 DLL」：编译 `net48 + WPF` 类库 → 实现 `IDTExtension` →
用 16 字节随机密钥做循环 XOR 打包成 `.dtx` → 丢进 Duotab 安装目录的 `extensions\`。
本仓库把那套流程、31 个插件的源码、已发布的 `.dtx` 和踩过的坑一次性收拢。

## 三部分

| 目录 | 内容 | 入口 |
|---|---|---|
| [`src/`](src/) | 31 个插件的 C# 源码 + 共享 UI 主题包 + 新建扩展模板 | [`src/README.md`](src/README.md) |
| [`dist/`](dist/) | 已发布的 `.dtx`（31 个）+ 解密校验指纹清单 | [`dist/README.md`](dist/README.md) |
| [`docs/`](docs/) | 开发约定：扩展骨架、命令注册、致命错误防御、UI 样式基准、打包部署、插件清单 | [`docs/README.md`](docs/README.md) |

支撑脚本在 [`tools/`](tools/)：构建、打包、校验、部署、生成清单 —— 见 [`tools/README.md`](tools/README.md)。

```
src/
├─ AttEditExt/ …                   31 个插件工程（一目录一插件）
├─ shared/DuotabUi/                共享 UI 基础件（源码级 Link，不复制）
├─ _template/                      新建扩展的骨架
└─ legacy/Duotab.CommonTools/      未完成的历史尝试（不参与构建）
dist/
├─ *.dtx                          已发布产物
├─ manifest.json / SHA256SUMS.txt  每个包的程序集名、版本、两级 sha256
docs/
├─ 开发规范.md                     ★ 先读这个
├─ UI样式基准.md / UI规范全文.md    WPF 面板的样式真值与约定
├─ 打包与部署.md                   .dtx 格式、发版流程、双目录部署
├─ 插件清单.md                     31 个插件的对照表（自动生成）
└─ 环境与依赖.md                   目标环境、外部依赖、常见构建错误
tools/
├─ build_all.py / pack_all.py / deploy.py
├─ pack_dtx.py（pack / unpack / info）/ verify_dtx.py
└─ plugins.json（工程 ↔ 程序集 ↔ .dtx 的唯一映射）/ gen_plugin_list.py
```

## 快速开始

```bash
# 1. 指到本机的 Duotab 与 AutoCAD 2020（也可只改 Directory.Build.props）
set DUOTAB_DIR=D:\Duotab          & rem 改成你机器上的 Duotab 安装目录
set ACAD_DIR=C:\Program Files\Autodesk\AutoCAD 2020

# 2. 构建、打包、校验、部署
python tools/build_all.py
python tools/pack_all.py
python tools/deploy.py --to "%DUOTAB_DIR%\extensions"
```

只改一个插件时：

```bash
python tools/pack_all.py QuickSelectExt
python tools/deploy.py --only QuickSelect.dtx --to "%DUOTAB_DIR%\extensions"
```

详见 [`docs/打包与部署.md`](docs/打包与部署.md)。部署后重启 AutoCAD，Duotab 启动时扫描 `extensions\`。

## 插件一览

31 个插件（批量改块属性、图层工具、快速选择、批量打印、钢筋/钢结构绘图、尺寸避让、字体管理……）
的显示名、程序集、版本、固定命令与说明见 **[`docs/插件清单.md`](docs/插件清单.md)**。

## 写新插件前必读

1. [`docs/开发规范.md`](docs/开发规范.md) §2–§4：`IDTExtension` 骨架、多实例防护、命令注册三原则；
2. [`docs/UI样式基准.md`](docs/UI样式基准.md)：宿主逆向出来的调色板/控件真值，新面板不得自创样式；
3. 复制 [`src/_template/`](src/_template/) 开工，别从零写骨架。

三条最容易出人命的规则（详细理由见规范）：

- 命令一律 `Utils.AddCommand("Duotab", name, name, (CommandFlags)0, cb)`，**不要** `[CommandMethod]`，
  **绝不**用 `(CommandFlags)64`（布局空间会「未知命令」）。
- 命令回调整体 `try/catch` + `%TEMP%\*_trace.log`：托管异常逃出回调 = AutoCAD 直接致命错误退出。
- WPF 按钮回调里**不许**碰 `Editor.SelectAll/GetSelection/SetImpliedSelection`，一律「收集 → 静态
  `Pending` → `CommandClick.SendCommand` → 命令上下文里执行」。

## 状态说明

- `dist/` 是**已发布版本**的存档（2026-12-01 / 12-04 部署批次），不是「当前源码的构建结果」。
  用 `tools/pack_all.py` 重新打包会得到字节不同的新包（编译器/源码微调），属正常现象。
- 本仓库不包含、也不依赖：AutoCAD/Duotab 的商业 DLL、第三方 `MSteelBatchPlot.dtx`、
  XTab（宿主本体反编译重建）那条线的产物。原因见 [`docs/环境与依赖.md`](docs/环境与依赖.md) §7。
- 各插件目录里的 `README.md` 保留原始版本沿革与踩坑记录，是比提交信息更有价值的现场资料。

## 许可

本仓库尚未指定开源许可证。若准备公开，请先确认：

- 各插件源码的归属与授权（这批代码从 OranceTools 系列扩展整理而来）；
- 不含 Autodesk/Duotab 的二进制或反编译内容（当前已排除，见 `docs/环境与依赖.md` §7）。

确定后补一个 `LICENSE` 文件即可（MIT / Apache-2.0 / 专有 均可，按实际需要选）。

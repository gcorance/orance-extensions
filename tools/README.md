# tools —— 构建 / 打包 / 校验 / 部署

全部是 Python 3 脚本，无第三方依赖；在仓库根目录执行。Windows 专用（要调 `dotnet` 与 .NET 反射）。

| 脚本 | 作用 | 典型用法 |
|---|---|---|
| [`plugins.json`](plugins.json) | 工程 ↔ 程序集 ↔ `.dtx` 的唯一映射，其余脚本都读它 | 新增插件先在这里登记 |
| [`build_all.py`](build_all.py) | 逐个 `dotnet build` 所有工程，汇总失败 | `python tools/build_all.py` / `python tools/build_all.py QuickSelectExt` |
| [`pack_dtx.py`](pack_dtx.py) | `.dtx` 打包 / 解包 / 查看 | `python tools/pack_dtx.py pack <dll> <dtx>`、`... unpack <dtx> <dll>`、`... info <dtx>` |
| [`pack_all.py`](pack_all.py) | 构建 + 打包 + 校验（+ 可选部署） | `python tools/pack_all.py`、`--no-build`、`--deploy`、`python tools/pack_all.py QuickSelectExt` |
| [`verify_dtx.py`](verify_dtx.py) | 校验 `dist/` 与 `plugins.json` 一致：PE、程序集名、指纹 | `python tools/verify_dtx.py [--write]` |
| [`deploy.py`](deploy.py) | 把 `dist/*.dtx` 拷到 `extensions\`（支持多处） | `python tools/deploy.py --to "D:\Duotab\extensions"` |
| [`gen_plugin_list.py`](gen_plugin_list.py) | 重新生成 `docs/插件清单.md` | `python tools/gen_plugin_list.py` |
| [`hosts/`](hosts/) | 脱离 CAD 的离线宿主探针（`LM_Host` / `QS_Host` / `SB_Host` / `QSCap` 截屏） | `dotnet run --project tools/hosts/QS_Host` |

## 环境变量

| 变量 | 用途 |
|---|---|
| `DUOTAB_DIR` | Duotab 安装目录（含 `AutoCAD Duotab.dll`），构建与部署默认都用它 |
| `ACAD_DIR` | AutoCAD 安装目录（含 `acmgd.dll` 等），默认 `C:\Program Files\Autodesk\AutoCAD 2020` |
| `MBATCHPLOT_DIR` | 原 M-BatchPlot 安装目录（可选，提供 `Data\itextsharp.dll` 启用 PDF 合并） |
| `DUOTAB_EXT_DIRS` | 部署目标，多个用 `;` 分隔（`deploy.py` 用） |

## tools/hosts 说明

这些是「不开 CAD 也能把面板跑起来」的探针程序：引用插件 DLL + CAD 托管 DLL，
`AssemblyResolve` 兜底，`DispatcherUnhandledException` 接住异常，方便调 WPF 布局与样式。

- `QS_Host` / `LM_Host` / `SB_Host`：分别加载 `QuickSelectExt` / `LayerManagerExt` / `SteelBeamExt`；
- `QSCap`：屏幕截取小工具（配合宿主窗口 `Topmost` 截图核对）。

注意：宿主里不能碰 `ObjectId` 等仅 CAD 内可用的类型，构造样例数据时要剥离。

# InsertBlocksExt —— 插入块（Duotab 扩展）

移植 LISP `GC@BG#InsertBlocks`（`G:/dsh/duotab/_src/insblk.lsp` 第 69-99 行）。

## 用法
- 命令 `INSBLK`；别名默认 `CRK`（Duotab 扩展管理 → 设置页修改，点「应用」即时生效）。
- 首次运行先弹设置窗（块名默认 `_ArchTick`、比例默认 1），持久化到
  `%LocalAppData%\InsertBlocksExt\settings.json`。
- `选取图块插入点 [设置(S)]`：S 在命令上下文内 `Application.ShowModalWindow` 弹宿主样式小窗
  （块名可编辑下拉，列出当前图块表；比例）。
- `选取图块方向`：基点拖拽定旋转角；回车 = 0°。
- 块缺失：① 支持路径 `FindFile(块名.dwg)` → `Database.Insert` 载入定义；
  ② 借 `DIMBLK` 让 CAD 生成系统箭头块（_ArchTick 等）后恢复原值；③ 仍无 → 命令行提示。
- 当前空间（模型/布局）插入 BlockReference（按 UCS 变换），非常量属性定义同步生成 AttributeReference。

## 规则遵守
`Utils.AddCommand(..., (CommandFlags)0, ...)`；回调全 try/catch + `%TEMP%\InsertBlocksExt_trace.log`；
`_live/_current` 多实例防护；设置窗 `Dispatcher.UnhandledException` 兜底；合并宿主 12 个资源字典。

## 构建 / 部署
```
dotnet build -c Release
python G:/downloads/Data/library/skills/duotab-dtx-dev/scripts/pack_dtx.py bin/Release/InsertBlocksExt.dll InsertBlocks.dtx
```
复制到 Duotab 两个 `extensions\` 目录。

## v1.0.0（2026-11-25）
- 初版。编译问题：缺 `using Duotab.FucPackage;`（IDTExtension/DTExtensionAddition 所在）→ 补上。

## 2026-11-25 矢量图标不显示

- **症状**：代码里有 `IconFactory` 矢量图标，但 Duotab 扩展列表看不到图标。
- **根因**：宿主列表模板在 16×16 图标区里最上层叠了
  `TextBlock Style=IconText Text={Binding IconText}`（图标字体）。本扩展 `IconText="插块"`，
  非空文字盖在 DrawingBrush/Image 之上，汉字在图标字体下又渲染成乱块/溢出 → 矢量图标被遮住。
  能正常显示的 QuickSelect/LayerManager 都是 `IconText=""`。
- **修法**：`IconText` 置空；DrawingGroup 首个子项加透明 0,0,24,24 外框（与 DtxContextMenu
  `ExtensionIcon` 做法一致），锁定画布、居中缩放不变形；Icon/IconDrawing 仍返回已 Freeze 的有效值。

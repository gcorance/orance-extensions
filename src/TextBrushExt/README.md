# TextBrushExt —— 文字刷（Duotab 扩展）

移植 `G:/dsh/duotab/_src/brush.lsp` 的 `Text-brush`。

- 命令：`TEXTBRUSH`，别名 `4S`（"Duotab" 组，`(CommandFlags)0`）
- IconText：刷；扩展列表点击 → `CommandClick.SendCommand(TEXTBRUSH)`
- 日志：`%TEMP%\TextBrushExt_trace.log`

## 用法
1. 选源文字（嵌套选择，可选块内）；回车沿用上次源文字。
2. 循环选目标：点选按拾取点再做嵌套选择（穿透块），框选逐个修改；回车/Esc 结束。

## 类型映射
| 类型 | 源取值 | 目标写入 |
|---|---|---|
| TEXT / MTEXT / MULTILEADER | 内容（MTEXT 去格式符） | TextString/Contents |
| ATTDEF | 标记 Tag | Tag |
| ATTRIB | TextString | TextString |
| TCH_TEXT / TCH_ELEVATION | COM Text | Text |
| TCH_DRAWINGNAME | COM NameText | NameText |
| TCH_MULTILEADER | UpText / DownText | UpText / DownText |
| TCH_ARROW | Text / Text2 | Text / Text2 |

块内修改后 `RecordGraphicsModified` 刷新容器块参照并 `Regen`。整个命令包在 COM `StartUndoMark/EndUndoMark` 中，多实例 `_live/_current` 防护，所有回调 try/catch + Trace。

## v1.0.0（2026-11-25）
首版。与 LSP 差异：
- LSP 选源时要求 DXF 组码 7（文字样式）存在；C# 改为按类型识别，非文字对象提示后退出。
- TCH_MULTILEADER 源下标 LSP 取组码 2，C# 改用 COM DownText（未实测天正环境）。
- `push-var/pop-var`、`cmdecho` 不需要，未移植。
- 天正对象 COM 属性名未在装天正的环境中实测。

## 2026-11-25 v1.0.0.0 修订：快捷命令设置页 + 图标

### 1) 没有快捷命令设置
- **症状**：Duotab 扩展管理里 文字刷 无设置页，别名 4S 写死，无法修改。
- **根因**：`SettingView` 返回 null（Duotab 从 `IDTExtension.SettingView` 取设置页，见 LayerManagerExt / InsertBlocksExt 及反编译 DtxContextMenuExtension）；别名是 const `AliasCommand`。
- **修法**：新增 `ExtensionSettings`（`%LocalAppData%\TextBrushExt\settings.json`，默认 `4S`，`NormalizeAlias` 去 `C:`、只留字母数字下划线、转大写）、`QuickCommand.Register`（Remove 旧名 → Add 新名，(CommandFlags)0；与主命令同名不另注册）、`SettingsView : UserControl`（合并宿主 12 个资源字典，`NormalTextBox`/`NormalButtonStyle`），「应用」→ 规范化 → 存盘 → 重注册 → 行内蓝字“已生效：命令 TEXTBRUSH / XX。”。ctor 读设置注册别名；Dispose 在 `_live<=0` 时 `QuickCommand.Unregister()`。

### 2) 没有图标
- **症状**：扩展列表无图标。
- **根因**：旧 IconFactory 图形未带固定边界、Brush 未单独 Freeze；Duotab 列表读取的是 `IconDrawing`（DrawingGroup，DtxContextMenu 的 `Icon` 为 null 仍能显示）。
- **修法**：IconFactory 重写——24×24 透明底矩形定边界 + 蓝色“T” + 刷柄 + 黄色刷毛，Geometry/Brush/Pen/Drawing/Group 全部 Freeze；`IconDrawing` 返回 DrawingGroup，`Icon` 返回同源 `DrawingImage`（均非 null）。

### 构建部署
`dotnet build -c Release`（0 警告 0 错误）→ `pack_dtx.py bin/Release/TextBrushExt.dll TextBrush.dtx` → 覆盖两处 `extensions\`（MD5 bce23c08959aa1d9f45c7004b4a0d40b 三份一致）。需重启 AutoCAD 生效。

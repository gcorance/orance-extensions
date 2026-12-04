# FontManagerExt —— 字体管理（Duotab 扩展）

移植自 LISP `EA:Font-Management`（`G:/dsh/duotab/_src/font.lsp` 第 1–289 行，含 DCL 布局）。

- 命令：`FONTMGR`（显示面板）、`FONTMGREXEC`（内部执行命令）
- 扩展列表图标：IconText「字」
- 打包：`python pack_dtx.py bin/Release/FontManagerExt.dll FontManager.dtx`
- 部署：`%DUOTAB_DIR%\extensions\`（有云同步副本的话两处都覆盖）
- 日志：`%TEMP%\FontManagerExt_trace.log`

## v1.0.0（2026-11-25）首版

面板（合并宿主样式字典：NormalButtonStyle / ComboBoxStyle1 / SlideToggle）：
- 左边列表「字体样式」可多选，显示为 `样式名[shx,大字体]`；右边列表「标注样式」可多选，显示为 `标注样式[文字样式]`
- 底部：「忽略标注」开关（只有选中的样式被某个标注样式引用时才能取消）、目标样式下拉框（默认是当前 TEXTSTYLE）、「转换」、「退出」
- 双击字体列表打开 STYLE，双击标注列表打开 DDIM；对话框关闭后会自动重新执行 FONTMGR，列表随之刷新

转换流程：面板只负责收集 → 存入 `Pending` → `CommandClick.SendCommand(FONTMGREXEC)` → 在命令回调里执行：
1. 删除模型/图纸空间里的空文字和空多行文字
2. 解锁全部图层
3. 遍历全部块表记录（模型、图纸、块定义；跳过外部参照），把文字、多行文字、属性定义、块参照属性、标注、多重引线的样式改为目标样式；天正对象（TCH*/TDB*）通过 COM 的 TextStyle/FontStyle 动态属性尝试修改
4. 没有忽略标注时：如果用户选了标注样式，就改这些；否则改所有引用源样式的标注样式。DIMTXSTY 改为目标样式，相关标注重算
5. 只选了标注样式（没选字体样式）时，只改这些标注样式
6. 删除被转换的源文字样式（无法清理的跳过），TEXTSTYLE 设为目标样式，命令行报告耗时

## 与原版差异
- DCL 对话框改为 WPF 非模态面板，用宿主样式
- 撤销：整个转换在一次 FONTMGREXEC 命令里完成，CAD 会把它当作一个撤销组，没有显式调用 StartUndoMark
- 没有改用 ssget + vla-Update，改为直接遍历数据库并调用 RecomputeDimensionBlock，所以块内标注也会更新，结束时只 Regen 一次
- 不再用 GRTEXT 显示百分比进度
- 删除样式前先用 Purge 检查，仍被引用的样式会保留，不会报错
- 转换时，目标样式如果也在选中集合里，会自动排除（与原版 VL-REMOVE NSTY 一致）

## 2026-11-25 图标不显示 + 补快捷命令别名

- **症状**：Duotab 扩展列表里「字体管理」没有图标（只有一个"字"或空白）。
- **根因**：宿主 DTExtensionsSettingsWindow 的列表模板是 16×16 `Border`，
  背景 `DrawingBrush Drawing={Binding IconDrawing}`，上层依次叠 `Image Source={Binding Icon}`
  和 `TextBlock Style=IconText Text={Binding IconText}`（图标字体）。原实现 `Icon`/`IconDrawing`
  都返回 `null`，`IconText="字"` 用 Segoe MDL2 类图标字体渲染不出汉字 → 列表无图标。
- **修法**：新增 `IconFactory`（DrawingGroup 自绘：蓝色字母 A + 黄/蓝双向切换箭头，24×24 画布，
  首个子项为透明 0,0,24,24 外框锁定比例，全部 Freeze）；`Icon => DrawingImage`、
  `IconDrawing => DrawingGroup` 均返回有效值；`IconText` 置空（与 QuickSelect/LayerManager 一致）。
- **新增**：设置页 `FontSettingsView`「快捷命令」：默认空 = 不注册别名；填写后点「应用」
  即时 `Utils.AddCommand` 注册（改名先注销旧别名），持久化 `%LocalAppData%\FontManagerExt\alias.txt`，
  启动时自动注册，Dispose（_live<=0）注销。

# BlockTextEditExt —— 块内文字修改

移植 LISP `nameless:Modifying-Text-within-Block`（`G:/dsh/duotab/_src/blockText.lsp` 第 1–17 行）。

- 命令：`BLKTXTEDIT`，别名 `4K`（同一个回调）
- 图标文字：块字
- 日志：`%TEMP%\BlockTextEditExt_trace.log`

## 用法

1. 输入 `BLKTXTEDIT`（或 `4K`）。
2. 点选块里的单行文字或多行文字（用 `Editor.GetNestedEntity` 选嵌套对象）。如果选中的不是 DBText/MText，会提示"所选对象不是文字"，然后继续让你选。
3. 输入新字符（可以带空格），默认值就是原来的文字内容，直接回车表示不改。
4. 写入新文字后，对所有外层块参照调 `RecordGraphicsModified` 并 `Regen`。
5. 会循环让你接着选，回车或 ESC 退出。

## 实现要点

- 命令注册用 `(CommandFlags)0`，所有逻辑都在命令回调上下文里跑，整个回调套 try/catch 并写 Trace。
- 多实例防护：用 `_live` 计数 + `_current` 静态转发，只有最后一个实例 Dispose 时才注销命令。
- 读和写各用一个事务；写之前先 `LockDocument`。

## 版本

### 1.0.0（2026-11-25）
- 首版。

### 1.1.0（2026-11-25）—— 设置页 + 图标

- **快捷命令设置页**：`SettingsView : UserControl`（宿主样式），由 `IDTExtension` 的设置页成员返回，在 Duotab 扩展管理里可以打开。
  - 可以改快捷命令别名（默认 `4K`）。
  - 点「应用」后马上生效：先规范化名称，存到 `%LocalAppData%\BlockTextEditExt\settings.json`，再注销旧别名、注册新别名，行内提示"已生效"。
  - 主命令 `BLKTXTEDIT` 保持不变。
- **图标**：`IconFactory` 用 `DrawingGroup` 画矢量图标（块方框里一个文字 A，加一支小铅笔），`Icon` 和 `IconDrawing` 都返回有效值并 Freeze。

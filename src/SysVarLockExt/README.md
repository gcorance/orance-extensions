# SysVarLockExt —— 系统变量锁定

Duotab .dtx 扩展，不注册命令，在 Duotab 扩展设置页里操作。

## 功能
- 锁定任意系统变量（默认 PICKFIRST=1、DBLCLKEDIT=1）。不管从哪里改的（命令行、OPTIONS、LISP、其他插件），都会在 Idle 时改回锁定值，并在命令行提示。
- 设置页可以添加或删除变量、修改锁定值、单独开关某个变量；「保存并应用」后立即生效。
- UNDO 编组守护：每个命令结束（包括取消、失败）后检查 UNDOCTL，如果 bit 8 有未关闭的编组，就自动执行 `UNDO E`，并在命令行提示是哪个命令留下的。
- 设置文件：`%LocalAppData%\SysVarLockExt\settings.json`；日志：`%TEMP%\SysVarLockExt_trace.log`。

## 实现要点
- SystemVariableChanged 事件里只记下变量名，Idle 且没有命令在执行时才 SetSystemVariable，以免重入或崩溃。自己写入时用 `_applying` 标记跳过。
- 文档创建、切换以及扩展加载时，重新应用全部锁定值。
- 同一变量被反复争夺 20 次时写一条警告日志。
- 支持整数、实数、字符串类型；点类型的变量不支持。

## v1.0.0（2026-11-26）
初版。

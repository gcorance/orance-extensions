# QuickBlockExt —— 快速建块（Duotab 扩展，C# 版）

命令：`QKB`（可在设置页改）

## 行为

- 先选对象再输入命令（预选集被保留），或先输入命令再框选（回车结束）。
- 基点**不提示**，自动取所选对象包围盒的**左下角**（min X / min Y / min Z）。
- 块名 = **前缀 + 时间戳**（`BK` + `yyMMddHHmmss`，如 `BK261201182437`），同秒冲突再补 `_1`、`_2`。
  前缀可在设置页改（默认 `BK`）。
  之所以不用 `BK1`、`BK2` 顺序号：顺序号在每张图都从 1 开始，把块从 A 图拷到已有 `BK1` 的 B 图时，
  AutoCAD 会认为是同一定义而合并/覆盖，导致图形错乱。时间戳基本不可能跨图重复。
- 建块后原对象被块参照替换（原位、比例 1、角度 0），并自动选中新块。
- 块参照上的属性会一并复制；锁定层/参照内对象复制或删除失败时跳过并记日志
  （`%TEMP%\QuickBlockExt_trace.log`）。

## 设置页

- **快捷命令**：文本框 + 「应用」。规范化（去空格、去 `C:`、仅字母数字`_`-、转大写）→
  摘旧命令 → 挂新命令 → 存盘 → 命令行回报"已生效"。模型/布局空间都能用。
- **块名前缀**：默认 `BK`，自动过滤块名非法字符。块名 = 前缀 + 时间戳。
- **命令重复检查**（`Autodesk.AutoCAD.Internal.Utils.IsCommandDefined` /
  `IsCommandNameInUse`）：
  - 为空 → 拒绝；
  - 与当前命令相同 → 提示无需修改；
  - 已被 AutoCAD 内置或其它插件占用 → 拒绝并说明是哪个名字被占用；
  - 注册抛异常时回滚到旧命令名，保证原命令仍可用。
- 启动时若配置里的名字已被别人占用，自动回退默认 `QKB` 并写回配置，避免静默顶掉别人的命令。

## 实现要点

- 命令注册：`Utils.AddCommand("Duotab", 别名, 别名, Modal | UsePickSet | Redraw, cb)`。
  `UsePickSet` 是"先选后执行"能成立的关键；不用 `64`（NoPaperSpace，布局空间会失效）。
- 整个流程在一个事务里：
  1. 遍历 `Entity.GeometricExtents` 求并集 → 下限点作基点；
  2. `BlockTable.Add(new BlockTableRecord{Name})`；
  3. 每个对象 `Clone()` 后 `TransformBy(-基点位移)` 再 `AppendEntity` 进块定义；
     块参照的属性在 `Clone()` 没带过来时逐个补；
  4. 在当前空间 `AppendEntity(new BlockReference(bp, btrId))`；
  5. `Erase()` 原对象 → `Commit()`；
  6. `SetImpliedSelection` + `UpdateScreen`，`PICKFIRST=0` 时先置 1。
- 相比 LISP 版（`vla-GetBoundingBox` 走 COM + `-BLOCK` 命令行）少了逐实体 COM 往返和命令行交互，
  对象多时更快；几十个对象时两者差别感觉不出来。
- 配置：`%LocalAppData%\QuickBlockExt\settings.json`（`DataContractJsonSerializer`，坏配置回退默认）。

## 与 LISP 版的关系

`LispHotkeyExt` 面板里的"快速建块"条目已改为：检测到 `QKB`（当前命令名）就用 C# 版，
否则退回 LISP 实现。

```lisp
(if (getcname "QKB")
  (command "QKB")
  (progn ...LISP 版...))
```

注意：命令在设置页改名后，面板那条里的 `"QKB"` 也要跟着改，或直接把代码写成新命令名。

## 版本

- v1.2.0（2026-12-01）：块名由顺序号 `BK1…` 改为 **前缀 + 时间戳**，避免跨图同名块被合并；
  设置页增加「块名前缀」；LISP 版同步改。
- v1.1.0（2026-12-01）：设置页支持自定义快捷命令（「应用」即生效）；增加命令重复检查
  （空 / 同名 / 已被 AutoCAD 或其它插件占用）；启动时冲突自动回退默认名；注册失败回滚。
- v1.0.0（2026-12-01）：首版。选中对象 → 包围盒左下角建块 → 原位替换并选中；属性复制；
  锁定层/参照内对象容错；Trace 日志。

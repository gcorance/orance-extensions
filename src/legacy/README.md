# legacy —— 归档源码（不参与构建）

这里的东西**能读、不能指望能编译**。保留原因：里面的功能清单、命令名、LISP 移植思路仍有参考价值。

## Duotab.CommonTools

旧版 `orancetools2026.lsp` 的「42 项无对话框功能」C# 化尝试（`OT_*` 命令 + 别名注册）。

不进入 `src/` 正式工程的原因：

1. 从未打包成 `.dtx`，也从未部署；
2. 用的是 `[CommandMethod]` 特性注册（与本仓库「一律 `Utils.AddCommand`」的规范冲突）；
3. 编译不过：依赖不存在的 `Entity.MoveEntities` 扩展方法，`IDTExtension` 成员也停留在旧版接口。

保留的源码做过的最小整理：csproj 里写死的 `..\duotab_src\AutoCAD Duotab.dll` 换成了
`$(DuotabDllPath)`，并补上 acmgd/acdbmgd/accoremgd 的 HintPath；业务代码原样未动。

要复活它：先按 [`docs/开发规范.md`](../../docs/开发规范.md) 把命令注册改成 `Utils.AddCommand`，
再把缺失的 `MoveEntities` 等 API 用 `Entity.TransformBy` / `Hatch.AppendLoop` 之类重写，
最后补齐 `IDTExtension` 的 `NewVersion*` / `Date` / `IconDrawing` 成员。

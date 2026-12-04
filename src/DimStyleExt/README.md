# DimStyleExt（标注样式）

整合 orancetools2026.lsp 中的 `GC@AB#DiSt`（TSSD标注样式）与 `GC@ABa#DiSt`（Dimensi标注样式）。

## v1.0.0（2026-11-25）

- 面板：样式族 TSSD / Dimensi 二选一 + 出图比例 + 图框比例（默认 100/100），实时预览样式名。
- 「创建并置为当前」：面板只收集 → Pending → `Duotab_DimStyleExec` 命令上下文写库。
- 规则对齐 LSP：
  - TSSD_<出图>_<图框>：DIMSCALE=1，箭头/超出/文字偏移=图框，起点偏移=2.5×图框，字高=3×图框，DIMLFAC=出图/图框。
  - Dimensi_<出图>_<图框>：DIMSCALE=图框/100，箭头/超出/文字偏移=100，起点偏移/字高=250，DIMLFAC=出图/100。
  - 共用文字样式 TSSD_Dimension（tssdeng.shx+tssdchn.shx，宽 0.7）、箭头块 _ARCHTICK；样式已存在则不改，只置为当前。
- 快捷命令默认 `CC`（设置页可改，「应用」即时生效）；日志 `%TEMP%\DimStyle_trace.log`。
- 与 LSP 的差异：LSP 的两个函数分别用 `CC` / `CC1`；插件只注册一个别名 `CC`，样式族在面板里选。

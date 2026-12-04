# WeldSeamExt —— 标注焊缝

移植自 `orancetools2026.lsp` 的 **Weld-seam-drawing** 一族（`dcl_bzhf` / `jhf` / `shf` / `djh` /
`sv` / `dv` / `dv2` + `hfdim` / `pt` / `hfxch` / `hfyhb` / `hfxth` / `hfwqht`），
做成 Duotab 托管扩展。独立于 QuickSelectExt / LayerManagerExt / BeamDemoExt，互不影响。

## 功能

面板（模态窗，样式按 Duotab 宿主基准：SlideToggle 开关 + NormalTextBox + 宿主字典合并）：

- **焊缝类型**（对应原 DCL 单选）：角焊缝 / 塞焊缝 / 对接焊 / 双边V形焊 / 单边V形焊 / 单边V形焊2
- **开关**：现场焊 / 双边焊 / 引弧板（仅双边焊时可用）/ 围焊 / 相同焊
  （原 DCL 的"完全焊透"iswqht 在 LSP 中已注释，不实现）
- **参数**：绘图比例（edit0，对应 `#tsc`）、焊缝高度a/b、预留宽度、间隙、钝边、坡口角度；
  按类型显示/隐藏与可用性对齐原 `mode_tile` 序列
- 参数按类型分别记忆上次值（对应 `old_edit*`），持久化到
  `%LocalAppData%\WeldSeamExt\settings.json`

命令（"Duotab" 组、`(CommandFlags)0`）：**HF** —— 面板 → 拾取截面起点（箭头端）→
截面终点（符号侧）→ 在 `S-钢结构-焊缝` 图层绘制引线 + 符号 + 参数文字（AutoCAD 层色 7）。

几何 1:1 移植：坐标偏移 × 绘图比例 t；文字高 3t、BottomCenter（原 TEXT J BC）；
引线箭头实心（长 1.5t，对应原 dimasz=1.5t 的 leader）；现场焊=竖线+闭合三角+SOLID 填充；
相同焊弧线按原 `hfxth` 四象限分支逐一移植；引弧板/围焊/V 形/角焊/塞焊/对接符号偏移量
与原 LSP 完全一致。文字样式优先 `TSSD_Dimension`，缺失回退 `Standard`。

## 结构

```
WeldSeamExt/
├─ WeldSeamExt.csproj     net48 + WPF（AutoCAD 2020 ARX 引用 + AutoCAD Duotab.dll）
├─ WeldSeamExtension.cs   全部逻辑：Trace / WeldSettings / WeldPanelWindow / WeldGeom / IDTExtension
├─ pack_dtx.py            DLL → .dtx（16 字节 XOR 密钥）
└─ WeldSeam.dtx           打包产物（同时部署两处 extensions 目录）
```

## 版本沿革

### v1.0.0（2026-11-20）

- 首发：把 orancetools2026.lsp 的 Weld-seam-drawing 整合成独立 .dtx 扩展。
- 原实现依赖 DCL 临时文件 + `(command ...)` 链式改层改色；移植为纯托管 API：
  Polyline/Line/Circle/Arc/Solid/Hatch/DBText，实体统一 `Layer=S-钢结构-焊缝`、`ColorIndex=7`。
- 原 `sub_issbh` 的 0.5 步进计数器逻辑（点一次关、点两次才开）简化为：
  双边焊开启时"引弧板"才可用并绘制，语义与原 LSP 终态一致。
- UI 遵循 Duotab 样式基准：宿主 12 字典合并（`WeldTheme.MergeHost`，逐字典 try/catch）、
  SlideToggle + 0.875 缩放 + BindAccent、FocusVisualStyle=null。
- 防御规范齐全：多实例 `_live/_current`、回调 try/catch + `%TEMP%\WeldSeamExt_trace.log`、
  `Dispatcher.UnhandledException` 兜底、WPF 只收集参数（面板在命令上下文弹出，
  收集完成后回到 `HF` 回调内拾点绘制，不触碰 SelectAll/GetEntity）。

## 已知差异 / 待验证

- 相同焊弧线（hfxth）在四象限边界（x1==x2 或 y1==y2）不绘制，与原 LSP 一致。
- 需在 CAD 中回归：六种类型 × 开关组合、布局空间可用性（CommandFlags 0）。

## 版本沿革

- **1.0.2** 面板版式与联动对齐原 DCL：
  - 三列 boxed 布局（类型单选 | 5 开关 | 5 参数行），radio 顺序同原 DCL，
    底部 ok_cancel 居中；补回原 edit4 占位行（原图纸中恒禁用）。
  - 可用性矩阵 1:1 复刻 mode_tile：角焊缝禁引弧板、塞焊缝禁双边焊/引弧板/围焊、
    对接焊禁围焊、双边焊开启时禁引弧板（对接/V形）。
  - 参数标签随类型切换：焊缝高度a:/焊缝高度/预留宽度:/间隙: + 钝边:/坡口角度:。
  - 补 sub_issbh/sub_isyhb 联动：双边焊开→间隙归 2（对接/V形）、角焊缝隐藏焊缝高度b
    （原实现方向写反）；引弧板开/关→间隙 6/2。
- **1.0.1** 文字样式修正：改用原 LSP 的 `TSSD_Norm`（tssdeng.shx + 大字体 tssdchn.shx，
  宽度因子 0.7，高度 0）；图纸中无该样式时按原 `font:TSSD_Norm_Font` 逻辑自动创建，
  不再退回 Standard。
- **1.0.0** 首版：功能与几何 1:1 移植自 orancetools.lsp 的 Weld-seam-drawing。

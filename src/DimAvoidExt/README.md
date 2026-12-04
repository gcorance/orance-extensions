# DimAvoidExt —— 尺寸避让（探索者「重叠处理 CHDCHL」行为复刻）

复刻探索者 TSSD『TS 工具 → 尺寸 → 重叠处理』（CHDCHL，即"尺寸避让"）：
选择一组尺寸，同一尺寸线上区间重叠的尺寸自动错开排到第 2/3/… 排。

## 使用

- 面板：Duotab 扩展列表「尺寸避让」，或快捷命令 `CC`（设置页可改）。
- 直接执行：命令行 `Duotab_DimAvoidExec`（等于命令行版 CHDCHL）。
- 参数：排间距（毫米，默认 8，实际位移 = 排间距 × DIMSCALE）、错开方向
  （向下/向右 = 默认，向上/向左）。

## 算法

1. 选中的 RotatedDimension / AlignedDimension（2020 托管 API 中两者互不派生），
   按标注方向聚类（1e-4 rad），组内按 DimLinePoint·法向 聚成"同一尺寸线"簇（1e-3 tol）。
2. 每条尺寸线上：区间按起点排序 → 贪心分配到第一个不重叠的排；
   链式相邻尺寸端点相接（交长=0）不算重叠，留在首排。
3. 第 k 排尺寸沿法向平移 k × 排间距 × 方向系数，TextPosition 同步平移
   （手动偏移过的文字保持相对位置）。

## 版本沿革

### v1.1.0.0（2026-11-23）—— 压字避让（用户实测反馈）
- 症状：区间不重叠（链式相接）但文字互相压字（如 922/414/410 链，段长小于文字宽度），
  v1.0 不处理。
- 根因：分排只比较尺寸线区间，没算文字宽度。
- 修法：每个尺寸增加「占位区间 = 尺寸线区间 ∪ 文字区间」，文字区间以 TextPosition 投影
  为中心、宽度 = 字符数 × 字高 × DIMSCALE（ASCII 0.75/CJK 1.0/空格 0.4）；分排改用占位区间。
  手动挪过文字的尺寸按实际文字位置判压字。
- 字高来源：Dimension 基类无 TextHeight 属性 → 优先 XData ACAD/DSTYLE 组码 140（实体级
  样式覆盖），其次 db.Dimtxt，回退 2.5。2020 acdbmgd 没有 GetXDataForRead，用
  GetXDataForApplication。
- 模拟验证（4 场景，同排占位区间两两无交）：截图链 → 压字尺寸交错错开；大段链全留首排；
  完全重叠逐排错开；正常链按需分排。
- 33,296 B dtx 双目录已部署。

### v1.0.0.0（2026-11-23）
- 初版：方向聚类 → 同线聚类 → 区间贪心分排 → 法向平移写回。
- 快捷命令 CC（已核对不与 GGGG/Q3/Q2/ZZC/TC/QS 冲突）。
- 排间距/方向持久化到 %LocalAppData%\DimAvoidExt\settings.json。
- 已知限制：
  - 不处理 UCS 与 WCS 不一致的尺寸（法向 ≠ +Z 跳过并计数）；
  - 不处理半径/直径/弧长/角度/坐标类尺寸（跳过并计数）；
  - 只做避让不做合并（探索者 BZHHB 标注合并是另一条命令）。
- 编译坑：AcDbMgd 2020 中 `AlignedDimension` 不派生自 `RotatedDimension`
  （`is` 会报 CS0184 始终为 false），两分支分别取 XLine1/2Point、DimLinePoint；
  `PromptSelectionOptions` 没有 `Message` 属性，用 `MessageForAdding`。
- Release 0 警 0 错，DimAvoid.dtx 31,760 B，双目录已部署。

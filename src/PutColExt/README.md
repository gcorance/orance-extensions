# PutColExt（钢柱布置）

整合 `orancetools2026.lsp` 中 `GC@AL#PutCol`（钢柱绘制）与 `GC@AA#PutCol`（钢柱绘制-旧）
为一个 Duotab 扩展：面板选模式/改参数，命令上下文拾取插入点后 DrawJig 拖拽布置。

## v1.0.0 —— 2026/11/20 初版

### 功能
- 面板「钢柱布置」：
  - 模式切换（旧版 / 新版），新版专属参数：壁厚、防火涂料厚度、是否灌芯、填充比例；
  - 公共参数：长度、宽度、是否偏移（柱长度方向 / 柱宽度方向）；
  - 点「布置钢柱」→ `PendingRequest` → `CommandClick.SendCommand(Duotab_PutColExec)`，
    命令上下文 `Editor.GetPoint` + `DrawJig` 预览 + 落图；参数自动存
    `%LocalAppData%\PutColExt\settings.json`。
- CAD 快捷命令默认 `ZZC`（扩展设置页「应用」即时生效）；内部命令
  `Duotab_PutCol`（开面板）、`Duotab_PutColExec`（布置执行）。

### 与 LSP 行为对齐（逐字）
- 几何：锚点角 pt0，柱沿光标主方向延伸；|dx|>|dy| 时长边沿 X；dx/dy 为 0 时跳过。
  旧版涂料外框固定 +40（内缩 20 的 SOLID 灰度填充），新版 = 2×涂料厚（内缩 fhtl）+
  角部壁厚细线 + 可选灌芯（AR-CONC，比例 TCBL，边界=角部细线，关联）。
  偏移：横向用 ofsx/ofsy，纵向两者互换后整体负向平移（对齐 LSP）。
- 图层（颜色/打印性/说明一致）：
  `S-通用-防火涂料不打印`202 不打印、`S-通用-钢柱`2、
  新版 `S-通用-填充-灰度`25 / `S-通用-钢柱细线`21、旧版 `S-通用-柱填充-灰度`83。
- 轮廓/细线：闭合 LWPOLYLINE，`(6 . "ByBlock")` + `(48 . 0.2)`；SOLID 顶点顺序
  与 LSP entmake 相同；涂料线 ByLayer。
- 与 LSP 的差异（有意为之）：设置入口由 DCL 改为面板（免重启循环 `(quit)`）；
  拖拽由 grread 改为 DrawJig；灌芯由 bhatch 改为托管 Hatch（失败仅记日志不影响柱体）。

### 本版踩坑
- `Polyline`/`ImageSource`/`Geometry`/`Color` 与 `Autodesk.AutoCAD.GraphicsInterface`、
  `System.Windows.Media` 同名歧义：统一 `using xxx = ...` 别名解决。
- `DrawJig` 没有 `Dispose(bool)` 可重写（Drawable 的 IDisposable 是显式实现），
  预览实体改为在 Sampler 重建时手动 Dispose。
- `Hatch.Evaluate(bool,bool)` 在本机 AcDbMgd 不存在——删掉该调用，显示时自然重建。
- 面板内 `Visibility.Visible` 写成同名属性链会撞 `Window.Visibility` 属性实例
  （CS0176），需 `System.Windows.Visibility.Visible` 全限定。
- 灌芯 Hatch 必须在同一事务 Commit 前创建（首轮写在 Commit 后，已修）。

### v1.0.1 —— 2026/11/20 修布置失败 eKeyNotFound
- 症状：ZZC → Duotab_PutColExec 立刻报"钢柱布置执行失败：eKeyNotFound"，插点提示都出不来。
- 根因：EnsureLayers 给新图层设线型时写成了 `lt["Continuous"]`——`lt` 是 **LayerTable**（图层表），
  图里没有叫 "Continuous" 的图层，字符串索引器抛 eKeyNotFound。
- 修法：改查 **LinetypeTable**（`db.LinetypeTableId`），"Continuous" 不在时回退 "ByLayer"；
  ObjectId 为 Null 时干脆不设线型（新建 LayerTableRecord 默认就是 Continuous）。
- 版本 1.0.1.0，已打包双目录部署。需重启 CAD（或重载扩展）后复测。

### v1.0.2 —— 2026/11/20 修第 2 次点击后卡死崩溃
- 症状：v1.0.1 拾取插入点后拖拽正常（无托管异常、trace 无异常记录），单击放置的
  第 2 次点击后 CAD 卡死数秒然后致命错误退出。
- 根因（对照 dev-spec §4 发现两处偏离标准链路 + 一个 hatch 时序隐患）：
  1. **布置按钮点击后没关面板窗**——命令上下文里跑 GetPoint/Drag（嵌套消息泵），
     开着的模式窗参与消息循环引发重入 → 卡死/崩溃。规范本来就要求
     "收集 → 存 Pending → **关窗** → SendCommand"，LayerManagerExt 也是这么做的。
  2. **Jig.Sampler 里手动 Dispose 上一帧预览实体**——宿主可能还持有上次 WorldDraw
     的图形缓存，采样期内 Dispose 有原生 AV 风险。改为只替换引用交给 GC。
  3. 灌芯 Hatch 改为**独立事务**（边界 ObjectId 先落库再建关联填充），并在
     Sampler/WorldDraw 整体 try/catch（托管异常逃出 jig 回调 = 直接崩）。
- 附带：RunPending 每步埋 Trace（图层就绪/插入点/Drag 状态/落图完成），
  再出问题可直接从 %TEMP%\PutCol_trace.log 看到卡在哪一步。
- 版本 1.0.2.0，已打包双目录部署。

### v1.0.3 —— 2026/11/20 修卡死闪退真凶：漏 AddNewlyCreatedDBObject
- 症状：v1.0.2 依旧"Drag 状态 OK"后卡死闪退，trace 无托管异常（原生层 AV）。
- 根因：Commit 里涂料外框、钢柱轮廓两条多段线只 `AppendEntity` 没
  `tr.AddNewlyCreatedDBObject(ent, true)`——AppendEntity 只挂块表，事务不托管该实体，
  提交后非托管对象被回收/析构，图纸仍引用它 → 重生图原生 AV（SOLID 和角部线登记了，
  所以正好漏了的两条是必现触发点）。
- 修法：每条新建实体（含多条 Polyline）一律 AppendEntity + AddNewlyCreatedDBObject 成对出现。
- 经验（入档）：**AppendEntity 与 AddNewlyCreatedDBObject 必须成对**；症状特征是
  "命令正常跑完、无托管异常、稍后/重生图时崩溃"。
- 版本 1.0.3.0，已打包双目录部署。

### v1.0.4 —— 2026/11/20 继续排查卡死：Hatch 去关联 + Commit 全埋点
- 症状：v1.0.3 仍在 "Drag 状态 OK" 之后、无托管异常地卡死闪退 → 崩点仍在 Commit 内。
- 本版动作：
  1. 灌芯 Hatch 改**非关联**（去掉 `Associative=true`）：关联式 AppendLoop 会触发
     填充求值引擎，是剩下的头号嫌疑；非关联 + ObjectId 引用边界是最广泛验证的
     稳定配方，填充效果与 LSP bhatch 一致。
  2. Commit/Major 事务与 Hatch 各步骤全埋 Trace（涂料外框 OK/钢柱轮廓 OK/
     角部细线 OK/主事务已提交/Hatch 开始/图案 OK/边界 OK/已提交）——
     再崩，trace 最后一条即崩点。
- 版本 1.0.4.0，已打包双目录部署。

### v1.0.5 —— 2026/11/23 灌芯崩点实证 + 按 PicFill 配方重写、AR-CONC 内嵌
- v1.0.4 埋点实证：崩在 `hatch.AppendLoop(HatchLoopTypes.Polyline, ObjectIdCollection)`
  （trace 停在"图案 AR-CONC OK"，"边界 OK"未出）——Polyline 环类型触发填充求值引擎崩溃。
- 按 PicFillExt.FillObjects 生产配方逐条重写灌芯时序：
  `new Hatch → AppendEntity+AddNewly → SetDatabaseDefaults/Layer/Color →
  落库后 SetHatchPattern（三级回退）→ PatternScale/Angle → Associative=true →
  AppendLoop(HatchLoopTypes.Default, ids) → EvaluateHatch(true) → Commit`。
  关键差异就是环类型 **Default**（PicFill 生产环境从未崩）。
- **AR-CONC 内嵌进 DLL**（用户指定）：从本机 acad.pat 提取定义存
  `pat/AR-CONC.pat`（EmbeddedResource，GBK），照 PicFill 三级回退：
  ① PreDefined → ② CustomDefined（支持路径搜 .pat）→ ③ 内嵌定义落盘
  LocalAppData + RoamableRootFolder/%APPDATA% 下 Support 目录后重试 ②，零外部依赖。
- 版本 1.0.5.0，已打包双目录部署。

### v1.0.6 —— 2026/11/23 五项修正（用户反馈）
1. **旧版填充颜色**：LSP 旧版 SOLID entmake 带 `'(62 . 0)`（实体色 ByBlock，
   根级显示白/黑），此前写成 ByLayer（显示为层色 83 灰）→ 改回 ByBlock 对齐 LSP。
2. **空格连续布置**：`PendingRequest.Take()` 不再清空请求——命令结束后按
   空格/回车重复 `Duotab_PutColExec` 即可用当前参数继续画下一根。
3. 面板去掉「（新版=原钢柱绘制，旧版=钢柱绘制-旧）」说明文字。
4. **旧版也加灌芯选项**：「是否灌芯 + 填充比例」移出新版专属区，两种模式都显示；
   旧版灌芯边界 = 钢柱轮廓（新版 = 角部细线），SOLID 保留。
5. **灌芯交叉线**：勾选灌芯时在灌芯边界矩形内部补两条对角线（Line，规格同
   LSP 轮廓线 `ByBlock + 48.0.2`），图层随边界：新版 `S-通用-钢柱细线`(21)、
   旧版 `S-通用-钢柱`(2)；拖拽预览同步显示交叉线。
- 版本 1.0.6.0，已打包双目录部署。

### v1.0.7 —— 2026/11/23 灌芯语义反转为"未灌芯标记"（用户澄清）
- 澄清：AR-CONC + 交叉线是**未灌芯（空箱）标记**，勾灌芯（已灌/有填充）时不画。
  trace 实证 v1.0.6 行为与 LSP 一致（勾→bhatch），故按用户新规则整体反转条件：
- 新版：勾灌芯 → 只有涂料外框 + 钢柱轮廓 + 角部细线（不额外加画）；
  **不勾** → 角部细线内 AR-CONC（比例 TCBL，层 `S-通用-填充-灰度`25）+ 交叉线（细线层21）。
- 旧版：勾灌芯 → 保持原 SOLID 灰度填充（ByBlock，层 83）；
  **不勾** → SOLID 去掉，钢柱轮廓内 AR-CONC + 交叉线（钢柱层2）。
  旧版 EnsureLayers 补建 `S-通用-填充-灰度`(25) 供 AR-CONC 使用。
- 拖拽预览同步：不勾时显示交叉线（AR-CONC 无法轻量预览），勾选旧版显示 SOLID。
- 版本 1.0.7.0，已打包双目录部署。

### v1.0.8 —— 2026/11/23 新版灌芯语义再澄清（用户最终确认）
- **新版**：勾灌芯 → 角部细线内 AR-CONC 填充（无交叉线）；不勾 → 只画交叉线（无填充）。
- **旧版**不变（v1.0.7 规则）：勾灌芯 → SOLID 灰度填充；不勾 → 无 SOLID，
  钢柱轮廓内 AR-CONC + 交叉线。
- 汇总真值表：
  | 模式 | 勾灌芯 | 不勾灌芯 |
  |------|--------|----------|
  | 新版 | AR-CONC（细线内，层25） | 交叉线（细线层21） |
  | 旧版 | SOLID 灰度（层83, ByBlock） | AR-CONC（层25）+ 交叉线（钢柱层2） |
- 预览同步：交叉线不勾时显示；旧版勾选显示 SOLID；AR-CONC 落图后可见。
- 版本 1.0.8.0，已打包双目录部署。

### 回归验证清单
- [ ] 新版勾灌芯：角部细线内 AR-CONC（层25，比例0.5），无交叉线
- [ ] 新版不勾：只画交叉线（细线层21），无填充
- [ ] 旧版勾灌芯：SOLID 灰度填充保留（ByBlock 白/黑，层83）
- [ ] 旧版不勾：无 SOLID，钢柱轮廓内 AR-CONC（层25）+ 交叉线（钢柱层2）
- [ ] 布置一根后按空格：能以相同参数继续画下一根
- [ ] 偏移开（x/y 各设 10）组合验证
- [ ] 布局空间命令可用（CommandFlags 0）；多开文档后 ZZC 仍生效
- [ ] 参数关掉 CAD 重开仍在（settings.json）

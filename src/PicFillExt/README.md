# PicFillExt（图层填充）

移植 `orancetools2026.lsp` 中 `GC@AC#PicFill`（图层填充）为 Duotab 扩展：
面板点填充类型按钮 → 框选对象填充或拾取内部点填充，图案/比例/图层逐字对齐 LSP `AC_Tbl`。

## v1.0.0 —— 2026/11/20 初版

### 功能
- 面板「图层填充」：15 个填充按钮（卫生间/设备平台/飘窗/阳台/连廊/挑檐/▽/+/□/STARS/∷/~/
  SOLID/混凝土/钢筋混凝土），tooltip 显示 图案｜比例｜图层；上次使用的类型以强调蓝高亮，
  存 `%LocalAppData%\PicFillExt\settings.json`（`LastCode` 对齐 LSP `AC_old`）。
- 执行链路（规范 §4）：按钮 → `PendingRequest` → 关窗 →
  `CommandClick.SendCommand(Duotab_PicFillExec)` → 命令上下文执行：
  - 已有夹选集 → 直接对象填充（对齐 LSP `(ssget)` 拿到预选集的行为）；
  - 否则提示「选择填充对象 <回车=拾取内部点>」，选了对象 → 对象填充；回车 → 循环
    `Editor.GetPoint` + `Editor.TraceBoundary` 建非关联 Hatch，回车/Esc 结束
    （对齐 LSP `bhatch` 交互分支）。
- CAD 快捷命令默认 `TC`（同 LSP 快捷键；扩展设置页「应用」即时生效）；内部命令
  `Duotab_PicFill`（开面板）、`Duotab_PicFillExec`（填充执行）。

### 与 LSP 行为对齐（逐字）
- 图案/比例/图层（AC_Tbl 原样）：
  卫生间 ANGLE 30、设备平台 ANSI32 20、飘窗 GLASS 30、阳台 BOX 50、连廊 ANSI37 80、
  挑檐 HEX 30、▽ TRIANG 40、+ CROSS 30、□ SQUARE 80、STARS STARS 20、∷ DOTS 30、
  ~ FLEX 30（前 12 种 → `S-板配筋-填充-灰度`）；
  SOLID → 图层 `0`；混凝土 AR-CONC 10、钢筋混凝土 钢筋混凝土 50 → `S-通用-填充-灰度`。
- 图层（lay:newLayer 组码一致）：
  `S-板配筋-填充-灰度`24、`S-通用-柱填充-灰度`83、`S-通用-填充-灰度`25，均 Continuous 可打印。
- 填充角 0°、颜色 ByLayer（对齐 LSP `cecolor` 256）。

### 与 LSP 的差异（有意为之）
- 不改 `clayer`/`cecolor` 全局变量，Hatch 直接赋目标图层（LSP 靠 setvar + pop-var 还原）。
- 对象填充：单个 Hatch 逐边界 `AppendLoop`，无效边界跳过并计数提示（LSP bhatch 整体成败）。
- 内部点填充：`Editor.TraceBoundary` 取边界 + 托管 Hatch，不调 `bhatch` 命令。
- 输入方式：LSP 是输入编号（`AC_old` 记忆），面板直接点按钮，语义一致。

### 自定义图案「钢筋混凝土」的依赖（重要）
- 该图案不在 acad.pat 内，来自自定义 `钢筋混凝土.pat`（`*钢筋混凝土` 头定义，UTF-8 编码）。
- AutoCAD 只在**会话启动时**从支持路径加载 .pat，运行中放入无效，需重启 CAD。
- 支持路径三选一：
  1. 与 DWG 同目录（临时用，图随环境走）；
  2. 选项(OPTIONS) → 文件 → 支持文件搜索路径 → 加入 `<图案库目录>`（放 `.pat` 文件的目录）；
  3. 直接放入 `C:\Users\<用户>\AppData\Roaming\Autodesk\AutoCAD 2020\R23.1\chs\Support`
     （与 acad.pat / acadiso.pat 同目录）。
- 图案缺失时：`SetHatchPattern` 抛 `eInvalidInput`，插件已捕获并在命令行提示
  「图案不可用」，不会崩溃。编码注意：AutoCAD 中文版解析 .pat 按本地 ANSI（GBK），
  若中文图案名显示异常，把 .pat 另存为 ANSI/GBK 编码（本仓库坚果云副本目前是 UTF-8）。

## v1.1.0 —— 2026/11/23 图案内嵌（免外部 .pat 依赖）

### 背景
- 浩辰CAD（GstarCAD）内置这些建筑图案（`钢筋混凝土.pat` 描述"浩辰建筑"，本来就是从
  浩辰扒的）；AutoCAD 侧才需要外部 .pat。目标：插件自带图案定义，零外部依赖。
- 其余 14 种（ANGLE/ANSI32/GLASS/BOX/ANSI37/HEX/TRIANG/CROSS/SQUARE/STARS/DOTS/
  FLEX/SOLID/AR-CONC）都是 acad.pat 内置图案，无需内嵌。

### 实现（PatternKit 三级回退）
1. `PreDefined`：GstarCAD 内置 / acad.pat 内置 / 启动时已装的自定义 .pat，行为不变；
2. `CustomDefined`：`SetHatchPattern(CustomDefined, 名)` 运行时按支持路径搜图案文件
   （`HostApplicationServices.FindFile(名, db, FindFileHint.PatternFile)` 诊断可见），
   启动后新放入支持路径的 .pat 也能立即命中，免重启；
3. 内嵌落盘 + 重试：`钢筋混凝土.pat` 作为 EmbeddedResource 打进 DLL（pat\RebarConcrete.pat，
   资源名 PicFillExt.pat.RebarConcrete.pat），PreDefined/CustomDefined 都失败时解出为
   GBK 编码写到 `RoamableRootFolder` 下各语言子目录的 `Support\`（即 CAD 默认用户支持
   目录），立即重试 CustomDefined；即使本次仍失败，重启 CAD 后 PreDefined 必命中。
- 解出副本同时在 `%LocalAppData%\PicFillExt\pat\钢筋混凝土.pat`（GBK，供诊断/手动复制）。
- 命中 ②③ 时 trace（%TEMP%\PicFill_trace.log）记录图案来源；成功的 Hatch 图案定义
  已存在实体内，DWG 拷到任何机器都正常显示。

### 本版踩坑
- **AcDbMgd 的 `Hatch` 没有 `PatternFile` 属性**——acdbmgd.dll 字符串里的 "PatternFile"
  只是 `FindFileHint` 枚举值，探针编译首轮被 head 截断误判为存在（教训：探针输出别截断）。
- `HostApplicationServices.FindFile` 签名是 `(string 文件名, Database, FindFileHint)`，
  与 ARX `findFile(fname, db, hint)` 一致；`RoamableRootFolder` 直接给出
  `%APPDATA%\Autodesk\AutoCAD 2020\R23.1`，比目录扫描猜版本号可靠。
- CustomDefined 的图案名按 .pat 内 `*名称` 匹配，文件须与 CAD ANSI 代码页一致
  （统一落盘为 GBK/936；资源源文件是 UTF-8，运行时转码）。

## v2.0.0 —— 2026/11/23 UI 重做 + 内嵌修复

### 失败根因（v1.1.0 内嵌没生效）
- trace 日志：PreDefined/CustomDefined 失败属预期（机器没装 pat），但第③级
  `InstallToRoamingSupport` 静默写入 **0 处**——用 `Directory.GetDirectories(root,"Support")`
  只扫了 RoamableRootFolder 的**直接子目录**，而 Support 在 `chs\` 深一层。
- 修复：`PatLib.SupportDirs()` 改为**递归**搜 RoamableRootFolder + `%APPDATA%\Autodesk`
  下所有名为 Support 的目录，并记录 root 值到 trace；写完立即重试 CustomDefined。
  即使本次仍失败，pat 已在支持路径里，重启 CAD 后 PreDefined 必命中。

### UI：名称 + 图案预览 两列
- 面板每行 = 左列名称按钮 + 右列 100×22 图案预览（白底描边 Border + Image），
  点名称或预览都触发填充；预览由 `.pat` 线定义直接渲染（PatLib.Render）：
  - 定义来源：内嵌资源 → `%LocalAppData%\PicFillExt\pat\` → roaming 的
    acad.pat / acadiso.pat（GBK 转码后按 `*图案名` 定位段，折行合并、分号注释跳过）；
  - 线族按"旋转矩阵 + 线族偏移向量"画平行线，虚线用 Pen.DashStyle，
    密度自适应（最密线族间距≈7px，f 限 0.8~8）；
  - SOLID 画灰底，无定义画对角线占位。
- 面板底部加「设置」按钮 → 独立设置窗口（快捷命令别名一并搬进设置页）。

### 设置页：条目管理 + 拾取替换
- 两列列表（名称/参数 + 预览），点行选中：
  - 左侧 **＋/－**：＋复制选中条目新增（Code=U+时间戳），－删除选中条目；
  - 右侧 **拾取**：选中条目 → 隐藏宿主窗口 → `Duotab_PicFillPick` 命令上下文
    `GetEntity`（限定 Hatch，渐变拒绝）→ 读取 PatternType/PatternName/PatternScale/Layer
    + `GetPatternDefinitionAt(i)`（返回 `PatternDefinition` 对象：Angle/Base/Offset/GetDashes）
    → 替换条目并恢复窗口、回写结果。
- 拾取到的图案若没有文件来源（自定义图案）：用定义生成 .pat（`*名称` + 线定义行，
  不变式数值 G12）→ 写 LocalAppData + Support 目录（RegisterPatFile）→ 之后
  CustomDefined/PreDefined 可直接用。UserDefined 单线转成一行 pat，图案名 PicFill_Uxx。
- 条目目录持久化到 settings.json（Catalog=null 时用 LSP AC_Tbl 默认 15 条）；
  设置版本号机制：改动后面板下次打开自动重建。

### 本版踩坑
- **`Hatch.GetPatternDefinitionAt` 不是 out 参数组**：本机 AcDbMgd（2020）只有
  `GetPatternDefinitionAt(int)` 返回 `Autodesk.AutoCAD.DatabaseServices.PatternDefinition`
  （属性 Angle/BaseX/BaseY/OffsetX/OffsetY + `GetDashes()`）。
- `Hatch` 仍无 `PatternFile`（v1.1 已踩）；`DoubleCollection`/`Vector`/`Image`/`Color`/
  `TextAlignment`/`ScrollBarVisibility` 与 Autodesk 同名歧义，全部 using 别名解决；
  `PicFillSettings.Catalog` 属性与 `Catalog` 类重名导致 CS0120，类改名 `FillCatalog`。
- accoreconsole 探针（验证 CustomDefined 免重启行为）因 AutoCAD GUI 正占用许可
  （ErrorStatus=53）无法运行——改用 trace 埋点让真实 CAD 运行时自证，见 trace 的
  `CustomDefined 尝试 ... FindFile=` 行。
- 设置页拾取用 `Window.GetWindow(this)` 拿宿主窗口隐藏/恢复（含 Duotab 自带设置页）。

### 本版踩坑
- 命令上下文里 `Editor.TraceBoundary` 必须在未 `LockDocument` 的状态下调用（加锁会抛
  `eNotApplicable`），取回边界后再开事务建 Hatch，边界曲线（非库驻留）在事务提交后 Dispose。
- `Hatch.SetHatchPattern(PreDefined, 名)` 对未加载的自定义图案抛 `eInvalidInput`
  —— 必须 try/catch 并先 `hatch.Erase()` 回滚再提示，异常逃出回调 = CAD 致命错误。
- 对象填充 `AppendLoop(HatchLoopTypes.Default, ids)` 前要先 `AppendEntity + AddNewlyCreatedDBObject`
  让 Hatch 落库（与 PutColExt 灌芯同坑）。

## v2.1.0（2026-11-23）—— 预览修复 + 三列面板 + 设置分列编辑

- **预览修复（关键 bug）**：.NET 正则多行模式下 `$` 只锚定 `\n` 前、不匹配 `\r` 之前，
  pat 文件是 CRLF 行尾 → 头部 `*图案名,...\r` 永远匹配失败 → 所有图案解析出 0 行，
  预览全部显示占位对角线。行尾正则改用 `.*$`（`.` 匹配 `\r` 不匹配 `\n`）。
- 预览自适应改为按各线族间距**中位数**归一（原取最小值），相对疏密与虚线节奏更保真；
  密族间距下限 1.2px 防摩尔纹。
- 面板改三列：名称 | 比例 | 预览（比例 0 显示 —），宽 380。
- 设置页条目分列：名称/比例/图层为行内编辑框（LostFocus 提交，非法输入回退），
  图案列只读（点「拾取」替换），带表头行；目录编辑直接落到 settings.json。

## v2.1.1（2026-11-23）—— 设置列表布局修复 + GLASS 内嵌 + 面板比例可编辑

- **设置页修复**：行内 Grid 忘了加 ColumnDefinitions，五个元素全部落在隐式第 0 列叠加、
  最上面的预览盖住编辑框 → 行网格列宽复制外层 grid，名称/图案/比例/图层/预览各就各位。
- **飘窗（GLASS）修复**：浩辰内置 GLASS，但 AutoCAD 2020 的 acad.pat/acadiso.pat 都没有
  → 取坚果云 GOST_GLASS.pat 改名 `*GLASS` 内嵌（pat/Glass.pat），预览与填充兜底共用。
- 面板比例列改为可编辑 TextBox：失焦提交（InvariantCulture 解析），非法输入回退旧值，
  保存进 settings.json；0 = 不适用。

## v2.1.2（2026-11-23）—— 设置行被压进第一列（跨列缺失）

- v2.1.1 仍不对的根因：行 Border 加入外层表格时只 SetRow 没 SetColumn，默认第 0 列。
  v2.0 第 0 列是星号列侥幸可用；v2.1 名称列改固定 88px 后整行被压进 88px，右四列全被裁掉。
- 修复：Grid.SetColumnSpan(border, 5)。WPF 教训：嵌套 Grid 里放"整行"容器必须显式跨列。

## v2.2.0（2026-11-23）—— 颜色列 + 布局调整

- 设置列表加「颜色」列：点色块弹出 16 色色板（含「按层」），选定即存 settings.json；
  填充时非空颜色以 FromRgb 覆盖 Hatch 实体颜色（两个填充分支都生效），null=随图层。
- 图层列改弹性宽度 + 窗口加宽 660×480，长图层名（S-板配筋-填充-灰度）不再截断。
- ＋/－ 移到「拾取图案」（原拾取）按钮下方；应用旁加「取消」（关窗）与
  「恢复默认」（确认后条目重置为 LSP 默认 15 条）。

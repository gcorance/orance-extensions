# QuickSelectExt —— Duotab 快速选择扩展

移植 `orancetools2026.lsp` 的 `XC#QUICKSELECT`（小菜快速选择）为 AutoCAD Duotab 的 .dtx 扩展。

## 使用流程（与原版一致）

1. 输入命令 `QS`（或点扩展按钮）→ 命令行提示：
   `请选择样板实体 <回车/空格-沿用上次模板, Esc-取消命令> [H-帮助/N-块属性显示/B-动态块特性显示]:`
2. **点选一个样板实体** → 面板按该实体的类型与**自身当前值**自动生成条件（每个属性一行，值已填好），在此基础上改值/换运算符即可。
3. **回车或空格** → 不选样板，直接沿用**上次使用的模板**（类型 + 条件 + 范围）打开面板。
4. **Esc** → 取消整个命令，不弹面板。

## 功能

- **样板驱动**：类型自动锁定为样板实体类型；属性值预填样板实体的实际值（含长度、面积、块名、文字内容等计算属性）。
- **块属性 / 动态块特性**（原版 N/B 键）：样板为图块时把块属性逐项列为 `属性 · 标记` 条件；样板为动态块时把动态块特性逐项列为 `特性 · 名称` 条件。设置页可设默认开关。
- **实体类型 22 种**，各带对应属性表（对应原版 `LST2`）。
- **运算符**：`= /= > < >= <= 包含 不含`，多条件 AND。
- **搜索范围**：整个图形 / 当前选择集（无则提示框选）。
- **结果**：置为 CAD 隐含选择并回写命令行；「选择」成功后自动关窗；「仅计数」不改选择集。
- **预设**：条件可命名保存；设置页管理预设、块属性开关、快捷命令（默认 QS）。

## 工程

```
QuickSelectExt.csproj     net48 + WPF，引用 AcMgd/AcDbMgd/AcCoreMgd + AutoCAD Duotab.dll
QuickSelectExtension.cs   模型 / 属性目录 / 过滤引擎 / 样板采样 / 面板 / 设置页 / 图标
pack_dtx.py               DLL → .dtx（前 16 字节随机密钥 + 循环 XOR）
```

## 构建与部署

```bash
dotnet build -c Release
python pack_dtx.py bin/Release/QuickSelectExt.dll QuickSelect.dtx
# 复制 QuickSelect.dtx 到 <Duotab 安装目录>\extensions\
```

## 与 LSP 原版的差异

- `ssget` 只按实体类型取候选，全部条件在托管侧判定——不再依赖 DCL 通配转义，计算属性（长度/面积/块名）与普通属性用同一套比较逻辑。
- 原版「按句柄 / 按 APPID 扩展数据 / 上次选择集」入口暂未移植（DXF -3 过滤留作二期）。
- 模板持久化于 `%LocalAppData%\QuickSelectExt\settings.json`（替代原版 `%temp%\ss_filter.txt`）。

## 实现要点：为什么"选择"要绕一圈命令

面板按钮的事件回调运行在 WPF 消息循环里，**不在 CAD 命令上下文**。在这种状态下调用
`Editor.SelectAll / SelectImplied / GetSelection / SetImpliedSelection`（哪怕套了 `LockDocument`）
会让 AutoCAD 直接致命错误退出。

因此执行链路被拆成两段：

1. 按钮回调（WPF）：收集条件 → 存 `Last*` 模板 → 关窗 → 把请求塞进 `QuickCommand.Pending`
   → `CommandClick.SendCommand("Duotab_QuickSelectRun", true)`；
2. 命令回调（CAD 上下文）：`QuickSelectClass.RunPending()` 消费请求，跑 `FilterEngine.Run`、
   设隐含选择集、回写命令行。这里**不加** `LockDocument`（命令上下文已持锁）。

两条内部命令：`Duotab_QuickSelect`（开面板）、`Duotab_QuickSelectRun`（执行筛选）。

## 已修的致命错误：选完样板实体弹面板就崩（v1.5）

**现场**：AutoCAD 自带的 `%LOCALAPPDATA%\Temp\acminidump.dmp` 解析结果 —— `0xC0000005` 读地址 `0x0`，
出错指令不在任何已加载/已卸载模块内（JIT 代码堆），栈为 `accore/acdb23 → Acmgd → WPF Dispatcher → JIT`。

**真因**：`Catalog.C()` 造出来的计算属性（长度/面积/角度…）`Options` 字段是 **null**，
`CondRow.BuildValues()` 里 `foreach (var kv in p.Options)` 直接空引用。这个异常从
`CommandCallback` 逃回 AutoCAD，就成了致命错误（换成 try/catch 后就变成弹框报错）。

**修法**：
- `PropertyDef.Options` 给默认空列表；
- `CondRow.BuildValues()` / `RebuildRows()` 全面防空（`p.Options`、`_owner`、空属性集）；
- 命令回调整体 try/catch + 面板 `Dispatcher.UnhandledException` 兜底，异常不再外泄；
- 开窗改 `Dispatcher.BeginInvoke(Background)`，等命令结束再弹面板。

**回归验证**：`tools/hosts/QS_Host` 是脱离 CAD 的 WPF 宿主，可带样板直接构造面板：

```bash
QSHost.exe            # 无样板（沿用上次模板）
QSHost.exe sample     # 多段线样板
QSHost.exe block      # 图块样板（含块属性 + 动态块特性）
```

诊断日志：`%TEMP%\QuickSelect_trace.log`（每步即时落盘，崩溃后最后一行即崩溃点）。

## 界面（v1.6 起，仿原版 DCL）

```
样板：多段线（句柄 2A1F，图层 梁-实线）
实体类型 [轻多义线 v]   预设 [      v] [载入]
[x] 在整个图形中搜索（不勾选 = 先框选一个范围）
──────── 通用 ────────
[x] 所在图层   [= v] [梁-实线        ]  实体图层
[x] 实体线型   [= v] [ByLayer        ]  实体线型
...
──────── 轻多义线 ────────
[ ] 固定宽度   [= v] [               ]  容差
──────── 附加过滤 ────────      （图块样板：块属性 / 动态块特性）
[已勾选 N 项：...]   [存为预设][仅计数][手选][全图][取消]
```

### 两种范围（v1.7）

| 按钮 | 行为 |
|---|---|
| **手选** | 关面板 → 命令行提示「请选择搜索范围（框选/点选，回车 = 整个图形）」→ 在范围内按类型 + 条件过滤 → 结果置为选择集并高亮 |
| **全图** | 不做范围提示，直接在当前空间按条件过滤 → 结果置为选择集并高亮 |
| **仅计数** | 全图统计，不改变当前选择集，结果回写到面板 |

执行后对象处于 **pickfirst 选中状态（高亮 / 夹点可见）**：实现上用
`Editor.SetImpliedSelection(ids)` + `Editor.UpdateScreen()`，并在 PICKFIRST=0 时自动置 1
（PICKFIRST 关闭时该 API 无效、对象不会高亮）。
命令行会回报「手选范围内 128 个该类型对象，匹配 9 个，已选中（高亮显示）」。
手选范围里混着别的类型没关系——先按类型筛，再逐条判定条件。

### 数值匹配规则（v1.8 修正）

- 之前：样板值 `0.####` 只留 4 位小数 + 容差固定 `1e-6` → **样板自己都匹配不上**
  （1234.56789 预填成 1234.5679，差 8.8e-6 > 1e-6），AND 条件下一票否决，全图 0 命中。
- 现在：样板值用 `NumStr()`（整数不带小数点、小数 12 位有效数字）全精度回填；
  容差改为**相对 1e-6**（`max(1e-9, |输入值|*1e-6)`），取样→预填→比对全程不失真。
- 注意：手输"四舍五入"的粗略值（如 1234.57）不一定命中，请重新取样或改用 ≥/≤。


- **勾选 = 启用该条件**；每行是「复选框 + 属性名 + 运算符 + 值 + 提示」，与原版一致。
- 分组：`通用`（图层/线型/颜色/线宽/比例/长度/面积）、`<图元名>`（该图元专属属性）、`附加过滤`（块属性 / 动态块特性）。
- 属性名、分组、提示都来自 `PropertyDef`，**必须是属性（property）而不是字段**，否则 `DisplayMemberPath` 绑不上会显示空白。
- `DockPanel` 的最后一个子元素会填满剩余空间：必须先 `Add(top)`、`Add(bottom)`，最后 `Add(scroll)`，否则按钮区会被挤到右侧盖住表单。


### 图块（INSERT）支持（v1.9.1）

原版 LSP 的 INSERT 属性表是
`((-4 . 图块)(10 . 图块位置)(2 . 图块名称)(41/42/43 . 比例)(50 . 旋转角度)(66 . 伴随属性))`，
外加 FJ4/FJ5/FJ6 三个附加项：`EffectiveName`（有效块名）、`IsDynamicBlock`（是否动态块）、`IsXRef`（是否外部引用）。
本版按此补齐：

| 条件 | 键 | 取值 / 说明 |
|---|---|---|
| 图块名称 | `2` | 动态块取动态块的可见名（不是 `*U12` 这类匿名名） |
| X / Y / Z 轴比例 | `41` / `42` / `43` | `BlockReference.ScaleFactors` |
| 旋转角度 | `50` | 度 |
| 伴随属性 | `66` | 否 / 是（有块属性引用时为是） |
| 有效块名 | `BLKNAME` | 计算属性，同 FJ4 |
| 是动态块 | `ISDYN` | 否 / 是（FJ5） |
| 外部引用 | `XREF` | 否 / 是；读 `BlockTableRecord.IsFromExternalReference`（FJ6） |
| 图块位置 | `POS` | `x,y,z` 全精度字符串，可用「包含」按前缀/片段筛 |
| 属性值(任一项) / 属性数值 | `ATT` / `ATTNUM` | 拼接全部块属性文本后做文本/数值比较 |

修复的关键点：**`DxfNameOf` 缺 `BlockReference → INSERT`**。之前点选图块会掉进「所有实体」，
一个块条件都不出。现在 `DxfNameOf` 是唯一映射源（同时覆盖 `Dimension` 基类、`DBPoint→POINT`、
`Ole2Frame→OLE2FRAME`、`Wipeout→WIPEOUT`、`MLeader→MULTILEADER`），
`SamplePicker.Capture` 与 `FilterEngine.Run` 共用它，不会再出现"取样类型 ≠ 过滤类型"。

细节：

- 值列下拉显示 `否/是`，**内部仍存 `0/1`**（`FilterRow._valueAlias` 双向映射），
  数字化比较逻辑不受影响；提示列也改成 `否/是` 而不是"容差"。
- 文本条件先做**精确比较**，不命中才退化到通配 —— 匿名块名 `*U12` 里的 `*` 不会被当成通配符。
- 动态块特性的读取仍走 COM（`GetDynamicProperties`），已整体 try/catch，取不到就只是少几行条件。

## v1.9.2：UI 按 Duotab 基准配色（2026-11-20）

- 新增 DuotabUi 基准样式助手（调色板 + TemplateBinding 版按钮模板，与 LayerManagerExt 同款）。
- 主窗口：底色 AppBackground #FFF0F0F0；全部按钮走基准模板，「全图」为主按钮（蓝底白字，
  悬停 #FF00579C）；分组标题由蓝字改黑字加粗、分隔线 #FFE5E5E5；表单区边框 #FFE5E5E5；
  提示/摘要文字统一灰色次级（#FF808080）。
- 预设命名对话框：底色基准、确定=主按钮；设置页：保存=主按钮、删除选中预设=普通按钮。
- 已打包 QuickSelect.dtx 并双目录部署。

## v1.9.3：全选/全不选 + 分组复选框（2026-11-20）

- 主窗口底部左侧新增「全选」「全不选」按钮：一键勾选 / 取消全部过滤条件。
- 每个分组标题前加复选框：勾选 = 全选该组条件，再点 = 取消该组；部分勾选时显示不定态，
  随行勾选自动同步。
- 已打包 QuickSelect.dtx（81,424 B）双目录部署。

## v1.9.4：迁移到 shared/DuotabUi 共享 UiKit（2026-12-01）

按 duotab-dtx-dev skill §10/§11 新要求完成迁移（症状：工程内自绘 DuotabUi 类与共享
UiKit 并行，样式必然分叉）：

- **根因**：老工程升级三步批处理只做了「Merge 入口 + 禁用态换字色」，工程内
  `internal static class DuotabUi`（自绘调色板 + 按钮模板）仍在被引用。
- **修法**：
  1. 删除工程内自绘 DuotabUi 类，全部改走 `global::DuotabUi.UiKit`（防 CS0117 遮蔽）；
  2. 按钮/输入框/下拉统一走 UiKit 工厂（MakeButton / MakeTextBox / MakeComboBox，
     主题包样式键 DuotabPrimaryButton / DuotabSecondaryButton / DuotabTextBox /
     ComboBoxStyle1 优先，代码模板兜底）；
  3. 窗口骨架 DressWindow（布局取整 / AppBackground / 12 号雅黑 / 不进任务栏），
     预设命名对话框根留白改 10（规范 §10.3-6）；载入按钮 24 → 28；
  4. 表单区白底 → NormalBackground 令牌；「载入」等次按钮悬停/按压/禁用改走
     共享模板（悬停亮边 BlueBrush、禁用换 WeakForegroud 字色）。
- 验证：0 警 0 错；`theme/extensiontheme` BAML 已确认编入程序集（§11.5）；
  QuickSelect.dtx 91,664 B 双目录部署。

## v1.9.4.1：复选框套宿主圆形点选样式（2026-12-01）

- 症状：过滤行 / 分组标题 / 设置页的复选框仍是 WPF 默认黑色方勾，与基准不符。
- 根因：宿主 CheckBoxDictionary 的 7 种复选框全部是**具名样式键**、没有隐式样式，
  代码里 new CheckBox 不套键就落回 WPF 默认模板。
- 修法：三处 CheckBox（FilterRow 勾选、分组标题、设置页 N/B 开关）统一
  `SetResourceReference(StyleProperty, "NormalRadioLikeCheckBox")`（基准 §2：
  16×16 圆形点选，选中/悬停边框强调蓝 #FF0261BF），宿主字典缺失时保持默认外观。
- 已重打包双目录部署（解密哈希与 DLL 一致）。

# LayerManagerExt —— Duotab 图层管理扩展

移植 LSP `orancetools2026.lsp` 中 `orance#Layer_Management`（TongMsk 常用图层管理 by GaoChen）为 AutoCAD Duotab 的 .dtx 扩展。

## 功能
- 面板分 7 组（竖向构件/梁图/板图/通用/通用1/节点/其他），共 55 个预定义图层，逐字对应 `lay:tongmsk` 的定义表（名称/线型/ACI颜色/是否打印/说明）。
- 点击图层按钮：
  - 图层不存在 → 自动创建（含线型加载：`DASH→DASHED`、`CENTER`，缺则从 acad.lin 装载）并写入说明、打印属性 → **置为当前层**（对应 `lay:newLayer-clayer`）；
  - 图层已存在 → 仅同步打印属性与说明（不覆盖用户改过的颜色/线型）→ 置为当前。
- 按钮底色 = 图层 ACI 颜色；不打印层显示 "⃠" 前缀；当前层蓝色描边；顶部支持按层名/说明搜索过滤。

## 工程结构
```
LayerManagerExt.csproj        net48 + WPF；引用 AcMgd/AcDbMgd/AcCoreMgd + AutoCAD Duotab.dll
LayerManagerExtension.cs      IDTExtension 实现（LayerManagerClass）+ 纯代码 WPF 面板（LayerManagerView）
pack_dtx.py                   DLL → .dtx 打包（前16字节随机密钥 + 循环 XOR）
```

## 构建与安装
1. 修改 `csproj` 中 AcMgd / AutoCAD Duotab.dll 的 HintPath 到本机路径。
2. `dotnet build -c Release` → `bin/Release/LayerManagerExt.dll`
3. `python pack_dtx.py` → 生成 `LayerManager.dtx`
4. 把 `LayerManager.dtx` 放入 Duotab 的 `extensions` 目录，重启 Duotab，在扩展列表中启用「图层管理」。

## 实现要点（对齐 Duotab 宿主约定）
- 实现 `Duotab.FucPackage.IDTExtension`；`Guid` 固定为 `5A1C9E42-8B3D-4F76-9E21-C7D0A31B6E08`（商店/更新比对用）。
- `HeaderView` 返回面板 UI；`Command => null`（纯面板型，模式 A）。
- 文档操作前 `doc.LockDocument()`（WPF 线程点击不直接改库）；`Dispose()` 无需清理（未挂事件/Overrule）。
- 未使用 XAML/BAML，UI 全部 C# 代码构建，避免与宿主主题资源耦合。

## 与 LSP 原版差异
- 原版 55 层中的空说明层（如 `S-板配筋-索引`）保留空说明。
- 原版"图层状态管理"（Layer#State#Management）暂未移植，可作为扩展二期（加 SettingView 或组内保存/恢复槽位）。

## v3.2：独立 WPF 设置窗口（2026-11-17）

用户诉求：快捷键只在 Duotab 扩展管理里设置；主面板加按钮跳到一个独立 WPF 设置窗口，
按分组显示图层、可过滤、颜色用选择器、线型也选；正常工作点图层后自动关窗。

- **快捷命令**仍只在 Duotab「扩展管理 → 图层管理 → 设置页」里改（有「应用」按钮即时生效），
  面板里不重复放别名输入。
- **主面板底部**改为「设置」+「关闭」两个按钮；「设置」打开 `LayerSettingsWindow`（模型无关，
  `ShowSettingsWindow()` 走 `DocWindow.Dispatcher`）。
- **LayerSettingsWindow**：
  - 顶部过滤框：按 图层名 / 分组 / 说明 过滤，支持 `*` `?` 通配，底部显示「匹配 N / 共 M」。
  - 中部按 `GroupBox` 分组显示，标题带数量；每行 = 置为当前 | 图层名 | 颜色块 | 线型下拉 | 打印 | 说明。
  - 颜色块 → `LayerColorPicker`：仿 AutoCAD 索引色布局（1-9 一行、24 列 × 10 行 = 10-249、250-255 灰阶），
    点色块即选中关闭。颜色存 ACI 号。
  - 线型下拉：当前图线型表（`LinetypeTable`）+ 常用线型兜底，可编辑手输。
  - 底部：保存 / 添加图层 / 删除选中（先单击选中一行）/ 恢复出厂 / 关闭。
- **自动关窗**：双击图层行或点「置为当前」= 应用到 CAD（建层、设颜色/线型/打印、置为当前）并
  立即 `Close()`；主面板点任意图层后也联动 `CloseSettingsWindow()`，避免两个窗口都挂着。
- 踩坑：脱离 CAD 的调试宿主里，`Autodesk.AutoCAD.*` 的 JIT 解析失败发生在方法入口，
  写在方法体内的 try/catch 拦不住 —— `AciPalette.Brush` / `ReadCadLinetypes` /
  `ReadCurrentLayerName` / `SetLayerCurrentCore` 都拆出 `[MethodImpl(NoInlining)]` 外层包 try；
  ACI 配色另加了近似 HSV 兜底表，宿主里也能看到正常色块。
- 调试宿主：`tools/hosts/LM_Host`（`LMHost.exe` / `settings` / `picker` 三种模式 + QSCap 截图）。

## v3.3：行内 − / + 增删 + 导入导出（2026-11-17）

用户反馈：设置窗口里的「置为当前」按钮没用（点它不会切层），要求换成 `−` / `+`，并把预设改成可导入导出。

- **行首两枚小按钮**（原「置为当前」位置，宽 56）：
  - `−` 删除该行图层预设（带确认框）；
  - `+` 在本行**后面插入一个副本**：分组 / 线型 / 颜色 / 打印 / 说明全部照抄，名称加 `-副本` 后缀；
    重名时自动追加序号（`X-副本`、`X-副本2`…，由 `UniqueName()` 保证表内唯一）。插入后自动清空过滤框，保证新行可见。
- **去掉「置为当前」与双击应用**：设置窗口只负责编辑预设，实际切层仍在主面板点行（点完自动关窗并联动关设置窗）。
  双击行现在无特殊行为，避免误触以为「切层失败」。
- **底部按钮**：`导入` / `导出` / `保存` / `添加图层` / `删除选中` / `恢复出厂` / `关闭`。
- **文件格式 `*.layers.json`**（UTF-8，DataContractJsonSerializer）：
  ```json
  {"App":"LayerManagerExt","Version":1,
   "Layers":[{"ColorIndex":3,"Description":"…","Group":"竖向构件",
              "Linetype":"Continuous","Name":"S-钢柱-尺寸","Plottable":true}]}
  ```
  - 导出：默认文件名「图层预设.layers.json」，导出的是**当前表内全部**预设（含未保存的改动）。
  - 导入：弹出三选一 —— 是 = 替换全部；否 = 合并追加（重名自动改名，不覆盖现有）；取消 = 放弃。
    导入后只改内存表，点「保存」才写入 `settings.json`。
  - 新增模型 `LayerPresetFile`（App / Version / Layers），与 `settings.json` 的 `LayerDef` 共用字段定义。
- 校验：`LM_Host.exe io` 模式做 JSON 往返（51 个图层，7,835 B，App/Version/字段全部还原）。
- 产物 `LayerManager.dtx` 49,168 B（v3.3.0.0），双目录部署；截图 `LM_Host/_shot9_crop.png`。

## v3.4：设置页只留快捷命令 + UI 按基准配色（2026-11-20）

按 duotab-dtx-dev skill 的 Duotab UI 样式基准统一外观。

- **扩展管理设置页（SettingsView）只保留快捷命令设置**：快捷命令输入框 + 「应用」按钮 + 一行反馈文字；
  原来的图层 DataGrid、保存 / 恢复出厂预设按钮、说明文字全部移除——图层预设的编辑只走独立设置窗口。
- **新增 `DuotabUi` 基准样式助手**（代码构建面板用）：基准调色板（AppBackground #FFF0F0F0、
  NormalBackground #FFFBFBFB、边 #FFE5E5E5、悬停 #FFF6F6F6 / 按压 #FFF0F0F0、强调蓝 #FF0063B1、
  浅蓝选中 #FFE5F3FF）+ 基准按钮 ControlTemplate（FrameworkElementFactory 构建，圆角 5、
  悬停/按压/禁用三态、FocusVisualStyle=null、ContentPresenter 对齐走 TemplateBinding）。
- **主面板**：窗口底色 #FFF0F0F0；分组标题条 #FFE5E5E5 圆角 5；图层按钮改基准白底圆角 5
  （当前层边框 #FF0063B1、1.5px）；底部 设置/关闭 按钮走基准模板。
- **独立设置窗口**：底色 #FFF0F0F0；导入/导出/添加/删除/恢复出厂/关闭走基准模板，保存=主按钮（蓝底白字）；
  过滤标签改灰色次级文字；选中行底色 #FFE5F3FF；行内 − / + 小按钮同基准模板。
- 版本 3.4.0.0，已打包双目录部署。

## v3.4.1：修「保存」空白按钮 + 去掉扩展管理说明（2026-11-20）

- 修复：基准按钮模板 Border 背景此前写死 NormalBackground、未走 TemplateBinding，
  主按钮「保存」的蓝底被覆盖成白底 + 白字 → 显示为空白按钮。现背景/边框走
  TemplateBinding，主按钮用独立模板（悬停 #FF00579C / 按压 #FF004B87）。
- 扩展管理详情页的 Description 置空（不再显示长说明文字）。
- 已重新打包并双目录部署。

## v3.4：选中物体置入图层（2026-11-26）

需求：先选中物体，再点图层，把选中的物体放进该图层；主面板（Q1 命令窗口）加复选框控制这个功能。

- **主面板底部复选框**「选中物体置入图层」（在 设置 / 关闭 之前），状态即时写入 `settings.json`
  （`ExtensionSettings.MoveSelectedToLayer`，默认 false，无需再点保存）。
- **点击图层按钮的行为**：
  1. 先 `SetLayerCurrent(def)` —— 建层（缺线型自动从 acad.lin 加载）、设颜色/线型/打印、置为当前；
  2. 若复选框勾上，再 `MoveSelectionToLayer(def)`：用 `Editor.SelectImplied()` 读 PICKFIRST 预选集。
     有选中 → `doc.LockDocument()` + 事务里逐个 `Entity.LayerId = 目标层`；没有选中 → 静默跳过（只切当前层）；
  3. 关面板 + 联动关设置窗（原有行为不变）。
- **容错**：逐实体 try/catch —— 锁定图层里的对象单独失败不拖累整批，命令行回报
  「已将 N 个对象置入图层 X（M 个失败：可能位于锁定图层）」。无活动文档 / 图层不存在返回 -1 并给出原因。
- **API 注意**：AutoCAD 2020 的 `Editor` 没有 `GetSelectionImplied()`，读预选集要用 **`Editor.SelectImplied()`**；
  `PromptStatus` 在 `Autodesk.AutoCAD.EditorInput` 命名空间（本文件未 using，需全限定）。
- 校验：`LM_Host.exe io` 增加 `ExtensionSettings` 往返 —— `MoveSelectedToLayer=True` 可正确存取；主面板截图
  `_shot10_crop.png` 确认复选框位置与面板布局。
- 产物 `LayerManager.dtx` 51,216 B（v3.4.0.0），双目录部署。

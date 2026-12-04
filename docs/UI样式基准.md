# Duotab UI 样式基准（所有扩展面板默认遵循）

> 来源：用 REA（托管元数据分析）+ 运行时 BAML→XAML 导出器逆向
> `AutoCAD Duotab.dll`（4.1.9813）内嵌的 `ResourceDictionary/*.baml`，
> 并反编译 `DtxContextMenu.dll` 的 `WheelMenu.Palette` / `DuotabTheme` / `CadTheme`。
> 完整真值 XAML 见 `docs/duotab-ui-dump.txt`（本机生成，不入库）（每个 KEY 一段，可直接抄）。
> Duotab 升级后可用 本机技能目录的 `scripts/style_dump/`（不入库） 重新导出核对。

## 0. 主题机制（怎么拿到这些样式）

`DtxContextMenu` 的 `CtxMenu2016.Editor.DuotabTheme.Merge(host)` 把宿主 12 个字典
合并进面板 `host.Resources.MergedDictionaries`（失败静默跳过）：

```
FontDictonary / VarDictionary / TextBlockDictionary / CheckBoxDictionary /
TextboxDictionary / ButtonDictionary / PathDictionary / ComboBoxDictionary /
ComboBoxItemDictionary / ScrollViewDictionary / RadioButtonDictionary / ContextMenu
```

- pack URI 形式：`/AutoCAD Duotab;component/ResourceDictionary/xxx.xaml`（Relative 或绝对均可）。
  **扩展不需要引用 DtxContextMenu 程序集**——自己逐字典 try/catch 合并这 12 个 URI 即可
  （每个 `new ResourceDictionary { Source = new Uri(...) }` 独立 try/catch + Trace，宿主缺失时静默跳过走回退样式）。
- 之后在面板里直接 `Style="{DynamicResource 键名}"`、`{DynamicResource Blue}` 即可。
- 提示字典：`ToolTipDictionary.xaml`（`MergeToolTips` 单独合并）。
- 明暗主题：`Themes/DarkTheme.xaml`、`Themes/LightTheme.xaml`（含同名键覆盖，
  如 Foregroud/SubForegroud/BorderBackground）。`CadTheme.IsLight()` 用
  `DocumentViewModel.Instance.Background` 亮度 ≥0.5 判定明色。
- 强调色（Accent）：`DuotabTheme.AccentColor()` = `DocumentViewModel.ActiveColor`，
  取不到时回退 `#FF0078D4`；想跟随用户主题用 `DuotabTheme.BindAccent(obj, prop)`
  （OneWay 绑定 ActiveColor）。

## 1. 颜色调色板

### VarDictionary（浅色基色，所有扩展默认用这套）
| 键 | 值 | 用途 |
|---|---|---|
| Foregroud | #FF000000 | 主文字 |
| SubForegroud | #FF808080 | 次级文字 / 禁用文字 |
| WeakForegroud | #FFC1C1C1 | 弱化文字 |
| TitleForeground | #FF777777 | 标题文字 |
| AppBackground | #FFF0F0F0 | 应用底色 |
| NormalBackground | #FFF8F8F8 | 常规底色（按钮默认底） |
| NormalBorderBackground | #FFFBFBFB | 按钮底（比 NormalBackground 更亮） |
| HoverBackground | #FFF6F6F6 | 悬停底色 |
| NormalBorder | #FFE5E5E5 | 默认边框 |
| TextBorderColor | #FFE1E1E2 | 输入框边框 |
| ShadowBorder | #FF868686 | 输入框聚焦下划线 |
| Highlight / HighliteBorder | #FF0066C0 | 选中/强调 |
| Blue | #FF0063B1 | 品牌蓝（选中态） |
| BlueBrush | #FF008BFF | 亮蓝 |
| DownBlueBrush | #FF0067BD | 按压蓝 |
| HoverBlueBrush | #FF46ABFF | 悬停蓝 |
| LightBlue | #FFE5F3FF | 浅蓝底 |
| Green | #FF165A35、Red | #FFD13438、Rose | #FFF46B6F、Brown | #FF9D5D00 | 语义色 |
| BlueColor | #FF0063B1（Color 类型） | 需要纯 Color 时 |

### DarkTheme 覆盖（暗色下同名键变体）
Foregroud=#FFFFFFFF、SubForegroud=#FFD3D3D3、BorderBackground=#22FFFFFF、
Red=#FFD13438（同浅色）、暗色面板悬停 #44FFFFFF、按压遮罩 #10000000、
浅色面板悬停 #FFEAEAEA / #FFF6F6F6 / #FFF0F0F0。

### DtxContextMenu 右键菜单运行时配色（WheelMenu.Palette，硬编码冻结笔刷）
Text=#FF1E1E1E、SubText=#FF808080、WeakText=#FF9A9A9A、Danger=#FFCD5C5C、
HoverRow=#FFF0F0F0、Surface=#FFFFFFFF、Accent=同上（回退 #FF0078D4）。

### 字体
- `JetBrainsMono`：/Fonts/JetBrainsMono[wght].ttf（数字/代码对齐场景用）。
- `AwesomeKey`（Segoe Fluent Icons）+ `IconText` 样式：图标字形统一用
  `Style="{DynamicResource IconText}"` 的 TextBlock 渲染（FontSize 8/14/16 常见）。
- 正文字号 12，辅助 13，图标 16；右键菜单行高 28，编辑面板行高约 24–30。

## 2. 复选框（CheckBoxDictionary.xaml，7 种）

| 键 | 形态 | 关键参数 |
|---|---|---|
| `SlideToggle` | 开关滑条 | 32×16，外框 CornerRadius 8、**BorderBrush 即强调色绑定（见 §8）**；滑块 12×12 CornerRadius 6，Canvas.Left 2→16 动画 0.1s；关：透明轨道 + 灰环/灰块 #FF808080；关态悬停：环与块轮廓亮显为强调色；开：轨道无边框纯强调色 + 白块；禁用+关 Opacity 1、禁用+开 0.6。**菜单实际显示 28×14（套 ScaleTransform 0.875，见 §8）** |
| `NormalRadioLikeCheckBox` | 圆形勾选点 | 圆 16×16 CornerRadius 8，边 #FFE0E0E0、底白；勾=#FF0261BF 同心圆(EllipseGeometry r6)；选中/悬停时边框变 #FF0261BF |
| `ButtonLikeCheckBoxStyle` | 按钮式整块 | CornerRadius 5、边 #FFE5E5E5、底 #FFFBFBFB；悬停 #FFF6F6F6、按压 #FFF0F0F0；选中=底 Blue + 白字；禁用 Opacity 0.5；FocusVisualStyle=null |
| `OutborderCheckBoxStyle` | 带外框标签 | Padding 5,0、CornerRadius 5；选中底 #FFCCE8FF + 边 #FF99D1FF；悬停 #FFECECEC |
| `WeakCheckBox` | 弱化行内 | 悬停底 #FFEAEAEA、CornerRadius 5；选中字色 #FF0054A6；禁用 Opacity 0.6 |
| `CheckBox`（隐式键） | 图标勾选行 | 左侧 16px Fluent 图标字形代替勾框；悬停 #FFEAEAEA；未选中弱字色；禁用 0.6 |
| `ExpandCheckBox` | 展开箭头折叠条 | 右侧箭头 10×10，IsChecked→Angle -90° 0.2s 动画 |

规则：所有变体 FocusVisualStyle=null（隐式样式除外）、禁用一律 Opacity 而非换色。

**接入规则（实测踩坑：QuickSelectExt 复选框黑色）**：除上表标注的隐式键外，
CheckBoxDictionary 里全部是**具名样式键、没有 TargetType 隐式样式**——代码里
`new CheckBox()` 不套键就落回 WPF 默认模板（黑方勾），合并了宿主字典也不会自动生效。
必须显式套键，两种写法：

```csharp
// 推荐：走共享 UiKit（含宿主缺失回退）
var cb = DuotabUi.UiKit.MakeCheckBox(host, "标签文字");

// 手写：SetResourceReference 挂键（键缺失时自动回退默认外观，不会崩）
cb.SetResourceReference(FrameworkElement.StyleProperty, "NormalRadioLikeCheckBox");
```

选型：行内"启用某条件"开关用 `NormalRadioLikeCheckBox`（圆形点选）；
成组多选标签用 `ButtonLikeCheckBoxStyle` / `OutborderCheckBoxStyle`；
开关滑条用 `SlideToggle`（§8）。注意这些模板大多**没有不定态（IsChecked=null）视觉**，
partial 状态会显示为未勾——需要三态就自绘或不用复选框表达。
Button/ComboBox 族同理（详见 §7 与 shared/DuotabUi 的 MakeButton/MakeComboBox）。

## 3. 右键菜单 / 下拉菜单（ContextMenu.xaml）

- **ContextMenu 样式**：背景 #FFFCFCFC、边框 #FFE5E5E5、CornerRadius 5、外边距 5；
  阴影 DropShadowEffect(Black, ShadowDepth=0, BlurRadius=10, Opacity=0.3)；
  ContextMenuService 偏移 -5,-5、无系统阴影；ItemsPresenter Padding 3。
- **MenuItem 样式**：Height 26、VerticalAlignment Center、Padding 12,0,40,0。
- **MenuItemControlTemplate1**：Border r5 透明底；列布局 24|*|Auto|15
  （Icon 24px 列 / Header / InputGestureText / 15px 收尾）；
  IsHighlighted → 底 #FFF0F0F0；按下 → 底 #FFF3F3F3 + 文字/图标 #FF808080；
  IsChecked → GlyphPanel 显示（对勾 Path，Fill=前景色）；禁用 Opacity 0.4。
- **Separator**：MaxHeight 1，BorderBrush #FFD7D7D7，Margin 5,0,4,0。
- **ZombieMenuItem**：无交互占位行（Height 26、无 Padding、纯 ContentPresenter）。

## 4. 滚动条与"滑块"（ScrollViewDictionary.xaml）

Duotab 主题**没有 Slider 控件样式**——扩展里的"滑块"一律指滚动条 Thumb（细条滑块）：

- 键：`NormalBarWdith=4`、`HoverBarWdith=10`（注意拼写 Wdith）、
  `ScrollBarDisabledBackground=#FFF4F4F4`。
- `MyScrollBarStyle`（隐式 ScrollBar）：轨道透明（RepeatButton 透明矩形），
  条底透明用 `{DynamicResource Background}`；默认宽/高 4（竖/横），
  Thumb 悬停 0.1s DoubleAnimation 4→10；Thumb 圆角 r4（RectangleRoundRadiusConverter）。
- `_Single` 变体（悬浮细条）：`ScrollBarThumb_Single` = Rectangle Fill #FFCACACA、
  悬停 #FF0261BF；`MyScrollViewer_Single` 模板把 PART_VerticalScrollBar 贴边
  （列 Auto、行 0 顶部），内容区 Margin 由 Padding 控制。
- 自绘滑条（需要真 Slider 视觉时）：轨道 4px、圆角 4、滑块 #FFCACACA/悬停 #FF0261BF，
  与滚动条视觉一致。

## 5. 按钮（ButtonDictionary.xaml）

标准按钮族（`NormalButtonStyle`/`HeaderPushButtonStyle`/`StackPushButtonStyle`/
`DataPagerButton` 共用模板）：Border CornerRadius 5、边 #FFE5E5E5、底 #FFFBFBFB；
悬停底 #FFF6F6F6、按压底 #FFF0F0F0、禁用 Opacity 0.6、FocusVisualStyle=null。

- `WeakButton` / `CreateTabButton`：透明底，悬停 #FFEAEAEA 遮罩；按压用
  #66FFFFFF 内层 Border 或 #FFDADADA 缩放动画（ThicknessAnimation 10→1）。
- `OverMaskButton`：悬停遮罩 #11000000、按压 #15000000（叠在图标上，即图标库的
  半透明覆盖按钮）。
- `SolidFillButton`：实心按钮，Foreground 白；悬停 #33FFFFFF、按压 #44FFFFFF+字 #88FFFFFF。
- `LinkedButton`：文字链接，Blue 字色、悬停 TitleForegroud、手型光标。
- `CloseButton`：Fluent 图标 ✕，字 #FFE81123，悬停 #FFF1707A + 旋转 90° 0.2s。
- `SolidBorderButton`：边框色=背景色（TemplateBinding），悬停同色 0.2 透明度内层。

## 6. 文本框 / 单选 / 下拉

- **NormalTextBox**：Border 1,1,1,0（下边 1px 由内层补）、CornerRadius 5、
  底 #FFFBFBFB、悬停 #FFFFFFFF、聚焦内层下划线 ShadowBorder #FF868686、
  SelectionBrush=Highlight、禁用字 #FF808080；水印字 #FFD3D3D3。
- **PlanTextBox/AloneEditableTextBox**：CornerRadius 3。
- **RadioButtonStyle**：Height 30、Padding 10,0、CornerRadius 5；
  选中底 #FF0066C0 + 白字；`NormalRadioLikeCheckBox` 同款圆形 16×16 #FF0261BF。
- **ComboBox**：CornerRadius 5、边 #FFCCCCCC、Glyph #FF606060；悬停边 #FFCCCCCC、
  按压 #FFCCCCCC；禁用底 #FFF0F0F0、边 #FFBFBFBF；Item 悬停/聚焦边 #FFF2F3F4。

## 7. 通用硬规则（写面板时直接遵守）

1. 一律 `FocusVisualStyle = null`（FocusVisualStyle={x:Null}）。
2. 禁用态用 `Opacity`（0.3–0.6 按控件类型），不改颜色。
3. 圆角：按钮/输入框 5，右键菜单条目 5，紧凑(3)用于暗色/小件，圆形开关 8。
4. 悬停/按压三色组：#FFF6F6F6 / #FFF0F0F0（浅色）；#44FFFFFF / #10000000（暗色）。
5. 强调蓝三件套：#FF0063B1（Blue）、#FF0066C0（Highlight）、#FF0261BF（勾选/滑块）。
6. 面板合并字典用 `DuotabTheme.Merge(host)` 套路（try/catch 每个字典），
   取样式一律 `FindResource`/`DynamicResource` + 静态回退值（DuotabTheme.Brush 套路）。
7. 明暗适配：颜色引用 `{DynamicResource Foregroud/SubForegroud/...}` 而非硬编码，
   需要判断时用 `CadTheme.IsLight()`（亮度法，回退明色）。
8. 动画统一 0.1s（滑条/悬停宽度）/0.2s（旋转、展开），全部 DoubleAnimation。
9. 行高：右键菜单 26（模板）/28（自绘轮盘行）；列表行 24–30；图标 16×16。

## 8. 菜单开关真值与复刻（DtxContextMenu 反编译确认，写带开关的面板必读）

> 依据：`本机反编译目录 `.workbuddy/tmp/dtx-src/`（不入库）` 反编译源码
> （`CtxMenu2016.Editor/ExtensionHeader.cs` 菜单行开关用法、
> `CtxMenu2016.Editor/DuotabTheme.cs` Toggle/BindAccent/AccentColor 实现）+
> `duotab-ui-dump.txt` SlideToggle 完整触发器。

### 8.1 菜单开关的准确构成

右键菜单行内的开关 **不是** 32×16 原样显示：

```
SlideToggle(32×16) + LayoutTransform = ScaleTransform(0.875, 0.875) → 视觉 28×14
DuotabTheme.BindAccent(checkBox, Control.BorderBrushProperty)      → 颜色绑定强调色
```

直接用 32×16 会比菜单"大一点"——必须加 0.875 缩放。

### 8.2 颜色机制（为什么"开启会变蓝色"）

SlideToggle 模板里 B（轨道）/T（滑块）/T2（内环）/Hover 全部取
`TemplateBinding Border.BorderBrush`，触发器只改结构不改色相：

| 状态 | 表现 |
|---|---|
| 关 | B Background 透明 + 灰环 #FF808080（B Border）、灰块 #FF808080（T） |
| 关态悬停 | Hover 环可见（BorderBrush=强调色）+ B 隐藏 + T2 可见（块轮廓变强调色）→ 亮显 |
| 开 | B BorderThickness=0（轨道即 BorderBrush=强调色）、T 白块、Canvas.Left 2→16（0.1s） |

强调色来源（BindAccent 复刻，宿主程序集引用 `Private=false` 即可直接用）：

```csharp
var vm = Duotab.ViewModel.DocumentViewModel.Instance;   // 在 "AutoCAD Duotab.dll"
BindingOperations.SetBinding(cb, Control.BorderBrushProperty, new Binding("ActiveColor")
    { Source = vm, Mode = BindingMode.OneWay, FallbackValue = AccentBrush() });
// AccentColor()：vm.ActiveColor.Color，取不到回退 #FF0078D4
```

### 8.3 回退自建模板的代码套路（宿主字典取不到 SlideToggle 时）

用 FrameworkElementFactory 逐项复刻，注意三个 API 坑：

1. `TemplateBinding` 用 `new TemplateBindingExtension(Control.BorderBrushProperty)`
   挂到 `Border.BorderBrushProperty` 等附加属性位置。
2. `BeginStoryboard` 用对象初始化器 `new BeginStoryboard { Storyboard = sb }`
   （部分目标框架无单参构造重载）。
3. 动画目标用附加方法而非属性：
   `Storyboard.SetTargetName(anim, "T")` + `Storyboard.SetTargetProperty(anim, new PropertyPath("(Canvas.Left)"))`。

触发器：IsChecked=true 的 Enter/ExitActions 各挂 0.1s DoubleAnimation(16/2) +
`B BorderThickness=0` + `T Background=White`；IsChecked=false 挂透明轨道/灰环/灰块；
`IsMouseOver && !IsChecked` 的 MultiTrigger 挂 `Hover Visible` + `B Collapsed` + `T2 Visible`。

### 8.4 行点击含开关时的误触发保护

开关模板内部含 Grid/Canvas（都是 Panel）。若外层行有
`MouseLeftButtonDown` 整行点击逻辑且判断 `OriginalSource is Panel`，点开关会误触发行命令。
处理：行处理器开头 `if (toggle.IsMouseOver) return;`。

### 8.5 跨面板全局参数同步（DemoSync 套路，BeamDemoExt 参考）

同一全局参数出现在多处 UI（插件页行开关 / 设置页开关）时：

- 静态事件 `Action<bool> Changed` + 统一写入入口
  `Set(ext, value)`：先查 `GetSettings()`，**值未变直接 return**（天然防循环），
  变了才写 + `ApplySettings` + 广播。
- 各面板订阅 `Changed` → 刷新控件 `IsChecked`（程序化赋值会再触发回调 →
  再调 `Set` → 值相同早退，不会死循环）。
- 设置页「保存并应用」批量写入后调用 `NotifyApplied(value)` 让插件页行开关同步。
- 订阅方在 `Unloaded` 退订（静态事件持强引用，防止窗口泄漏）。

## 9. 插件页（HeaderView）行布局真值 —— ExtensionHeader（写扩展菜单行必读）

要让扩展在 Duotab 右键菜单里与其他行**完全对齐**，必须逐项复刻
`CtxMenu2016.Editor.ExtensionHeader`
（反编译源码：`本机反编译目录 `.workbuddy/tmp/dtx-src/`（不入库）CtxMenu2016.Editor/ExtensionHeader.cs`）：

```
UserControl（DuotabTheme.Merge 宿主 12 字典）
 └ Grid
    └ MenuItem { HorizontalContentAlignment = Stretch }
       ├ Icon = Border{16×16, Background=DrawingBrush{Stretch=Uniform}}
       └ Header = DockPanel { Margin = (0, 0, -50, 0) }
          ├ CheckBox SlideToggle（LayoutTransform ScaleTransform 0.875）
          │   Margin=(5,1,0,0)，Dock=Right，Focusable=false，Click→e.Handled=true
          └ TextBlock 名称（VerticalCenter）
```

要点：

- **必须套真 MenuItem**：宿主 ContextMenu.xaml 的隐式 `Style x:Key="{x:Type MenuItem}"`
  给行 高26 / Padding 12,0,40,0 / 图标列 24 / 悬停亮显 #FFF0F0F0。
  自绘 DockPanel 行（自定义 Margin + 18×18 Image 图标）就是"和其他行不齐"的根因
  （BeamDemoExt v1.7.8 修复案）。
- **右负 margin -50**：补偿 MenuItem Header 的右 Padding 40，把滑块拉到行右缘。
- 图标用 16×16 DrawingBrush（`DrawingGroup → DrawingImage` 同源），不要 18×18 Image。
- 参考实现：`src/BeamDemoExt/BeamHeaderView.cs`（v1.7.8）——
  MergeHost + DemoUiTheme.CreateToggle（0.875 + BindAccent）复刻，
  无需引用 DtxContextMenu 程序集；行点击 = MenuItem.Click，开关 Click 置 e.Handled 防误触。

## 10. 方式 B：自包含主题包（不引用宿主 DLL 也能一致）

§0–§9 是"方式 A：宿主内合并 12 个字典 + DynamicResource"的真值。若扩展需要
**不依赖宿主资源、独立可显示**（或想让样式在自己工程里可控），用方式 B：

- **资源**：`src/shared/DuotabUi/Theme/ExtensionTheme.xaml` —— 自包含主题包，直接拷进扩展工程
  （`Theme/ExtensionTheme.xaml`），窗口/面板 Resources 里合并即可：

```xml
<ResourceDictionary.MergedDictionaries>
    <ResourceDictionary Source="pack://application:,,,/你的程序集;component/Theme/ExtensionTheme.xaml" />
</ResourceDictionary.MergedDictionaries>
```

- **规范全文**：`docs/UI规范全文.md`（颜色令牌 23 个 / 尺寸字体 /
  宿主控件样式键清单 / 界面元素清单 / 标准设置项模板 / 标准对话框骨架 /
  8 条硬约定 / 自检验证清单）。
- **推荐策略：B 打底、A 增强**。自包含包保证任何环境都能显示；键名与宿主完全一致
  （`Blue` / `NormalBorder` / `NormalBackground` …），宿主字典在时同名同色不冲突，
  也可继续用 `{DynamicResource 宿主键}` 覆盖增强。

### 10.1 主题包提供的键

| 类别 | 键 |
|---|---|
| 颜色令牌（与宿主 vardictionary 同名同值） | `Foregroud` `SubForegroud` `WeakForegroud` `TitleForeground` `TitleForegroud` `AppBackground` `NormalBackground` `NormalBorderBackground` `HoverBackground` `NormalBorder` `TextBorderColor` `ShadowBorder` `Blue` `BlueBrush` `HoverBlueBrush` `DownBlueBrush` `Highlight` `HighliteBorder` `LightBlue` `Green` `Brown` `Red` `Rose` |
| 尺寸令牌 | `DuotabCornerRadius`(5) `DuotabBorderThickness`(1) `DuotabRowHeight`(28) |
| 字体令牌 | `DuotabUiFont`(Microsoft YaHei UI, Segoe UI, SimSun)、`DuotabMonoFont`(Consolas, JetBrains Mono, Courier New) |
| 控件样式 | `DuotabPrimaryButton`（蓝底白字 28 高，悬停 HoverBlueBrush/按下 DownBlueBrush/禁用 NormalBorder 底）、`DuotabSecondaryButton`（白底描边，悬停 HoverBackground+BlueBrush 边、按下 LightBlue）、`DuotabTextBox`（白底/TextBorderColor 边/r5/聚焦 Blue 边/禁用 NormalBackground+WeakForegroud）、`DuotabSectionTitle`（12/TitleForeground/Margin 0,10,0,4）、`DuotabBodyText`、`DuotabHintText`（灰 + Wrap） |

### 10.2 与宿主真值的差异（别混用）

- **禁用态**：宿主模板多用 `Opacity 0.3–0.6`（§7.2）；自包含包按规范改为
  **换字色**（`WeakForegroud`）+ 主按钮换 `NormalBorder` 底。写自包含面板按 §10.2，
  写"宿主内直接引用宿主样式"的面板按 §7。
- **字体**：宿主内嵌 `Segoe Fluent Icons`、`JetBrains Mono`，插件不引用 DLL 拿不到
  ——**不要依赖其字形**，图标用 Path 几何或本地图片（§1 字体段是宿主内视角）。
- **图标**：方式 A 可用 `{DynamicResource IconText}` 渲染 Fluent 字形；方式 B 必须自备 Path。

### 10.3 规范硬约定（两种方式都适用）

1. 键名照抄，**包括宿主拼写错误**：`Foregroud`、`SubForegroud`、`TitleForegroud`。
2. 不自定颜色；新颜色先找语义相近令牌，实在没有再补并同步规范。
3. 圆角一律 5、边框 1px（宿主没有 8/10/12 圆角）。
4. 交互必须有反馈：悬停 `HoverBackground`、按下 `LightBlue`、聚焦 `Blue` 描边。
5. 主操作按钮每屏最多一个（蓝底白字），其余次按钮。
6. 窗口 `UseLayoutRounding=True`、对话框 `ResizeMode=NoResize`、`ShowInTaskbar=False`、
   根容器 `Margin=10`；控件高 28、列表行 26–28、正文 12px。

## 11. 多插件共享同一套主题（源码 Link，不复制）

一个仓库里有 N 个 .dtx 插件时，**不要每个工程复制一份主题代码**——复制必然分叉。
用源码级 `Link` 共享同一份真值（参考实现：`src/shared/DuotabUi/`）。

### 11.1 csproj 两行

```xml
<ItemGroup>
  <Compile Include="$(MSBuildThisFileDirectory)..\shared\DuotabUi\DuotabTheme.cs" Link="Ui\DuotabTheme.cs" />
  <Page   Include="$(MSBuildThisFileDirectory)..\shared\DuotabUi\Theme\ExtensionTheme.xaml" Link="Theme\ExtensionTheme.xaml" />
</ItemGroup>
```

`Page` 的外部文件经 Link 后仍编成 BAML 进**本程序集**的 `.g.resources`。
所以主题包 pack URI 必须用各工程自己的程序集名——在代码里用反射取，别硬编码：

```csharp
var asm = typeof(UiKit).Assembly.GetName().Name;
new ResourceDictionary { Source = new Uri("/" + asm + ";component/Theme/ExtensionTheme.xaml", UriKind.Relative) };
```

### 11.2 坑：`DuotabUi.` 被工程内同名类遮蔽（CS0117）

老工程里普遍有 `internal static class DuotabUi`（自绘样式助手）。此时写
`DuotabUi.UiKit.MergeTheme(this)` 会解析到**工程自己的** `DuotabUi`，报
「DuotabUi 未包含 UiKit 的定义」。必须加 `global::`：

```csharp
global::DuotabUi.UiKit.MergeTheme(this);   // ✅
```

### 11.3 坑：ControlTemplate 工厂里变量重名（CS0136）

`FrameworkElementFactory` 的参数名与模板里的 `Border` 局部变量别同名
（`BuildButtonTemplate(SolidColorBrush border, ...)` + `var border = new FrameworkElementFactory(...)`
会直接编译失败）。统一用 `borderBrush` / `bd`。

### 11.4 老工程升级的三步批处理（已验证 26 个工程）

1. **合并入口**：把各工程已有的 `Merge` / `MergeHost(FrameworkElement host)` 方法体
   整体替换为 `{ global::DuotabUi.UiKit.MergeTheme(host); }` —— 调用点零改动，
   且自动从「只合并宿主字典」升级为「主题包打底 + 宿主字典增强」。
2. **补漏**：对没有合并调用的 UI 类，在构造函数第一条语句插入同一行
   （用正则找 `class X : Window|UserControl` → 类内首个 `public X(` → 其后 `{`）。
   注意构造可能是 `private X()`（单例面板），正则要带上 `private`。
3. **尺寸/状态**：`Height = 26` → `28`；禁用态
   `Setter(UIElement.OpacityProperty, 0.6)` → `Setter(Control.ForegroundProperty, UiKit.WeakForeground)`。

### 11.5 dtx ↔ 程序集映射：解密校验，别按大小猜

`.dtx` = 前 16 字节随机 XOR 密钥 + 其后 DLL 逐字节与密钥循环异或的密文。
批量部署前用解密校验，避免把 A 插件的 dll 装成 B 插件的 dtx：

```python
key = data[:16]; body = data[16:]
dec = bytes(b ^ key[i % 16] for i, b in enumerate(body))
assert dec[:2] == b"MZ"
# 程序集名就在解密流的 metadata strings 里
assert asm_name.encode() in dec
# 顺带可验证主题包是否真的编进去了（BAML 资源名是 UTF-16）
assert "theme/extensiontheme".encode("utf-16le") in dec
```

（直接用可复用的脚本：`tools/pack_all.py`，含 26 工程的映射表与双目录部署。）

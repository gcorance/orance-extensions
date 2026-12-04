# Duotab 扩展界面规范（自包含主题包 + 宿主样式）

> 本文与 `docs/UI样式基准.md` 配套：本文给「完整规范」，基准文档给「宿主真值速查」。

> 面向后续 `.dtx` 插件开发：**不引用 Duotab.dll / XTab.dll**，也能做出与宿主一致的界面。
>
> 本文所有数值与键名都取自宿主实际使用的资源字典（`resourcedictionary/*.baml` 导出结果），不是估计值。

---

## 一、两种取用方式，按需选择

| 方式 | 适用场景 | 做法 |
| --- | --- | --- |
| **A. 宿主内复用** | 插件由 Duotab/XTab 加载，且宿主已合并自己的资源字典 | 直接用 `{DynamicResource 键名}` 引用。零成本，天然一致 |
| **B. 自包含** | 插件要能独立显示、或不想依赖宿主资源 | 引入随附的 [`ExtensionTheme.xaml`](../src/shared/DuotabUi/Theme/ExtensionTheme.xaml)，键名与宿主保持一致 |

推荐：**B 打底、A 增强**。即插件自带一份主题包（保证任何环境都能显示），键名与宿主同名，宿主在时自然同色。

---

## 二、颜色令牌（23 个，与宿主 `vardictionary` 完全一致）

### 文字

| 键名 | 色值 | 用途 |
| --- | --- | --- |
| `Foregroud` | `#FF000000` | 正文（注意：宿主拼写就是 Foregroud，少一个 n，照抄即可） |
| `SubForegroud` | `#FF808080` | 次要说明、描述文字 |
| `WeakForegroud` | `#FFC1C1C1` | 禁用态文字 |
| `TitleForeground` | `#FF777777` | 小标题（灰色） |
| `TitleForegroud` | `#FF001A68` | 深蓝标题（少用） |

### 背景

| 键名 | 色值 | 用途 |
| --- | --- | --- |
| `AppBackground` | `#FFF0F0F0` | 窗口底色 |
| `NormalBackground` | `#FFF8F8F8` | 列表/面板底 |
| `NormalBorderBackground` | `#FFFBFBFB` | 卡片底 |
| `HoverBackground` | `#FFF6F6F6` | 悬停底色 |

### 边框

| 键名 | 色值 | 用途 |
| --- | --- | --- |
| `NormalBorder` | `#FFE5E5E5` | 常规分隔/描边 |
| `TextBorderColor` | `#FFE1E1E2` | 输入框描边 |
| `ShadowBorder` | `#FF868686` | 阴影/强调描边 |

### 强调色（蓝）

| 键名 | 色值 | 用途 |
| --- | --- | --- |
| `Blue` | `#FF0063B1` | 主色（主按钮底、聚焦边框） |
| `BlueBrush` | `#FF008BFF` | 亮蓝（悬停描边） |
| `HoverBlueBrush` | `#FF46ABFF` | 悬停态 |
| `DownBlueBrush` | `#FF0067BD` | 按下态 |
| `Highlight` / `HighliteBorder` | `#FF0066C0` | 选中高亮 |
| `LightBlue` | `#FFE5F3FF` | 浅蓝底（按下/选中背景） |

### 语义色

| 键名 | 色值 | 用途 |
| --- | --- | --- |
| `Green` | `#FF165A35` | 成功 |
| `Brown` | `#FF9D5D00` | 警告 |
| `Red` | `#FFD13438` | 危险/卸载 |
| `Rose` | `#FFF46B6F` | 错误提示 |

---

## 三、尺寸与字体

| 项 | 约定 | 依据 |
| --- | --- | --- |
| 圆角 | **5px** | 宿主模板里 `CornerRadius="5,5,5,5"` 出现 17 次 |
| 边框 | **1px** 实线 | 全部控件模板 |
| 控件高度 | 按钮/输入框 **28**，列表行 **26~28** | 宿主模板取值 |
| 窗口内边距 | **10**（`Margin="10,10,10,10"`） | 各窗口根 Grid |
| 元素间距 | 主要用 **5 / 6 / 10** | 宿主窗口与列表项 |
| 正文字号 | **12**（少数标题 13、14） | 全局 |
| 界面字体 | `Microsoft YaHei UI, Segoe UI, SimSun` | 宿主未强制字体，按系统 |
| 等宽字体 | `JetBrains Mono`（宿主内嵌）、回退 `Consolas` | `fontdictonary` |
| 图标字体 | `Segoe Fluent Icons`（宿主内嵌） | 同上；插件不引用 DLL 时改用字符/图片 |

> ⚠️ 宿主内嵌了两个 TTF（`Segoe Fluent Icons`、`JetBrains Mono`）。插件不引用 DLL 就拿不到这两个字体，**不要依赖其字形**；图标建议用 Path 几何或本地图片。

---

## 四、宿主控件样式键（可直接 `DynamicResource` 引用）

只在**方式 A**（宿主内加载）可用；名字照抄，区分大小写。

| 字典 | 主要键 |
| --- | --- |
| `buttondictionary` | `NormalButtonStyle`、`WeakButton`、`SolidBorderButton`、`SolidFillButton`、`CloseButton`、`SystemButton`、`LinkedButton`、`CreateTabButton`、`StackNaviButton`、`DataPagerButton` |
| `textboxdictionary` | `NormalTextBox`（另有隐式 `TextBox` 样式 `BackgoundTextBoxTemplate`） |
| `checkboxdictionary` | 隐式 `CheckBox`、`NormalRadioLikeCheckBox`、`ButtonLikeCheckBoxStyle`、`OutborderCheckBoxStyle`、`ExpandCheckBox` |
| `radiobuttondictionary` | 隐式 `RadioButton`、`NormalRadioButton`、`NormalRadioButtonStyle`、`RadioButtonStyle` |
| `comboboxdictionary` | 隐式 `ComboBox`、`ComboBoxStyle1`、`ComboBoxTemplate`、`ComboBoxToggleButton` |
| `tabcontroldictionary` | `MainTab`、`NormalTab`、`NormalLeftTabItem`、`MainLeftTabItem` |
| `scrollviewdictionary` | `MyMaskScrollViewer`、`MyMaskScrollBarStyle`、`ScrollBarThumb` |
| `contextmenu` | 隐式 `ContextMenu` / `MenuItem` / `Separator` |
| `tooltipdictionary` | 隐式 `ToolTip`、`TopToolTip`、`BottomToolTip` |
| `groupboxdictionary` | 隐式 `GroupBox` |
| `filelistviewdictionary` | `gvColumnHeaderStyle`、`GridViewScrollViewerStyle` |

**转换器**（`vardictionary`）：`ObjectIsNotNullConverter`、`BooleanToVisibilityConverter`、`BoolConverter`、`VisibilityHiddenConverter`、`VisibilityCollapseConverter`、`LessThanConverter`、`GreaterThanConverter`、`ThicknessConverter`、`FileNameConverter`。

---

## 五、界面元素清单与用法

宿主所有界面只用了这些基础元素，插件照此组合即可保持观感统一：

| 元素 | 用法要点 |
| --- | --- |
| `Window` | `UseLayoutRounding="True"`、`ResizeMode="NoResize"`（对话框）、`ShowInTaskbar="False"` |
| `Grid` | 根容器，`Margin="10"` |
| `StackPanel` | 纵向排列设置项，项间距 5~6 |
| `Border` | 卡片/分组：`CornerRadius="5"`、`BorderBrush="{DynamicResource NormalBorder}"`、`Background="White"` |
| `TextBlock` | 正文 12px；标题用 `TitleForeground` |
| `TextBox` | `Style="{DynamicResource NormalTextBox}"`（方式 A）或 `DuotabTextBox`（方式 B） |
| `Button` | 主操作用 `NormalButtonStyle` / `DuotabPrimaryButton`；次要操作用 `WeakButton` / `DuotabSecondaryButton` |
| `CheckBox` / `RadioButton` | 用隐式样式即可，勿自定颜色 |
| `ComboBox` | 用隐式样式；宽度常用 160 |
| `TabControl` / `TabItem` | `MainTab` + `NormalTab`；页签标题为「图标 + 文字」横向排列 |
| `ListBox` / `ListView` | 白底、1px 边框、行高 26~28；悬停用 `HoverBackground` |
| `ScrollViewer` | 用 `MyMaskScrollViewer`（细滚动条） |
| `ToolTip` | 用隐式样式，勿自绘 |

---

## 六、标准设置项模板

宿主「设置」窗口的每一项都是「标签 + 控件」的纵向结构，照此写即可：

```xml
<StackPanel>
    <TextBlock Text="启用某某功能" Style="{DynamicResource DuotabBodyText}" />
    <CheckBox Content="启用" Margin="0,5,0,0" IsChecked="{Binding EnableXxx}" />

    <TextBlock Text="某某模式" Style="{DynamicResource DuotabSectionTitle}" />
    <ComboBox Width="160" HorizontalAlignment="Left" Margin="0,5,0,0" />
</StackPanel>
```

## 七、标准对话框骨架

```xml
<Window x:Class="YourExt.YourWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="标题" Width="400" Height="150"
        ResizeMode="NoResize" ShowInTaskbar="False" UseLayoutRounding="True"
        Background="{DynamicResource AppBackground}">
    <Window.Resources>
        <ResourceDictionary>
            <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="pack://application:,,,/YourExt;component/Theme/ExtensionTheme.xaml" />
            </ResourceDictionary.MergedDictionaries>
        </ResourceDictionary>
    </Window.Resources>

    <Grid Margin="10">
        <Grid.RowDefinitions>
            <RowDefinition />
            <RowDefinition Height="Auto" />
        </Grid.RowDefinitions>

        <TextBox Style="{StaticResource DuotabTextBox}" VerticalContentAlignment="Center" />

        <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" Grid.Row="1" Margin="0,10,0,0">
            <Button Content="取消" Style="{StaticResource DuotabSecondaryButton}" Margin="0,0,8,0" />
            <Button Content="确定" Style="{StaticResource DuotabPrimaryButton}" />
        </StackPanel>
    </Grid>
</Window>
```

---

## 八、必须遵守的几条硬约定

1. **键名照抄**，包括宿主的拼写错误（`Foregroud`、`SubForegroud`、`TitleForegroud`、`TextBorderColor` 等）。这些名字一旦改动，宿主内就取不到值。
2. **不要自定颜色**。需要新颜色时，先在本文档里找语义相近的令牌，实在没有再加，并同步本规范。
3. **圆角一律 5**，边框 1px。宿主里没有 8/10/12 的圆角。
4. **图标不要依赖内嵌字体**。宿主给的 `Segoe Fluent Icons` 字形在插件里不可用。
5. **交互要有可见反馈**：悬停 `HoverBackground`、按下 `LightBlue`、聚焦 `Blue` 描边。
6. **禁用态用 `WeakForegroud`**，不要降低整块透明度。
7. 主操作按钮**每屏最多一个**（蓝底），其余用次按钮。

---

## 九、验证清单（自检）

- [ ] 窗口底色是 `AppBackground`，不是纯白
- [ ] 所有输入控件高度 28、圆角 5、边框 1px 浅灰
- [ ] 文字分三层：正文黑、说明灰、禁用浅灰
- [ ] 悬停/按下/聚焦都有反馈色
- [ ] 主按钮只有一个，且蓝底白字
- [ ] 中文断行正常，长描述用 `TextWrapping="Wrap"`
- [ ] 不依赖任何 Duotab/XTab 的内嵌字体与自定义控件

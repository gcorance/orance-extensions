# shared/DuotabUi —— 所有 Duotab .dtx 插件共用的 UI 基础件

单一真值。插件**不复制**这套代码，而是源码级 `Link` 引用，改一处全插件生效。

```
shared/DuotabUi/
├── DuotabTheme.cs              命名空间 DuotabUi.UiKit：令牌 + 资源合并 + 控件工厂
└── Theme/ExtensionTheme.xaml   自包含主题包（docs/UI规范全文.md §B 所述那份）
```

## 一、接入（csproj 两行）

```xml
<ItemGroup>
  <Compile Include="$(MSBuildThisFileDirectory)..\shared\DuotabUi\DuotabTheme.cs"
           Link="Ui\DuotabTheme.cs" />
  <Page Include="$(MSBuildThisFileDirectory)..\shared\DuotabUi\Theme\ExtensionTheme.xaml"
        Link="Theme\ExtensionTheme.xaml" />
</ItemGroup>
```

`Page` 会被编成 BAML 塞进本程序集，所以 pack URI 用**各工程自己的程序集名**
（`UiKit.MergeTheme` 内部用反射取，无需传参）。

## 二、每个窗口/面板三件事

```csharp
using DuotabUi;

public MyWindow()
{
    InitializeComponent();          // 或纯代码建 UI
    UiKit.MergeTheme(this);         // ① 合并主题包 + 宿主字典（B 打底 A 增强）
    UiKit.DressWindow(this);        // ② 统一外观：背景 / 字号 / 布局取整 / 不进任务栏
    // ③ 控件改用工厂：按钮/输入框/标题/说明/开关
}
```

| 需要 | 用 | 结果 |
|---|---|---|
| 主操作按钮（每屏 ≤1） | `UiKit.MakeButton(this, "确定", isPrimary: true)` | 蓝底白字、高 28、圆角 5 |
| 次操作按钮 | `UiKit.MakeButton(this, "取消")` | 白底描边、悬停亮边 |
| 输入框 | `UiKit.MakeTextBox(this)` | 高 28、聚焦蓝边 |
| 下拉框 | `UiKit.MakeComboBox(this)` | 高 28、可编辑 |
| 分组标题 | `UiKit.SectionTitle(this, "全局参数")` | 12 号 / 灰 |
| 正文 / 说明 | `UiKit.BodyText` / `UiKit.HintText` | 主字色 / 灰字换行 |
| 滑块开关 | `UiKit.CreateToggle(this, on, v => …)` | SlideToggle 0.875（视觉 28×14） |
| 取色 | `UiKit.Blue` / `UiKit.SubForeground` … | 与主题包同值，不用 `Color.FromRgb` |

## 三、硬约定（与 duotab-ui-spec.md 一致）

1. 颜色只从 `UiKit.*` 或主题令牌取，**不写 `Color.FromRgb`**。
2. 圆角 5、边框 1px、控件高 28、行高 28、正文 12 号。
3. 禁用态**换字色**（`WeakForeground`）或主题包样式自带，不用 `Opacity` 降整块。
4. 主按钮每屏最多一个，其余用次按钮。
5. 窗口根 `Margin=10`、`ResizeMode=NoResize`、`ShowInTaskbar=False`（`DressWindow` 已处理后两项）。
6. 菜单扩展行（`IDTExtension` 的 HeaderView）**不走本套样式**：
   必须复刻 `CtxMenu2016.Editor.ExtensionHeader`（ui-style-baseline §9）才能与其他菜单行对齐。

## 四、注意

- 本目录不在任何 `.csproj` 的默认 glob 范围内（工程外），只通过 `Link` 引入，不会重复编译。
- 修改主题包后需重新编译所有引用它的插件（BAML 编进了各自 DLL）。

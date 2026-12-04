# src —— 插件源码

一个目录一个插件：`src/<Name>Ext/` → 程序集 `<Name>Ext.dll` → 打包成 `<Short>.dtx`。
映射表在 [`tools/plugins.json`](../tools/plugins.json)，插件清单见 [`docs/插件清单.md`](../docs/插件清单.md)。

```
src/
├─ <Name>Ext/
│  ├─ <Name>Ext.csproj       net48 + WPF，引用 $(DuotabDllPath) / $(AcadDir)\*.dll
│  ├─ <Name>Extension.cs     入口：IDTExtension 实现 + 命令注册 + 面板 + 设置
│  └─ README.md              版本沿革与踩坑记录（每个版本一节）
├─ shared/DuotabUi/          共享主题包 + UiKit（源码级 Link 进各工程，不复制）
├─ _template/                新建插件的骨架（复制后全局替换 TemplateExt / TPLEXEC）
└─ legacy/Duotab.CommonTools/ 未完成、不参与构建的历史工程
```

## 工程约定

- **TargetFramework**：`net48`（`InputControl` / `Miaochuan` 例外，为 net472）。
- **引用**：不要写死本机路径，统一用根 [`Directory.Build.props`](../Directory.Build.props) 提供的
  `$(DuotabDllPath)` 与 `$(AcadDir)\...`，且一律 `Private=false`（AutoCAD/Duotab 的 DLL 不随插件输出）。
- **共享 UI**：每个工程两行 Link（照抄现有 csproj 末尾的 `ItemGroup`）：

  ```xml
  <Compile Include="$(MSBuildThisFileDirectory)..\shared\DuotabUi\DuotabTheme.cs" Link="Ui\DuotabTheme.cs" />
  <Page Include="$(MSBuildThisFileDirectory)..\shared\DuotabUi\Theme\ExtensionTheme.xaml" Link="Theme\ExtensionTheme.xaml" />
  ```

  窗口构造里调 `global::DuotabUi.UiKit.MergeTheme(this)`（必须写全名，否则会被工程内同名类遮蔽）。
- **命令**：`Utils.AddCommand("Duotab", name, name, (CommandFlags)0, new CommandCallback(cb))`；
  禁用 `[CommandMethod]`，禁用 `(CommandFlags)64`。
- **多实例**：`static int _live` + `static _current` + 静态回调转发，`Dispose` 只在 `_live <= 0` 时注销命令。
- **异常**：回调整体 `try/catch` 并写 `%TEMP%\<Name>Ext_trace.log`；面板加
  `Dispatcher.UnhandledException`（`Handled = true`）兜底。
- **UI 线程 ≠ 命令上下文**：按钮回调只收集数据到 `static Pending`，再
  `Class.CommandClick.SendCommand(...)` 回到命令上下文里碰 `Editor`。

细节与理由见 [`docs/开发规范.md`](../docs/开发规范.md)。

## 新建一个插件

1. 复制 `src/_template/` → `src/FooExt/`，全局替换 `TemplateExt` / `TemplateClass` /
   `TPLSHOW` / `TPLEXEC`；
2. 在 `tools/plugins.json` 登记 `FooExt → (FooExt, Foo.dtx)`；
3. `python tools/build_all.py FooExt` → `python tools/pack_all.py FooExt`；
4. 在 `src/FooExt/README.md` 记下这一版改了什么、踩了什么坑。

## 现有工程

31 个可构建工程：批量改块属性、钢梁绘制、常用块、块内文字、柱定位、尺寸避让、标注样式、
字体管理、隐藏对象、输入控制、插入块、图层管理/状态/工具、Lisp 快捷键、批量打印、妙传、
图案填充、型钢、放置柱、快速块、快速选择、钢筋、板支座、钢梁、系统变量锁、文字刷、文字编辑、
焊缝、词库、云线 —— 对照表见 [`docs/插件清单.md`](../docs/插件清单.md)。

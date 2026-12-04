# 妙传（Miaochuan）— orance.store 插件

把 XTab / Duotab 内置的「妙传」剪贴板功能，按 `XTab.FucPackage.ClipboardShare` 的源码移植成一个
可独立安装的 `.dtx` 插件。Duotab 与 orance.store 都能加载它。

## 功能

| 行为 | 说明 |
| --- | --- |
| 复制 CAD 对象 | `COPYCLIP` / `COPYBASE` 结束后，把剪贴板里 `AutoCAD.rNN` 格式携带的临时 DWG 路径写成 `FileDrop`，因此可以直接粘贴到微信 / QQ 等聊天软件，以文件形式发送 |
| 复制文本 | 勾选后，若当前只选中一个 `DBText` / `MText`，改为复制文本内容（多行文字同时带 RTF），不再发送文件 |
| 原格式保留 | 原剪贴板的全部格式都会先原样复制，粘贴回 AutoCAD 仍然可用 |
| 设置页 | 「启用妙传」「复制文本」两个开关，与 XTab 内置版一致；默认关闭 |

复制成功时命令行提示 `**已经复制到妙传**`（与 XTab 文案一致）。

## 与 XTab 源码的对应关系

| XTab | 本插件 |
| --- | --- |
| `ClipboardShare.IsUsed` / `IsTextShared` | `MiaochuanSettings.Enabled` / `CopyText` |
| `AddReactor`：`DocumentActivated` / `DocumentToBeDeactivated` | `CadBridge.Subscribe` / `Unsubscribe` |
| `AddDocReactor`：每文档 `CommandEnded` | `CadBridge.HookDocument` / `UnhookDocument` |
| `Doc_CommandEnded`：`COPYCLIP` / `COPYBASE` | `CadBridge.OnCommandEnded` |
| `GetClipData`：复制全部格式 → 文字或 FileDrop → `Clipboard.SetDataObject` | `CadBridge.BuildSharedData` + `SetClipboard` |
| `_formateRegex` `^AutoCAD\.r(\d{2})$` + 版本 ≤ 当前主版本 | `CadBridge.FindCadFormat` |
| UTF-16LE 双字节读路径，遇 `0x0000` 停止 | `CadBridge.ReadPath` |
| `ClipboardShare.xml`（配置目录） | `%APPDATA%\orance.store\plugins\Miaochuan.xml` |

有意的差异（更稳，不改变语义）：

- 写剪贴板时对 `CLIPBRD_E_CANT_OPEN`（被其它程序短暂占用）重试，读取剪贴板兜底重试一次；
- 只有路径确实以 `.dwg` 结尾或文件存在时才写 `FileDrop`，避免把解析噪声发给聊天软件；
- 事件在 `Dispatcher` 的 `ApplicationIdle` 才挂接，避免扩展在非命令上下文里碰 AutoCAD 混合模式模块；
- 不在 AutoCAD 进程里时（独立商店）不碰任何 CAD API，只显示设置页。

## 构建与打包

```bash
dotnet build -c Release src_plugins/Miaochuan/Miaochuan.csproj
python tools/dtxpack.py src_plugins/Miaochuan/bin/Release/Miaochuan.dll Miaochuan.dtx
```

- 目标框架 `net472`；引用 `src_standalone_store/DuotabContract/bin/Release/AutoCAD Duotab.dll`
  （契约 shim，身份 `AutoCAD Duotab 4.1.9817.29231`）与 AutoCAD 2020 的 `AcMgd/AcDbMgd/AcCoreMgd`，
  全部 `Private=false`，不随插件分发。
- 产物是单文件 `Miaochuan.dtx`（`[16 字节密钥][循环异或密文]`）。

## 部署位置

| 位置 | 用途 |
| --- | --- |
| `dist/orance.store_独立版/extensions/Miaochuan.dtx` | 商店读取目录（`store.settings.xml` 已包含），「已安装」里可见 |
| `%DUOTAB_DIR%\extensions\Miaochuan.dtx` | Duotab 宿主扩展目录，随 CAD 启动加载 |

部署后重启 AutoCAD；或在 orance.store「已安装」里点开该扩展触发即时加载。

## 验证

| 手段 | 结论 |
| --- | --- |
| `tools/DtxProbe`（shim + 解密加载） | 元数据正确，`SettingView` 可实例化 |
| `tools/probe_dtx_sta.ps1`（STA 渲染） | 设置页连续取两次、布局 440×305，浅色/启用两态渲染正常 |
| `tools/probe_store_load.ps1`（真实 `XTab.Store.ShimLoader`） | 商店加载路径通过，`SettingViewSource=扩展属性` |
| `tools/CadSmokeTest`（AutoCAD 2020 内 NETLOAD） | 已挂接 1 个文档；`BuildSharedData` 生成 `FileDrop=<临时 DWG>`、保留 `AutoCAD.r23`；无 CAD 格式时不误生成 |

## 注意

- 本机 Duotab 4.1.9828 自带「妙传」且处于启用状态（`config/ClipboardShare.xml` 的 `isused=True`）。
  两个实现会同时处理 `COPYCLIP`，建议只保留一个：在 Duotab 设置里关掉内置妙传，或让本插件保持关闭。
- 本插件的「启用妙传」默认关闭，与 XTab 内置版一致；在设置页打开后立即生效（无需重启）。

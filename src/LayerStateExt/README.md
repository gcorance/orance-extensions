# LayerStateExt —— Duotab 图层状态管理扩展

移植 LSP `orancetools2026.lsp` 中 `Layer#State#Management`（图层状态管理，原快捷键 Q2）为 AutoCAD Duotab 的 .dtx 扩展。

## 功能
- 面板分 2 组（保存图层状态 / 恢复图层状态），各 10 个槽位按钮，对应 `get-layer-status n` / `restore-layer-status n`。
- 快照内容 = **每图层的 开/关、锁定、冻结、颜色(ACI)、线型、线宽** 六项（对应原版六个 vla-get 列表）。
- 保存：一键快照全部图层 → 存词典 → 命令行问名称（回车保持旧名，默认槽位号）。
- 恢复：按图层名逐层写回六项属性；**当前层跳过冻结**（防错，同原版）；已删除图层、缺失线型自动跳过并在命令行计数提示。
- 槽位状态色条：红 = 快照与当前全部图层状态完全一致（`equal`）；黄 = 已改变（可恢复）；灰 = 无数据。底部有图例，悬停有说明。
- 快捷命令默认 **Q2**（同原菜单），Duotab 设置页可改，带「应用」即时生效。

## 工程结构
```
LayerStateExt.csproj         net48 + WPF；引用 AcMgd/AcDbMgd/AcCoreMgd + AutoCAD Duotab.dll
LayerStateExtension.cs       IDTExtension 实现 + 纯代码 WPF 面板 + DWG 持久化 + 命令上下文操作
pack_dtx.py                  DLL → .dtx 打包（前16字节随机密钥 + 循环 XOR）
```

## 构建与安装
1. `dotnet build -c Release` → `bin/Release/LayerStateExt.dll`
2. `python pack_dtx.py bin/Release/LayerStateExt.dll LayerState.dtx`
3. `LayerState.dtx` 放入 Duotab `extensions` 目录（已双目录部署），重启 Duotab，在扩展列表中启用「图层状态管理」。

## 实现要点（对齐 dev-spec 硬性规则）
- 命令注册 `Utils.AddCommand("Duotab", name, name, (CommandFlags)0, cb)`；内部命令 `Duotab_LayerState`（开面板）+ `Duotab_LayerStateExec`（命令上下文执行）。
- UI 回调只收集 → `static Pending` → `CommandClick.SendCommand(EXEC)`；保存时的 `GetString` 命名在命令回调里执行；执行完 `RefreshPanel()` 刷新色条。
- 持久化：DWG 命名字典 **`ORANCE_LAYER_STATE`**，槽位 XRecord `LSLOT1..LSLOT10`（code1=名称；每图层一段：code3=图层名、code70=标志位 bit0开/bit1锁/bit2冻结、code62=ACI、code6=线型名、code370=线宽 short）。线宽用原始 short 往返（含 -3/-2/-1 特殊值），绕开 COM/托管枚举差异。
- 状态比较：按图层名（不区分大小写）+ 六项属性值全等；图层数量或任一属性变化 → 黄。
- 多实例防护 `_live/_current` + 静态回调转发；Trace 落盘 `%TEMP%\LayerStateExt_trace.log`。

## 与 LSP 原版差异
- 存**图层名**而非 vla 对象：原版重开图后 vla 对象全部失效（恢复必报错），本版按名字解析，跨存盘可用。
- 恢复时线型表里找不到的线型跳过（原版 `vlax-put-property` 直接报错中断）。
- 每次操作后面板保持打开并自动刷新状态色条（原 DCL 点一下整窗关闭）。

## API 坑（编译期踩过）
- `LayerTableRecord` 的线型/线宽属性名是 **`LinetypeObjectId`** 和 **`LineWeight`**（大写 W）——不是 `Linetype` / `Lineweight`（那两个在 Entity 上）。反射探针确认（ReflectionOnlyLoadFrom + DeclaredOnly）。
- `Autodesk.AutoCAD.Colors.Color` 与 `System.Windows.Media.Color` 歧义：操作代码用全名限定。

## v1.0.0.0（2026-11-23）
首版：完整移植 Layer#State#Management 两分组面板 + 10 槽位快照持久化 + 状态色条 + Q2 快捷命令 + 设置页别名「应用」。

## v1.1.0.0：新增「完全不同」状态色（2026-11-23）
- 原版只有两态（红=完全一致 / 黄=已改变），无法区分"图全变了"和"只改了几层"。新增：快照与当前**没有任何一个图层完全一致**时显示绿色 = 完全不同；黄色改为"部分相同（部分已改变）"。
- 判定（StatusColor）：对比范围 = 快照图层 ∪ 当前图层（新增/删除的图层永远算"不同"）；逐层按六项属性计 match 数——match=总数 → 红；match=0 → 绿（新增）；否则 → 黄。红色语义不变（完全一致，含图层数量一致）。
- 色值用基准绿 #165A35（ui-style-baseline 调色板 Green）。图例与悬停提示同步更新。

# HideStateExt —— Duotab 隐藏对象管理扩展

移植 LSP `orancetools2026.lsp` 中 `Hide#State#Management`（隐藏对象管理，原快捷键 Q3）为 AutoCAD Duotab 的 .dtx 扩展。

## 功能
- 面板分 3 组，每组 10 个槽位按钮 + 1 个「全部」按钮，逐行对应原 DCL 面板：
  - **隐藏对象**：点击槽位 N → 选择对象 → 隐藏并保存为状态 N（可命名，回车保持原名）→ `get-hide-status n`
  - **显示对象**：恢复状态 N 对象的显示 → `restore-hide-status n`；「显示全部」= 显示图中全部隐藏对象 → `Show-all-objects`
  - **显示对象并选中**：恢复显示 + 设为当前选择集（高亮夹点）→ `restore-hide-status-2 n`；「显示并选中以上全部」→ `restore-hide-status-all`；「隐藏以上全部」把 10 个槽位全部再隐藏 → `get-hide-status-all`
- 槽位下方状态色条（对应原 `get-hide-status-color` 的 DCL 彩色分割线）：
  - 红 = 状态对象与当前全部隐藏对象完全一致；绿 = 仍在隐藏中（当前隐藏集子集）；黄 = 部分已恢复；灰 = 无数据。面板底部有图例。
- 状态数据（对象句柄 + 名称）持久化在 **DWG 命名字典 `ORANCE_HIDE_STATE`**（对应原 `vlax-ldata "hide&state&date"/"hide&state&name"`），随图保存、重开图仍在。
- 快捷命令默认 **Q3**（同原菜单），在 Duotab「扩展管理 → 隐藏对象管理 → 设置页」可改，带「应用」即时生效。

## 工程结构
```
HideStateExt.csproj          net48 + WPF；引用 AcMgd/AcDbMgd/AcCoreMgd + AutoCAD Duotab.dll
HideStateExtension.cs        IDTExtension 实现 + 纯代码 WPF 面板 + DWG 持久化 + 命令上下文操作
pack_dtx.py                  DLL → .dtx 打包（前16字节随机密钥 + 循环 XOR）
```

## 构建与安装
1. `dotnet build -c Release` → `bin/Release/HideStateExt.dll`
2. `python pack_dtx.py bin/Release/HideStateExt.dll HideState.dtx`
3. `HideState.dtx` 放入 Duotab `extensions` 目录（已双目录部署），重启 Duotab，在扩展列表中启用「隐藏对象管理」。

## 实现要点（对齐 dev-spec 硬性规则）
- 命令注册 `Utils.AddCommand("Duotab", name, name, (CommandFlags)0, cb)`；内部命令 `Duotab_HideState`（开面板）+ `Duotab_HideStateExec`（命令上下文执行）。
- **UI 回调只收集**：面板按钮 → `static Pending` → `CommandClick.SendCommand(EXEC)` → 命令回调里才 `GetSelection / SetImpliedSelection / GetString`；执行完 `RefreshPanel()` 刷新色条。
- 持久化改用 **对象句柄（Handle 十六进制串）而非 ename**：句柄跨存盘稳定，恢复时自动跳过已删除/无效对象（原 LSP 存 ename，重开图后全失效）。
- 多实例防护 `_live/_current` + 静态回调转发；Dispose 只在最后一个实例时注销。
- Trace 落盘 `%TEMP%\HideStateExt_trace.log`（ctor/Initial/RequestOp/异常）。
- 状态比较：槽位句柄解析后与"当前全部隐藏对象"（模型+各布局 Visible==false）做集合比较，与原 `subsetp` 双向判断语义一致（无效句柄在比较前剔除）。

## 与 LSP 原版差异
- 每次操作后面板保持打开并自动刷新状态色条（原 DCL 点一下就整窗关闭，需重新打开）。
- 保存时命令行显示对象数量；名称默认沿用旧名（同原 `getstring <default>`）。
- 「显示全部」遍历模型空间 + 各布局空间（原 `ssget "x" '((60 . 1))` 含块定义内部实体，块内子实体不恢复——实际场景隐藏的均为可选中的顶层对象）。

## v1.0.0.0（2026-11-20）
首版：完整移植 Hide#State#Management 三组面板 + 10 槽位状态持久化 + 全部按钮 + 状态色条 + Q3 快捷命令 + 设置页别名「应用」。

## v1.1.0.0：新增「完全已恢复」状态色（2026-11-23）
- 原版只有三态（红/绿/黄），「部分已恢复」（黄）无法区分"全恢复了"和"恢复了一半"。新增：状态对象与当前隐藏集**交集为空**时显示蓝色 = 完全已恢复（原版此情况归入黄色）。
- 判定顺序（HideStore.StatusColor）：完全一致(红) → 仍隐藏(绿, 子集) → 完全已恢复(蓝, 交集空) → 部分恢复(黄)。空槽位/对象全被删的槽位仍是子集判定走绿色，与原 LSP subsetp 语义一致。
- 色值用基准强调蓝 #FF0063B1（ui-style-baseline 调色板 Blue）。图例与悬停提示同步增加"完全已恢复"。

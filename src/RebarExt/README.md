# RebarExt —— 钢筋绘制（拉筋180° / 拉筋135° / 箍筋）

这个扩展把 `orancetools2026.lsp` 里的 `GC@AE#PullRe`、`GC@AJ#PullRe135`、`GC@Draw-stirrups`（林霄云 ReinforceBar / ReinforceBar_G）移植过来，打包成一个 Duotab 扩展。

| 命令 | 原函数 | 说明 |
|---|---|---|
| LJ | GC@AE#PullRe | 按顺序选点筋，画 180° 弯钩拉筋 |
| LJ135 | GC@AJ#PullRe135 | 同上，用 135° 弯钩（凸度 -0.668179） |
| GGJ | GC@Draw-stirrups | 选 2 个点筋画拉筋，选 3 个及以上画外箍 + U 箍；左击切换形式或弯钩位置，回车/右键结束 |

点筋指闭合、2 顶点的 LWPOLYLINE。绘出的实体放在 `S-通用-钢筋` 图层（不存在时自动建，红色、可打印），颜色随层。

## v1.0.0（2026-11-25）

- 首发。命令注册用 `(CommandFlags)0`，带多实例防护 `_live/_current`，回调整体 try/catch，日志写到 `%TEMP%\RebarExt_trace.log`，Dispatcher 有兜底。
- 箍筋外框原来是 `vla-offset` 加 `(command "fillet" "p")`，现改成纯几何：每边外偏 h=16，转角处加 R=h 圆弧，结果与原做法等价。
- grread 循环改成 `GetPoint(AllowNone)` 循环：左击（拾点）切换，回车/空格/Esc 结束。
- 待在 CAD 里回归：选择顺序（原 LSP 用 cons 累积，点序是逆序，这里保留了这个行为）、135° 弯钩朝向、凹多边形箍筋。

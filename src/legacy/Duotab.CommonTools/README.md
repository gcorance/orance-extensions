# Duotab 扩展：常用功能（Duotab.CommonTools v2）

把 `orancetools2026.lsp` 面板中**没有 DCL 设置对话框**的功能，全部用 **C# 原生实现**，
做成 Duotab 扩展。每个功能 = 独立 CAD 命令（`OT_*` 固定命令）+ 面板按钮；
在 Duotab「扩展 → 设置」里可**分别为每个功能配置快捷命令别名**（保存后以动态 LISP
`defun c:别名 () (c:内置命令)` 方式注册，立即生效）。

## 收录功能（42 项，全部无 DCL 菜单，已逐个核对源码排除带对话框的项）

### 钢结构绘图（5）
| 功能 | 命令 | 实现 |
|---|---|---|
| 绘制拉筋 | OT_PULLRE | 两点+线宽，135° 弯钩，S-通用-钢筋 层（对照 GC@AE#PullRe） |
| 绘制拉筋-90°弯钩 | OT_PULLRE90 | 同上，90° 弯钩变体 |
| 绘制箍筋 | OT_STIRRUP | 多角点闭合多段线 + 起点弯钩（对照 GC@Draw-stirrups） |
| 图案填充 | OT_PICFILL | 闭合边界 + 图片插入 + 多段线裁剪（实用化简化版） |
| 选择上一个选择集 | OT_PREVSS | 恢复上次选择集（CommandEnded 记录 implied selection） |

### 图层管理（12）
| 功能 | 命令 | 实现 |
|---|---|---|
| 更改为当前图层 | OT_LAYCUR | LAYCUR 命令 |
| 画出当前文件所有图层 | OT_DRAWLAYERS | 每层绘制标记实体（对照 nm:Draw-all-layers） |
| 关闭不打印图层 | OT_OFFNP | 批量 Off 不打印层并记录（GC@BA#OffNPLay） |
| 仅显不打印图层 | OT_ONLYNP | 关闭全部可打印层 |
| 恢复不打印图层 | OT_ONNP | 按记录恢复（GC@BB#OnNPLay） |
| 不打印图块检查 | OT_CHKNP | 遍历块定义列出嵌套不打印层（GC@BC#NPLayTil） |
| 不打印图块置入【0】层 | OT_NP2ZERO | 块内不打印层实体移到 0 层（GC@BD#NPLayTil0） |
| 隐藏实体 | OT_HIDE | 移到 ORN_HIDDEN 关闭层 + NOD 记录原层 |
| 显示隐藏实体 | OT_UNHIDE | 按记录恢复 |
| 隐藏状态管理 | OT_HIDESTATE | 按名称保存/恢复隐藏映射（Hide#State#Management） |
| 图层管理 | OT_LAYMGR | 批量建层（名称-颜色）/列出图层与描述 |
| 图层状态管理 | OT_LAYSTATE | 按名称保存/恢复颜色线型冻结锁定打印全套 |

### 视口 / 标注（10）
| 功能 | 命令 | 实现 |
|---|---|---|
| 左右/上下双视口 | OT_VPLR / OT_VPUD | -VPORTS 2 L/H |
| 视口合并 / 关闭其余 | OT_VPMERGE / OT_VPCLOSE | -VPORTS J / SI |
| 视口同步-重设参照点 | OT_VPSYNCBASE | 拾取左右参照点 |
| 左右视口同步 | OT_VPSYNC | COM ZoomCenter 按参照点换算（对照 Viewport-Syn） |
| 视图切换-重设参照点 / 视图切换 | OT_VIEW2BASE / OT_VIEW2 | 双视口联动缩放（gc:views-switching） |
| 标注避让 | OT_DIMAVOID | 重叠检测 + 步距错开（nameless:Size-avoidance 简化版） |
| 重置尺寸位置 | OT_DIMRESET | 53→0 / 71→5 / 72→1 / 70→32 |

### 多段线 / 块（11）
| 功能 | 命令 | 实现 |
|---|---|---|
| 直线转多段线 | OT_L2P | 隐含选择 + PEDIT Join |
| 批量闭合多段线 | OT_PLCLOSE | 遍历 Closed=true |
| 增加/减少顶点 | OT_PADDV / OT_PDELV | 按参数插删顶点 |
| 继续多段线 | OT_PLCONT | 取近端点续画 LINE |
| 智能中心线 | OT_CLINE | 两线采样取中点连线 |
| 在位编辑块 ×4 | OT_REFEDIT / OT_REFADD / OT_REFDEL / OT_REFCLOSE | REFEDIT/REFSET/REFCLOSE |
| 外部参照 | OT_XREF | XREF 面板 |

### 其他（4）
| 功能 | 命令 | 实现 |
|---|---|---|
| 修改块内文字 | OT_BLKTEXT | 遍历块定义 TEXT/MTEXT 逐个改 |
| 文字刷 | OT_TEXTBRUSH | 样式/字高/宽/颜色/层，可选含内容 |
| 批量偏移 | OT_BATOFF | 按偏移侧自动判定方向逐个偏移 |
| 填充拉伸 | OT_FILLSTRETCH | 边界+同范围填充同步位移（实用化简化版） |

> 带 DCL 的功能（钢柱绘制、焊缝、快速选择、综合管理、自检类、重命名块、插入块、编号刷、快速改色、TSSD/Dimensi 标注样式等）不在本扩展范围。

## 快捷命令设置

- 设置页列出全部 42 项：`功能名 | 内置命令(只读) | 快捷命令(可编辑)`。
- 默认别名 = 内置命令名；改成别的（如 `YCT`）并保存后，扩展自动发送
  `(defun c:YCT () (c:OT_HIDE))` 注册别名，命令行输入 `YCT` 即执行。
- 「恢复默认」一键重置；`OT_ALIASRELOAD` 命令可随时重新注册全部别名。
- 配置持久化：`%APPDATA%\OranceTools\DuotabCommonTools.json`。

## 编译与安装

1. 编译 `Duotab.CommonTools.csproj`（net45；引用宿主 `AutoCAD Duotab.dll`、acmgd/acdbmgd/accoremgd、Microsoft.CSharp，路径按本机调整）。
2. `python pack_dtx.py bin/Duotab.CommonTools.dll 常用功能.dtx`
3. 放入 Duotab `extensions` 目录，重启加载。

## 已知说明

- 图案填充/填充拉伸为实用化简化版（原图案填充基于图像字典裁剪，简化版保留核心能力；填充拉伸用同步位移替代 Overrule 方案）。
- 标注避让按文字包围盒近似 + 步距错开，复杂重叠场景建议人工微调。
- UI 全部纯代码构建（无 XAML/BAML）；所有执行入口统一文档锁 + 异常捕获。

# YunXianExt —— 图纸批注（修订云线）

移植自 `04老版图纸批注（YX，YunXian_rename）.VLX`（Gavin 图纸批注 V3.0）。

- 命令：`YUNXIAN`（主命令）/ `YX`（别名，可在 Duotab 设置页改，「应用」即时生效）
- 流程：按设置形状（矩形/椭圆/圆形/任意）取点 → 生成曲线 → `REVCLOUD` 转云线（弧长 = 云线弧长 × 绘图比例，周长 < 12×比例 时不转）→ 放到批注图层（不打印，默认「审图云线」，颜色 1）→ 指定云线外一点 → 引线 + 「时间：yyyy-mm-dd / 批注：xxx」多行文字（TSSD 样式）+ 外框
- 取点时输入 `S` 打开设置窗；批注词库并入 settings.json
- 配置：`%LocalAppData%\YunXianExt\settings.json`（替代原版沿用的 ini 配置文件）
- 日志：`%TEMP%\YunXianExt_trace.log`

## v1.0.0（2026-11-25）
首版。遵循 dev-spec：(CommandFlags)0、多实例防护、回调 try/catch + Trace、宿主样式合并。
与原版差异：任意形状改为逐点拾取（C 闭合 / 回车结束，仅直线段）；外框按 MText 实际范围外扩 0.2×字高，不再 explode 文字。

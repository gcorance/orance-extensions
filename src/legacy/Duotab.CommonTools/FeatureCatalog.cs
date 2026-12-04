using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;

namespace Duotab.CommonTools
{
    /// <summary>功能目录：orancetools2026.lsp 中无 DCL 对话框的功能全集。</summary>
    public static class FeatureCatalog
    {
        public static List<FeatureDef> Build() => new List<FeatureDef>
        {
            // ============ 钢结构绘图 ============
            new FeatureDef{ Id="OT_PULLRE",    Name="绘制拉筋",   Category="钢结构绘图", DefaultCommand="OT_PULLRE",    Description="两点+线宽绘制拉筋(135°弯钩)", Run=()=>Features.PullRe(135.0) },
            new FeatureDef{ Id="OT_PULLRE90",  Name="绘制拉筋-90°弯钩", Category="钢结构绘图", DefaultCommand="OT_PULLRE90", Description="两点+线宽绘制拉筋(90°弯钩)", Run=()=>Features.PullRe(90.0) },
            new FeatureDef{ Id="OT_STIRRUP",   Name="绘制箍筋",   Category="钢结构绘图", DefaultCommand="OT_STIRRUP",   Description="多边形角点生成闭合箍筋+弯钩", Run=Features.Stirrup },
            new FeatureDef{ Id="OT_PICFILL",   Name="图案填充",   Category="钢结构绘图", DefaultCommand="OT_PICFILL",   Description="闭合边界+图片文件插入并裁剪", Run=Features.PicFill },
            new FeatureDef{ Id="OT_PREVSS",    Name="选择上一个选择集", Category="钢结构绘图", DefaultCommand="OT_PREVSS", Description="恢复上次选择集并加亮", Run=Features.SelectPrevious },

            // ============ 图层管理 ============
            new FeatureDef{ Id="OT_LAYCUR",    Name="更改为当前图层", Category="图层管理", DefaultCommand="OT_LAYCUR",  Description="选中实体移到当前层(LAYCUR)", Run=Features.ChangeToCurrentLayer },
            new FeatureDef{ Id="OT_DRAWLAYERS",Name="画出当前文件所有图层", Category="图层管理", DefaultCommand="OT_DRAWLAYERS", Description="为每个图层绘制标记实体", Run=Features.DrawAllLayers },
            new FeatureDef{ Id="OT_OFFNP",     Name="关闭不打印图层", Category="图层管理", DefaultCommand="OT_OFFNP",   Description="批量关闭不打印图层并记录", Run=Features.OffNonPlotLayers },
            new FeatureDef{ Id="OT_ONLYNP",    Name="仅显不打印图层", Category="图层管理", DefaultCommand="OT_ONLYNP",  Description="关闭全部可打印图层", Run=Features.OnlyNonPlotLayers },
            new FeatureDef{ Id="OT_ONNP",      Name="恢复不打印图层", Category="图层管理", DefaultCommand="OT_ONNP",    Description="恢复被关闭的不打印图层", Run=Features.OnNonPlotLayers },
            new FeatureDef{ Id="OT_CHKNP",     Name="不打印图块检查", Category="图层管理", DefaultCommand="OT_CHKNP",   Description="列出块内不打印图层实体", Run=Features.CheckNonPlotInBlocks },
            new FeatureDef{ Id="OT_NP2ZERO",   Name="不打印图块置入【0】图层", Category="图层管理", DefaultCommand="OT_NP2ZERO", Description="块内不打印层实体移到0层", Run=Features.NonPlotToZero },
            new FeatureDef{ Id="OT_HIDE",      Name="隐藏实体",   Category="图层管理", DefaultCommand="OT_HIDE",      Description="选中实体移到关闭层并记录", Run=Features.HideSelection },
            new FeatureDef{ Id="OT_UNHIDE",    Name="显示隐藏实体", Category="图层管理", DefaultCommand="OT_UNHIDE",   Description="按记录恢复隐藏实体", Run=Features.ShowHidden },
            new FeatureDef{ Id="OT_HIDESTATE", Name="隐藏状态管理", Category="图层管理", DefaultCommand="OT_HIDESTATE", Description="按名称保存/恢复隐藏状态", Run=Features.HideStateManagement },
            new FeatureDef{ Id="OT_LAYMGR",    Name="图层管理",   Category="图层管理", DefaultCommand="OT_LAYMGR",    Description="批量建层/列出图层与描述", Run=Features.LayerManagement },
            new FeatureDef{ Id="OT_LAYSTATE",  Name="图层状态管理", Category="图层管理", DefaultCommand="OT_LAYSTATE", Description="按名称保存/恢复图层状态", Run=Features.LayerStateManagement },

            // ============ 视口 / 标注 ============
            new FeatureDef{ Id="OT_VPLR",      Name="左右双视口", Category="视口 标注", DefaultCommand="OT_VPLR",    Description="-VPORTS 2 L", Run=Features.ViewportLR },
            new FeatureDef{ Id="OT_VPUD",      Name="上下双视口", Category="视口 标注", DefaultCommand="OT_VPUD",    Description="-VPORTS 2 H", Run=Features.ViewportUD },
            new FeatureDef{ Id="OT_VPMERGE",   Name="视口合并",   Category="视口 标注", DefaultCommand="OT_VPMERGE", Description="-VPORTS J", Run=Features.ViewportMerge },
            new FeatureDef{ Id="OT_VPCLOSE",   Name="关闭其余视口", Category="视口 标注", DefaultCommand="OT_VPCLOSE", Description="-VPORTS SI", Run=Features.ViewportCloseOthers },
            new FeatureDef{ Id="OT_VPSYNCBASE",Name="左右视口同步-重设参照点", Category="视口 标注", DefaultCommand="OT_VPSYNCBASE", Description="拾取左右视口参照点", Run=Features.ViewportSyncSetBase },
            new FeatureDef{ Id="OT_VPSYNC",    Name="左右视口同步", Category="视口 标注", DefaultCommand="OT_VPSYNC",  Description="按参照点联动左右视口视图", Run=Features.ViewportSync },
            new FeatureDef{ Id="OT_VIEW2BASE", Name="视图切换-重设参照点", Category="视口 标注", DefaultCommand="OT_VIEW2BASE", Description="设置视图切换参照点", Run=Features.ViewSwitchingSetBase },
            new FeatureDef{ Id="OT_VIEW2",     Name="视图切换",   Category="视口 标注", DefaultCommand="OT_VIEW2",   Description="双视口联动切换缩放", Run=Features.ViewSwitching },
            new FeatureDef{ Id="OT_DIMAVOID",  Name="标注避让",   Category="视口 标注", DefaultCommand="OT_DIMAVOID", Description="检测尺寸文字重叠并错开", Run=Features.DimAvoidance },
            new FeatureDef{ Id="OT_DIMRESET",  Name="重置尺寸位置", Category="视口 标注", DefaultCommand="OT_DIMRESET", Description="DXF 70→32,71→5,72→1,53→0", Run=Features.ResetDimPosition },

            // ============ 多段线 / 块 ============
            new FeatureDef{ Id="OT_L2P",       Name="直线转多段线", Category="多段线 块", DefaultCommand="OT_L2P",    Description="选中线批量 PEDIT Join", Run=Features.LineToPolyline },
            new FeatureDef{ Id="OT_PLCLOSE",   Name="批量闭合多段线", Category="多段线 块", DefaultCommand="OT_PLCLOSE", Description="开口多段线批量闭合", Run=Features.ClosePolylines },
            new FeatureDef{ Id="OT_PADDV",     Name="增加多段线顶点", Category="多段线 块", DefaultCommand="OT_PADDV",  Description="线上点选插入顶点", Run=Features.AddVertex },
            new FeatureDef{ Id="OT_PDELV",     Name="减少多段线顶点", Category="多段线 块", DefaultCommand="OT_PDELV",  Description="点选附近顶点删除", Run=Features.DeleteVertex },
            new FeatureDef{ Id="OT_PLCONT",    Name="继续多段线", Category="多段线 块", DefaultCommand="OT_PLCONT",  Description="从端点续画直线", Run=Features.ContinuePolyline },
            new FeatureDef{ Id="OT_CLINE",     Name="智能中心线", Category="多段线 块", DefaultCommand="OT_CLINE",   Description="两条线的公中线", Run=Features.Centerline },
            new FeatureDef{ Id="OT_REFEDIT",   Name="在位编辑块", Category="多段线 块", DefaultCommand="OT_REFEDIT", Description="REFEDIT", Run=Features.InPlaceEdit },
            new FeatureDef{ Id="OT_REFADD",    Name="在位编辑块-添加对象", Category="多段线 块", DefaultCommand="OT_REFADD", Description="REFSET A", Run=Features.InPlaceAdd },
            new FeatureDef{ Id="OT_REFDEL",    Name="在位编辑块-删除对象", Category="多段线 块", DefaultCommand="OT_REFDEL", Description="REFSET R", Run=Features.InPlaceDel },
            new FeatureDef{ Id="OT_REFCLOSE",  Name="退出在位编辑块", Category="多段线 块", DefaultCommand="OT_REFCLOSE", Description="REFCLOSE 存盘退出", Run=Features.InPlaceClose },
            new FeatureDef{ Id="OT_XREF",      Name="外部参照",   Category="多段线 块", DefaultCommand="OT_XREF",    Description="打开外部参照面板", Run=Features.ExternalReferences },

            // ============ 其他 ============
            new FeatureDef{ Id="OT_BLKTEXT",   Name="修改块内文字", Category="其他", DefaultCommand="OT_BLKTEXT",  Description="不进块编辑器逐个改块内文字", Run=Features.ModifyBlockText },
            new FeatureDef{ Id="OT_TEXTBRUSH", Name="文字刷",     Category="其他", DefaultCommand="OT_TEXTBRUSH", Description="源文字属性刷到目标文字", Run=Features.TextBrush },
            new FeatureDef{ Id="OT_BATOFF",    Name="批量偏移",   Category="其他", DefaultCommand="OT_BATOFF",   Description="多实体同距同侧偏移", Run=Features.BatchOffset },
            new FeatureDef{ Id="OT_FILLSTRETCH", Name="填充拉伸", Category="其他", DefaultCommand="OT_FILLSTRETCH", Description="边界与填充同步位移", Run=Features.FillStretch },
        };
    }

    /// <summary>把每个功能注册为 CAD 命令（固定命令名 = DefaultCommand）。</summary>
    public static class FeatureCommands
    {
        [CommandMethod("OT_PULLRE")] public static void C01() => FeatureRegistry.Run("OT_PULLRE");
        [CommandMethod("OT_PULLRE90")] public static void C02() => FeatureRegistry.Run("OT_PULLRE90");
        [CommandMethod("OT_STIRRUP")] public static void C03() => FeatureRegistry.Run("OT_STIRRUP");
        [CommandMethod("OT_PICFILL")] public static void C04() => FeatureRegistry.Run("OT_PICFILL");
        [CommandMethod("OT_PREVSS")] public static void C05() => FeatureRegistry.Run("OT_PREVSS");
        [CommandMethod("OT_LAYCUR")] public static void C06() => FeatureRegistry.Run("OT_LAYCUR");
        [CommandMethod("OT_DRAWLAYERS")] public static void C07() => FeatureRegistry.Run("OT_DRAWLAYERS");
        [CommandMethod("OT_OFFNP")] public static void C08() => FeatureRegistry.Run("OT_OFFNP");
        [CommandMethod("OT_ONLYNP")] public static void C09() => FeatureRegistry.Run("OT_ONLYNP");
        [CommandMethod("OT_ONNP")] public static void C10() => FeatureRegistry.Run("OT_ONNP");
        [CommandMethod("OT_CHKNP")] public static void C11() => FeatureRegistry.Run("OT_CHKNP");
        [CommandMethod("OT_NP2ZERO")] public static void C12() => FeatureRegistry.Run("OT_NP2ZERO");
        [CommandMethod("OT_HIDE")] public static void C13() => FeatureRegistry.Run("OT_HIDE");
        [CommandMethod("OT_UNHIDE")] public static void C14() => FeatureRegistry.Run("OT_UNHIDE");
        [CommandMethod("OT_HIDESTATE")] public static void C15() => FeatureRegistry.Run("OT_HIDESTATE");
        [CommandMethod("OT_LAYMGR")] public static void C16() => FeatureRegistry.Run("OT_LAYMGR");
        [CommandMethod("OT_LAYSTATE")] public static void C17() => FeatureRegistry.Run("OT_LAYSTATE");
        [CommandMethod("OT_VPLR")] public static void C18() => FeatureRegistry.Run("OT_VPLR");
        [CommandMethod("OT_VPUD")] public static void C19() => FeatureRegistry.Run("OT_VPUD");
        [CommandMethod("OT_VPMERGE")] public static void C20() => FeatureRegistry.Run("OT_VPMERGE");
        [CommandMethod("OT_VPCLOSE")] public static void C21() => FeatureRegistry.Run("OT_VPCLOSE");
        [CommandMethod("OT_VPSYNCBASE")] public static void C22() => FeatureRegistry.Run("OT_VPSYNCBASE");
        [CommandMethod("OT_VPSYNC")] public static void C23() => FeatureRegistry.Run("OT_VPSYNC");
        [CommandMethod("OT_VIEW2BASE")] public static void C24() => FeatureRegistry.Run("OT_VIEW2BASE");
        [CommandMethod("OT_VIEW2")] public static void C25() => FeatureRegistry.Run("OT_VIEW2");
        [CommandMethod("OT_DIMAVOID")] public static void C26() => FeatureRegistry.Run("OT_DIMAVOID");
        [CommandMethod("OT_DIMRESET")] public static void C27() => FeatureRegistry.Run("OT_DIMRESET");
        [CommandMethod("OT_L2P")] public static void C28() => FeatureRegistry.Run("OT_L2P");
        [CommandMethod("OT_PLCLOSE")] public static void C29() => FeatureRegistry.Run("OT_PLCLOSE");
        [CommandMethod("OT_PADDV")] public static void C30() => FeatureRegistry.Run("OT_PADDV");
        [CommandMethod("OT_PDELV")] public static void C31() => FeatureRegistry.Run("OT_PDELV");
        [CommandMethod("OT_PLCONT")] public static void C32() => FeatureRegistry.Run("OT_PLCONT");
        [CommandMethod("OT_CLINE")] public static void C33() => FeatureRegistry.Run("OT_CLINE");
        [CommandMethod("OT_REFEDIT")] public static void C34() => FeatureRegistry.Run("OT_REFEDIT");
        [CommandMethod("OT_REFADD")] public static void C35() => FeatureRegistry.Run("OT_REFADD");
        [CommandMethod("OT_REFDEL")] public static void C36() => FeatureRegistry.Run("OT_REFDEL");
        [CommandMethod("OT_REFCLOSE")] public static void C37() => FeatureRegistry.Run("OT_REFCLOSE");
        [CommandMethod("OT_XREF")] public static void C38() => FeatureRegistry.Run("OT_XREF");
        [CommandMethod("OT_BLKTEXT")] public static void C39() => FeatureRegistry.Run("OT_BLKTEXT");
        [CommandMethod("OT_TEXTBRUSH")] public static void C40() => FeatureRegistry.Run("OT_TEXTBRUSH");
        [CommandMethod("OT_BATOFF")] public static void C41() => FeatureRegistry.Run("OT_BATOFF");
        [CommandMethod("OT_FILLSTRETCH")] public static void C42() => FeatureRegistry.Run("OT_FILLSTRETCH");
        /// <summary>重新注册全部自定义快捷命令别名。</summary>
        [CommandMethod("OT_ALIASRELOAD")] public static void C99() => AliasRegistrar.RegisterNow();
    }
}

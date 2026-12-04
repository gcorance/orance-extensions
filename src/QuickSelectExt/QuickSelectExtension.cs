// ============================================================================
//  QuickSelectExt —— AutoCAD Duotab 扩展
//  移植 orancetools2026.lsp 的 XC#QUICKSELECT（小菜快速选择）
//
//  能力：
//    · 按实体类型（20+ 种）+ 属性条件（图层/颜色/线型/文字/块名/标注样式…）过滤
//    · 计算属性后过滤：长度 / 面积 / 文字内容 / 块名 / 动态块 / 顶点数 / 角度 / 字符数
//    · 图块（INSERT）专属条件：图块名称(2) / 比例(41·42·43) / 旋转(50) / 伴随属性(66)
//      + 有效块名 / 是动态块 / 外部引用(XREF) / 图块位置 / 属性内容 / 属性数值（对齐源 LSP）
//    · 范围：整个图形 / 当前选择集；结果直接置为 CAD 选择集
//    · 条件可保存为预设；设置页管理预设与 CAD 快捷命令（默认 QS）
//
//  打包：python pack_dtx.py → QuickSelect.dtx → Duotab/extensions/
// ============================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Class;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using MessageBox = System.Windows.MessageBox;

namespace QuickSelectExt
{
    // ========================================================================
    //  轨迹日志（诊断致命错误用：每次写盘即 flush，崩溃前最后一行就是崩溃点）
    // ========================================================================
    internal static class Trace
    {
        private static readonly object _lock = new object();
        public static readonly string FilePath =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "QuickSelect_trace.log");

        public static void Reset()
        {
            try { lock (_lock) System.IO.File.WriteAllText(FilePath, "== " + DateTime.Now + " ==\r\n"); }
            catch { }
        }

        public static void Log(string msg)
        {
            try
            {
                lock (_lock)
                    System.IO.File.AppendAllText(FilePath,
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + "\r\n");
            }
            catch { }
        }

        public static void Log(string msg, Exception ex) => Log(msg + " → " + ex);
    }

    // ========================================================================
    //  模型
    // ========================================================================
    public enum OpKind { Eq, Ne, Gt, Lt, Ge, Le, Wildcard, NotWildcard }

    [DataContract]
    public class Condition
    {
        [DataMember] public string PropKey { get; set; }
        [DataMember] public OpKind Op { get; set; }
        [DataMember] public string Value { get; set; }

        public Condition Clone() => new Condition { PropKey = PropKey, Op = Op, Value = Value };
    }

    [DataContract]
    public class Preset
    {
        [DataMember] public string Name { get; set; }
        [DataMember] public string TypeName { get; set; }
        [DataMember] public List<Condition> Conditions { get; set; } = new List<Condition>();
        [DataMember] public bool WholeDrawing { get; set; } = true;

        public string Summary
        {
            get
            {
                int n = Conditions?.Count ?? 0;
                return $"{TypeName} · {n} 个条件" + (WholeDrawing ? " · 全图" : " · 当前选择");
            }
        }
    }

    [DataContract]
    public class QsSettings
    {
        [DataMember] public string CommandAlias { get; set; } = "QS";
        [DataMember] public List<Preset> Presets { get; set; } = new List<Preset>();

        /// <summary>样板为块参照时，是否把块属性列入过滤项（对应原版 N 键）。</summary>
        [DataMember] public bool ShowBlockAttributes { get; set; } = true;
        /// <summary>样板为动态块时，是否把动态块特性列入过滤项（对应原版 B 键）。</summary>
        [DataMember] public bool ShowDynamicProps { get; set; } = true;

        // 上次使用的模板（不选样板实体时沿用）
        [DataMember] public string LastType { get; set; } = "";
        [DataMember] public List<Condition> LastConditions { get; set; } = new List<Condition>();
        [DataMember] public bool LastWholeDrawing { get; set; } = true;

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuickSelectExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "QS";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? "QS" : s.ToUpperInvariant();
        }

        public void Save(string path)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(QsSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
            }
        }

        public static QsSettings Load(string path)
        {
            QsSettings s = null;
            if (File.Exists(path))
            {
                try
                {
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                        s = (QsSettings)new DataContractJsonSerializer(typeof(QsSettings)).ReadObject(ms);
                }
                catch { s = null; }
            }
            if (s == null) s = new QsSettings();
            if (s.Presets == null) s.Presets = new List<Preset>();
            if (s.LastConditions == null) s.LastConditions = new List<Condition>();
            if (string.IsNullOrWhiteSpace(s.CommandAlias)) s.CommandAlias = "QS";
            return s;
        }
    }

    /// <summary>属性定义：Scalar 直接进 ssget 过滤器；Computed 由托管代码后过滤。</summary>
    public class PropertyDef
    {
        // 注意：必须是属性（不能是字段），否则 WPF 的 DisplayMemberPath 绑不上，下拉框会显示空白
        public string Key { get; set; }          // 唯一键（如 "8" 或 "LEN"）
        public string Label { get; set; }        // 显示名
        public int DxfCode { get; set; }         // DXF 组码（Computed 时为 -1）
        public bool Computed { get; set; }       // 是否计算属性
        public bool Numeric { get; set; }        // 是否数值型（决定运算符集）
        public List<KeyValuePair<string, string>> Options { get; set; } = new List<KeyValuePair<string, string>>(); // 预置下拉值（值, 显示）
        public string ValueSource { get; set; }  // "LAYER"/"LTYPE"/"STYLE"/"BLOCK"/"DIMSTYLE"/"HATCH"/"COLOR"/null
        public string Group { get; set; } = "通用";   // 分组标题（通用 / 图块 / 多段线… / 附加过滤）
        public string Hint { get; set; }         // 右侧提示文字（实体图层 / 容差 / …）

        public override string ToString() => Label;
    }

    public class EntityTypeDef
    {
        public string Name { get; set; }             // "LINE" / "*"
        public string Label { get; set; }            // "直线段"
        public List<PropertyDef> Props { get; set; } = new List<PropertyDef>();
        public override string ToString() => Label;
    }

    // ========================================================================
    //  属性目录（对应 LSP LST2 表）
    // ========================================================================
    public static class Catalog
    {
        public static readonly List<EntityTypeDef> Types = Build();

        public static EntityTypeDef Get(string name)
            => Types.FirstOrDefault(t => t.Name == name) ?? Types[0];

        private static PropertyDef P(string key, string label, int code, bool numeric = false,
            string source = null, List<KeyValuePair<string, string>> options = null)
            => new PropertyDef
            {
                Key = key, Label = label, DxfCode = code, Numeric = numeric,
                ValueSource = source, Options = options ?? new List<KeyValuePair<string, string>>()
            };

        private static PropertyDef C(string key, string label, bool numeric = true,
            List<KeyValuePair<string, string>> options = null)
            => new PropertyDef
            {
                Key = key, Label = label, DxfCode = -1, Computed = true, Numeric = numeric,
                Options = options ?? new List<KeyValuePair<string, string>>()
            };

        private static List<KeyValuePair<string, string>> Opts(params object[] kv)
        {
            var l = new List<KeyValuePair<string, string>>();
            for (int i = 0; i + 1 < kv.Length; i += 2)
                l.Add(new KeyValuePair<string, string>(kv[i].ToString(), kv[i + 1].ToString()));
            return l;
        }

        private static List<PropertyDef> Common() => new List<PropertyDef>
        {
            P("8", "所在图层", 8, source: "LAYER"),
            P("6", "实体线型", 6, source: "LTYPE"),
            P("62", "实体颜色", 62, true, source: "COLOR"),
            P("370", "实体线宽", 370, true, null,
                Opts(-1,"ByLayer",0,"0.00",5,"0.05",9,"0.09",13,"0.13",15,"0.15",18,"0.18",20,"0.20",25,"0.25",30,"0.30",35,"0.35",40,"0.40",50,"0.50",53,"0.53",60,"0.60",70,"0.70",80,"0.80",90,"0.90",100,"1.00")),
            P("48", "线型比例", 48, true),
            C("LEN", "长度/曲线长"),
            C("AREA", "面积"),
        };

        private static List<EntityTypeDef> Build()
        {
            var list = new List<EntityTypeDef>();

            list.Add(new EntityTypeDef { Name = "*", Label = "所有实体", Props = Common() });

            list.Add(new EntityTypeDef
            {
                Name = "LINE", Label = "直线段",
                Props = Common().Concat(new[]
                {
                    C("ANGLE", "线段角度(°)"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "ARC", Label = "圆弧",
                Props = Common().Concat(new[]
                {
                    P("40", "圆弧半径", 40, true),
                    P("50", "起点角度", 50, true),
                    P("51", "终点角度", 51, true),
                    C("ANGLE", "弧长角度(°)"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "CIRCLE", Label = "圆形",
                Props = Common().Concat(new[]
                {
                    P("40", "圆形半径", 40, true),
                    P("39", "实体厚度", 39, true),
                    C("CIRCUM", "周长"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "LWPOLYLINE", Label = "轻多义线",
                Props = Common().Concat(new[]
                {
                    P("43", "固定宽度", 43, true),
                    P("39", "复线厚度", 39, true),
                    P("70", "闭合标志", 70, true, null, Opts(0, "不闭合", 1, "闭合", 128, "Plinegen", 129, "Plinegen闭合")),
                    C("VERT", "顶点个数"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "POLYLINE", Label = "重多义线",
                Props = Common().Concat(new[]
                {
                    P("40", "起始宽度", 40, true),
                    P("41", "结束宽度", 41, true),
                    P("70", "线段标志", 70, true, null, Opts(0, "不闭合", 1, "闭合", 8, "三维多段线", 16, "三维网格")),
                    C("VERT", "顶点个数"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "TEXT", Label = "单行文字",
                Props = Common().Concat(new[]
                {
                    P("1", "文字内容", 1, source: "TEXT"),
                    P("7", "文字样式", 7, source: "STYLE"),
                    P("40", "文字高度", 40, true),
                    P("41", "宽度系数", 41, true),
                    P("50", "旋转角度", 50, true),
                    P("51", "倾斜角度", 51, true),
                    P("72", "水平对齐", 72, true, null, Opts(0, "左", 1, "居中", 2, "右", 3, "对齐", 4, "中间", 5, "拟合")),
                    C("CHARS", "字符个数"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "MTEXT", Label = "多行文字",
                Props = Common().Concat(new[]
                {
                    P("1", "文字内容", 1, source: "TEXT"),
                    P("7", "文字样式", 7, source: "STYLE"),
                    P("40", "文字高度", 40, true),
                    P("50", "旋转角度", 50, true),
                    P("41", "参考矩形宽度", 41, true),
                    C("CHARS", "字符个数"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "ATTDEF", Label = "属性定义",
                Props = Common().Concat(new[]
                {
                    P("2", "属性标记", 2, source: "ATTTAG"),
                    P("3", "提示文字", 3),
                    P("1", "默认值", 1),
                    P("7", "文字样式", 7, source: "STYLE"),
                    P("40", "文字高度", 40, true),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "INSERT", Label = "图块",
                Props = Common().Concat(new[]
                {
                    P("2", "图块名称", 2, source: "BLOCK"),
                    P("41", "X轴比例", 41, true),
                    P("42", "Y轴比例", 42, true),
                    P("43", "Z轴比例", 43, true),
                    P("50", "旋转角度", 50, true),
                    P("66", "伴随属性", 66, true, null, Opts(0, "否", 1, "是")),
                    C("BLKNAME", "有效块名", false),
                    C("ISDYN", "是动态块", true, Opts(0, "否", 1, "是")),
                    C("XREF", "外部引用", true, Opts(0, "否", 1, "是")),
                    C("POS", "图块位置", false),
                    C("ATT", "属性值(任一项)", false),
                    C("ATTNUM", "属性数值", true),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "DIMENSION", Label = "尺寸标注",
                Props = Common().Concat(new[]
                {
                    P("3", "标注样式", 3, source: "DIMSTYLE"),
                    P("42", "测量数值", 42, true),
                    P("1", "标注文字", 1),
                    P("70", "标注类型", 70, true, null,
                        Opts(32, "水平垂直", 33, "对齐", 34, "角度", 35, "直径", 36, "半径", 37, "三点角度", 38, "坐标")),
                    C("DIMMEAS", "实测值"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "HATCH", Label = "图案填充",
                Props = Common().Concat(new[]
                {
                    P("2", "填充图案", 2, source: "HATCH"),
                    P("41", "填充比例", 41, true),
                    P("52", "填充角度", 52, true),
                    P("71", "边界关联", 71, true, null, Opts(0, "不关联", 1, "关联")),
                    P("76", "图案类型", 76, true, null, Opts(0, "用户定义", 1, "预定义", 2, "自定义")),
                    C("HATCHAREA", "填充面积"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "POINT", Label = "点",
                Props = Common().Concat(new[]
                {
                    P("39", "实体厚度", 39, true),
                    P("50", "旋转角度", 50, true),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "SPLINE", Label = "样条曲线",
                Props = Common().Concat(new[]
                {
                    P("70", "曲线标志", 70, true),
                    P("71", "曲线阶数", 71, true),
                    P("72", "节点数量", 72, true),
                    P("73", "控制点数", 73, true),
                    P("74", "拟合点数", 74, true),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "ELLIPSE", Label = "椭圆",
                Props = Common().Concat(new[]
                {
                    P("40", "长短轴比", 40, true),
                    P("41", "开始参数", 41, true),
                    P("42", "结束参数", 42, true),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "MLINE", Label = "多线",
                Props = Common().Concat(new[]
                {
                    P("2", "多线样式", 2),
                    P("40", "多线比例", 40, true),
                    P("70", "多线对正", 70, true, null, Opts(0, "顶端", 1, "中部", 2, "底端")),
                    P("72", "顶点个数", 72, true),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "3DFACE", Label = "三维面",
                Props = Common().Concat(new[]
                {
                    P("70", "边缘标志", 70, true, null, Opts(0, "可见", 1, "第一边缘不可见", 2, "第二边缘不可见", 4, "第三边缘不可见", 8, "第四边缘不可见")),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "SOLID", Label = "二维填充",
                Props = Common().Concat(new[] { P("39", "实体厚度", 39, true) }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "REGION", Label = "面域",
                Props = Common().Concat(new[]
                {
                    P("70", "建模格式", 70, true),
                    C("REGAREA", "面域面积"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "WIPEOUT", Label = "区域覆盖",
                Props = Common().Concat(new[]
                {
                    P("71", "边界类型", 71, true, null, Opts(1, "矩形", 2, "多边形")),
                    P("91", "顶点数", 91, true),
                    P("280", "剪裁状态", 280, true, null, Opts(0, "关闭", 1, "打开")),
                    P("281", "亮度值", 281, true),
                    P("282", "对比度值", 282, true),
                    P("283", "淡入度值", 283, true),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "IMAGE", Label = "图像",
                Props = Common().Concat(new[]
                {
                    P("71", "边界类型", 71, true, null, Opts(1, "矩形", 2, "多边形")),
                    P("280", "剪裁状态", 280, true, null, Opts(0, "关闭", 1, "打开")),
                    P("281", "亮度值", 281, true),
                    P("282", "对比度值", 282, true),
                    P("283", "淡入度值", 283, true),
                    C("IMGW", "图像宽度"),
                    C("IMGH", "图像高度"),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "LEADER", Label = "引线",
                Props = Common().Concat(new[]
                {
                    P("3", "标注样式", 3, source: "DIMSTYLE"),
                    P("71", "箭头标志", 71, true, null, Opts(0, "禁用", 1, "启用")),
                    P("72", "引线类型", 72, true, null, Opts(0, "直线", 1, "样条")),
                }).ToList()
            });

            list.Add(new EntityTypeDef
            {
                Name = "VIEWPORT", Label = "视口",
                Props = Common().Concat(new[] { P("69", "视口ID", 69, true) }).ToList()
            });

            // 后处理：给每个属性打上分组与提示（对应原版 DCL 的 通用 / 图块 / 附加过滤 三段式）
            var commonKeys = new HashSet<string>(Common().Select(x => x.Key));
            foreach (var t in list)
            {
                foreach (var p in t.Props)
                {
                    p.Group = commonKeys.Contains(p.Key) ? "通用" : t.Label;
                    p.Hint = HintOf(p);
                }
            }

            return list;
        }

        private static string HintOf(PropertyDef p)
        {
            switch (p.ValueSource)
            {
                case "LAYER": return "实体图层";
                case "LTYPE": return "实体线型";
                case "COLOR": return "随层/索引";
                case "BLOCK": return "块名";
                case "STYLE": return "文字样式";
                case "DIMSTYLE": return "标注样式";
                case "TEXT": return "文字内容";
                case "ATTTAG": return "属性标记";
                case "HATCH": return "填充图案";
            }
            if (p.Options != null && p.Options.Count > 0)
                return string.Join("/", p.Options.Select(o => o.Value));   // 如 "否/是"
            return p.Numeric ? "容差" : "";
        }
    }

    // ========================================================================
    //  过滤引擎
    // ========================================================================
    public static class FilterEngine
    {
        /// <summary>执行筛选：ssget 只按实体类型取候选，全部条件在托管侧统一判定。</summary>
        public static List<ObjectId> Run(Document doc, string typeName, List<Condition> conds,
            bool wholeDrawing, out string error, out int candidates)
        {
            error = null;
            candidates = 0;
            var result = new List<ObjectId>();
            var active = conds.Where(c => !string.IsNullOrWhiteSpace(c.PropKey)
                                          && !string.IsNullOrWhiteSpace(c.Value)).ToList();

            // 注意：本方法只在 CAD 命令上下文（CommandCallback）中调用，
            // 不要在 WPF 按钮回调里直接调用 —— 那会在无命令上下文时触碰编辑器，导致致命错误。
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                try
                {
                    var filter = typeName == "*"
                        ? null
                        : new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, typeName) });

                    PromptSelectionResult psr = null;
                    if (wholeDrawing)
                    {
                        // 全图：当前空间里所有该类型实体
                        psr = filter == null ? doc.Editor.SelectAll() : doc.Editor.SelectAll(filter);
                    }
                    else
                    {
                        // 手选：先框选一个搜索范围（不过滤类型，随便框），回车=取全图
                        try { Utils.SetFocusToDwgView(); } catch { }
                        var opts = new PromptSelectionOptions
                        {
                            MessageForAdding = "\n请选择搜索范围（框选/点选，回车 = 整个图形）：",
                            AllowDuplicates = false
                        };
                        psr = doc.Editor.GetSelection(opts);

                        if (psr.Status == PromptStatus.Cancel)
                        {
                            error = "已取消";
                            return result;
                        }
                        if (psr.Status != PromptStatus.OK || psr.Value == null || psr.Value.Count == 0)
                        {
                            // 回车/空选 → 退回全图
                            psr = filter == null ? doc.Editor.SelectAll() : doc.Editor.SelectAll(filter);
                        }
                    }

                    if (psr.Status != PromptStatus.OK || psr.Value == null)
                    {
                        error = psr.Status == PromptStatus.Cancel ? "已取消" : "未获得选择集";
                        return result;
                    }

                    foreach (var id in psr.Value.GetObjectIds())
                    {
                        var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        // 手选范围里可能混有其它类型，先按类型筛一遍（全图路径已由 ssget 筛过）
                        if (typeName != "*" && !IsSameKind(ent, typeName)) continue;
                        candidates++;
                        if (active.All(c => Matches(ent, typeName, c))) result.Add(id);
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                finally { tr.Commit(); }
            }
            return result;
        }

        /// <summary>运行时类型 → DXF 类型名（TEXT / MTEXT / LWPOLYLINE / POLYLINE …）。</summary>
        public static string DxfNameOf(Entity ent)
        {
            // 尺寸标注有很多派生类，先按基类判
            if (ent is Dimension) return "DIMENSION";
            switch (ent.GetType().Name)
            {
                case "DBText": return "TEXT";
                case "MText": return "MTEXT";
                case "AttributeDefinition": return "ATTDEF";
                case "BlockReference": return "INSERT";      // ← 之前缺这条，选块会掉进"所有实体"
                case "Polyline": return "LWPOLYLINE";
                case "Polyline2d":
                case "Polyline3d": return "POLYLINE";
                case "DBPoint": return "POINT";
                case "Ole2Frame": return "OLE2FRAME";
                case "Wipeout": return "WIPEOUT";
                case "MLeader": return "MULTILEADER";
                default: return ent.GetType().Name.ToUpperInvariant();
            }
        }

        public static bool IsSameKind(Entity ent, string typeName)
            => string.Equals(DxfNameOf(ent), typeName, StringComparison.OrdinalIgnoreCase);

        public static PropertyDef FindProp(string typeName, string key)
            => Catalog.Get(typeName).Props.FirstOrDefault(p => p.Key == key)
               ?? Catalog.Types[0].Props.FirstOrDefault(p => p.Key == key);

        /// <summary>单条件判定：数值按容差比较，文本支持通配（* ?）。</summary>
        public static bool Matches(Entity ent, string typeName, Condition c)
        {
            if (!TryRead(ent, typeName, c.PropKey, out string sv, out double nv)) return false;
            bool numeric = IsNumericKey(c.PropKey) || (FindProp(typeName, c.PropKey)?.Numeric ?? false);
            if (!numeric && c.PropKey != null &&
                (c.PropKey.StartsWith("ATT:") || c.PropKey.StartsWith("DYN:")))
            {
                // 样板属性：双方都能解析为数字时按数值比较，否则按文本比较
                numeric = double.TryParse(c.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out _)
                          && Math.Abs(nv) > double.Epsilon;
            }

            if (numeric)
            {
                double t;
                if (!double.TryParse(c.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out t)
                    && !double.TryParse(c.Value, NumberStyles.Any, CultureInfo.CurrentCulture, out t))
                    return true;   // 值非法则不作为限制条件
                // 相对容差：容得下手输的四舍五入值（如 1234.57 vs 1234.56789），
                // 又不至于把明显不同的对象误判为相等。绝对 1e-6 对大数值太苛刻。
                double tol = Math.Max(1e-9, Math.Abs(t) * 1e-6);
                switch (c.Op)
                {
                    case OpKind.Eq: return Math.Abs(nv - t) < tol;
                    case OpKind.Ne: return Math.Abs(nv - t) >= tol;
                    case OpKind.Gt: return nv > t + tol;
                    case OpKind.Lt: return nv < t - tol;
                    case OpKind.Ge: return nv >= t - tol;
                    case OpKind.Le: return nv <= t + tol;
                    default: return Math.Abs(nv - t) < tol;
                }
            }

            string a = sv ?? "";
            string b = c.Value ?? "";
            switch (c.Op)
            {
                case OpKind.Ne: return !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
                case OpKind.Wildcard: return Wildcard(a, "*" + b + "*");
                case OpKind.NotWildcard: return !Wildcard(a, "*" + b + "*");
                default: return string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
                                || Wildcard(a, b);   // 允许直接输入 *钢* 之类通配
            }
        }

        private static bool IsNumericKey(string key)
            => new[]
            {
                "LEN","AREA","ANGLE","VERT","CHARS","ISDYN","ATTNUM","DIMMEAS","HATCHAREA","XREF",
                "REGAREA","CIRCUM","IMGW","IMGH",
                "39","40","41","42","43","48","50","51","52","62","66","69","70","71","72","73","74",
                "76","90","91","280","281","282","283","370"
            }.Contains(key);

        /// <summary>数值 → 字符串：整数不带小数点；小数用 12 位有效数字，保证"取样 → 预填 → 比对"不失真。</summary>
        public static string NumStr(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "";
            if (Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < 1e15)
                return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            return v.ToString("G12", CultureInfo.InvariantCulture);
        }

        private static bool Wildcard(string text, string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return true;
            string rx = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return Regex.IsMatch(text ?? "", rx, RegexOptions.IgnoreCase);
        }

        /// <summary>读取实体属性/计算值。返回 false 表示该实体没有此属性（视为不匹配）。</summary>
        public static bool TryRead(Entity ent, string typeName, string key, out string sval, out double nval)
        {
            sval = null; nval = 0;
            try
            {
                // ---- 块属性 / 动态块特性（样板驱动时动态加入的条件） ----
                if (!string.IsNullOrEmpty(key) && key.StartsWith("ATT:"))
                {
                    string v = GetAttributeValue(ent, key.Substring(4));
                    if (v == null) return false;
                    sval = v;
                    double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out nval);
                    return true;
                }
                if (!string.IsNullOrEmpty(key) && key.StartsWith("DYN:"))
                {
                    object v = GetDynamicProperty(ent, key.Substring(4));
                    if (v == null) return false;
                    sval = v.ToString();
                    if (v is double || v is int || v is short || v is float)
                        nval = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                    else
                        double.TryParse(sval, NumberStyles.Any, CultureInfo.InvariantCulture, out nval);
                    return true;
                }

                // ---- 计算属性 ----
                switch (key)
                {
                    case "LEN": nval = GetLength(ent); return true;
                    case "AREA":
                    case "HATCHAREA":
                    case "REGAREA": nval = GetArea(ent); return true;
                    case "CIRCUM": nval = ent is Circle ci ? 2 * Math.PI * ci.Radius : GetLength(ent); return true;
                    case "ANGLE": nval = GetAngle(ent); return true;
                    case "VERT": nval = GetVertexCount(ent); return true;
                    case "CHARS": nval = GetText(ent).Length; return true;
                    case "BLKNAME": sval = GetBlockName(ent); return true;
                    case "ISDYN": nval = GetIsDynamic(ent) ? 1 : 0; return true;
                    case "XREF": nval = GetIsXRef(ent) ? 1 : 0; return true;
                    case "POS": sval = GetInsertPos(ent); return true;
                    case "ATT": sval = GetAttributeJoined(ent); return true;
                    case "ATTNUM": nval = ExtractNumber(GetAttributeJoined(ent)); return true;
                    case "DIMMEAS": nval = ReadDouble(ent, "Measurement"); return true;
                    case "IMGW": nval = ReadDouble(ent, "ImageWidth"); return true;
                    case "IMGH": nval = ReadDouble(ent, "ImageHeight"); return true;
                }

                // ---- 通用 DXF 属性 ----
                switch (key)
                {
                    case "8": sval = ent.Layer; return true;
                    case "6": sval = ent.Linetype; return true;
                    case "62": nval = ent.Color != null ? ent.Color.ColorIndex : 256; return true;
                    case "370": nval = (double)ent.LineWeight; return true;
                }

                // ---- 按类型映射 ----
                switch (typeName)
                {
                    case "LINE":
                        if (key == "39") { nval = ((Line)ent).Thickness; return true; }
                        break;

                    case "ARC":
                        if (key == "40") { nval = ((Arc)ent).Radius; return true; }
                        if (key == "50") { nval = ToDeg((ent as Arc)?.StartAngle ?? 0); return true; }
                        if (key == "51") { nval = ToDeg((ent as Arc)?.EndAngle ?? 0); return true; }
                        break;

                    case "CIRCLE":
                        if (key == "40") { nval = ((Circle)ent).Radius; return true; }
                        if (key == "39") { nval = ((Circle)ent).Thickness; return true; }
                        break;

                    case "TEXT":
                    case "ATTDEF":
                        {
                            var t = key == "1" ? GetText(ent) : null;
                            if (key == "1") { sval = t; return true; }
                            if (key == "7") { sval = key7(ent); return true; }
                            if (key == "40") { nval = ReadDouble(ent, "Height"); return true; }
                            if (key == "41") { nval = ReadDouble(ent, "WidthFactor"); return true; }
                            if (key == "50") { nval = ToDeg(ReadDouble(ent, "Rotation")); return true; }
                            if (key == "51") { nval = ToDeg(ReadDouble(ent, "Oblique")); return true; }
                            if (key == "72" || key == "73" || key == "74") { nval = ReadInt(ent, "HorizontalMode", "VerticalMode", "VerticalMode"); return true; }
                            break;
                        }

                    case "MTEXT":
                        if (key == "1") { sval = GetText(ent); return true; }
                        if (key == "7") { sval = key7(ent); return true; }
                        if (key == "40") { nval = ReadDouble(ent, "TextHeight"); return true; }
                        if (key == "41") { nval = ReadDouble(ent, "Width"); return true; }
                        if (key == "50") { nval = ToDeg(ReadDouble(ent, "Rotation")); return true; }
                        break;

                    case "INSERT":
                        if (key == "2") { sval = GetBlockName(ent); return true; }
                        if (key == "41" || key == "42" || key == "43")
                        {
                            var br = (BlockReference)ent;
                            var sf = br.ScaleFactors;
                            nval = key == "41" ? sf.X : key == "42" ? sf.Y : sf.Z;
                            return true;
                        }
                        if (key == "50") { nval = ToDeg(((BlockReference)ent).Rotation); return true; }
                        if (key == "66") { nval = ((BlockReference)ent).AttributeCollection?.Count > 0 ? 1 : 0; return true; }
                        break;

                    case "LWPOLYLINE":
                        if (key == "43") { nval = ReadDouble(ent, "ConstantWidth"); return true; }
                        if (key == "39") { nval = ((Polyline)ent).Thickness; return true; }
                        if (key == "70") { nval = ((Polyline)ent).Closed ? 1 : 0; return true; }
                        if (key == "90") { nval = ((Polyline)ent).NumberOfVertices; return true; }
                        break;

                    case "POLYLINE":
                        if (key == "40" || key == "41")
                        {
                            nval = ReadDouble(ent, key == "40" ? "StartWidth" : "EndWidth");
                            return true;
                        }
                        if (key == "70") { nval = ReadShort(ent, "PolylineFlag"); return true; }
                        if (key == "90") { nval = ReadInt(ent, "NumberOfVertices"); return true; }
                        break;

                    case "DIMENSION":
                        if (key == "3") { sval = ReadStr(ent, "DimensionStyleName"); return true; }
                        if (key == "42") { nval = ReadDouble(ent, "Measurement"); return true; }
                        if (key == "1") { sval = ReadStr(ent, "DimensionText"); return true; }
                        if (key == "70") { nval = ReadInt(ent, "DimensionType"); return true; }
                        if (key == "50") { nval = ToDeg(ReadDouble(ent, "Rotation")); return true; }
                        break;

                    case "HATCH":
                        if (key == "2") { sval = ReadStr(ent, "PatternName"); return true; }
                        if (key == "41") { nval = ReadDouble(ent, "PatternScale"); return true; }
                        if (key == "52") { nval = ToDeg(ReadDouble(ent, "PatternAngle")); return true; }
                        if (key == "71") { nval = ReadBool(ent, "Associative") ? 1 : 0; return true; }
                        break;

                    case "SPLINE":
                        if (key == "71") { nval = ReadInt(ent, "Degree"); return true; }
                        if (key == "73") { nval = ReadInt(ent, "NumControlPoints"); return true; }
                        if (key == "74") { nval = ReadInt(ent, "NumFitPoints"); return true; }
                        if (key == "70") { nval = ReadBool(ent, "IsClosed") ? 1 : 0; return true; }
                        break;

                    case "ELLIPSE":
                        if (key == "40") { nval = ReadDouble(ent, "MajorRadius"); return true; }
                        if (key == "41") { nval = ToDeg(ReadDouble(ent, "StartAngle")); return true; }
                        if (key == "42") { nval = ToDeg(ReadDouble(ent, "EndAngle")); return true; }
                        break;

                    case "MLINE":
                        if (key == "2") { sval = ReadStr(ent, "StyleName"); return true; }
                        if (key == "40") { nval = ReadDouble(ent, "Scale"); return true; }
                        if (key == "70") { nval = ReadInt(ent, "Justification"); return true; }
                        break;

                    case "IMAGE":
                        if (key == "281") { nval = ReadDouble(ent, "Brightness"); return true; }
                        if (key == "282") { nval = ReadDouble(ent, "Contrast"); return true; }
                        if (key == "283") { nval = ReadDouble(ent, "Fade"); return true; }
                        if (key == "280") { nval = ReadBool(ent, "ShowImage") ? 1 : 0; return true; }
                        break;

                    case "LEADER":
                        if (key == "3") { sval = ReadStr(ent, "DimensionStyleName"); return true; }
                        if (key == "72") { nval = ReadInt(ent, "PathType"); return true; }
                        break;

                    case "POINT":
                        if (key == "39") { nval = ReadDouble(ent, "Thickness"); return true; }
                        break;
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>数值键判断（供 UI 与采样用）。</summary>
        public static bool IsNumericKeyPublic(string key) => IsNumericKey(key);

        public static string GetAttributeValue(Entity ent, string tag)
        {
            if (!(ent is BlockReference br) || br.AttributeCollection == null) return null;
            foreach (ObjectId id in br.AttributeCollection)
            {
                if (id.GetObject(OpenMode.ForRead) is AttributeReference ar &&
                    string.Equals(ar.Tag, tag, StringComparison.OrdinalIgnoreCase))
                    return ar.TextString ?? "";
            }
            return null;
        }

        /// <summary>读取动态块特性（COM 接口），返回 名称→当前值。</summary>
        public static List<KeyValuePair<string, string>> GetDynamicProperties(BlockReference br)
        {
            var list = new List<KeyValuePair<string, string>>();
            try
            {
                object acadObj = br.AcadObject;
                var props = acadObj.GetType().InvokeMember("GetDynamicBlockProperties",
                    System.Reflection.BindingFlags.InvokeMethod, null, acadObj, null) as System.Array;
                if (props == null) return list;
                foreach (object p in props)
                {
                    string name = p.GetType().InvokeMember("PropertyName",
                        System.Reflection.BindingFlags.GetProperty, null, p, null) as string;
                    object val = p.GetType().InvokeMember("Value",
                        System.Reflection.BindingFlags.GetProperty, null, p, null);
                    if (!string.IsNullOrEmpty(name))
                        list.Add(new KeyValuePair<string, string>(name, val?.ToString() ?? ""));
                }
            }
            catch { }
            return list;
        }

        public static object GetDynamicProperty(Entity ent, string name)
        {
            if (!(ent is BlockReference br)) return null;
            try
            {
                object acadObj = br.AcadObject;
                var props = acadObj.GetType().InvokeMember("GetDynamicBlockProperties",
                    System.Reflection.BindingFlags.InvokeMethod, null, acadObj, null) as System.Array;
                if (props == null) return null;
                foreach (object p in props)
                {
                    string n = p.GetType().InvokeMember("PropertyName",
                        System.Reflection.BindingFlags.GetProperty, null, p, null) as string;
                    if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                        return p.GetType().InvokeMember("Value",
                            System.Reflection.BindingFlags.GetProperty, null, p, null);
                }
            }
            catch { }
            return null;
        }

        private static string key7(Entity ent) => ReadStr(ent, "TextStyleName");

        private static double ToDeg(double rad) => rad * 180.0 / Math.PI;

        private static double ReadDouble(Entity ent, string prop)
        {
            var pi = ent.GetType().GetProperty(prop);
            if (pi == null) return 0;
            object v = pi.GetValue(ent);
            return v == null ? 0 : Convert.ToDouble(v, CultureInfo.InvariantCulture);
        }

        private static int ReadInt(Entity ent, params string[] props)
        {
            foreach (var p in props)
            {
                var pi = ent.GetType().GetProperty(p);
                if (pi == null) continue;
                object v = pi.GetValue(ent);
                if (v == null) continue;
                return Convert.ToInt32(v);
            }
            return 0;
        }

        private static short ReadShort(Entity ent, string prop)
        {
            var pi = ent.GetType().GetProperty(prop);
            if (pi == null) return 0;
            object v = pi.GetValue(ent);
            return v == null ? (short)0 : Convert.ToInt16(v);
        }

        private static string ReadStr(Entity ent, string prop)
        {
            var pi = ent.GetType().GetProperty(prop);
            if (pi == null) return "";
            return pi.GetValue(ent)?.ToString() ?? "";
        }

        private static bool ReadBool(Entity ent, string prop)
        {
            var pi = ent.GetType().GetProperty(prop);
            if (pi == null) return false;
            object v = pi.GetValue(ent);
            return v is bool b && b;
        }

        private static double GetLength(Entity ent)
        {
            if (ent is Curve c)
                try { return c.GetDistanceAtParameter(c.EndParam); } catch { }
            return 0;
        }

        private static double GetArea(Entity ent)
        {
            var pi = ent.GetType().GetProperty("Area");
            if (pi != null)
                try { return Convert.ToDouble(pi.GetValue(ent), CultureInfo.InvariantCulture); } catch { }
            return 0;
        }

        private static double GetAngle(Entity ent)
        {
            if (ent is Line ln) return (ln.Angle * 180.0 / Math.PI + 360) % 180.0;
            if (ent is Curve c)
                try
                {
                    var p1 = c.GetPointAtParameter(c.StartParam);
                    var p2 = c.GetPointAtParameter(c.EndParam);
                    return (Math.Atan2(p2.Y - p1.Y, p2.X - p1.X) * 180.0 / Math.PI + 360) % 180.0;
                }
                catch { }
            var rot = ReadDouble(ent, "Rotation");
            return rot * 180.0 / Math.PI;
        }

        private static double GetVertexCount(Entity ent)
        {
            if (ent is Polyline pl) return pl.NumberOfVertices;
            if (ent is Hatch h) return h.NumberOfLoops;
            return 0;
        }

        public static string GetText(Entity ent)
        {
            if (ent is DBText t) return t.TextString ?? "";
            if (ent is MText m) return m.Text ?? "";
            if (ent is AttributeDefinition ad) return ad.TextString ?? "";
            if (ent is AttributeReference ar) return ar.TextString ?? "";
            return "";
        }

        private static string GetBlockName(Entity ent)
        {
            if (!(ent is BlockReference br)) return "";
            try
            {
                if (br.IsDynamicBlock)
                {
                    var dyn = (BlockTableRecord)br.DynamicBlockTableRecord.GetObject(OpenMode.ForRead);
                    return dyn.Name;
                }
                var btr = (BlockTableRecord)br.BlockTableRecord.GetObject(OpenMode.ForRead);
                return btr.Name;
            }
            catch { return ""; }
        }

        private static bool GetIsXRef(Entity ent)
        {
            if (!(ent is BlockReference br)) return false;
            try
            {
                return ((BlockTableRecord)br.BlockTableRecord.GetObject(OpenMode.ForRead)).IsFromExternalReference;
            }
            catch { return false; }
        }

        private static string GetInsertPos(Entity ent)
        {
            if (!(ent is BlockReference br)) return "";
            var p = br.Position;
            return NumStr(p.X) + "," + NumStr(p.Y) + "," + NumStr(p.Z);
        }

        private static bool GetIsDynamic(Entity ent)
        {
            if (!(ent is BlockReference br)) return false;
            try { return br.IsDynamicBlock; } catch { return false; }
        }

        private static string GetAttributeJoined(Entity ent)
        {
            if (!(ent is BlockReference br) || br.AttributeCollection == null) return "";
            var sb = new StringBuilder();
            foreach (ObjectId id in br.AttributeCollection)
            {
                var ar = id.GetObject(OpenMode.ForRead) as AttributeReference;
                if (ar != null) sb.Append(ar.TextString).Append(' ');
            }
            return sb.ToString().Trim();
        }

        private static double ExtractNumber(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            var m = Regex.Match(s, @"-?\d+(\.\d+)?");
            return m.Success && double.TryParse(m.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double d) ? d : 0;
        }
    }

    // ========================================================================
    //  样板实体：先选一个实体，按它的类型与当前值生成过滤条件（原版核心流程）
    // ========================================================================
    public class SampleEntity
    {
        public string TypeName;                       // LINE / INSERT / ...
        public string TypeLabel;                      // 直线段 / 图块
        public string Handle;
        public string Layer;
        public Dictionary<string, string> Values = new Dictionary<string, string>();
        public List<KeyValuePair<string, string>> Attributes = new List<KeyValuePair<string, string>>();
        public List<KeyValuePair<string, string>> DynamicProps = new List<KeyValuePair<string, string>>();

        public string Caption =>
            $"样板：{TypeLabel}（句柄 {Handle}，图层 {Layer}）";
    }

    public enum SamplePickResult { Picked, UseLast, Aborted }

    public static class SamplePicker
    {
        /// <summary>
        /// 提示选择样板实体。支持 H 帮助 / N 块属性开关 / B 动态块开关。
        /// 回车或空格 = 沿用上次模板；Esc = 取消整个命令。
        /// </summary>
        public static SamplePickResult Prompt(Document doc, ref bool showAttr, ref bool showDyn, out SampleEntity sample)
        {
            sample = null;
            if (doc == null) return SamplePickResult.Aborted;

            while (true)
            {
                var opts = new PromptEntityOptions(
                    $"\n请选择样板实体 <回车/空格-沿用上次模板, Esc-取消命令> " +
                    $"[H-帮助/N-块属性显示({(showAttr ? "开" : "关")})/B-动态块特性显示({(showDyn ? "开" : "关")})]: ");
                opts.SetRejectMessage("\n请选择单个实体作为样板。");
                opts.AddAllowedClass(typeof(Entity), false);
                opts.Keywords.Add("H");
                opts.Keywords.Add("N");
                opts.Keywords.Add("B");
                // 允许空输入（回车/空格）继续
                opts.AllowNone = true;

                var res = doc.Editor.GetEntity(opts);
                if (res.Status == PromptStatus.Keyword)
                {
                    string kw = res.StringResult.ToUpperInvariant();
                    if (kw == "H")
                    {
                        doc.Editor.WriteMessage("\n通配符说明：* 任意字符序列；? 任意单字符；# 任意数字；@ 任意字母；" +
                                                ". 任意非字母数字；~ 取反；[abc] 集合；[~abc] 排除；` 转义。");
                        continue;
                    }
                    if (kw == "N") { showAttr = !showAttr; continue; }
                    if (kw == "B") { showDyn = !showDyn; continue; }
                    continue;
                }
                // 回车 / 空格 → 沿用上次模板；Esc（取消） → 终止命令
                if (res.Status == PromptStatus.None) return SamplePickResult.UseLast;
                if (res.Status != PromptStatus.OK) return SamplePickResult.Aborted;

                try
                {
                    sample = Capture(doc, res.ObjectId, showAttr, showDyn);
                    return sample != null ? SamplePickResult.Picked : SamplePickResult.UseLast;
                }
                catch (Exception ex)
                {
                    doc.Editor.WriteMessage("\n读取样板实体失败：" + ex.Message);
                    return SamplePickResult.UseLast;
                }
            }
        }

        public static SampleEntity Capture(Document doc, ObjectId id, bool showAttr, bool showDyn)
        {
            var sample = new SampleEntity();
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null) return null;
                Trace.Log($"Capture: 实体={ent.GetType().Name}");

                sample.TypeName = FilterEngine.DxfNameOf(ent);   // 与过滤时同一套映射（含 INSERT/ Dimension 等）
                var def = Catalog.Types.FirstOrDefault(t => t.Name == sample.TypeName);
                if (def == null) sample.TypeName = "*";
                sample.TypeLabel = Catalog.Get(sample.TypeName).Label;
                sample.Handle = ent.Handle.ToString();
                sample.Layer = ent.Layer;

                foreach (var prop in Catalog.Get(sample.TypeName).Props)
                {
                    if (FilterEngine.TryRead(ent, sample.TypeName, prop.Key, out string sv, out double nv))
                        sample.Values[prop.Key] = prop.Numeric || FilterEngine.IsNumericKeyPublic(prop.Key)
                            ? FilterEngine.NumStr(nv)      // 全精度！0.#### 会截断，导致样板自己都匹配不上
                            : (sv ?? "");
                }

                if (ent is BlockReference br)
                {
                    if (showAttr && br.AttributeCollection != null)
                    {
                        Trace.Log("Capture: 读块属性");
                        foreach (ObjectId aid in br.AttributeCollection)
                            if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar)
                                sample.Attributes.Add(new KeyValuePair<string, string>(ar.Tag, ar.TextString ?? ""));
                    }

                    Trace.Log($"Capture: IsDynamicBlock={br.IsDynamicBlock}, showDyn={showDyn}");
                    if (showDyn && br.IsDynamicBlock)
                    {
                        Trace.Log("Capture: 读动态块特性(COM) 前");
                        foreach (var kv in FilterEngine.GetDynamicProperties(br))
                            sample.DynamicProps.Add(kv);
                        Trace.Log("Capture: 读动态块特性(COM) 后");
                    }
                }

                tr.Commit();
            }
            Trace.Log("Capture: 完成");
            return sample;
        }
    }

    // ========================================================================
    //  快捷命令
    // ========================================================================
    /// <summary>面板里点"选择/仅计数"后留下的请求，由 InternalExecute 命令在 CAD 命令上下文中消费。</summary>
    public class QuickRequest
    {
        public string TypeName;
        public List<Condition> Conditions;
        public bool WholeDrawing;
        public bool SelectThem;
        public string ScopeName = "";         // "全图" / "手选"
        public QuickSelectWindow Window;      // 仅计数时保留窗口，用于回写结果
    }

    public static class QuickCommand
    {
        public const string InternalCommand = "Duotab_QuickSelect";       // 打开面板
        public const string InternalExecute = "Duotab_QuickSelectRun";    // 命令上下文里真正执行筛选
        private static string _currentAlias;
        private static Action _onInvoke;

        public static QuickRequest Pending;

        public static void Register(string alias, Action onInvoke, bool force = false)
        {
            _onInvoke = onInvoke;
            alias = QsSettings.NormalizeAlias(alias);
            if (!force && alias == _currentAlias) return;

            if (_currentAlias != null)
            {
                try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            _currentAlias = null;

            try
            {
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(() => _onInvoke?.Invoke()));
                _currentAlias = alias;
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n快速选择：快捷命令 {alias} 已生效。");
                }
                catch { }
            }
            catch (Exception ex)
            {
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n快速选择：快捷命令 {alias} 注册失败 - {ex.Message}");
                }
                catch { }
            }
        }

        public static void Unregister()
        {
            if (_currentAlias == null) return;
            try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            _currentAlias = null;
        }
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class QuickSelectClass : IDTExtension, INotifyPropertyChanged
    {
        private static QuickSelectWindow _window;
        private QsSettings _settings;
        private readonly string _path = QsSettings.DefaultPath;

        public string Guid => "7E4B2C19-3A6F-4D82-9C11-5B8F0D2A6E93";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.9.4.1");
        public string Name => "快速选择";
        public string Description => "选样板实体 → 按其类型与当前值自动生成过滤条件 → 调整后筛选。支持块属性/动态块特性条件、预设与 CAD 快捷命令（默认 QS）。";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => null;
        public UserControl SettingView => new SettingsView(this);

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            // 点扩展列表这一行：先让弹出列表彻底收起（推到消息队列尾部，
            // 避免在它自己的点击处理里做关闭+起命令，那会重入 Duotab 的弹层逻辑），
            // 再派发真正的命令。
            var docWindow = DocumentTab.DocWindow;
            Action run = delegate
            {
                try
                {
                    if (docWindow != null)
                    {
                        foreach (var popup in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(docWindow, "")
                                 .Where(p => p.Name == "ExtensionListPop"))
                            popup.IsOpen = false;
                    }
                }
                catch (Exception ex) { Trace.Log("关闭扩展列表弹层异常", ex); }

                Trace.Log("扩展列表点击 → 派发 " + QuickCommand.InternalCommand);
                try { CommandClick.SendCommand(QuickCommand.InternalCommand, true); }
                catch (Exception ex) { Trace.Log("派发命令异常", ex); }
            };

            if (docWindow != null) docWindow.Dispatcher.BeginInvoke(run, DispatcherPriority.Background);
            else run();
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; RaisePropertyChanged(nameof(IsEnabled)); } }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/20";
        public bool NewVersionAvailabled { get; set; }
        public Version NewVersionVersion { get; set; }
        public string NewVersionUrl { get; set; }
        public string NewVersionDescription { get; set; }
        public bool NewVersionDownloading { get; set; }
        public double NewVersionDownloadPersent { get; set; }
        public bool NewVersionDownloaded { get; set; }
        public string NewVersionMd5 { get; set; }
        public DocumentViewModel DocumentViewModel { get; set; }
        public DTExtensionAddition DTExtensionAddition { get; set; }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void RaisePropertyChanged(string name)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public QuickSelectClass()
        {
            Trace.Log("================ 新实例 ctor v1.9.1 (块支持) ================");
            _live++;
            _current = this;
            HookExceptionLogging();
            try
            {
                _settings = QsSettings.Load(_path);
                if (DocumentTab.DocWindow != null)
                    DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else
                    Initial();
                Trace.Log("QuickSelectClass ctor 完成");
            }
            catch (Exception ex) { Trace.Log("QuickSelectClass ctor 异常", ex); }
        }

        /// <summary>只做记录（不吞掉异常），崩溃后可以从 trace 里看到真正的托管异常。</summary>
        private static void HookExceptionLogging()
        {
            try
            {
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                    Trace.Log("AppDomain.UnhandledException: " + e.ExceptionObject);

                var app = System.Windows.Application.Current;
                if (app != null)
                    app.DispatcherUnhandledException += (s, e) =>
                        Trace.Log("DispatcherUnhandledException: " + e.Exception);

                System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
                    Trace.Log("UnobservedTaskException: " + e.Exception);
            }
            catch (Exception ex) { Trace.Log("HookExceptionLogging 异常", ex); }
        }

        // Duotab 可能重复创建扩展实例；命令回调走静态转发，只有最后一个实例 Dispose 才注销命令
        private static int _live;
        private static QuickSelectClass _current;
        private static void ShowWindowCmd() => _current?.ShowWindow();
        private static void RunPendingCmd() => _current?.RunPending();

        private void Initial()
        {
            try
            {
                // (CommandFlags)64 = NoPaperSpace，布局空间会"未知命令"，改 Modal
                Utils.AddCommand("Duotab", QuickCommand.InternalCommand, QuickCommand.InternalCommand,
                    (CommandFlags)0, new CommandCallback(ShowWindowCmd));
                Utils.AddCommand("Duotab", QuickCommand.InternalExecute, QuickCommand.InternalExecute,
                    (CommandFlags)0, new CommandCallback(RunPendingCmd));
                QuickCommand.Register(_settings.CommandAlias, ShowWindowCmd);
                Trace.Log("命令注册完成");
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            if (_live <= 0)
            {
                QuickCommand.Unregister();
                try { Utils.RemoveCommand("Duotab", QuickCommand.InternalCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", QuickCommand.InternalExecute); } catch { }
                _current = null;
                CloseWindow();
            }
        }

        internal QsSettings GetSettings()
        {
            _settings = QsSettings.Load(_path);
            return _settings;
        }

        internal void ReloadSettings()
        {
            _settings = QsSettings.Load(_path);
            QuickCommand.Register(_settings.CommandAlias, ShowWindowCmd, force: true);
        }

        private void ShowWindow()
        {
            try
            {
                // 原版流程：先选样板实体（Esc/右键 = 沿用上次模板）
                SampleEntity sample = null;
                var doc = Application.DocumentManager.MdiActiveDocument;
                Trace.Log("ShowWindow 开始, doc=" + (doc != null));
                if (doc == null) return;

                bool showAttr = _settings.ShowBlockAttributes;
                bool showDyn = _settings.ShowDynamicProps;

                SamplePickResult pick;
                try { pick = SamplePicker.Prompt(doc, ref showAttr, ref showDyn, out sample); }
                catch (Exception ex)
                {
                    Trace.Log("Prompt 异常", ex);
                    SafeWrite(doc, "\n选择样板实体失败：" + ex.Message);
                    pick = SamplePickResult.Aborted;
                }
                Trace.Log($"Prompt 返回 {pick}, 样板={sample?.TypeName ?? "null"}");

                // 记录 N/B 开关状态
                if (showAttr != _settings.ShowBlockAttributes || showDyn != _settings.ShowDynamicProps)
                {
                    _settings.ShowBlockAttributes = showAttr;
                    _settings.ShowDynamicProps = showDyn;
                    try { _settings.Save(_path); } catch { }
                }

                if (pick == SamplePickResult.Aborted)
                {
                    SafeWrite(doc, "\n快速选择：已取消。");
                    return;                      // Esc 取消 → 命令结束
                }

                // 候选值（图层/线型/文字样式/块名…）先在命令上下文里取好，
                // 窗口构造时就完全不碰数据库了。
                Dictionary<string, List<string>> values = null;
                try { values = QuickSelectWindow.SnapshotTables(doc); }
                catch (Exception ex) { Trace.Log("SnapshotTables 异常", ex); }
                Trace.Log("候选值读取完成, keys=" + (values?.Count ?? 0));

                // 关键：把开窗推迟到本命令彻底结束之后（Dispatcher 空闲时）。
                // 在"命令执行中"创建并显示 modeless WPF 窗口，很容易让 AutoCAD 崩溃。
                var show = new Action(() => ShowWindowCore(sample, values));
                var docWindow = DocumentTab.DocWindow;
                if (docWindow != null) docWindow.Dispatcher.BeginInvoke(show, DispatcherPriority.Background);
                else Dispatcher.CurrentDispatcher.BeginInvoke(show, DispatcherPriority.Background);
                Trace.Log("已投递开窗请求，命令返回");
            }
            catch (Exception ex)
            {
                // 任何异常都绝不允许逃出命令回调（逃出去 AutoCAD 直接致命错误）
                Trace.Log("ShowWindow 顶层异常", ex);
                try { SafeWrite(Application.DocumentManager.MdiActiveDocument, "\n快速选择：打开面板失败 - " + ex.Message); } catch { }
            }
        }

        private void ShowWindowCore(SampleEntity sample, Dictionary<string, List<string>> values)
        {
            try
            {
                Trace.Log("ShowWindowCore 开始");
                if (_window == null)
                {
                    _window = new QuickSelectWindow(_settings, this, sample, values)
                    {
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        WindowStyle = WindowStyle.ToolWindow,
                        ShowInTaskbar = false,
                        ResizeMode = ResizeMode.CanResize
                    };
                    _window.Closed += (s, e) => { Trace.Log("面板关闭"); _window = null; };
                }
                Trace.Log("窗口已创建，准备 Show");
                _window.Show();
                _window.Loaded += (s2, e2) => Trace.Log("面板 Loaded");
                _window.ContentRendered += (s2, e2) => Trace.Log("面板 ContentRendered（渲染完成）");
                _window.Dispatcher.UnhandledException += (s2, e2) =>
                {
                    Trace.Log("面板 Dispatcher.UnhandledException: " + e2.Exception);
                    e2.Handled = true;           // 兜住，别让 WPF 异常把 CAD 带崩
                };
                Trace.Log("Show 完成");
                _window.Activate();
                Trace.Log("Activate 完成");
            }
            catch (Exception ex)
            {
                Trace.Log("ShowWindowCore 异常", ex);
                try { MessageBox.Show("打开快速选择面板失败：" + ex.Message, "快速选择"); } catch { }
            }
        }

        private static void SafeWrite(Document doc, string msg)
        {
            try { doc?.Editor.WriteMessage(msg); } catch { }
        }

        /// <summary>
        /// 真正执行筛选：本方法由 Utils.AddCommand 注册的命令回调调用，处于 CAD 命令上下文，
        /// 可以安全地访问 Editor（SelectAll / SelectImplied / GetSelection / SetImpliedSelection）。
        /// </summary>
        private void RunPending()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var req = QuickCommand.Pending;
            QuickCommand.Pending = null;
            Trace.Log($"RunPending: doc={doc != null}, req={req != null}");

            if (doc == null) return;
            if (req == null)
            {
                doc.Editor.WriteMessage("\n快速选择：没有待执行的筛选条件。");
                return;
            }

            try
            {
                List<ObjectId> ids;
                string err;
                int cands = 0;
                try
                {
                    ids = FilterEngine.Run(doc, req.TypeName, req.Conditions, req.WholeDrawing, out err, out cands);
                }
                catch (Exception ex)
                {
                    Trace.Log("RunPending 筛选异常", ex);
                    doc.Editor.WriteMessage("\n快速选择：筛选失败 - " + ex.Message);
                    return;
                }
                Trace.Log($"RunPending: 候选 {cands}, 匹配 {ids.Count}, err={err ?? "null"}");

                if (err != null && ids.Count == 0)
                {
                    doc.Editor.WriteMessage("\n快速选择：" + err);
                    req.Window?.ShowResult("结果：0 个（" + err + "）");
                    try { Utils.SetFocusToDwgView(); } catch { }
                    return;
                }

                if (req.SelectThem)
                {
                    // 已在命令上下文中，不需要（也不能）再 LockDocument。
                    // PICKFIRST=0 时 SetImpliedSelection 无效（对象不会高亮），先确保它是 1。
                    try
                    {
                        if (Convert.ToInt16(Application.GetSystemVariable("PICKFIRST")) == 0)
                            Application.SetSystemVariable("PICKFIRST", 1);
                    }
                    catch { }

                    doc.Editor.SetImpliedSelection(ids.ToArray());
                    doc.Editor.UpdateScreen();          // 立即刷新，让选择状态/夹点亮起来
                    doc.Editor.WriteMessage(
                        $"\n快速选择：{req.ScopeName}范围内 {cands} 个该类型对象，匹配 {ids.Count} 个，已选中（高亮显示）。");
                }
                else
                {
                    doc.Editor.WriteMessage($"\n快速选择：{req.ScopeName}范围内 {cands} 个该类型对象，匹配 {ids.Count} 个。");
                    req.Window?.ShowResult($"结果：匹配 {ids.Count} 个对象");
                }
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 顶层异常", ex);
                try { doc.Editor.WriteMessage("\n快速选择：执行失败 - " + ex.Message); } catch { }
            }
            finally
            {
                try { Utils.SetFocusToDwgView(); } catch { }
            }
        }

        private void CloseWindow()
        {
            var w = _window; _window = null;
            if (w != null) w.Dispatcher.Invoke(() => w.Close());
        }
    }

    // ========================================================================
    //  主窗口
    // ========================================================================

    public class QuickSelectWindow : Window
    {
        private readonly QsSettings _settings;
        private readonly QuickSelectClass _ext;

        private ComboBox _typeBox, _presetBox;
        private StackPanel _formHost;      // 分组表单宿主
        private TextBlock _resultText;
        private bool _wholeDrawingDefault = true;   // 上一次用的范围（预设里也会存）

        private EntityTypeDef _type;
        private readonly List<FilterRow> _rows = new List<FilterRow>();
        // 分组 → 该组各行 / 分组标题复选框（勾选 = 全选该组）
        private readonly Dictionary<StackPanel, List<FilterRow>> _rowsByGroup = new Dictionary<StackPanel, List<FilterRow>>();
        private readonly Dictionary<StackPanel, CheckBox> _groupCheckByPanel = new Dictionary<StackPanel, CheckBox>();
        private bool _syncingChecks;   // 批量勾选时抑制 SyncGroupChecks 重入

        private Dictionary<string, List<string>> _values;

        private readonly SampleEntity _sample;                       // 本次样板（null = 沿用上次模板）
        private readonly List<PropertyDef> _extraProps = new List<PropertyDef>();  // 块属性/动态块特性条件项
        private TextBlock _sampleText;

        /// <summary>当前可选的属性集合 = 类型固有属性 + 样板带来的块属性/动态块特性。</summary>
        private List<PropertyDef> Props => _type.Props.Concat(_extraProps).ToList();

        public QuickSelectWindow(QsSettings settings, QuickSelectClass ext, SampleEntity sample,
            Dictionary<string, List<string>> values)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _settings = settings;
            _ext = ext;
            _sample = sample;
            _values = values ?? new Dictionary<string, List<string>>();
            Trace.Log("窗口 ctor: 开始");
            Title = sample == null ? "快速选择（沿用上次模板）" : "快速选择（样板：" + sample.TypeLabel + "）";
            Width = 760; Height = 620; MinWidth = 680; MinHeight = 480;
            // 统一窗口骨架：布局取整 / AppBackground / 12 号雅黑 / 不进任务栏
            global::DuotabUi.UiKit.DressWindow(this);
            Trace.Log("窗口 ctor: BuildUi 前");
            Content = BuildUi();
            Trace.Log("窗口 ctor: BuildUi 完成");
            ApplyInitialTemplate();
            Trace.Log("窗口 ctor: ApplyInitialTemplate 完成");
        }

        // ---------- UI ----------
        private UIElement BuildUi()
        {
            var root = new DockPanel { Margin = new Thickness(12, 10, 12, 10) };

            // ===== 顶部：样板信息 + 实体类型 + 预设 =====
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };

            _sampleText = new TextBlock
            {
                Text = _sample == null ? "未选样板实体 —— 沿用上次模板" : _sample.Caption,
                Margin = new Thickness(0, 0, 0, 8),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            };
            top.Children.Add(_sampleText);

            var row1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row1.Children.Add(new TextBlock
            {
                Text = "实体类型", Width = 54,
                VerticalAlignment = VerticalAlignment.Center
            });
            _typeBox = global::DuotabUi.UiKit.MakeComboBox(this, editable: false);
            _typeBox.Width = 160;
            _typeBox.ItemsSource = Catalog.Types;
            _typeBox.DisplayMemberPath = "Label";
            _typeBox.SelectionChanged += (s, e) =>
            {
                if (!(_typeBox.SelectedItem is EntityTypeDef t)) return;
                if (t == _type) return;
                _type = t;
                _extraProps.Clear();              // 换类型后块属性/特性条件失效
                RebuildRows(null);
            };
            row1.Children.Add(_typeBox);

            row1.Children.Add(new TextBlock
            {
                Text = "预设", Width = 34, Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            _presetBox = global::DuotabUi.UiKit.MakeComboBox(this, editable: false);
            _presetBox.Width = 120;
            _presetBox.DisplayMemberPath = "Name";
            _presetBox.Margin = new Thickness(0, 0, 4, 0);
            RefreshPresets();
            row1.Children.Add(_presetBox);
            var loadPreset = MkBtn("载入", (s, e) => LoadPreset());
            loadPreset.MinWidth = 56;
            row1.Children.Add(loadPreset);
            top.Children.Add(row1);

            top.Children.Add(new TextBlock
            {
                Text = "范围：「手选」= 先框选一个范围再过滤；「全图」= 当前空间所有该类型实体",
                Foreground = global::DuotabUi.UiKit.SubForeground,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            });
            DockPanel.SetDock(top, Dock.Top);

            // ===== 底部：结果摘要 + 按钮（结果在上，按钮在下，避免互相遮挡）=====
            var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            _resultText = new TextBlock
            {
                Text = "条件：未设置",
                TextWrapping = TextWrapping.Wrap,
                Foreground = global::DuotabUi.UiKit.SubForeground,
                Margin = new Thickness(2, 0, 0, 8)
            };
            bottom.Children.Add(_resultText);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            btnRow.Children.Add(MkBtn("存为预设", (s, e) => SavePreset()));
            btnRow.Children.Add(MkBtn("仅计数", (s, e) => Execute(false, true)));
            var manual = MkBtn("手选", (s, e) => Execute(true, false));
            manual.ToolTip = "先在图形中框选搜索范围，再在范围内按条件过滤并选中";
            btnRow.Children.Add(manual);
            var whole = MkBtn("全图", (s, e) => Execute(true, true), isPrimary: true);
            whole.FontWeight = FontWeights.Bold;
            whole.ToolTip = "在整个图形（当前空间）中按条件过滤并选中";
            btnRow.Children.Add(whole);
            btnRow.Children.Add(MkBtn("取消", (s, e) => Close()));

            // 底部按钮条：左侧 全选/全不选，右侧 动作按钮
            var btnBar = new DockPanel { LastChildFill = false };
            var leftRow = new StackPanel { Orientation = Orientation.Horizontal };
            var allBtn = MkBtn("全选", (s, e) => SetAllRows(true), toolTip: "勾选全部过滤条件");
            allBtn.Margin = new Thickness(0);
            leftRow.Children.Add(allBtn);
            var noneBtn = MkBtn("全不选", (s, e) => SetAllRows(false), toolTip: "取消全部过滤条件");
            noneBtn.Margin = new Thickness(6, 0, 0, 0);
            leftRow.Children.Add(noneBtn);
            DockPanel.SetDock(leftRow, Dock.Left);
            btnBar.Children.Add(leftRow);
            DockPanel.SetDock(btnRow, Dock.Right);
            btnBar.Children.Add(btnRow);
            bottom.Children.Add(btnBar);
            DockPanel.SetDock(bottom, Dock.Bottom);

            // ===== 中部：分组表单（复选 = 启用该条件）=====
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                BorderBrush = global::DuotabUi.UiKit.NormalBorder,
                BorderThickness = new Thickness(1),
                Background = global::DuotabUi.UiKit.NormalBackground,
                Padding = new Thickness(10, 8, 10, 8)
            };
            _formHost = new StackPanel();
            scroll.Content = _formHost;

            // 顺序很重要：DockPanel 的"最后一个子元素"会填满剩余空间（LastChildFill），
            // 所以必须先加 top / bottom，最后加 scroll，否则按钮区会被挤到右侧。
            root.Children.Add(top);
            root.Children.Add(bottom);
            root.Children.Add(scroll);

            _type = Catalog.Types[0];
            _typeBox.SelectedItem = _type;
            RebuildRows(null);
            return root;
        }

        private Button MkBtn(string text, RoutedEventHandler onClick, bool isPrimary = false, string toolTip = null)
        {
            var b = global::DuotabUi.UiKit.MakeButton(this, text, toolTip: toolTip, margin: new Thickness(6, 0, 0, 0), isPrimary: isPrimary);
            b.Height = 28;
            b.MinWidth = 78;
            b.Padding = new Thickness(12, 0, 12, 0);
            b.Click += onClick;
            return b;
        }

        /// <summary>用样板实体自身的当前值生成条件（原版行为）；无样板则用上次模板。</summary>
        private void ApplyInitialTemplate()
        {
            if (_sample != null)
            {
                var t = Catalog.Types.FirstOrDefault(x => x.Name == _sample.TypeName);
                if (t != null)
                {
                    _type = t;
                    _typeBox.SelectedItem = t;
                }

                // 块属性 / 动态块特性 → 附加过滤组
                BuildExtraProps(_sample);

                var conds = new List<Condition>();
                foreach (var p in _type.Props)
                {
                    if (_sample.Values.TryGetValue(p.Key, out string v) && !string.IsNullOrWhiteSpace(v))
                        conds.Add(new Condition { PropKey = p.Key, Op = OpKind.Eq, Value = v });
                }
                foreach (var p in _extraProps)
                {
                    string v = p.Key.StartsWith("ATT:")
                        ? _sample.Attributes.FirstOrDefault(a => "ATT:" + a.Key == p.Key).Value
                        : _sample.DynamicProps.FirstOrDefault(a => "DYN:" + a.Key == p.Key).Value;
                    if (!string.IsNullOrWhiteSpace(v))
                        conds.Add(new Condition { PropKey = p.Key, Op = OpKind.Eq, Value = v });
                }

                RebuildRows(conds);
                return;
            }

            // 无样板：上次模板
            var lastType = Catalog.Types.FirstOrDefault(x => x.Name == _settings.LastType);
            if (lastType != null)
            {
                _type = lastType;
                _typeBox.SelectedItem = lastType;
            }
            _wholeDrawingDefault = _settings.LastWholeDrawing;
            RebuildRows(_settings.LastConditions);
        }

        private void BuildExtraProps(SampleEntity sample)
        {
            foreach (var a in sample.Attributes)
                _extraProps.Add(new PropertyDef
                {
                    Key = "ATT:" + a.Key,
                    Label = "属性 · " + a.Key,
                    DxfCode = -1,
                    Computed = true,
                    Numeric = false,
                    Group = "附加过滤",
                    Hint = "块属性"
                });
            foreach (var d in sample.DynamicProps)
                _extraProps.Add(new PropertyDef
                {
                    Key = "DYN:" + d.Key,
                    Label = "特性 · " + d.Key,
                    DxfCode = -1,
                    Computed = true,
                    Numeric = double.TryParse(d.Value, out _),
                    Group = "附加过滤",
                    Hint = "动态块特性"
                });
        }

        /// <summary>按分组重建整个表单；conds 里出现的属性 = 已勾选并填好值。</summary>
        private void RebuildRows(List<Condition> conds)
        {
            _rows.Clear();
            _rowsByGroup.Clear();
            _groupCheckByPanel.Clear();
            _formHost.Children.Clear();

            var byKey = new Dictionary<string, Condition>();
            if (conds != null)
                foreach (var c in conds)
                    if (c != null && !string.IsNullOrWhiteSpace(c.PropKey) && !byKey.ContainsKey(c.PropKey))
                        byKey[c.PropKey] = c;

            string currentGroup = null;
            StackPanel groupPanel = null;

            foreach (var p in Props)
            {
                string grp = string.IsNullOrEmpty(p.Group) ? "通用" : p.Group;
                if (grp != currentGroup)
                {
                    groupPanel = AddGroup(grp);
                    currentGroup = grp;
                }
                byKey.TryGetValue(p.Key, out Condition cond);
                var row = new FilterRow(p, cond, _values);
                row.Changed += OnRowChanged;
                _rows.Add(row);
                _rowsByGroup[groupPanel].Add(row);
                groupPanel.Children.Add(row.Ui);
            }

            UpdateResultText();
            SyncGroupChecks();
        }

        /// <summary>加一个分组小节，返回该组用于放行的面板。标题前带复选框：勾选 = 全选该组条件。</summary>
        private StackPanel AddGroup(string title)
        {
            var section = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var panel = new StackPanel();       // 本组行的容器（字典的 key，先建好供事件闭包引用）
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            var cb = new CheckBox
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0),
                FocusVisualStyle = null,
                ToolTip = "勾选 = 启用本组全部条件；取消 = 全不选本组"
            };
            // 宿主同款圆形点选复选框（基准 §2）；宿主字典缺失时保持默认外观
            cb.SetResourceReference(FrameworkElement.StyleProperty, "NormalRadioLikeCheckBox");
            cb.Checked += (s, e) => SetGroupChecked(panel, true);
            cb.Unchecked += (s, e) => SetGroupChecked(panel, false);
            header.Children.Add(cb);
            header.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.Bold,
                Foreground = global::DuotabUi.UiKit.Foreground,
                VerticalAlignment = VerticalAlignment.Center
            });
            section.Children.Add(header);
            section.Children.Add(new Border
            {
                Height = 1,
                Background = global::DuotabUi.UiKit.NormalBorder,
                Margin = new Thickness(0, 0, 0, 6)
            });
            section.Children.Add(panel);
            _formHost.Children.Add(section);
            _rowsByGroup[panel] = new List<FilterRow>();
            _groupCheckByPanel[panel] = cb;
            return panel;
        }

        // ---------------- 全选 / 全不选 ----------------

        /// <summary>行勾选变化：刷新结果摘要 + 分组复选框三态。</summary>
        private void OnRowChanged()
        {
            UpdateResultText();
            if (!_syncingChecks) SyncGroupChecks();
        }

        /// <summary>勾选 / 取消勾选全部过滤条件（底部「全选」「全不选」按钮）。</summary>
        private void SetAllRows(bool isChecked)
        {
            _syncingChecks = true;
            foreach (var row in _rows)
                row.SetChecked(isChecked);
            _syncingChecks = false;
            UpdateResultText();
            SyncGroupChecks();
        }

        /// <summary>分组标题复选框：勾选 / 取消该组全部条件。</summary>
        private void SetGroupChecked(StackPanel panel, bool isChecked)
        {
            if (_syncingChecks) return;
            if (!_rowsByGroup.TryGetValue(panel, out var rows)) return;
            _syncingChecks = true;
            foreach (var row in rows)
                row.SetChecked(isChecked);
            _syncingChecks = false;
            UpdateResultText();
        }

        /// <summary>按各组勾选状态同步分组标题复选框（全勾 = 勾，全不勾 = 空，部分 = 不定态）。</summary>
        private void SyncGroupChecks()
        {
            _syncingChecks = true;
            foreach (var kv in _groupCheckByPanel)
            {
                if (!_rowsByGroup.TryGetValue(kv.Key, out var rows) || rows.Count == 0) continue;
                int n = rows.Count(r => r.IsChecked);
                kv.Value.IsChecked = n == rows.Count ? true : (bool?)null;
                if (n == 0) kv.Value.IsChecked = false;
            }
            _syncingChecks = false;
        }

        private void UpdateResultText()
        {
            var conds = CollectConditions();
            if (conds.Count == 0)
            {
                _resultText.Text = "已勾选 0 项 —— 将选中全部该类型对象";
                return;
            }
            var parts = conds.Take(6).Select(c => $"{LabelOf(c.PropKey)} {OpText(c.Op)} {c.Value}");
            _resultText.Text = $"已勾选 {conds.Count} 项：" + string.Join("  且  ", parts) +
                               (conds.Count > 6 ? " …" : "");
        }

        private string LabelOf(string key)
            => Props.FirstOrDefault(p => p.Key == key)?.Label ?? key;

        internal string[] ValuesOf(string source)
        {
            if (string.IsNullOrEmpty(source)) return new string[0];
            return _values != null && _values.TryGetValue(source, out var list) ? list.ToArray() : new string[0];
        }

        private List<Condition> CollectConditions()
            => _rows.Where(r => r.IsChecked && !string.IsNullOrWhiteSpace(r.Value))
                    .Select(r => r.Condition.Clone())
                    .ToList();

        internal static string OpText(OpKind op)
        {
            switch (op)
            {
                case OpKind.Eq: return "=";
                case OpKind.Ne: return "/=";
                case OpKind.Gt: return ">";
                case OpKind.Lt: return "<";
                case OpKind.Ge: return ">=";
                case OpKind.Le: return "<=";
                case OpKind.Wildcard: return "包含";
                default: return "不含";
            }
        }

        // ---------- 执行 ----------
        /// <summary>
        /// WPF 按钮回调只做两件事：收集条件（记住模板）+ 把执行甩给 CAD 命令上下文。
        /// 直接在这里调 Editor.SelectAll / SetImpliedSelection 会在"无命令上下文"下
        /// 触碰编辑器，AutoCAD 会直接致命错误。
        /// </summary>
        /// <param name="selectThem">true = 结果置为选中（高亮）；false = 只统计数量</param>
        /// <param name="wholeDrawing">true = 全图范围；false = 手选（先框选范围）</param>
        private void Execute(bool selectThem, bool wholeDrawing)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) { MessageBox.Show("没有活动文档。", "快速选择"); return; }

            var conds = CollectConditions();
            _wholeDrawingDefault = wholeDrawing;

            // 记住本次模板：下次不选样板实体时直接沿用
            _settings.LastType = _type.Name;
            _settings.LastConditions = conds.Select(c => c.Clone()).ToList();
            _settings.LastWholeDrawing = wholeDrawing;
            try { _settings.Save(QsSettings.DefaultPath); } catch { }

            QuickCommand.Pending = new QuickRequest
            {
                TypeName = _type.Name,
                Conditions = conds,
                WholeDrawing = wholeDrawing,
                SelectThem = selectThem,
                ScopeName = wholeDrawing ? "全图" : "手选",
                Window = selectThem ? null : this
            };

            if (!selectThem)
            {
                // 仅计数：窗口留着，结果由命令回写到 _resultText
                _resultText.Text = "正在统计…";
                CommandClick.SendCommand(QuickCommand.InternalExecute, true);
                return;
            }

            // 手选/全图：先关窗把焦点还给图纸，再进命令上下文框选/过滤/设选择集
            _resultText.Text = "正在执行…";
            Close();
            CommandClick.SendCommand(QuickCommand.InternalExecute, true);
        }

        /// <summary>供 CAD 命令回写状态文本（同线程直接改，跨线程走 Dispatcher）。</summary>
        internal void ShowResult(string text)
        {
            if (_resultText == null) return;
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(() => ShowResult(text)); return; }
            _resultText.Text = text;
        }

        // ---------- 预设 ----------
        private void RefreshPresets()
        {
            _presetBox.ItemsSource = null;
            _presetBox.ItemsSource = _settings.Presets;
        }

        private void LoadPreset()
        {
            if (!(_presetBox.SelectedItem is Preset p)) return;
            var t = Catalog.Types.FirstOrDefault(x => x.Name == p.TypeName);
            if (t != null) { _type = t; _extraProps.Clear(); _typeBox.SelectedItem = t; }
            _wholeDrawingDefault = p.WholeDrawing;
            RebuildRows(p.Conditions.Select(c => c.Clone()).ToList());
        }

        private void SavePreset()
        {
            var dlg = new PresetNameDialog { Owner = this };
            if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.PresetName)) return;

            var preset = new Preset
            {
                Name = dlg.PresetName.Trim(),
                TypeName = _type.Name,
                WholeDrawing = _wholeDrawingDefault,
                Conditions = CollectConditions().Select(c => c.Clone()).ToList()
            };
            _settings.Presets.RemoveAll(x => x.Name == preset.Name);
            _settings.Presets.Add(preset);
            _settings.Save(QsSettings.DefaultPath);
            RefreshPresets();
            _presetBox.SelectedItem = preset;
            _resultText.Text = $"已保存预设「{preset.Name}」（{preset.Conditions.Count} 项条件）";
        }

        // ---------- 候选值来源 ----------
        /// <summary>
        /// 在 CAD 命令上下文中预先读取图层/线型/文字样式/块名/标注样式等候选值。
        /// 窗口只消费这份快照，构造与操作过程中不再访问数据库。
        /// </summary>
        public static Dictionary<string, List<string>> SnapshotTables(Document doc)
        {
            var values = new Dictionary<string, List<string>>();
            if (doc == null) return values;

            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var db = doc.Database;

                var layers = new List<string>();
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId id in lt) layers.Add(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                layers.Sort(StringComparer.OrdinalIgnoreCase);
                values["LAYER"] = layers;

                var ltypes = new List<string>();
                var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                foreach (ObjectId id in ltt) ltypes.Add(((LinetypeTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                ltypes.Sort(StringComparer.OrdinalIgnoreCase);
                values["LTYPE"] = ltypes;

                var styles = new List<string>();
                var st = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                foreach (ObjectId id in st) styles.Add(((TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                styles.Sort(StringComparer.OrdinalIgnoreCase);
                values["STYLE"] = styles;

                var blocks = new List<string>();
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId id in bt)
                {
                    var btr = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!btr.IsLayout && !btr.Name.StartsWith("*")) blocks.Add(btr.Name);
                }
                blocks.Sort(StringComparer.OrdinalIgnoreCase);
                values["BLOCK"] = blocks;

                var dims = new List<string>();
                var dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                foreach (ObjectId id in dst) dims.Add(((DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                dims.Sort(StringComparer.OrdinalIgnoreCase);
                values["DIMSTYLE"] = dims;

                values["COLOR"] = new List<string> { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", "256" };
            }
            return values;
        }
    }

    // ========================================================================
    //  条件行（复选框 + 属性名 + 运算符 + 值 + 提示）
    // ========================================================================
    internal class FilterRow
    {
        public PropertyDef Prop { get; }
        public Condition Condition { get; }
        public FrameworkElement Ui { get; }

        private readonly CheckBox _chk;
        private readonly ComboBox _op, _value;
        // 下拉显示文本 → 实际存储值（如 "是" → "1"、"否" → "0"），保证界面像原 LSP 一样好读
        private readonly Dictionary<string, string> _valueAlias =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public event Action Changed;

        public FilterRow(PropertyDef prop, Condition cond, Dictionary<string, List<string>> values)
        {
            Prop = prop;
            Condition = cond ?? new Condition { PropKey = prop.Key, Op = OpKind.Eq, Value = "" };
            Condition.PropKey = prop.Key;

            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });

            _chk = new CheckBox
            {
                IsChecked = cond != null,
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null,
                ToolTip = "勾选 = 启用此条件"
            };
            // 宿主同款圆形点选复选框（基准 §2）；宿主字典缺失时保持默认外观
            _chk.SetResourceReference(FrameworkElement.StyleProperty, "NormalRadioLikeCheckBox");
            _chk.Checked += (s, e) => Raise();
            _chk.Unchecked += (s, e) => Raise();
            Grid.SetColumn(_chk, 0);

            var label = new TextBlock
            {
                Text = prop.Label ?? prop.Key,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = prop.Key
            };
            Grid.SetColumn(label, 1);

            _op = global::DuotabUi.UiKit.MakeComboBox(null, editable: false);
            _op.Margin = new Thickness(2, 0, 4, 0);
            var ops = prop.Numeric
                ? new[] { OpKind.Eq, OpKind.Ne, OpKind.Gt, OpKind.Lt, OpKind.Ge, OpKind.Le }
                : new[] { OpKind.Eq, OpKind.Ne, OpKind.Wildcard, OpKind.NotWildcard };
            _op.ItemsSource = ops.Select(o => new KeyValuePair<OpKind, string>(o, QuickSelectWindow.OpText(o))).ToList();
            _op.DisplayMemberPath = "Value";
            _op.SelectedValuePath = "Key";
            _op.SelectedValue = Condition.Op;
            if (_op.SelectedValue == null) _op.SelectedIndex = 0;
            _op.SelectionChanged += (s, e) => Raise();
            Grid.SetColumn(_op, 2);

            _value = global::DuotabUi.UiKit.MakeComboBox(null, editable: true);
            var items = new List<string>();
            if (prop.Options != null)
                foreach (var kv in prop.Options)
                {
                    string display = string.IsNullOrEmpty(kv.Value) ? kv.Key : kv.Value;
                    items.Add(display);
                    if (!string.IsNullOrEmpty(kv.Value) && !_valueAlias.ContainsKey(display))
                        _valueAlias[display] = kv.Key;
                }
            if (!string.IsNullOrEmpty(prop.ValueSource) && values != null
                && values.TryGetValue(prop.ValueSource, out var src) && src != null)
                items.AddRange(src);
            _value.ItemsSource = items;
            _value.Text = DisplayOf(Condition.Value ?? "");
            _value.AddHandler(TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((s, e) => Raise()));
            _value.SelectionChanged += (s, e) => Raise();
            Grid.SetColumn(_value, 3);

            var hint = new TextBlock
            {
                Text = prop.Hint ?? "",
                Foreground = global::DuotabUi.UiKit.SubForeground,
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(hint, 4);

            grid.Children.Add(_chk);
            grid.Children.Add(label);
            grid.Children.Add(_op);
            grid.Children.Add(_value);
            grid.Children.Add(hint);

            Ui = grid;
        }

        public bool IsChecked => _chk.IsChecked == true;

        /// <summary>程序化勾选/取消（全选、全不选、分组勾选用），正常触发 Changed 事件。</summary>
        public void SetChecked(bool isChecked) => _chk.IsChecked = isChecked;
        public string Value
        {
            get
            {
                string t = (_value.Text ?? "").Trim();
                return _valueAlias.TryGetValue(t, out var raw) ? raw : t;
            }
        }

        /// <summary>存储值 → 下拉显示文本（"1" → "是"，其余原样）。</summary>
        private string DisplayOf(string raw)
        {
            foreach (var kv in _valueAlias)
                if (string.Equals(kv.Value, raw, StringComparison.OrdinalIgnoreCase)) return kv.Key;
            return raw;
        }

        private void Raise()
        {
            Condition.Op = _op.SelectedValue is OpKind op ? op : OpKind.Eq;
            Condition.Value = Value;
            Changed?.Invoke();
        }
    }

    // ========================================================================
    //  预设命名对话框
    // ========================================================================
    public class PresetNameDialog : Window
    {
        private readonly TextBox _box;
        public string PresetName => _box.Text;

        public PresetNameDialog()
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            Title = "保存为预设";
            Width = 320; Height = 140;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Height;
            // 对话框骨架：布局取整 / 不进任务栏 / 根留白 10（规范 §10.3-6）
            global::DuotabUi.UiKit.DressWindow(this);

            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(new TextBlock { Text = "预设名称：", Margin = new Thickness(0, 0, 0, 4) });
            _box = global::DuotabUi.UiKit.MakeTextBox(this);
            root.Children.Add(_box);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var ok = global::DuotabUi.UiKit.MakeButton(this, "确定", 70, margin: new Thickness(0, 0, 8, 0), isPrimary: true);
            ok.IsDefault = true;
            ok.Click += (s, e) => { DialogResult = true; };
            var cancel = global::DuotabUi.UiKit.MakeButton(this, "取消", 70);
            cancel.IsCancel = true;
            bar.Children.Add(ok);
            bar.Children.Add(cancel);
            root.Children.Add(bar);
            Content = root;
            Loaded += (s, e) => _box.Focus();
        }
    }

    // ========================================================================
    //  设置页：快捷命令 + 预设管理
    // ========================================================================
    public class SettingsView : UserControl
    {
        private readonly QuickSelectClass _ext;
        private QsSettings _settings;
        private TextBox _aliasBox;
        private ListBox _presetList;
        private CheckBox _chkAttr, _chkDyn;

        public SettingsView(QuickSelectClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            _settings = ext.GetSettings();
            Background = Brushes.White;
            Content = BuildUi();
        }

        private UIElement BuildUi()
        {
            var root = new DockPanel();

            var top = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = "CAD 快捷命令：", VerticalAlignment = VerticalAlignment.Center });
            _aliasBox = global::DuotabUi.UiKit.MakeTextBox(this);
            _aliasBox.Width = 110;
            _aliasBox.Text = _settings.CommandAlias;
            _aliasBox.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(_aliasBox);
            row.Children.Add(new TextBlock
            {
                Text = "（在 CAD 命令行输入回车即弹出快速选择）",
                Foreground = global::DuotabUi.UiKit.SubForeground,
                VerticalAlignment = VerticalAlignment.Center
            });
            top.Children.Add(row);

            var row2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var chkAttr = new CheckBox
            {
                Content = "样板为图块时列出块属性作为过滤项（原版 N 键）",
                IsChecked = _settings.ShowBlockAttributes,
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null
            };
            // 宿主同款圆形点选复选框（基准 §2）；宿主字典缺失时保持默认外观
            chkAttr.SetResourceReference(FrameworkElement.StyleProperty, "NormalRadioLikeCheckBox");
            var chkDyn = new CheckBox
            {
                Content = "样板为动态块时列出动态块特性（原版 B 键）",
                IsChecked = _settings.ShowDynamicProps,
                Margin = new Thickness(20, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null
            };
            chkDyn.SetResourceReference(FrameworkElement.StyleProperty, "NormalRadioLikeCheckBox");
            row2.Children.Add(chkAttr);
            row2.Children.Add(chkDyn);
            top.Children.Add(row2);
            _chkAttr = chkAttr;
            _chkDyn = chkDyn;
            DockPanel.SetDock(top, Dock.Top);

            var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var del = global::DuotabUi.UiKit.MakeButton(this, "删除选中预设", toolTip: null, margin: new Thickness(0, 0, 8, 0));
            del.Height = 28;
            del.Padding = new Thickness(12, 0, 12, 0);
            del.Click += (s, e) =>
            {
                if (_presetList.SelectedItem is Preset p)
                {
                    _settings.Presets.Remove(p);
                    _presetList.ItemsSource = null;
                    _presetList.ItemsSource = _settings.Presets;
                }
            };
            var save = global::DuotabUi.UiKit.MakeButton(this, "保 存", 90, isPrimary: true);
            save.Height = 28;
            save.Click += (s, e) => Save();
            bottom.Children.Add(del);
            bottom.Children.Add(save);
            DockPanel.SetDock(bottom, Dock.Bottom);

            var mid = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var hint = new TextBlock { Text = "已保存的预设（在面板顶部「预设」下拉中载入）：", Foreground = global::DuotabUi.UiKit.SubForeground, Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(hint, Dock.Top);
            _presetList = new ListBox { ItemsSource = _settings.Presets, DisplayMemberPath = "Summary" };
            mid.Children.Add(hint);
            mid.Children.Add(_presetList);

            root.Children.Add(top);
            root.Children.Add(mid);
            root.Children.Add(bottom);
            return root;
        }

        private void Save()
        {
            _settings.CommandAlias = QsSettings.NormalizeAlias(_aliasBox.Text);
            _settings.ShowBlockAttributes = _chkAttr?.IsChecked == true;
            _settings.ShowDynamicProps = _chkDyn?.IsChecked == true;
            try
            {
                _settings.Save(QsSettings.DefaultPath);
                _ext.ReloadSettings();
                _aliasBox.Text = _settings.CommandAlias;
                MessageBox.Show($"已保存。快捷命令：{_settings.CommandAlias}", "快速选择",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存失败：" + ex.Message, "快速选择", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    // ========================================================================
    //  图标：放大镜 + 漏斗
    // ========================================================================
    internal static class IconFactory
    {
        private static DrawingGroup _group;
        private static ImageSource _image;

        public static DrawingGroup Drawing { get { Ensure(); return _group; } }
        public static ImageSource Create() { Ensure(); return _image; }

        private static void Ensure()
        {
            if (_group != null) return;
            var g = new DrawingGroup();

            // 放大镜圆环
            var ring = new GeometryDrawing
            {
                Geometry = new EllipseGeometry(new Point(10, 9), 6.5, 6.5),
                Brush = null,
                Pen = new Pen(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4A, 0x90, 0xD9)), 2.2)
            };
            // 手柄
            var handle = new GeometryDrawing
            {
                Geometry = Geometry.Parse("M14.5,13.5 L20,19"),
                Pen = new Pen(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2C, 0x6C, 0xB0)), 2.6)
            };
            // 漏斗（筛选）
            var funnel = new GeometryDrawing
            {
                Geometry = Geometry.Parse("M7,6 L13,6 L10.8,10 L10.8,13 L9.2,13 L9.2,10 Z"),
                Brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xC5, 0x3D))
            };

            foreach (var d in new Drawing[] { funnel, ring, handle })
            {
                d.Freeze();
                g.Children.Add(d);
            }
            g.Freeze();
            _group = g;
            _image = new DrawingImage(g);
            _image.Freeze();
        }
    }
}

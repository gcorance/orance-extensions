// ============================================================================
//  PicFillExt —— AutoCAD Duotab 扩展 v2
//
//  移植 orancetools2026.lsp 的 GC@AC#PicFill（图层填充）为 Duotab 插件：
//    · 面板：名称 + 图案预览 两列（预览由 .pat 线定义直接渲染，不依赖 CAD 界面）
//    · 设置按钮 → 设置页：条目管理（左侧 ＋/− 增删）+ 右侧「拾取」按钮，
//      从图中拾取已有填充，把所选条目的 图案/比例/图层 替换为拾取值；
//      拾取的自定义图案自动提取定义生成 .pat 并装进 CAD 支持目录
//    · 填充执行：框选对象填充 / 回车拾取内部点填充（对齐 LSP bhatch 两分支）
//    · 图案三级回退：PreDefined → CustomDefined(运行时搜支持路径) →
//      内嵌 .pat 落盘 Support 后重试（钢筋混凝土等自定义图案零外部依赖）
//    · 目录可编辑并持久化（settings.json），默认目录逐字对齐 LSP AC_Tbl
//
//  打包：python pack_dtx.py → PicFill.dtx → Duotab/extensions/（双目录）
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;
using ImageSource = System.Windows.Media.ImageSource;
using GeoDashes = Autodesk.AutoCAD.Geometry.DoubleCollection;
using Popup = System.Windows.Controls.Primitives.Popup;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using WpfVector = System.Windows.Vector;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Class;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Image = System.Windows.Controls.Image;
using TextAlignment = System.Windows.TextAlignment;
using ScrollBarVis = System.Windows.Controls.ScrollBarVisibility;

namespace PicFillExt
{
    // ========================================================================
    //  跟踪日志：%TEMP%\PicFill_trace.log，每步即写即刷
    // ========================================================================
    internal static class Trace
    {
        private static readonly string LogPath =
            Path.Combine(System.IO.Path.GetTempPath(), "PicFill_trace.log");

        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n",
                    Encoding.UTF8);
            }
            catch { /* 日志失败不影响主流程 */ }
        }
    }

    // ========================================================================
    //  填充条目（可编辑目录，持久化到 settings.json）
    //  ========================================================================
    [DataContract]
    public class CatalogEntry
    {
        [DataMember] public string Code { get; set; }      // 稳定 ID（对齐 LSP 输入码 / U+时间戳）
        [DataMember] public string Name { get; set; }      // 显示名
        [DataMember] public string Pattern { get; set; }   // 图案名（PreDefined / CustomDefined / SOLID）
        [DataMember] public double Ratio { get; set; }     // 比例，0=SOLID 不适用
        [DataMember] public string Layer { get; set; }     // 目标图层
        [DataMember(EmitDefaultValue = false)]
        public string Color;                               // 填充颜色 "#RRGGBB"；null=按层(ByLayer)

        public CatalogEntry Clone() => new CatalogEntry
        { Code = Code, Name = Name, Pattern = Pattern, Ratio = Ratio, Layer = Layer };
    }

    internal static class FillCatalog
    {
        public const string LayRebarFill = "S-板配筋-填充-灰度";
        public const string LayColFill = "S-通用-柱填充-灰度";
        public const string LayGenFill = "S-通用-填充-灰度";

        /// <summary>默认目录（逐字对齐 orancetools2026.lsp 的 AC_Tbl）。</summary>
        public static List<CatalogEntry> Defaults() => new List<CatalogEntry>
        {
            E("1",  "卫生间",     "ANGLE",     30, LayRebarFill),
            E("2",  "设备平台",   "ANSI32",    20, LayRebarFill),
            E("3",  "飘窗",       "GLASS",     30, LayRebarFill),
            E("4",  "阳台",       "BOX",       50, LayRebarFill),
            E("5",  "连廊",       "ANSI37",    80, LayRebarFill),
            E("6",  "挑檐",       "HEX",       30, LayRebarFill),
            E("11", "▽",          "TRIANG",    40, LayRebarFill),
            E("12", "+",          "CROSS",     30, LayRebarFill),
            E("13", "□",          "SQUARE",    80, LayRebarFill),
            E("14", "STARS",      "STARS",     20, LayRebarFill),
            E("15", "∷",          "DOTS",      30, LayRebarFill),
            E("16", "~",          "FLEX",      30, LayRebarFill),
            E("21", "SOLID",      "SOLID",     0,  "0"),
            E("22", "混凝土",     "AR-CONC",   10, LayGenFill),
            E("23", "钢筋混凝土", "钢筋混凝土", 50, LayGenFill),
        };

        private static CatalogEntry E(string code, string name, string pattern,
            double ratio, string layer) => new CatalogEntry
            { Code = code, Name = name, Pattern = pattern, Ratio = ratio, Layer = layer };

        public static string NextCode(List<CatalogEntry> list)
        {
            long t = DateTime.Now.Ticks % 100000;
            string c = "U" + t;
            while (list.Any(x => x.Code == c)) c = "U" + (++t);
            return c;
        }
    }

    // ========================================================================
    //  .pat 解析 + 图案预览渲染（纯 WPF，不依赖 CAD 界面）
    //  ========================================================================
    internal class PatLine
    {
        public double Angle;         // 度
        public double BaseX, BaseY;
        public double OffX, OffY;    // 线族偏移向量（未旋转坐标系）
        public List<double> Dashes;  // 正=画线 负=空走；null=实线
    }

    internal static class PatLib
    {
        private static readonly Dictionary<string, List<PatLine>> _cache =
            new Dictionary<string, List<PatLine>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>内嵌自定义图案：图案名 → 嵌入资源名。</summary>
        private static readonly Dictionary<string, string> Embedded =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "钢筋混凝土", "PicFillExt.pat.RebarConcrete.pat" },
                // GLASS（飘窗）：浩辰内置，但 AutoCAD 2020 的 acad.pat/acadiso.pat 都没有，
                // 取坚果云 GOST_GLASS 图案改名内嵌（预览 + 填充兜底共用）
                { "GLASS", "PicFillExt.pat.Glass.pat" },
            };

        public static bool EmbeddedContains(string pattern) => Embedded.ContainsKey(pattern);

        // ---------------- 取图案定义文本 ----------------
        private static string EmbeddedText(string pattern)
        {
            if (!Embedded.TryGetValue(pattern, out var res)) return null;
            byte[] raw;
            using (var s = typeof(PatLib).Assembly.GetManifestResourceStream(res))
            {
                if (s == null) return null;
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    raw = ms.ToArray();
                }
            }
            try { return new UTF8Encoding(false, true).GetString(raw); }
            catch { return Encoding.GetEncoding(936).GetString(raw); }
        }

        /// <summary>从 CAD 支持路径递归找一个文件（roaming + 本地安装根）。</summary>
        public static string FindSupportFile(string fileName)
        {
            try
            {
                foreach (var root in new[]
                {
                    HostApplicationServices.Current.RoamableRootFolder,
                    HostApplicationServices.Current.LocalRootFolder
                })
                {
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    foreach (var f in Directory.GetFiles(root, fileName, SearchOption.AllDirectories))
                        return f;
                }
            }
            catch (Exception ex) { Trace.Log($"FindSupportFile {fileName} 异常", ex); }
            return null;
        }

        private static string DecodeFile(string f)
        {
            var bytes = File.ReadAllBytes(f);
            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch { return Encoding.GetEncoding(936).GetString(bytes); }
        }

        private static string _acadPat, _acadIsoPat;

        private static string BigPatText()
        {
            if (_acadPat != null) return _acadPat;
            var f = FindSupportFile("acad.pat") ?? FindSupportFile("acadiso.pat");
            return _acadPat = f == null ? "" : DecodeFile(f);
        }

        private static string IsoPatText()
        {
            if (_acadIsoPat != null) return _acadIsoPat;
            var f = FindSupportFile("acadiso.pat");
            return _acadIsoPat = f == null ? "" : DecodeFile(f);
        }

        /// <summary>图案定义来源：内嵌资源 → LocalAppData 解出目录 → CAD 支持路径 acad.pat/acadiso.pat。</summary>
        public static string LoadPatternText(string pattern)
        {
            var emb = EmbeddedText(pattern);
            if (emb != null) return emb;

            try
            {
                var f = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PicFillExt", "pat", pattern + ".pat");
                if (File.Exists(f)) return DecodeFile(f);
            }
            catch { }

            var big = BigPatText();
            if (ContainsPattern(big, pattern)) return big;
            var iso = IsoPatText();
            if (ContainsPattern(iso, pattern)) return iso;
            return null;
        }

        private static bool ContainsPattern(string text, string pattern)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return Regex.IsMatch(text,
                @"^\*\s*" + Regex.Escape(pattern) + @"\s*,",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
        }

        // ---------------- 解析 ----------------
        public static List<PatLine> Parse(string text, string pattern)
        {
            if (_cache.TryGetValue(pattern, out var hit)) return hit;
            var result = new List<PatLine>();
            try
            {
                if (!string.IsNullOrEmpty(text))
                {
                    // 注意：.NET 多行模式 $ 不匹配 \r 之前，pat 是 CRLF 行尾，
                    // 行尾用 .*（. 匹配 \r 不匹配 \n）而不是 [^\r\n]*$
                    var head = Regex.Match(text,
                        @"^\*\s*" + Regex.Escape(pattern) + @"\s*,.*$",
                        RegexOptions.Multiline | RegexOptions.IgnoreCase);
                    if (head.Success)
                    {
                        var rest = text.Substring(head.Index + head.Length);
                        int end = rest.IndexOf("\n*", StringComparison.Ordinal);
                        var body = end >= 0 ? rest.Substring(0, end) : rest;

                        // 以逗号结尾的行与下一行合并（.pat 允许折行）
                        var merged = new List<string>();
                        foreach (var raw in body.Replace("\r", "").Split('\n'))
                        {
                            var line = raw.Trim();
                            if (line.Length == 0 || line.StartsWith(";")) continue;
                            if (merged.Count > 0 && merged[merged.Count - 1].EndsWith(","))
                                merged[merged.Count - 1] = merged[merged.Count - 1] + line;
                            else
                                merged.Add(line);
                        }

                        foreach (var line in merged)
                        {
                            var parts = line.Split(',').Select(p => p.Trim()).ToArray();
                            if (parts.Length < 5) continue;
                            double a, bx, by, ox, oy;
                            if (!double.TryParse(parts[0], out a)) continue;
                            if (!double.TryParse(parts[1], out bx)) continue;
                            if (!double.TryParse(parts[2], out by)) continue;
                            if (!double.TryParse(parts[3], out ox)) continue;
                            if (!double.TryParse(parts[4], out oy)) continue;
                            var dashes = new List<double>();
                            bool ok = true;
                            for (int i = 5; i < parts.Length; i++)
                            {
                                double d;
                                if (!double.TryParse(parts[i], out d)) { ok = false; break; }
                                if (Math.Abs(d) > 1e-9) dashes.Add(d);
                            }
                            if (!ok || dashes.Count == 0) dashes = null;   // 纯实线
                            result.Add(new PatLine
                            { Angle = a, BaseX = bx, BaseY = by, OffX = ox, OffY = oy, Dashes = dashes });
                        }
                    }
                }
            }
            catch (Exception ex) { Trace.Log($"Parse {pattern} 异常", ex); }
            _cache[pattern] = result;
            return result;
        }

        public static List<PatLine> GetDefinition(string pattern)
            => Parse(LoadPatternText(pattern), pattern);

        // ---------------- 拾取提取 → 生成 .pat 文本 ----------------
        public static string SanitizePatName(string s)
        {
            s = (s ?? "").Trim();
            var sb = new StringBuilder();
            foreach (var c in s)
                if (c != '*' && c != ',' && c != ';' && c != '[' && c != ']' && !char.IsControl(c))
                    sb.Append(c);
            return sb.Length == 0 ? "PicFill拾取" : sb.ToString();
        }

        public static string BuildPatText(string name, List<PatLine> lines)
        {
            var sb = new StringBuilder();
            sb.Append("*").Append(SanitizePatName(name)).Append(", PicFillExt 拾取提取\r\n");
            foreach (var l in lines)
            {
                sb.Append(Num(l.Angle)).Append(", ").Append(Num(l.BaseX)).Append(", ")
                  .Append(Num(l.BaseY)).Append(", ").Append(Num(l.OffX)).Append(", ")
                  .Append(Num(l.OffY));
                if (l.Dashes != null)
                    foreach (var d in l.Dashes) sb.Append(", ").Append(Num(d));
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        private static string Num(double v)
            => Math.Abs(v) < 1e-12 ? "0" : v.ToString("G12", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>把图案文本注册为可用文件（LocalAppData + CAD 用户级 Support 目录）。</summary>
        public static int RegisterPatFile(string pattern, string text)
        {
            int n = 0;
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PicFillExt", "pat");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, pattern + ".pat"), text, Encoding.GetEncoding(936));
                n++;
                foreach (var sup in SupportDirs())
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(sup, pattern + ".pat"), text, Encoding.GetEncoding(936));
                        n++;
                    }
                    catch (Exception ex) { Trace.Log($"写入支持目录失败 {sup}", ex); }
                }
                _cache.Remove(pattern);
                Trace.Log($"图案 {pattern} 已注册为文件，写入 {n} 处");
            }
            catch (Exception ex) { Trace.Log("RegisterPatFile 异常", ex); }
            return n;
        }

        /// <summary>CAD 用户级 Support 目录：RoamableRootFolder / %APPDATA%\Autodesk
        /// 下递归找名为 Support 的目录。</summary>
        public static List<string> SupportDirs()
        {
            var list = new List<string>();
            var roots = new List<string>();
            try
            {
                string roam = HostApplicationServices.Current.RoamableRootFolder;
                Trace.Log("RoamableRootFolder = " + roam);
                if (!string.IsNullOrEmpty(roam)) roots.Add(roam);
            }
            catch { }
            try
            {
                roots.Add(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk"));
            }
            catch { }
            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (var d in Directory.GetDirectories(root, "Support", SearchOption.AllDirectories))
                        if (!list.Contains(d)) list.Add(d);
                }
                catch (Exception ex) { Trace.Log($"SupportDirs 扫描 {root} 异常", ex); }
            }
            return list;
        }

        // ---------------- 预览渲染 ----------------
        /// <summary>渲染图案平铺预览（按 .pat 线定义画线族，自适应密度）。</summary>
        public static ImageSource Render(List<PatLine> lines, bool solid, int w, int h)
        {
            var g = new DrawingGroup();
            g.ClipGeometry = new RectangleGeometry(new Rect(0, 0, w, h));

            g.Children.Add(new GeometryDrawing
            {
                Geometry = new RectangleGeometry(new Rect(0, 0, w, h)),
                Brush = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF))
            });

            if (solid)
            {
                g.Children.Add(new GeometryDrawing
                {
                    Geometry = new RectangleGeometry(new Rect(1, 1, w - 2, h - 2)),
                    Brush = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44))
                });
            }
            else if (lines == null || lines.Count == 0)
            {
                g.Children.Add(LineDg(0, h, w, 0, GrayPen(1.0)));   // 占位对角线
            }
            else
            {
                try
                {
                    // 取各线族间距的中位数归一到约 8px（比取最小值更能保留图案间的
                    // 相对疏密与虚线节奏，不同图案肉眼可辨）
                    var spacings = lines
                        .Select(l => Math.Sqrt(l.OffX * l.OffX + l.OffY * l.OffY))
                        .Where(s => s > 1e-6)
                        .OrderBy(s => s)
                        .ToList();
                    double sp = spacings.Count > 0 ? spacings[spacings.Count / 2] : 1.0;
                    if (sp < 1e-6) sp = 1;
                    double f = 8.0 / sp;
                    double cx = w / 2.0, cy = h / 2.0;
                    double L = (w + h) * 1.5;

                    foreach (var l in lines)
                    {
                        double rad = l.Angle * Math.PI / 180.0;
                        double ca = Math.Cos(rad), sa = Math.Sin(rad);
                        // 图案坐标 → 像素坐标（先按角度旋转，再 Y 翻转适配屏幕向下）
                        Func<double, double, Point> toPx = (px, py) => new Point(
                            cx + f * (px * ca - py * sa),
                            cy - f * (px * sa + py * ca));
                        var dir = new WpfVector(ca, -sa);

                        Pen pen;
                        if (l.Dashes == null)
                        {
                            pen = GrayPen(1.0);
                        }
                        else
                        {
                            var dashList = l.Dashes.Select(d => Math.Max(0.5, Math.Abs(d) * f)).ToList();
                            pen = dashList.Count > 0
                                ? new Pen(new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)), 1.0)
                                { DashStyle = new DashStyle(dashList, 0) }
                                : GrayPen(1.0);
                        }
                        pen.Freeze();

                        double spacingPx = Math.Max(f * Math.Sqrt(l.OffX * l.OffX + l.OffY * l.OffY), 1.2);
                        int kmax = Math.Min(300, (int)Math.Ceiling(Math.Max(w, h) / spacingPx) + 2);
                        for (int k = -kmax; k <= kmax; k++)
                        {
                            var p = toPx(l.BaseX + k * l.OffX, l.BaseY + k * l.OffY);
                            g.Children.Add(LineDg(p.X - dir.X * L, p.Y - dir.Y * L,
                                p.X + dir.X * L, p.Y + dir.Y * L, pen));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.Log("Render 异常", ex);
                    g.Children.Add(LineDg(0, h, w, 0, GrayPen(1.0)));
                }
            }

            g.Freeze();
            return new DrawingImage(g);
        }

        private static Pen GrayPen(double thickness)
        {
            var p = new Pen(new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)), thickness);
            p.Freeze();
            return p;
        }

        private static GeometryDrawing LineDg(double x1, double y1, double x2, double y2, Pen pen)
        {
            var geo = new LineGeometry(new Point(x1, y1), new Point(x2, y2));
            var dg = new GeometryDrawing { Geometry = geo, Pen = pen };
            dg.Freeze();
            return dg;
        }

        public static ImageSource Preview(CatalogEntry e, int w = 100, int h = 22)
        {
            bool solid = string.Equals(e.Pattern, "SOLID", StringComparison.OrdinalIgnoreCase)
                         || e.Ratio <= 0;
            return Render(GetDefinition(e.Pattern), solid, w, h);
        }
    }

    // ========================================================================
    //  内嵌图案三级回退
    //  ========================================================================
    internal static class PatternKit
    {
        /// <summary>
        /// 给 Hatch 套图案，三级回退：
        /// ① PreDefined（GstarCAD 内置 / acad.pat 内置 / 启动时已装的自定义 pat）；
        /// ② CustomDefined（运行时按支持路径搜 .pat，启动后新放入的也能命中）；
        /// ③ 内嵌落盘（Support 目录）后重试 ②。
        /// </summary>
        public static bool TryApply(Hatch hatch, string pattern, Database db, out string how)
        {
            how = null;

            // ① PreDefined
            try
            {
                hatch.SetHatchPattern(HatchPatternType.PreDefined, pattern);
                how = "PreDefined";
                Trace.Log($"SetHatchPattern PreDefined {pattern} OK");
                return true;
            }
            catch (Exception ex)
            {
                Trace.Log($"PreDefined {pattern} 不可用：{ex.Message}");
            }

            // ② CustomDefined
            try
            {
                var found = FindPatFile(pattern, db);
                Trace.Log($"CustomDefined 尝试 {pattern}，FindFile={found ?? "(未找到)"}");
                hatch.SetHatchPattern(HatchPatternType.CustomDefined, pattern);
                how = "CustomDefined";
                Trace.Log($"SetHatchPattern CustomDefined {pattern} OK");
                return true;
            }
            catch (Exception ex)
            {
                Trace.Log($"CustomDefined {pattern} 失败：{ex.Message}");
            }

            // ③ 内嵌落盘（Support 目录）后重试
            if (!PatLib.EmbeddedContains(pattern)) return false;
            try
            {
                string text = PatLib.LoadPatternText(pattern);
                if (text == null) return false;
                int n = PatLib.RegisterPatFile(pattern, text);
                if (n <= 1)
                {
                    Trace.Log($"内嵌落盘仅 {n} 处，Support 目录写入失败");
                    return false;
                }
                hatch.SetHatchPattern(HatchPatternType.CustomDefined, pattern);
                how = "CustomDefined(内嵌已装)";
                Trace.Log($"SetHatchPattern CustomDefined(内嵌已装) {pattern} OK");
                return true;
            }
            catch (Exception ex)
            {
                Trace.Log($"CustomDefined(内嵌已装) {pattern} 失败", ex);
            }
            return false;
        }

        public static string FindPatFile(string pattern, Database db)
        {
            try
            {
                return HostApplicationServices.Current.FindFile(
                    pattern + ".pat", db, FindFileHint.PatternFile);
            }
            catch (Exception ex)
            {
                Trace.Log($"FindFile {pattern}.pat 异常（诊断用，忽略）", ex);
                return null;
            }
        }
    }

    // ========================================================================
    //  参数持久化：%LocalAppData%\PicFillExt\settings.json
    //  ========================================================================
    [DataContract]
    public class PicFillSettings
    {
        [DataMember] public string LastCode { get; set; } = "21";
        [DataMember] public string CommandAlias { get; set; } = "TC";
        [DataMember] public List<CatalogEntry> Catalog { get; set; }   // null=未定制，用默认

        public List<CatalogEntry> EffectiveCatalog
            => (Catalog != null && Catalog.Count > 0) ? Catalog : CatalogDefaults();

        public static List<CatalogEntry> CatalogDefaults() => FillCatalog.Defaults();

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PicFillExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "TC";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return string.IsNullOrEmpty(s) ? "TC" : s.ToUpperInvariant();
        }

        public void Save(string path)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(PicFillSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
            }
        }

        public static PicFillSettings Load(string path)
        {
            PicFillSettings s = null;
            if (File.Exists(path))
            {
                try
                {
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                        s = (PicFillSettings)new DataContractJsonSerializer(typeof(PicFillSettings)).ReadObject(ms);
                }
                catch { s = null; }
            }
            if (s == null) s = new PicFillSettings();
            if (string.IsNullOrWhiteSpace(s.CommandAlias)) s.CommandAlias = "TC";
            return s;
        }
    }

    // ========================================================================
    //  UI → 命令上下文的请求
    //  ========================================================================
    public static class PendingRequest
    {
        private static CatalogEntry _fill;
        private static string _pickCode;
        private static Window _pickHost;      // 拾取时要隐藏的宿主窗口（拾取后恢复）

        public static void SubmitFill(CatalogEntry e) => _fill = e;
        public static CatalogEntry TakeFill() { var e = _fill; _fill = null; return e; }

        public static void SubmitPick(string code, Window host) { _pickCode = code; _pickHost = host; }
        public static string TakePick() { var c = _pickCode; _pickCode = null; return c; }
        public static Window PeekPickHost() => _pickHost;
        public static void ClearPickHost() => _pickHost = null;
    }

    // ========================================================================
    //  CAD 快捷命令（别名默认 TC；Register 模式）
    //  ========================================================================
    public static class QuickCommand
    {
        public const string ShowCommand = "Duotab_PicFill";
        public const string ExecCommand = "Duotab_PicFillExec";
        public const string PickCommand = "Duotab_PicFillPick";
        private static string _currentAlias;
        private static Action _onInvoke;

        public static void Register(string alias, Action onInvoke, bool force = false)
        {
            _onInvoke = onInvoke;
            alias = PicFillSettings.NormalizeAlias(alias);
            if (!force && alias == _currentAlias) return;

            if (_currentAlias != null)
            {
                try { Utils.RemoveCommand("Duotab", _currentAlias); } catch { }
            }
            try { Utils.RemoveCommand("Duotab", alias); } catch { }
            _currentAlias = null;

            try
            {
                // (CommandFlags)0 = Modal。绝不用 64（NoPaperSpace，布局空间"未知命令"）。
                Utils.AddCommand("Duotab", alias, alias, (CommandFlags)0,
                    new CommandCallback(() => _onInvoke?.Invoke()));
                _currentAlias = alias;
                try
                {
                    Application.DocumentManager.MdiActiveDocument?.Editor
                        .WriteMessage($"\n图层填充：快捷命令 {alias} 已生效。");
                }
                catch { }
            }
            catch (Exception ex)
            {
                Trace.Log($"Register 失败 {alias}", ex);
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
    //  扩展入口（多实例防护）
    //  ========================================================================
    public class PicFillClass : IDTExtension, INotifyPropertyChanged
    {
        private static PicFillPanel _panelWindow;
        private static Window _settingsHost;      // 面板「设置」按钮打开的窗口
        private static SettingsView _settingsView;
        private PicFillSettings _settings;
        private readonly string _settingsPath = PicFillSettings.DefaultPath;

        // ---------------- IDTExtension 元数据 ----------------
        public string Guid => "4C61E8D2-93FA-4B07-A5D8-2E9C41B6F7E0";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("2.2.0.0");
        public string Name => "图层填充";
        public string Description => "名称+比例+图案预览三列面板；设置页名称/比例/图层分列可编辑，条目可增删，拾取图中填充替换条目（自动提取 .pat 定义装进支持路径）；框选对象填充/回车拾取内部点，自动归层。钢筋混凝土已内嵌免依赖。";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => null;
        public UserControl SettingView => CreateSettingsView();

        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            var docWindow = DocumentTab.DocWindow;
            if (docWindow != null)
            {
                foreach (var popup in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(docWindow, "")
                         .Where(p => p.Name == "ExtensionListPop"))
                    popup.IsOpen = false;
            }
            CommandClick.SendCommand(QuickCommand.ShowCommand, true);
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; RaisePropertyChanged(nameof(IsEnabled)); } }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/23";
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

        // ---------------- 生命周期 ----------------
        private static int _live;
        private static PicFillClass _current;
        private static void ShowPanelCmd() => _current?.ShowPanel();
        private static void ExecCmd() => _current?.RunPending();
        private static void PickCmd() => _current?.RunPick();

        public PicFillClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try
            {
                _settings = PicFillSettings.Load(_settingsPath);
                if (DocumentTab.DocWindow != null)
                    DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else
                    Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try
            {
                Utils.AddCommand("Duotab", QuickCommand.ShowCommand, QuickCommand.ShowCommand,
                    (CommandFlags)0, new CommandCallback(ShowPanelCmd));
                Utils.AddCommand("Duotab", QuickCommand.ExecCommand, QuickCommand.ExecCommand,
                    (CommandFlags)0, new CommandCallback(ExecCmd));
                Utils.AddCommand("Duotab", QuickCommand.PickCommand, QuickCommand.PickCommand,
                    (CommandFlags)0, new CommandCallback(PickCmd));
                QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd);
                Trace.Log("命令注册完成");
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0)
            {
                QuickCommand.Unregister();
                try { Utils.RemoveCommand("Duotab", QuickCommand.ShowCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", QuickCommand.ExecCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", QuickCommand.PickCommand); } catch { }
                _current = null;
            }
            if (_live <= 0)
            {
                ClosePanel();
                CloseSettingsHost();
            }
        }

        internal PicFillSettings GetSettings() => _settings ?? (_settings = PicFillSettings.Load(_settingsPath));

        private static int _settingsVersion;

        internal void SaveSettings(PicFillSettings s)
        {
            try { s.Save(_settingsPath); } catch (Exception ex) { Trace.Log("设置存盘失败", ex); }
            _settings = s;
            _settingsVersion++;     // 面板下次打开时按版本重建（条目可能已增删）
        }

        internal void ReloadSettings()
        {
            _settings = PicFillSettings.Load(_settingsPath);
            QuickCommand.Register(_settings.CommandAlias, ShowPanelCmd, force: true);
        }

        internal string ApplyAlias(string rawAlias)
        {
            var s = GetSettings();
            s.CommandAlias = PicFillSettings.NormalizeAlias(rawAlias);
            SaveSettings(s);
            QuickCommand.Register(s.CommandAlias, ShowPanelCmd, force: true);
            return s.CommandAlias;
        }

        // ---------------- 面板 ----------------
        private void ShowPanel()
        {
            void Show()
            {
                var old = _panelWindow;
                if (old != null && old.BuiltVersion == _settingsVersion)
                {
                    old.Show();
                    old.Activate();
                    return;
                }
                var w = NewPanel(GetSettings());
                w.BuiltVersion = _settingsVersion;
                try { old?.Close(); } catch { }
                _panelWindow = w;
                w.Show();
                w.Activate();
            }
            if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Show);
            else Show();
        }

        private PicFillPanel NewPanel(PicFillSettings s)
        {
            var w = new PicFillPanel(s, this)
            {
                Title = "图层填充 by:OranceTools",
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                SizeToContent = SizeToContent.Height,
                Width = 380,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            w.Closed += (sender, e) => { if (_panelWindow == w) _panelWindow = null; };
            return w;
        }

        /// <summary>条目增删后面板整体重建（保留位置）。</summary>
        internal void ReplacePanel(PicFillPanel oldPanel, PicFillPanel newPanel)
        {
            var left = oldPanel?.Left ?? double.NaN;
            var top = oldPanel?.Top ?? double.NaN;
            if (!double.IsNaN(left)) { newPanel.WindowStartupLocation = WindowStartupLocation.Manual; newPanel.Left = left; newPanel.Top = top; }
            _panelWindow = newPanel;
            try { oldPanel?.Close(); } catch { }
            newPanel.Show();
        }

        private void ClosePanel()
        {
            var w = _panelWindow; _panelWindow = null;
            if (w != null) { try { w.Dispatcher.Invoke(() => w.Close()); } catch { } }
        }

        // ---------------- 设置窗口 ----------------
        internal void OpenSettingsWindow()
        {
            void Open()
            {
                if (_settingsHost == null)
                {
                    _settingsView = CreateSettingsView();
                    _settingsHost = new Window
                    {
                        Title = "图层填充 - 设置",
                        Content = _settingsView,
                        Width = 660,
                        Height = 480,
                        SizeToContent = SizeToContent.Manual,
                        ResizeMode = ResizeMode.NoResize,
                        WindowStyle = WindowStyle.ToolWindow,
                        ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.CenterScreen
                    };
                    _settingsHost.Closed += (s, e) => { _settingsHost = null; _settingsView = null; };
                }
                _settingsView.Reload(GetSettings());
                _settingsHost.Show();
                _settingsHost.Activate();
            }
            if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Open);
            else Open();
        }

        internal void CloseSettingsHost()
        {
            var w = _settingsHost; _settingsHost = null; _settingsView = null;
            if (w != null) { try { w.Dispatcher.Invoke(() => w.Close()); } catch { } }
        }

        private SettingsView CreateSettingsView() => new SettingsView(this);

        // ---------------- 命令上下文：填充执行 ----------------
        private void RunPending()
        {
            var entry = PendingRequest.TakeFill();
            if (entry == null) return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                Editor ed = doc.Editor;
                Trace.Log($"RunPending: code={entry.Code} pattern={entry.Pattern} ratio={entry.Ratio} layer={entry.Layer}");
                EnsureLayers(doc);
                Trace.Log("RunPending: 图层就绪");

                // 对齐 LSP (setq AC_ss (ssget))：已有夹选集 → 直接填充
                ObjectId[] implied = GetImpliedIds(ed);
                if (implied != null && implied.Length > 0)
                {
                    FillObjects(doc, entry, implied);
                    Trace.Log("RunPending: 预选集填充完成");
                    return;
                }

                var pso = new PromptSelectionOptions
                {
                    MessageForAdding = "\n选择填充对象 <回车=拾取内部点>：",
                    AllowDuplicates = false
                };
                var psr = ed.GetSelection(pso);
                if (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
                {
                    FillObjects(doc, entry, psr.Value.GetObjectIds());
                    Trace.Log("RunPending: 对象填充完成");
                    return;
                }
                Trace.Log("RunPending: 进入内部点拾取分支");

                while (true)
                {
                    var ppr = ed.GetPoint(new PromptPointOptions("\n拾取填充内部点 <回车或Esc结束>："));
                    if (ppr.Status != PromptStatus.OK) break;
                    FillAtPoint(doc, entry, ppr.Value);
                }
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 异常", ex);
                try { doc.Editor.WriteMessage("\n图层填充执行失败：" + ex.Message); } catch { }
            }
        }

        private static ObjectId[] GetImpliedIds(Editor ed)
        {
            try
            {
                var sel = ed.SelectImplied();     // 2020 AcMgd 没有 GetImpliedSelection
                if (sel.Status != PromptStatus.OK || sel.Value == null) return null;
                var ids = sel.Value.GetObjectIds();
                return ids != null && ids.Length > 0 ? ids : null;
            }
            catch { return null; }
        }

        /// <summary>创建灰度填充图层（名称/颜色/打印性/说明逐字对齐 lay:newLayer）。</summary>
        private static void EnsureLayers(Document doc)
        {
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForWrite);
                var ltt = (LinetypeTable)tr.GetObject(doc.Database.LinetypeTableId, OpenMode.ForRead);

                void A(string name, short aci, bool plottable, string desc)
                {
                    if (lt.Has(name)) return;
                    using (var ltr = new LayerTableRecord())
                    {
                        ltr.Name = name;
                        ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, aci);
                        if (ltt.Has("Continuous")) ltr.LinetypeObjectId = ltt["Continuous"];
                        ltr.IsPlottable = plottable;
                        ltr.Description = desc;
                        lt.Add(ltr);
                        tr.AddNewlyCreatedDBObject(ltr, true);
                    }
                }
                A(FillCatalog.LayRebarFill, 24, true, "只在板配筋图中绘制的填充");
                A(FillCatalog.LayColFill, 83, true, "用于柱填充");
                A(FillCatalog.LayGenFill, 25, true, "灰度填充层.用于柱墙等的灰度填充");
                tr.Commit();
            }
        }

        /// <summary>条目颜色（#RRGGBB；null=按层）应用到填充实体。</summary>
        private static void ApplyEntryColor(Hatch hatch, CatalogEntry entry)
        {
            if (string.IsNullOrEmpty(entry.Color)) return;
            try
            {
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(entry.Color);
                hatch.Color = Autodesk.AutoCAD.Colors.Color.FromRgb(c.R, c.G, c.B);
                Trace.Log($"条目颜色 {entry.Color} 已应用");
            }
            catch (Exception ex) { Trace.Log("条目颜色解析失败：" + entry.Color, ex); }
        }

        /// <summary>对象填充：单个 Hatch 多边界（对齐 bhatch "S"），逐边界尝试，失败跳过。</summary>
        internal static void FillObjects(Document doc, CatalogEntry entry, ObjectId[] ids)
        {
            var ed = doc.Editor;
            int ok = 0, fail = 0;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                var hatch = new Hatch();
                ms.AppendEntity(hatch);
                tr.AddNewlyCreatedDBObject(hatch, true);
                hatch.SetDatabaseDefaults();
                hatch.Layer = entry.Layer;
                hatch.ColorIndex = 256;
                ApplyEntryColor(hatch, entry);

                string how;
                if (!PatternKit.TryApply(hatch, entry.Pattern, doc.Database, out how))
                {
                    hatch.Erase();
                    tr.Commit();
                    Trace.Log($"图案 {entry.Pattern} 三级回退全部失败");
                    ed.WriteMessage("\n图案「" + entry.Pattern + "」创建失败：内嵌定义安装失败，请手动将 .pat 放入 CAD 支持路径。");
                    return;
                }
                if (entry.Ratio > 0)
                {
                    try { hatch.PatternScale = entry.Ratio; } catch { }
                }
                hatch.PatternAngle = 0.0;
                hatch.Associative = true;

                foreach (var id in ids)
                {
                    try
                    {
                        hatch.AppendLoop(HatchLoopTypes.Default, new ObjectIdCollection { id });
                        ok++;
                    }
                    catch (Exception lex)
                    {
                        fail++;
                        Trace.Log($"边界跳过 {id.Handle}", lex);
                    }
                }

                if (ok == 0)
                {
                    hatch.Erase();
                    tr.Commit();
                    ed.WriteMessage("\n所选对象都不能作为填充边界（需闭合曲线）。");
                    return;
                }
                hatch.EvaluateHatch(true);
                tr.Commit();
                Trace.Log($"FillObjects 完成 ok={ok} fail={fail} 来源={how}");
            }
            ed.WriteMessage($"\n图层填充：{ok} 个边界已填充（图层 {entry.Layer}）" +
                (fail > 0 ? $"，{fail} 个无效边界已跳过。" : "。"));
        }

        /// <summary>内部点填充：TraceBoundary 取边界 → 非关联 Hatch。</summary>
        internal static void FillAtPoint(Document doc, CatalogEntry entry, Point3d pt)
        {
            var ed = doc.Editor;

            // TraceBoundary 必须在未加锁状态下调用
            DBObjectCollection curves;
            try
            {
                curves = ed.TraceBoundary(pt, false);
            }
            catch (Exception bex)
            {
                Trace.Log("TraceBoundary 异常", bex);
                ed.WriteMessage("\n未找到有效边界，请点取闭合区域内部。");
                return;
            }
            if (curves == null || curves.Count == 0)
            {
                ed.WriteMessage("\n未找到有效边界，请点取闭合区域内部。");
                return;
            }

            try
            {
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    var hatch = new Hatch();
                    ms.AppendEntity(hatch);
                    tr.AddNewlyCreatedDBObject(hatch, true);
                    hatch.SetDatabaseDefaults();
                    hatch.Layer = entry.Layer;
                    hatch.ColorIndex = 256;
                    ApplyEntryColor(hatch, entry);

                    string how;
                    if (!PatternKit.TryApply(hatch, entry.Pattern, doc.Database, out how))
                    {
                        hatch.Erase();
                        tr.Commit();
                        ed.WriteMessage("\n图案「" + entry.Pattern + "」创建失败，请检查图案定义。");
                        return;
                    }
                    if (entry.Ratio > 0)
                    {
                        try { hatch.PatternScale = entry.Ratio; } catch { }
                    }
                    hatch.PatternAngle = 0.0;
                    hatch.Associative = false;

                    foreach (DBObject c in curves)
                    {
                        var pl = c as Polyline;
                        if (pl == null || pl.NumberOfVertices < 2) continue;
                        var pts = new Point2dCollection();
                        var bulges = new GeoDashes();
                        for (int i = 0; i < pl.NumberOfVertices; i++)
                        {
                            pts.Add(pl.GetPoint2dAt(i));
                            bulges.Add(pl.GetBulgeAt(i));
                        }
                        hatch.AppendLoop(HatchLoopTypes.Default, pts, bulges);
                    }
                    hatch.EvaluateHatch(true);
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                Trace.Log("FillAtPoint 异常", ex);
                ed.WriteMessage("\n该点填充失败：" + ex.Message);
                return;
            }
            finally
            {
                foreach (DBObject c in curves) c.Dispose();
            }
            ed.WriteMessage($"\n已填充 1 处（图层 {entry.Layer}）。");
        }

        // ---------------- 命令上下文：拾取图中填充替换条目 ----------------
        private void RunPick()
        {
            string code = PendingRequest.TakePick();
            if (code == null) return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) { RestorePickHost(null); return; }
            string resultMsg = null;
            try
            {
                var ed = doc.Editor;
                var peo = new PromptEntityOptions("\n选择要拾取的图案填充 <Esc取消>：");
                peo.SetRejectMessage("\n请选择填充(HATCH)对象。");
                peo.AddAllowedClass(typeof(Hatch), true);
                var per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) { RestorePickHost(null); return; }

                string pattern = null; double ratio = -1; string layer = null;
                List<PatLine> defs = null;
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var h = (Hatch)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                    if (h.GradientName != null)
                    {
                        resultMsg = "拾取的是渐变填充，不能作为图案条目。";
                    }
                    else
                    {
                        layer = h.Layer;
                        // 提取图案定义（PreDefined/CustomDefined/UserDefined 都可读）
                        int n = h.NumberOfPatternDefinitions;
                        defs = new List<PatLine>();
                        for (int i = 0; i < n; i++)
                        {
                            var pd = h.GetPatternDefinitionAt(i);
                            var dl = new List<double>();
                            var dashes = pd.GetDashes();
                            if (dashes != null)
                                foreach (double d in dashes)
                                    if (Math.Abs(d) > 1e-9) dl.Add(d);
                            defs.Add(new PatLine
                            {
                                Angle = pd.Angle, BaseX = pd.BaseX, BaseY = pd.BaseY,
                                OffX = pd.OffsetX, OffY = pd.OffsetY,
                                Dashes = dl.Count > 0 ? dl : null
                            });
                        }

                        if (h.PatternType == HatchPatternType.UserDefined)
                        {
                            // 用户自定义单线：图案名用条目名，定义转成一行 pat（间距已含实际值）
                            pattern = PatLib.SanitizePatName("PicFill_" + code);
                            ratio = 1;
                        }
                        else if (h.PatternType == HatchPatternType.PreDefined &&
                                 string.Equals(h.PatternName, "SOLID", StringComparison.OrdinalIgnoreCase))
                        {
                            pattern = "SOLID";
                            ratio = 0;
                        }
                        else
                        {
                            pattern = h.PatternName;
                            ratio = h.PatternScale;
                        }
                        Trace.Log($"拾取: type={h.PatternType} name={h.PatternName} scale={h.PatternScale} defs={n}");
                    }
                    tr.Commit();
                }

                if (pattern != null)
                {
                    // 图案定义没有可用文件来源时（拾取自定义图案），生成 .pat 并注册
                    if (!string.Equals(pattern, "SOLID", StringComparison.OrdinalIgnoreCase)
                        && PatLib.LoadPatternText(pattern) == null
                        && defs != null && defs.Count > 0)
                    {
                        string text = PatLib.BuildPatText(pattern, defs);
                        int written = PatLib.RegisterPatFile(pattern, text);
                        Trace.Log($"拾取图案 {pattern} 无文件来源，已生成 .pat 写入 {written} 处");
                        if (written <= 1)
                            resultMsg = "图案定义已保存到本地，但写入 CAD 支持目录失败，本次填充可能提示图案不可用。";
                    }

                    var s = GetSettings();
                    if (s.Catalog == null) s.Catalog = PicFillSettings.CatalogDefaults();
                    var entry = s.Catalog.FirstOrDefault(e => e.Code == code);
                    if (entry == null) { resultMsg = "条目已不存在。"; }
                    else
                    {
                        entry.Pattern = pattern;
                        entry.Ratio = ratio;
                        entry.Layer = layer ?? entry.Layer;
                        SaveSettings(s);
                        resultMsg = $"条目「{entry.Name}」已替换：图案 {pattern}｜比例 {(entry.Ratio > 0 ? NumStr(entry.Ratio) : "—")}｜图层 {entry.Layer}";
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.Log("RunPick 异常", ex);
                resultMsg = "拾取失败：" + ex.Message;
            }

            RestorePickHost(resultMsg);
        }

        /// <summary>恢复拾取前隐藏的宿主窗口并回写结果。</summary>
        private void RestorePickHost(string msg)
        {
            var host = PendingRequest.PeekPickHost();
            PendingRequest.ClearPickHost();
            void Finish()
            {
                try { host?.Show(); host?.Activate(); } catch { }
                if (msg != null && _settingsView != null) _settingsView.ShowFeedback(msg);
            }
            if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Finish);
            else Finish();
        }

        private static string NumStr(double v)
            => v == Math.Floor(v) && Math.Abs(v) < 1e12 ? ((long)v).ToString() : v.ToString("G12");
    }

    // ========================================================================
    //  面板：名称 + 图案预览 两列
    //  ========================================================================
    public class PicFillPanel : Window
    {
        private readonly PicFillClass _ext;
        private readonly List<KeyValuePair<CatalogEntry, Button>> _rows =
            new List<KeyValuePair<CatalogEntry, Button>>();

        /// <summary>构造时的设置版本号（设置页改动后按版本重建面板）。</summary>
        internal int BuiltVersion;

        public PicFillPanel(PicFillSettings settings, PicFillClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;

            Dispatcher.UnhandledException += (s, e) =>
            {
                Trace.Log("面板 Dispatcher 未处理异常", e.Exception);
                e.Handled = true;
            };

            Background = DuotabUi.AppBackground;

            var root = new StackPanel { Margin = new Thickness(10) };

            var box = new GroupBox { Header = "填充类型" };
            var scroll = new ScrollViewer
            {
                MaxHeight = 380,
                VerticalScrollBarVisibility = ScrollBarVis.Auto
            };
            var host = new Grid();
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });   // 比例
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });

            int r = 0;
            foreach (var entry in settings.EffectiveCatalog)
            {
                host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var nameBtn = DuotabUi.MakeButton(entry.Name, double.NaN, TipOf(entry), new Thickness(2, 1, 4, 1));
                nameBtn.Click += (s, e) => Pick(entry);

                var ratioBox = new TextBox
                {
                    Text = entry.Ratio > 0 ? NumStr(entry.Ratio) : "0",
                    Height = 22,
                    FontSize = 11,
                    Foreground = DuotabUi.SubForeground,
                    Background = Brushes.Transparent,
                    BorderBrush = DuotabUi.NormalBorder,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 1, 4, 1),
                    ToolTip = "比例可直接修改，失焦保存（0 = 不适用）"
                };
                ratioBox.LostFocus += (s, e) => CommitPanelRatio(entry, ratioBox);
                ratioBox.GotFocus += (s, e) => Highlight(entry.Code);

                var preview = DuotabUi.MakePreview(entry);
                preview.PreviewMouseLeftButtonDown += (s, e) => Pick(entry);
                preview.Cursor = Cursors.Hand;
                preview.Margin = new Thickness(2, 1, 2, 1);

                Grid.SetRow(nameBtn, r); Grid.SetColumn(nameBtn, 0);
                Grid.SetRow(ratioBox, r); Grid.SetColumn(ratioBox, 1);
                Grid.SetRow(preview, r); Grid.SetColumn(preview, 2);
                host.Children.Add(nameBtn);
                host.Children.Add(ratioBox);
                host.Children.Add(preview);
                _rows.Add(new KeyValuePair<CatalogEntry, Button>(entry, nameBtn));
                r++;
            }
            scroll.Content = host;
            box.Content = scroll;
            root.Children.Add(box);

            root.Children.Add(new TextBlock
            {
                Text = "点名称或预览 → 框选对象填充，回车则拾取内部点填充。",
                Foreground = DuotabUi.SubForeground,
                FontSize = 11,
                Margin = new Thickness(2, 6, 2, 6)
            });

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var settingsBtn = DuotabUi.MakeButton("设置", 80, "管理填充条目：增删 / 拾取图中图案替换");
            settingsBtn.Click += (s, e) => _ext.OpenSettingsWindow();
            bar.Children.Add(settingsBtn);
            var close = DuotabUi.MakeButton("关闭", 80);
            close.Click += (s, e) => Close();
            bar.Children.Add(close);
            root.Children.Add(bar);

            Content = root;
            Highlight(settings.LastCode);
        }

        private static string TipOf(CatalogEntry e)
            => $"{e.Name}｜图案 {e.Pattern}｜比例 {(e.Ratio > 0 ? NumStr(e.Ratio) : "—")}｜图层 {e.Layer}";

        private static string NumStr(double v)
            => v == Math.Floor(v) && Math.Abs(v) < 1e12 ? ((long)v).ToString() : v.ToString("G12");

        /// <summary>面板上直接改比例：失焦提交，非法输入回退显示旧值。</summary>
        private void CommitPanelRatio(CatalogEntry entry, TextBox box)
        {
            bool ok = double.TryParse((box.Text ?? "").Trim(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double v) && v >= 0;
            if (ok && Math.Abs(v - entry.Ratio) > 1e-12)
            {
                entry.Ratio = v;
                try { _ext.SaveSettings(_ext.GetSettings()); }
                catch (Exception ex) { Trace.Log("面板比例保存失败", ex); }
            }
            box.Text = entry.Ratio > 0 ? NumStr(entry.Ratio) : "0";     // 非法输入回退
        }

        internal void Highlight(string code)
        {
            foreach (var kv in _rows)
            {
                bool sel = kv.Key.Code == code;
                var btn = kv.Value;
                btn.Background = sel ? DuotabUi.Blue : DuotabUi.NormalBackground;
                btn.Foreground = sel ? Brushes.White : DuotabUi.ForegroundBrush;
                btn.BorderBrush = sel ? DuotabUi.Blue : DuotabUi.NormalBorder;
            }
        }

        private void Pick(CatalogEntry entry)
        {
            // 记忆 + 存盘
            try
            {
                var s = _ext.GetSettings();
                s.LastCode = entry.Code;
                _ext.SaveSettings(s);
                Highlight(entry.Code);
            }
            catch { }
            PendingRequest.SubmitFill(entry);
            Close();                                   // 先关窗再交权（GetSelection/GetPoint 需要命令上下文）
            CommandClick.SendCommand(QuickCommand.ExecCommand, true);
        }
    }

    // ========================================================================
    //  设置页：条目管理（左 ＋/− / 中间两列列表 / 右 拾取替换）+ 快捷命令
    //  ========================================================================
    public class SettingsView : UserControl
    {
        private readonly PicFillClass _ext;
        private PicFillSettings _s;
        private readonly StackPanel _listHost = new StackPanel();
        private readonly List<KeyValuePair<CatalogEntry, Border>> _rowBorders =
            new List<KeyValuePair<CatalogEntry, Border>>();
        private string _selectedCode;
        private readonly TextBlock _feedback = new TextBlock
        { Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };

        private TextBox _aliasBox;

        public SettingsView(PicFillClass ext)
        {
            // 统一主题：自包含主题包（B 打底）+ 宿主字典（A 增强）
            global::DuotabUi.UiKit.MergeTheme(this);
            _ext = ext;
            _s = ext.GetSettings();
            Dispatcher.UnhandledException += (s, e) =>
            {
                Trace.Log("设置页 Dispatcher 未处理异常", e.Exception);
                e.Handled = true;
            };
            Content = BuildUi();
            RebuildList();
        }

        internal void Reload(PicFillSettings s)
        {
            _s = s;
            if (_aliasBox != null) _aliasBox.Text = s.CommandAlias ?? "TC";
            RebuildList();
        }

        internal void ShowFeedback(string msg)
        {
            _feedback.Foreground = DuotabUi.Blue;
            _feedback.Text = msg;
        }

        private UIElement BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(8) };

            // ---- 条目管理 ----
            var box = new GroupBox { Header = "填充条目（点行选中）" };
            var dock = new DockPanel { LastChildFill = true };

            // 条目管理按钮（＋/− 放在拾取图案下方）
            var right = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(6, 0, 0, 0) };
            var pick = DuotabUi.MakeButton("拾取图案", 72, "拾取图中填充，替换选中条目的图案/比例/图层");
            pick.Click += (s, e) => StartPick();
            right.Children.Add(pick);
            var addDel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            };
            var add = DuotabUi.MakeButton("＋", 30, "新增一条填充条目（复制当前选中条目）");
            add.Click += (s, e) => AddEntry();
            var del = DuotabUi.MakeButton("－", 30, "删除当前选中条目");
            del.Click += (s, e) => RemoveEntry();
            addDel.Children.Add(add);
            addDel.Children.Add(del);
            right.Children.Add(addDel);
            right.Children.Add(new TextBlock
            {
                Text = "先选中条目，\n再点拾取。",
                FontSize = 10,
                Foreground = DuotabUi.SubForeground,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            });
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);

            // 中：两列列表（名称/参数 + 预览）
            var scroll = new ScrollViewer
            {
                MaxHeight = 330,
                VerticalScrollBarVisibility = ScrollBarVis.Auto
            };
            scroll.Content = _listHost;
            dock.Children.Add(scroll);

            box.Content = dock;
            root.Children.Add(box);

            // ---- 快捷命令 ----
            var aliasRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            aliasRow.Children.Add(DuotabUi.MakeLabel("快捷命令："));
            _aliasBox = new TextBox
            {
                Width = 100,
                Height = 28,
                Text = _s.CommandAlias ?? "TC",
                Margin = new Thickness(0, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = DuotabUi.NormalBackground,
                BorderBrush = DuotabUi.NormalBorder
            };
            aliasRow.Children.Add(_aliasBox);
            var apply = DuotabUi.MakeButton("应用", 64, "立即生效：规范化并注册该快捷命令（模型/布局空间均可）");
            apply.Click += (snd, e) => ApplyAlias();
            aliasRow.Children.Add(apply);
            var cancel = DuotabUi.MakeButton("取消", 64, "关闭设置窗口");
            cancel.Click += (snd, e) => Window.GetWindow(this)?.Close();
            aliasRow.Children.Add(cancel);
            var reset = DuotabUi.MakeButton("恢复默认", 72, "把填充条目恢复为默认目录（15 条），需二次确认");
            reset.Click += (snd, e) => ResetDefaults();
            aliasRow.Children.Add(reset);
            root.Children.Add(aliasRow);
            root.Children.Add(_feedback);
            return root;
        }

        private void RebuildList()
        {
            _listHost.Children.Clear();
            _rowBorders.Clear();
            // 编辑直接落到 _s.Catalog：先实体化（null 时 EffectiveCatalog 返回默认副本，改动不持久）
            if (_s.Catalog == null) _s.Catalog = PicFillSettings.CatalogDefaults();

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });                     // 名称
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });                     // 图案
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });                     // 比例
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });                     // 颜色
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });   // 图层
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });                     // 预览

            // 表头
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] heads = { "名称", "图案", "比例", "颜色", "图层", "" };
            for (int c = 0; c < heads.Length; c++)
            {
                var hd = new TextBlock
                {
                    Text = heads[c],
                    FontSize = 11,
                    Foreground = DuotabUi.SubForeground,
                    Margin = new Thickness(6, 0, 2, 2),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    TextAlignment = c == 2 ? TextAlignment.Center : TextAlignment.Left
                };
                Grid.SetRow(hd, 0); Grid.SetColumn(hd, c);
                grid.Children.Add(hd);
            }

            int r = 1;
            foreach (var entry in _s.Catalog)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var nameBox = MakeEditor(entry.Name);
                nameBox.LostFocus += (s, e) => CommitName(entry, nameBox);
                nameBox.GotFocus += (s, e) => Select(entry.Code);

                var patText = new TextBlock
                {
                    Text = entry.Pattern,
                    FontSize = 11,
                    Foreground = DuotabUi.SubForeground,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 2, 0),
                    ToolTip = $"图案 {entry.Pattern}（点「拾取」从图中替换）",
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Cursor = Cursors.Hand
                };
                patText.MouseLeftButtonDown += (s, e) => Select(entry.Code);

                var ratioBox = MakeEditor(entry.Ratio > 0 ? NumStr2(entry.Ratio) : "0");
                ratioBox.LostFocus += (s, e) => CommitRatio(entry, ratioBox);
                ratioBox.GotFocus += (s, e) => Select(entry.Code);

                var colorBtn = new Button
                {
                    Width = 44,
                    Height = 20,
                    Margin = new Thickness(2, 1, 2, 1),
                    FontSize = 10,
                    BorderBrush = DuotabUi.NormalBorder,
                    Cursor = Cursors.Hand,
                    ToolTip = "点击设置填充颜色（按层 = 随图层颜色）"
                };
                SetSwatch(colorBtn, entry);
                colorBtn.Click += (s, e) => ShowColorPopup(colorBtn, entry);

                var layerBox = MakeEditor(entry.Layer);
                layerBox.LostFocus += (s, e) => CommitLayer(entry, layerBox);
                layerBox.GotFocus += (s, e) => Select(entry.Code);

                var preview = DuotabUi.MakePreview(entry);
                preview.PreviewMouseLeftButtonDown += (s, e) => Select(entry.Code);

                // 行内网格列宽必须与外层 grid 完全一致（否则列索引越界、元素全部叠在第 0 列）
                var row = new Grid();
                foreach (var cd in grid.ColumnDefinitions)
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = cd.Width });
                void Put(UIElement el, int c) { Grid.SetColumn(el, c); row.Children.Add(el); }
                Put(nameBox, 0); Put(patText, 1); Put(ratioBox, 2); Put(colorBtn, 3); Put(layerBox, 4); Put(preview, 5);

                var border = new Border
                {
                    Child = row,
                    BorderBrush = DuotabUi.NormalBorder,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Background = Brushes.Transparent,
                    Tag = entry
                };
                border.MouseLeftButtonDown += (s, e) => Select(entry.Code);
                Grid.SetRow(border, r);
                Grid.SetColumn(border, 0);
                Grid.SetColumnSpan(border, grid.ColumnDefinitions.Count);   // 跨全部列，否则被压进第 0 列宽度
                grid.Children.Add(border);
                _rowBorders.Add(new KeyValuePair<CatalogEntry, Border>(entry, border));
                r++;
            }
            _listHost.Children.Add(grid);
            Highlight();
        }

        private static TextBox MakeEditor(string text)
            => new TextBox
            {
                Text = text,
                Height = 22,
                FontSize = 11,
                Margin = new Thickness(2, 1, 2, 1),
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = Brushes.White,
                BorderBrush = DuotabUi.NormalBorder
            };

        /// <summary>常用填充色预设（hex；null = 按层）。</summary>
        private static readonly string[] PresetColors =
        {
            null,
            "#FF0000", "#FFFF00", "#00FF00", "#00FFFF", "#0000FF", "#FF00FF", "#FFFFFF",
            "#333333", "#595959", "#7F7F7F", "#A5A5A5", "#CBCBCB", "#F1F1F1", "#808080", "#C0C0C0"
        };

        private static void SetSwatch(Button btn, CatalogEntry entry)
        {
            if (string.IsNullOrEmpty(entry.Color))
            {
                btn.Content = "按层";
                btn.Background = Brushes.Transparent;
                btn.Foreground = DuotabUi.SubForeground;
            }
            else
            {
                try
                {
                    var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(entry.Color);
                    btn.Content = "";
                    btn.Background = new SolidColorBrush(c);
                    btn.Foreground = Brushes.Black;
                }
                catch { btn.Content = "?"; btn.Background = Brushes.Transparent; }
            }
        }

        /// <summary>色板弹层：点色块即改条目颜色并存盘。</summary>
        private void ShowColorPopup(Button target, CatalogEntry entry)
        {
            var wrap = new WrapPanel { Width = 9 * 36, Margin = new Thickness(4) };
            Popup popup = null;
            foreach (var hex in PresetColors)
            {
                var b = new Button
                {
                    Width = 30,
                    Height = 22,
                    Margin = new Thickness(1),
                    FontSize = 9,
                    BorderBrush = DuotabUi.NormalBorder,
                    Content = hex == null ? "按层" : "",
                    ToolTip = hex ?? "按层（随图层颜色）"
                };
                if (hex != null)
                {
                    try { b.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)); }
                    catch { b.Background = Brushes.Transparent; }
                }
                else b.Background = Brushes.Transparent;

                var h = hex;
                b.Click += (s, e) =>
                {
                    entry.Color = h;
                    _ext.SaveSettings(_s);
                    popup.IsOpen = false;
                    RebuildList();
                    ShowFeedback($"条目「{entry.Name}」颜色 = {(h ?? "按层")}。");
                };
                wrap.Children.Add(b);
            }
            popup = new Popup
            {
                Child = new Border
                {
                    Child = wrap,
                    Background = DuotabUi.AppBackground,
                    BorderBrush = DuotabUi.NormalBorder,
                    BorderThickness = new Thickness(1)
                },
                PlacementTarget = target,
                Placement = PlacementMode.Bottom,
                StaysOpen = false
            };
            popup.IsOpen = true;
        }

        private void ResetDefaults()
        {
            var r = MessageBox.Show("确定把填充条目恢复为默认目录吗？\n自定义/修改过的条目将全部丢失。",
                "恢复默认", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            _s.Catalog = PicFillSettings.CatalogDefaults();
            _ext.SaveSettings(_s);
            _selectedCode = _s.Catalog.Count > 0 ? _s.Catalog[0].Code : null;
            RebuildList();
            ShowFeedback("已恢复默认填充条目（15 条）。");
        }

        private void CommitName(CatalogEntry entry, TextBox box)
        {
            string v = box.Text?.Trim();
            if (string.IsNullOrEmpty(v) || v == entry.Name) { box.Text = entry.Name; return; }
            entry.Name = v;
            SaveAndRebuild(entry);
        }

        private void CommitRatio(CatalogEntry entry, TextBox box)
        {
            if (double.TryParse((box.Text ?? "").Trim(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double v) && v >= 0)
            {
                if (Math.Abs(v - entry.Ratio) > 1e-12)
                {
                    entry.Ratio = v;
                    SaveAndRebuild(entry);
                    return;
                }
                box.Text = entry.Ratio > 0 ? NumStr2(entry.Ratio) : "0";
                return;
            }
            box.Text = entry.Ratio > 0 ? NumStr2(entry.Ratio) : "0";    // 非法输入回退
        }

        private void CommitLayer(CatalogEntry entry, TextBox box)
        {
            string v = box.Text?.Trim();
            if (string.IsNullOrEmpty(v) || v == entry.Layer) { box.Text = entry.Layer; return; }
            entry.Layer = v;
            SaveAndRebuild(entry);
        }

        private void SaveAndRebuild(CatalogEntry changed)
        {
            _ext.SaveSettings(_s);
            ShowFeedback($"条目「{changed.Name}」已更新（比例 {(changed.Ratio > 0 ? NumStr2(changed.Ratio) : "—")}，图层 {changed.Layer}）。");
        }

        private void Highlight()
        {
            foreach (var kv in _rowBorders)
                kv.Value.Background = kv.Key.Code == _selectedCode ? DuotabUi.SelectBackground : Brushes.Transparent;
        }

        private void Select(string code)
        {
            _selectedCode = code;
            Highlight();
        }

        private void AddEntry()
        {
            var s = _s;
            if (s.Catalog == null) s.Catalog = PicFillSettings.CatalogDefaults();
            var src = s.Catalog.FirstOrDefault(e => e.Code == _selectedCode) ?? s.Catalog.LastOrDefault();
            var ne = (src ?? FillCatalog.Defaults()[0]).Clone();
            ne.Code = FillCatalog.NextCode(s.Catalog);
            ne.Name = "新图案" + (s.Catalog.Count(e => e.Name != null && e.Name.StartsWith("新图案")) + 1);
            s.Catalog.Add(ne);
            _ext.SaveSettings(s);
            _selectedCode = ne.Code;
            RebuildList();
            ShowFeedback($"已新增「{ne.Name}」（可点「拾取」从图中替换图案）。");
        }

        private void RemoveEntry()
        {
            var s = _s;
            if (s.Catalog == null) s.Catalog = PicFillSettings.CatalogDefaults();
            var entry = s.Catalog.FirstOrDefault(e => e.Code == _selectedCode);
            if (entry == null) { ShowFeedback("请先选中要删除的条目。"); return; }
            s.Catalog.Remove(entry);
            if (s.LastCode == entry.Code) s.LastCode = s.Catalog.FirstOrDefault()?.Code ?? "21";
            _ext.SaveSettings(s);
            _selectedCode = null;
            RebuildList();
            ShowFeedback($"已删除「{entry.Name}」。");
        }

        /// <summary>拾取：收集 code → 隐藏宿主窗口 → SendCommand → 命令上下文 GetEntity。</summary>
        private void StartPick()
        {
            if (_selectedCode == null) { ShowFeedback("请先在列表中选中要替换的条目。"); return; }
            var s = _s;
            if (s.Catalog == null) s.Catalog = PicFillSettings.CatalogDefaults();
            if (s.Catalog.All(e => e.Code != _selectedCode)) { ShowFeedback("条目已不存在，请重新选择。"); return; }

            Window host = null;
            try { host = Window.GetWindow(this); } catch { }
            PendingRequest.SubmitPick(_selectedCode, host);
            try
            {
                host?.Hide();                      // 给 CAD 让出焦点，拾取完由命令回调重新 Show
            }
            catch (Exception ex) { Trace.Log("隐藏设置窗口失败", ex); }
            CommandClick.SendCommand(QuickCommand.PickCommand, true);
        }

        private void ApplyAlias()
        {
            try
            {
                string alias = _ext.ApplyAlias(_aliasBox.Text);
                _aliasBox.Text = alias;
                ShowFeedback($"已生效：在 CAD 命令行输入 {alias} 回车即可打开图层填充面板。");
            }
            catch (Exception ex)
            {
                _feedback.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));
                _feedback.Text = "应用失败：" + ex.Message;
            }
        }

        private static string NumStr2(double v)
            => v == Math.Floor(v) && Math.Abs(v) < 1e12 ? ((long)v).ToString() : v.ToString("G12");
    }

    // ========================================================================
    //  Duotab UI 样式基准
    //  ========================================================================
    internal static class DuotabUi
    {
        public static readonly SolidColorBrush AppBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush NormalBackground = Freeze(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush NormalBorder = Freeze(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush HoverBackground = Freeze(0xF6, 0xF6, 0xF6);
        public static readonly SolidColorBrush PressedBackground = Freeze(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush Blue = Freeze(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush SubForeground = Freeze(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush ForegroundBrush = Freeze(0x00, 0x00, 0x00);
        public static readonly SolidColorBrush SelectBackground = Freeze(0xE2, 0xEE, 0xF7);

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var b2 = new SolidColorBrush(Color.FromRgb(r, g, b));
            b2.Freeze();
            return b2;
        }

        private static ControlTemplate _buttonTemplate;

        public static ControlTemplate ButtonTemplate()
        {
            if (_buttonTemplate != null) return _buttonTemplate;
            var fBorder = new FrameworkElementFactory(typeof(Border), "Bd");
            fBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            fBorder.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            fBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            fBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            fBorder.SetValue(Border.SnapsToDevicePixelsProperty, true);

            var fPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            fPresenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,
                new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            fPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty,
                new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            fBorder.AppendChild(fPresenter);

            var t = new ControlTemplate(typeof(Button)) { VisualTree = fBorder };

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverBackground, "Bd"));
            t.Triggers.Add(hover);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, PressedBackground, "Bd"));
            t.Triggers.Add(pressed);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty, global::DuotabUi.UiKit.WeakForeground));
            t.Triggers.Add(disabled);

            t.Seal();
            _buttonTemplate = t;
            return t;
        }

        public static Button MakeButton(string content, double width = double.NaN,
            string toolTip = null, Thickness? margin = null)
        {
            var b = new Button
            {
                Content = content,
                Height = 28,
                FocusVisualStyle = null,
                Template = ButtonTemplate(),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Foreground = ForegroundBrush,
                Background = NormalBackground,
                BorderBrush = NormalBorder,
                ToolTip = toolTip
            };
            if (!double.IsNaN(width)) b.Width = width;
            if (margin.HasValue) b.Margin = margin.Value;
            return b;
        }

        /// <summary>图案预览控件（名称+预览两列的右列）。</summary>
        public static FrameworkElement MakePreview(CatalogEntry entry)
        {
            ImageSource img = null;
            try { img = PatLib.Preview(entry); }
            catch (Exception ex) { Trace.Log("预览渲染失败 " + entry.Pattern, ex); }
            var image = new Image
            {
                Source = img,
                Width = 100,
                Height = 22,
                Stretch = Stretch.Fill,
                VerticalAlignment = VerticalAlignment.Center
            };
            return new Border
            {
                Child = image,
                BorderBrush = NormalBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Background = Brushes.White,
                SnapsToDevicePixels = true
            };
        }

        public static TextBlock MakeLabel(string text)
            => new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = SubForeground,
                VerticalAlignment = VerticalAlignment.Center
            };
    }

    // ========================================================================
    //  图标：填充（方框 + 斜线纹理）
    //  ========================================================================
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

            GeometryDrawing Rect(double x, double y, double w, double h, string fill, string stroke, double penW)
            {
                var geo = System.Windows.Media.Geometry.Parse(
                    $"M{x},{y} L{x + w},{y} L{x + w},{y + h} L{x},{y + h} Z");
                geo.Freeze();
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fill));
                brush.Freeze();
                var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke)), penW);
                pen.Freeze();
                var dg = new GeometryDrawing { Geometry = geo, Brush = brush, Pen = pen };
                dg.Freeze();
                g.Children.Add(dg);
                return dg;
            }

            Rect(3, 3, 18, 18, "#FFF3F6FA", "#0063B1", 1.4);
            for (int i = 0; i < 5; i++)
            {
                double o = 5 + i * 3.5;
                var line = System.Windows.Media.Geometry.Parse($"M3,{o} L{o},3");
                line.Freeze();
                var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1)), 1);
                pen.Freeze();
                var dg = new GeometryDrawing { Geometry = line, Pen = pen };
                dg.Freeze();
                g.Children.Add(dg);
            }
            g.Freeze();
            _group = g;

            var img = new DrawingImage(g);
            img.Freeze();
            _image = img;
        }
    }
}

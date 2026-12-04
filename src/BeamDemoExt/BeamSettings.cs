// ============================================================================
//  BeamDemoExt —— 设置模型 + 快捷命令注册（对齐 SteelBeamExt 的做法）
//
//  · 8 种梁各占一个快捷命令：直梁 LL1~LL4 / 弧梁 LH1~LH4（可在设置页改）
//  · 工具命令（BDDM/BDDW/BDDNUM/BDDX）别名可在设置页改
//  · 设置持久化到 %LocalAppData%\BeamDemoExt\settings.json
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Autodesk.AutoCAD.Internal;

namespace BeamDemoExt
{
    // ========================================================================
    //  梁类型定义（每个类型 = 一个快捷命令）
    // ========================================================================
    [DataContract]
    public class BeamTypeDef
    {
        /// <summary>稳定标识：LL_F1..LL_F4（直梁）/ LL_H1..LL_H4（弧梁），改快捷键不影响。</summary>
        [DataMember] public string Key { get; set; } = "";
        /// <summary>设置页显示名：两端刚接 / 一端刚接 / 两端铰接 / 刚接悬挑 / 弧梁@...</summary>
        [DataMember] public string Name { get; set; } = "";
        /// <summary>CAD 快捷命令（命令名即该字符串），出厂 LL1~LL4 / LH1~LH4。</summary>
        [DataMember] public string Alias { get; set; } = "";
        /// <summary>true = 弧梁（三点：起点、弧中点、终点）。</summary>
        [DataMember] public bool IsArc { get; set; }
        /// <summary>true = 双线（有梁宽、端部刚接/铰接符号），false = 单线（按比例系数出线）。</summary>
        [DataMember] public bool DoubleLine { get; set; } = true;
    }

    // ========================================================================
    //  工具命令别名（BDDT/BDDM/BDDREGEN/BDDW/BDDNUM）
    // ========================================================================
    [DataContract]
    public class CmdAliasDef
    {
        /// <summary>稳定标识：TYPE/MODE/REGEN/WIDTH/NUM。</summary>
        [DataMember] public string Key { get; set; } = "";
        /// <summary>设置页显示名。</summary>
        [DataMember] public string Name { get; set; } = "";
        /// <summary>CAD 快捷命令，出厂 BDDT/BDDM/BDDREGEN/BDDW/BDDNUM。</summary>
        [DataMember] public string Alias { get; set; } = "";
    }

    // ========================================================================
    //  设置根对象
    // ========================================================================
    [DataContract]
    public class DemoSettings
    {
        /// <summary>梁宽（双线，图面单位）。</summary>
        [DataMember] public double BeamWidth { get; set; } = 200;
        /// <summary>比例系数 S（单线）。</summary>
        [DataMember] public double Scale { get; set; } = 100;
        /// <summary>梁编号文字（全局，新画梁的默认编号内容，对应 SteelBeamExt ff1_lbh）。</summary>
        [DataMember] public string NumberText { get; set; } = "GL1";
        /// <summary>是否显示梁编号（全局：梁宽窗口复选框 / 设置页）。</summary>
        [DataMember] public bool ShowNumber { get; set; } = true;
        /// <summary>单线模式（全局：勾选后画梁命令都出单线；不勾=双线）。</summary>
        [DataMember] public bool SingleMode { get; set; } = false;
        /// <summary>延长梁线（BDDX）的边界图层，逗号/分号分隔（如钢梁边、钢柱）。
        /// 默认含实线与虚线：双线梁体在虚线层、单线梁体在实线层。</summary>
        [DataMember] public string BoundaryLayers { get; set; } =
            "S-通用-钢主梁-实线,S-通用-钢次梁-实线,S-通用-钢主梁-虚线,S-通用-钢次梁-虚线";
        /// <summary>延长梁线（BDDX）单端最大延长长度，超过则该梁不修改。</summary>
        [DataMember] public double MaxExtendLen { get; set; } = 500;
        [DataMember] public List<BeamTypeDef> Types { get; set; } = DefaultTypes();
        [DataMember] public List<CmdAliasDef> Commands { get; set; } = DefaultCommands();

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "BeamDemoExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        /// <summary>8 种梁：直梁 4（LL1~LL4）+ 弧梁 4（LH1~LH4）。</summary>
        public static List<BeamTypeDef> DefaultTypes()
        {
            var L = new List<BeamTypeDef>();
            // ---- 直梁（快捷键 LL1~LL4）----
            L.Add(new BeamTypeDef { Key = "LL_F1", Name = "直梁·两端刚接", Alias = "F1", IsArc = false });
            L.Add(new BeamTypeDef { Key = "LL_F2", Name = "直梁·一端刚接", Alias = "F2", IsArc = false });
            L.Add(new BeamTypeDef { Key = "LL_F3", Name = "直梁·两端铰接", Alias = "F3", IsArc = false });
            L.Add(new BeamTypeDef { Key = "LL_F4", Name = "直梁·刚接悬挑", Alias = "F4", IsArc = false });
            // ---- 弧梁（快捷键 LH1~LH4）----
            L.Add(new BeamTypeDef { Key = "LL_H1", Name = "弧梁·两端刚接", Alias = "FF1", IsArc = true });
            L.Add(new BeamTypeDef { Key = "LL_H2", Name = "弧梁·一端刚接", Alias = "FF2", IsArc = true });
            L.Add(new BeamTypeDef { Key = "LL_H3", Name = "弧梁·两端铰接", Alias = "FF3", IsArc = true });
            L.Add(new BeamTypeDef { Key = "LL_H4", Name = "弧梁·刚接悬挑", Alias = "FF4", IsArc = true });
            return L;
        }

        /// <summary>工具命令（别名可改；端部切换/重生成不注册快捷命令，功能经夹点/内部调用）。</summary>
        public static List<CmdAliasDef> DefaultCommands()
        {
            return new List<CmdAliasDef>
            {
                new CmdAliasDef { Key = "MODE",  Name = "切换单双线",     Alias = "BDDM" },
                new CmdAliasDef { Key = "WIDTH", Name = "设置梁宽/比例",  Alias = "BDDW" },
                new CmdAliasDef { Key = "NUM",   Name = "恢复编号文本",   Alias = "BDDNUM" },
                new CmdAliasDef { Key = "EXTEND", Name = "延伸梁线",      Alias = "BDDX" },
                new CmdAliasDef { Key = "CONVERT", Name = "转换旧梁",     Alias = "BDDCVT" },
            };
        }

        /// <summary>命令名规范化：去空格 / 去前导 C: / 只留字母数字下划线 / 大写 / 不能以数字开头。</summary>
        public static string NormalizeAlias(string s, string fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            var sb = new StringBuilder();
            foreach (char c in s)
                if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
            string r = sb.ToString().ToUpperInvariant();
            if (r.Length == 0) return fallback;
            if (char.IsDigit(r[0])) r = "B" + r;
            return r.Length > 30 ? r.Substring(0, 30) : r;
        }

        /// <summary>表内别名去重（同名的自动加序号）。</summary>
        public static void NormalizeAliases(List<BeamTypeDef> types, List<CmdAliasDef> cmds)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (types != null)
                for (int i = 0; i < types.Count; i++)
                {
                    var t = types[i];
                    if (t == null) continue;
                    string b = NormalizeAlias(t.Alias, "LL" + (i + 1));
                    string a = b; int n = 2;
                    while (!used.Add(a)) a = b + (n++);
                    t.Alias = a;
                }
            if (cmds != null)
                for (int i = 0; i < cmds.Count; i++)
                {
                    var c = cmds[i];
                    if (c == null) continue;
                    string b = NormalizeAlias(c.Alias, "BDDCMD" + (i + 1));
                    string a = b; int n = 2;
                    while (!used.Add(a)) a = b + (n++);
                    c.Alias = a;
                }
        }

        public static DemoSettings Load(string path)
        {
            DemoSettings s = null;
            if (File.Exists(path))
            {
                try
                {
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path))))
                        s = (DemoSettings)new DataContractJsonSerializer(typeof(DemoSettings)).ReadObject(ms);
                }
                catch { s = null; }   // 坏配置绝不崩扩展
            }
            if (s == null) s = new DemoSettings();
            if (s.BeamWidth <= 0) s.BeamWidth = 200;
            if (s.Scale <= 0) s.Scale = 100;
            if (s.MaxExtendLen <= 0) s.MaxExtendLen = 500;
            if (string.IsNullOrWhiteSpace(s.NumberText)) s.NumberText = "GL1";
            if (string.IsNullOrWhiteSpace(s.BoundaryLayers))
                s.BoundaryLayers = "S-通用-钢主梁-实线,S-通用-钢次梁-实线";
            // 类型表校验：缺失/空 Key 时整体换默认表
            if (s.Types == null || s.Types.Count != 8 || s.Types.Any(t => t == null || string.IsNullOrEmpty(t.Key)))
                s.Types = DefaultTypes();
            if (s.Commands == null || s.Commands.Any(c => c == null || string.IsNullOrEmpty(c.Key)))
                s.Commands = DefaultCommands();
            else
            {
                // 兼容旧配置：缺哪个 Key 补哪个（如新增的 CONVERT 转换旧梁），不覆盖用户改过的别名
                foreach (var def in DefaultCommands())
                    if (!s.Commands.Any(c => string.Equals(c.Key, def.Key, StringComparison.OrdinalIgnoreCase)))
                        s.Commands.Add(def);
            }
            foreach (var t in s.Types)
                if (string.IsNullOrWhiteSpace(t.Name)) t.Name = t.Key;
            // v1.7.6 默认别名迁移：直梁 LL1~4→F1~4、弧梁 LH1~4→FF1~4（仅当仍是旧默认值，不覆盖用户自定义）
            var oldDefault = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "LL_F1", "LL1" }, { "LL_F2", "LL2" }, { "LL_F3", "LL3" }, { "LL_F4", "LL4" },
                { "LL_H1", "LH1" }, { "LL_H2", "LH2" }, { "LL_H3", "LH3" }, { "LL_H4", "LH4" },
            };
            var newDefault = DefaultTypes();
            foreach (var t in s.Types)
            {
                string od;
                if (t != null && oldDefault.TryGetValue(t.Key ?? "", out od) &&
                    string.Equals(t.Alias, od, StringComparison.OrdinalIgnoreCase))
                {
                    var nd = newDefault.FirstOrDefault(x => x.Key == t.Key);
                    if (nd != null) t.Alias = nd.Alias;
                }
            }
            foreach (var c in s.Commands)
                if (string.IsNullOrWhiteSpace(c.Name)) c.Name = c.Key;
            NormalizeAliases(s.Types, s.Commands);
            return s;
        }

        /// <summary>边界图层解析（支持 ，, ; ； 分隔，忽略空项）。</summary>
        public string[] BoundaryLayerList()
        {
            if (string.IsNullOrWhiteSpace(BoundaryLayers)) return new string[0];
            return BoundaryLayers
                .Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public void Save(string path)
        {
            if (Types == null || Types.Count == 0) Types = DefaultTypes();
            if (Commands == null || Commands.Count == 0) Commands = DefaultCommands();
            NormalizeAliases(Types, Commands);
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(DemoSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()));
            }
        }
    }

    // ========================================================================
    //  快捷命令注册：每个梁类型 / 工具命令一个别名，改完设置立即重注册
    // ========================================================================
    internal static class DemoCommandRegistry
    {
        private static readonly List<string> _aliases = new List<string>();

        public static void RegisterAll(DemoSettings s)
        {
            UnregisterAll();
            if (s == null) return;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (s.Types != null)
                for (int i = 0; i < s.Types.Count; i++)
                {
                    var t = s.Types[i];
                    if (t == null) continue;
                    string alias = DemoSettings.NormalizeAlias(t.Alias, "LL" + (i + 1));
                    if (!used.Add(alias)) continue;
                    int idx = i;
                    try
                    {
                        try { Autodesk.AutoCAD.Internal.Utils.RemoveCommand("Duotab", alias); } catch { }
                        // (CommandFlags)0 = Modal：模型空间/布局空间都能用
                        Autodesk.AutoCAD.Internal.Utils.AddCommand("Duotab", alias, alias, (Autodesk.AutoCAD.Runtime.CommandFlags)0,
                            new CommandCallback(() => BeamDemoClass.RunByIndex(idx)));
                        _aliases.Add(alias);
                    }
                    catch (Exception ex) { Trace.Log("AddCommand " + alias, ex); }
                }

            if (s.Commands != null)
                foreach (var c in s.Commands)
                {
                    if (c == null) continue;
                    string alias = DemoSettings.NormalizeAlias(c.Alias, "BDDCMD");
                    if (!used.Add(alias)) continue;
                    string key = c.Key;
                    try
                    {
                        try { Autodesk.AutoCAD.Internal.Utils.RemoveCommand("Duotab", alias); } catch { }
                        Autodesk.AutoCAD.Internal.Utils.AddCommand("Duotab", alias, alias, (Autodesk.AutoCAD.Runtime.CommandFlags)0,
                            new CommandCallback(() => BeamDemoClass.RunToolByKey(key)));
                        _aliases.Add(alias);
                    }
                    catch (Exception ex) { Trace.Log("AddCommand " + alias, ex); }
                }
        }

        public static void UnregisterAll()
        {
            foreach (string a in _aliases)
            {
                try { Autodesk.AutoCAD.Internal.Utils.RemoveCommand("Duotab", a); } catch { }
            }
            _aliases.Clear();
        }

        public static string AliasesText()
        {
            return _aliases.Count == 0 ? "（无）" : string.Join(" / ", _aliases);
        }
    }

}

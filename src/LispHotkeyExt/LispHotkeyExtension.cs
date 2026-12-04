// ============================================================================
//  LispHotkeyExt —— AutoCAD Duotab 扩展：自定义 LISP 快捷命令
//
//  · 设置页（Duotab 扩展管理 → 设置）：三列可编辑表格 名称 | 快捷命令 | 编辑
//  · 「编辑」打开独立 WPF 代码编辑框：AutoLISP 简易语法高亮 + 代码检查
//    （括号配对、字符串闭合、空代码），不合格不允许保存
//  · 「保存并应用」：校验 → 存盘 → 重新注册全部快捷命令（模型/布局空间均可）
//  · 命令回调里 SendStringToExecute 执行 LISP（命令上下文，不在 WPF 回调里碰 Editor）
//  · 默认条目：OranceTools 中的视口 / 在位编辑块 / 选择上一个选择集
//
//  打包：python pack_dtx.py bin/Release/LispHotkeyExt.dll LispHotkey.dtx
// ============================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using Class;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using Path = System.IO.Path;

namespace LispHotkeyExt
{
    // ========================================================================
    //  Trace：%TEMP%\LispHotkeyExt_trace.log
    // ========================================================================
    internal static class Trace
    {
        private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "LispHotkeyExt_trace.log");
        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? "\n    " + ex : "") + "\n", Encoding.UTF8);
            }
            catch { }
        }
    }

    // ========================================================================
    //  数据模型（属性，非字段）
    // ========================================================================
    [DataContract]
    public class HotkeyItem : INotifyPropertyChanged
    {
        private string _name = "", _alias = "", _code = "";
        [DataMember] public string Name { get => _name; set { _name = value ?? ""; On(nameof(Name)); } }
        [DataMember] public string Alias { get => _alias; set { _alias = value ?? ""; On(nameof(Alias)); } }
        [DataMember] public string Code { get => _code; set { _code = value ?? ""; On(nameof(Code)); On(nameof(CodePreview)); } }
        public string CodePreview => Regex.Replace(Code ?? "", @"\s+", " ").Trim();

        public HotkeyItem Clone() => new HotkeyItem { Name = Name, Alias = Alias, Code = Code };

        public event PropertyChangedEventHandler PropertyChanged;
        private void On(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    [DataContract]
    public class ExtensionSettings
    {
        [DataMember] public int Version { get; set; } = 1;
        /// <summary>执行面板的快捷命令（空 = 不注册，只能从扩展列表打开）。</summary>
        [DataMember] public string PanelAlias { get; set; } = "LSPP";
        [DataMember] public List<HotkeyItem> Items { get; set; } = DefaultItems();

        public static string DefaultPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "LispHotkeyExt");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public void Save(string path)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ExtensionSettings)).WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
            }
        }

        public static ExtensionSettings Load(string path)
        {
            ExtensionSettings s = null;
            try
            {
                if (File.Exists(path))
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path, Encoding.UTF8))))
                        s = (ExtensionSettings)new DataContractJsonSerializer(typeof(ExtensionSettings)).ReadObject(ms);
            }
            catch (Exception ex) { Trace.Log("配置读取失败，回退默认", ex); s = null; }
            if (s == null) s = new ExtensionSettings();
            if (s.Items == null) s.Items = DefaultItems();
            if (s.PanelAlias == null) s.PanelAlias = "LSPP";   // 旧配置无此字段 → 默认
            return s;
        }

        /// <summary>出厂默认：逐字对应 orancetools2026 中框选的功能。</summary>
        public static List<HotkeyItem> DefaultItems() => new List<HotkeyItem>
        {
            new HotkeyItem { Name = "选择上一个选择集", Alias = "QQ",  Code = "(sssetfirst nil (ssget \"P\"))" },
            new HotkeyItem { Name = "左右双视口",       Alias = "SKX", Code = "(command \"._vports\" \"2\" \"V\")" },
            new HotkeyItem { Name = "上下双视口",       Alias = "",    Code = "(command \"._vports\" \"2\" \"H\")" },
            new HotkeyItem { Name = "视口合并",         Alias = "",    Code = "(command \"._vports\" \"J\")" },
            new HotkeyItem { Name = "关闭其余视口",     Alias = "SKG", Code = "(command \"._vports\" \"SI\")" },
            new HotkeyItem { Name = "在位编辑块",       Alias = "R1",  Code = "(command \"._REFEDIT\")" },
            new HotkeyItem { Name = "在位编辑块-添加对象", Alias = "R2", Code = "(command \"._REFSET\" \"A\")" },
            new HotkeyItem { Name = "在位编辑块-删除对象", Alias = "R22", Code = "(command \"._REFSET\" \"R\")" },
            new HotkeyItem { Name = "退出在位编辑块",   Alias = "R3",  Code = "(command \"._REFCLOSE\")" },
            new HotkeyItem { Name = "更改为当前图层",   Alias = "1V",  Code = "(command \"._laycur\")" },
            new HotkeyItem { Name = "外部参照",         Alias = "",    Code = "(command \"._EXTERNALREFERENCES\")" },
            new HotkeyItem { Name = "关闭不打印图层",   Alias = "BDYG", Code =
@";; 先打开全部图层，再关闭不打印图层
(vl-load-com)
(command ""_layon"")
(vlax-for vlay (vla-get-layers (vla-get-ActiveDocument (vlax-get-acad-object)))
  (if (= 0 (cdr (assoc 290 (entget (vlax-vla-object->ename vlay)))))
    (vla-put-LayerOn vlay :vlax-false)
  )
)" },
            new HotkeyItem { Name = "仅显示不打印图层", Alias = "BDYX", Code =
@";; 先打开全部图层，再关闭可打印图层
(vl-load-com)
(command ""_layon"")
(vlax-for vlay (vla-get-layers (vla-get-ActiveDocument (vlax-get-acad-object)))
  (if (= 1 (cdr (assoc 290 (entget (vlax-vla-object->ename vlay)))))
    (vla-put-LayerOn vlay :vlax-false)
  )
)" },
            new HotkeyItem { Name = "隐藏实体",         Alias = "YC",  Code =
@"(vl-load-com)
(if (ssget)
  (vlax-for obj (vla-get-activeselectionset (vla-get-activedocument (vlax-get-acad-object)))
    (vla-put-Visible obj :vlax-false)
  )
)" },
            new HotkeyItem { Name = "显示隐藏实体",     Alias = "QX",  Code =
@"(vl-load-com)
(if (ssget ""X"" '((60 . 1)))
  (vlax-for obj (vla-get-activeselectionset (vla-get-activedocument (vlax-get-acad-object)))
    (vla-put-Visible obj :vlax-true)
  )
)" },
            new HotkeyItem { Name = "重置尺寸位置",     Alias = "CZCC", Code =
@";; 选标注，复位文字位置（70/71/72/53 组码）
(if (setq ss (ssget '((0 . ""DIMENSION""))))
  (repeat (setq i (sslength ss))
    (setq ent (entget (ssname ss (setq i (1- i)))))
    (setq ent (subst '(70 . 32) (assoc 70 ent) ent))
    (setq ent (subst '(71 . 5) (assoc 71 ent) ent))
    (setq ent (subst '(72 . 1) (assoc 72 ent) ent))
    (setq ent (subst '(53 . 0) (assoc 53 ent) ent))
    (entmod ent)
  )
)" },
            new HotkeyItem { Name = "批量闭合多段线",   Alias = "JJJ", Code =
@"(vl-load-com)
(setq ss nil hasnopl nil i -1 tj t)
(while (not ss) (setq ss (ssget '((0 . ""ARC,*LINE"")))))
(while (and tj (> (sslength ss) (1+ i)))
  (setq i (1+ i))
  (setq tj (vl-string-search ""Polyline""
             (vla-get-ObjectName (vlax-ename->vla-object (ssname ss i)))))
  (if (null tj) (setq hasnopl t))
)
(if hasnopl
  (command ""_.pedit"" ""m"" ss """" ""y"" ""j"" 1 """")
  (command ""_.pedit"" ""m"" ss """" ""j"" 1 """")
)" },
            new HotkeyItem { Name = "画出当前文件所有图层", Alias = "", Code =
@";; 指定插入点，每个图层画一条线 + 图层名
(vl-load-com)
(setq lays (vla-get-Layers (vla-get-ActiveDocument (vlax-get-acad-object))) outlst nil)
(vlax-for obj lays (setq outlst (cons (vlax-get-property obj 'Name) outlst)))
(if (setq p1 (getpoint ""\n请指定插入点:""))
  (foreach a outlst
    (setq ps1 (polar p1 0 200) ps2 (polar p1 0 350))
    (entmake (list '(0 . ""LINE"") (cons 8 a) (cons 48 0.2) (cons 10 p1) (cons 11 ps1)))
    (entmake (list '(0 . ""TEXT"") (cons 8 a) (cons 1 a) (cons 50 0) (cons 10 ps2) (cons 11 ps2) (cons 72 1) (cons 73 2) (cons 40 20)))
    (setq p1 (polar p1 (* 1.5 pi) 50))
  )
)" },
            new HotkeyItem { Name = "编组选择开关", Alias = "", Code =
@";; 切换 PICKSTYLE（贱人工具箱 Y62）
(if (= (getvar ""PICKSTYLE"") 1)
  (progn (setvar ""PICKSTYLE"" 0) (princ ""\n对象编组模式关闭了。(PICKSTYLE = 0)""))
  (progn (setvar ""PICKSTYLE"" 1) (princ ""\n对象编组模式打开了。(PICKSTYLE = 1)""))
)" },
            new HotkeyItem { Name = "解除标注关联", Alias = "", Code =
@";; 贱人工具箱 Y56
(command ""_.dimdisassociate"")" },
            new HotkeyItem { Name = "打开图纸所在文件夹", Alias = "", Code =
@";; 贱人工具箱 Y96
(startapp ""explorer"" (getvar ""dwgprefix""))" },
            new HotkeyItem { Name = "Z坐标归零", Alias = "", Code =
@";; 贱人工具箱 Y20：移动 +1e99 再 -1e99 压平 Z
(setq cmde (getvar ""cmdecho""))
(setvar ""cmdecho"" 0)
(if (setq ss (ssget))
  (progn
    (command ""_.UCS"" """")
    (command ""_.move"" ss """" '(0 0 1.0e+099) """")
    (command ""_.move"" ""_p"" """" '(0 0 -1.0e+099) """")
  )
)
(setvar ""cmdecho"" cmde)" },
            new HotkeyItem { Name = "前置", Alias = "", Code =
@";; 贱人工具箱 Y63：连续点选对象置于最前
(setq cmde (getvar ""cmdecho""))
(setvar ""cmdecho"" 0)
(while (setq ss (ssget "":S""))
  (command ""_.DRAWORDER"" ss """" ""_F"")
  (princ ""\n所选对象已前置！"")
)
(setvar ""cmdecho"" cmde)" },
            new HotkeyItem { Name = "后置", Alias = "", Code =
@";; 贱人工具箱 Y64：连续点选对象置于最后
(setq cmde (getvar ""cmdecho""))
(setvar ""cmdecho"" 0)
(while (setq ss (ssget "":S""))
  (command ""_.DRAWORDER"" ss """" ""_B"")
  (princ ""\n所选对象已后置！"")
)
(setvar ""cmdecho"" cmde)" },
            new HotkeyItem { Name = "快速建块", Alias = "", Code =
@";; 快速建块：优先调用 C# 版 QKB（QuickBlockExt）；未加载时退回 LISP 版
;; 先选对象再执行，或执行后框选（回车结束）
(if (getcname ""QKB"")
  (command ""QKB"")
  (progn
    (vl-load-com)
    (setq cmde (getvar ""cmdecho""))
    (setvar ""cmdecho"" 0)
    (if (setq ss (ssget))
      (progn
        (setq lo nil hi nil i 0)
        (repeat (sslength ss)
          (vla-GetBoundingBox (vlax-ename->vla-object (ssname ss i)) 'mn 'mx)
          (setq mn (vlax-safearray->list mn) mx (vlax-safearray->list mx))
          (setq lo (if lo (mapcar 'min lo mn) mn))
          (setq hi (if hi (mapcar 'max hi mx) mx))
          (setq i (1+ i))
        )
        (setq bp (list (car lo) (cadr lo) 0.0))
        ;; 块名 = 前缀 + 时间戳（不用顺序号，避免与其它图纸的同名块合并）
        (setq nm (strcat ""BK"" (vl-string-translate ""."" """" (rtos (getvar ""cdate"") 2 6))))
        (setq n 1)
        (while (tblsearch ""BLOCK"" nm)
          (setq nm (strcat ""BK"" (vl-string-translate ""."" """" (rtos (getvar ""cdate"") 2 6)) ""_"" (itoa n)))
          (setq n (1+ n))
        )
        (command ""_.-BLOCK"" nm bp ss """")
        (command ""_.-INSERT"" nm bp 1 1 0)
        (sssetfirst nil (ssadd (entlast)))
        (princ (strcat ""\n已建块："" nm))
      )
      (princ ""\n未选择对象"")
    )
    (setvar ""cmdecho"" cmde)
  )
)" },
        };

        public static string NormalizeAlias(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            s = s.Trim();
            if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            return new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray()).ToUpperInvariant();
        }
    }

    // ========================================================================
    //  AutoLISP 代码检查 + 词法（高亮共用）
    // ========================================================================
    public enum TokKind { Paren, String, Comment, Number, Keyword, Symbol, Quote }

    public struct Tok { public int Start, Length; public TokKind Kind; }

    public static class LispChecker
    {
        public static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "defun","setq","if","cond","progn","while","repeat","foreach","lambda","and","or","not",
            "command","command-s","vl-cmdf","princ","prompt","princ","prin1","print","alert",
            "ssget","sssetfirst","ssname","sslength","ssadd","ssdel","entget","entmod","entmake","entsel","entlast","entnext",
            "getpoint","getstring","getint","getreal","getdist","getvar","setvar","list","car","cdr","cadr","caddr","cons",
            "assoc","nth","length","append","reverse","mapcar","apply","strcat","substr","strlen","itoa","atoi","rtos","atof",
            "vl-load-com","vla-get-activedocument","vlax-get-acad-object","vlax-ename->vla-object","nil","t","quote","function",
            "eq","equal","member","null","minusp","zerop","numberp","listp","vl-catch-all-apply","*error*","exit","quit"
        };

        /// <summary>词法分析：字符串、; 注释、;| |; 块注释、括号、数字、符号。</summary>
        public static List<Tok> Tokenize(string s)
        {
            var list = new List<Tok>();
            int i = 0, n = s.Length;
            while (i < n)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == ';')
                {
                    int st = i;
                    if (i + 1 < n && s[i + 1] == '|')
                    {
                        int e = s.IndexOf("|;", i + 2, StringComparison.Ordinal);
                        i = e < 0 ? n : e + 2;
                    }
                    else { while (i < n && s[i] != '\n') i++; }
                    list.Add(new Tok { Start = st, Length = i - st, Kind = TokKind.Comment });
                    continue;
                }
                if (c == '"')
                {
                    int st = i++;
                    while (i < n && s[i] != '"') { if (s[i] == '\\' && i + 1 < n) i++; i++; }
                    if (i < n) i++;
                    list.Add(new Tok { Start = st, Length = i - st, Kind = TokKind.String });
                    continue;
                }
                if (c == '(' || c == ')') { list.Add(new Tok { Start = i, Length = 1, Kind = TokKind.Paren }); i++; continue; }
                if (c == '\'') { list.Add(new Tok { Start = i, Length = 1, Kind = TokKind.Quote }); i++; continue; }
                {
                    int st = i;
                    while (i < n && !char.IsWhiteSpace(s[i]) && s[i] != '(' && s[i] != ')' && s[i] != '"' && s[i] != ';' && s[i] != '\'') i++;
                    string w = s.Substring(st, i - st);
                    TokKind k = double.TryParse(w, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out _) ? TokKind.Number
                        : Keywords.Contains(w) ? TokKind.Keyword : TokKind.Symbol;
                    list.Add(new Tok { Start = st, Length = i - st, Kind = k });
                }
            }
            return list;
        }

        /// <summary>返回问题列表（空 = 合格）。</summary>
        public static List<string> Check(string code)
        {
            var errs = new List<string>();
            if (string.IsNullOrWhiteSpace(code)) { errs.Add("代码为空"); return errs; }
            int n = code.Length;
            // 字符串 / 块注释闭合
            int i = 0;
            while (i < n)
            {
                char c = code[i];
                if (c == ';')
                {
                    if (i + 1 < n && code[i + 1] == '|')
                    {
                        int e = code.IndexOf("|;", i + 2, StringComparison.Ordinal);
                        if (e < 0) { errs.Add($"第 {LineOf(code, i)} 行：块注释 ;| 未闭合"); return errs; }
                        i = e + 2;
                    }
                    else { while (i < n && code[i] != '\n') i++; }
                    continue;
                }
                if (c == '"')
                {
                    int st = i++;
                    while (i < n && code[i] != '"') { if (code[i] == '\\' && i + 1 < n) i++; i++; }
                    if (i >= n) { errs.Add($"第 {LineOf(code, st)} 行：字符串引号未闭合"); return errs; }
                    i++; continue;
                }
                i++;
            }
            // 括号配对
            var stack = new Stack<int>();
            int top = 0;
            foreach (var t in Tokenize(code))
            {
                if (t.Kind == TokKind.Paren)
                {
                    if (code[t.Start] == '(') { if (stack.Count == 0) top++; stack.Push(t.Start); }
                    else if (stack.Count == 0) errs.Add($"第 {LineOf(code, t.Start)} 行：多余的右括号 )");
                    else stack.Pop();
                }
                else if (stack.Count == 0 && t.Kind != TokKind.Comment)
                    errs.Add($"第 {LineOf(code, t.Start)} 行：括号外的内容 \"{code.Substring(t.Start, t.Length)}\"（应写成 (...) 表达式）");
            }
            foreach (var p in stack.Reverse()) errs.Add($"第 {LineOf(code, p)} 行：左括号 ( 未闭合");
            if (errs.Count == 0 && top == 0) errs.Add("没有任何 (...) 表达式");
            // 空表 () 调用提醒
            if (Regex.IsMatch(code, @"\(\s*\)") && errs.Count == 0) { /* () 即 nil，合法 */ }
            return errs;
        }

        private static int LineOf(string s, int pos)
        {
            int l = 1;
            for (int k = 0; k < pos && k < s.Length; k++) if (s[k] == '\n') l++;
            return l;
        }

        /// <summary>变成可送命令行的一行：去注释、压空白，外包 progn + princ 静默。</summary>
        public static string ToCommandLine(string code)
        {
            var sb = new StringBuilder();
            foreach (var t in Tokenize(code))
            {
                if (t.Kind == TokKind.Comment) continue;
                string w = code.Substring(t.Start, t.Length).Replace("\r", "").Replace("\n", "\\n");
                if (sb.Length > 0 && !(w == ")" || sb[sb.Length - 1] == '(' || sb[sb.Length - 1] == '\'')) sb.Append(' ');
                sb.Append(w);
            }
            return "(progn " + sb + " (princ))\n";
        }
    }

    // ========================================================================
    //  命令注册
    // ========================================================================
    internal static class HotkeyRegistry
    {
        private static readonly Dictionary<string, string> _registered = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void UnregisterAll()
        {
            foreach (var a in _registered.Keys.ToList())
                try { Utils.RemoveCommand("Duotab", a); } catch { }
            _registered.Clear();
        }

        // Modal + UsePickSet + Redraw：保留"先选后执行"的预选集；绝不含 64（NoPaperSpace）
        private const CommandFlags CmdFlags = CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw;
        public const string PanelCmd = "LISPHOTKEY_PANEL";   // 内部：打开执行面板
        public const string RunCmd = "LISPHOTKEY_RUN";       // 内部：执行面板塞进来的代码
        private const string PanelMark = "\u0001PANEL", RunMark = "\u0001RUN";
        /// <summary>面板按钮只收集代码，由 RunCmd 命令回调在命令上下文执行。</summary>
        public static string PendingCode;
        public static Action ShowPanel;
        public static string PanelAlias { get; private set; } = "";

        private static bool AddRaw(string a, string code, List<string> report)
        {
            try
            {
                // (CommandFlags)0 = Modal；绝不用 64（NoPaperSpace）
                Utils.AddCommand("Duotab", a, a, CmdFlags, new CommandCallback(() => Invoke(a)));
                _registered[a] = code;
                return true;
            }
            catch (Exception ex) { Trace.Log("注册失败 " + a, ex); report?.Add($"{a} 注册失败：{ex.Message}"); return false; }
        }

        public static int RegisterAll(IEnumerable<HotkeyItem> items, string panelAlias, List<string> report)
        {
            UnregisterAll();
            int ok = 0;
            AddRaw(PanelCmd, PanelMark, report);
            AddRaw(RunCmd, RunMark, report);
            PanelAlias = ExtensionSettings.NormalizeAlias(panelAlias);
            if (PanelAlias != "" && !_registered.ContainsKey(PanelAlias)) AddRaw(PanelAlias, PanelMark, report);
            foreach (var it in items)
            {
                string alias = ExtensionSettings.NormalizeAlias(it.Alias);
                if (alias == "" || _registered.ContainsKey(alias)) continue;
                if (LispChecker.Check(it.Code).Count > 0) { report?.Add($"{it.Name}：代码不合格，未注册"); continue; }
                try
                {
                    string a = alias;
                    // (CommandFlags)0 = Modal；绝不用 64（NoPaperSpace）
                    Utils.AddCommand("Duotab", a, a, CmdFlags, new CommandCallback(() => Invoke(a)));
                    _registered[a] = it.Code;
                    ok++;
                }
                catch (Exception ex) { Trace.Log("注册失败 " + alias, ex); report?.Add($"{alias} 注册失败：{ex.Message}"); }
            }
            Trace.Log($"注册完成 {ok} 个");
            return ok;
        }

        private static void Invoke(string alias)
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                if (!_registered.TryGetValue(alias, out var code)) return;
                if (code == PanelMark) { ShowPanel?.Invoke(); return; }
                if (code == RunMark)
                {
                    code = PendingCode; PendingCode = null;
                    if (string.IsNullOrWhiteSpace(code)) return;
                }
                doc.SendStringToExecute(LispChecker.ToCommandLine(code), true, false, false);
            }
            catch (Exception ex) { Trace.Log("执行异常 " + alias, ex); }
        }

        /// <summary>该命令名是否已被本扩展之外的命令占用（AutoCAD 内置 / 其它插件 / 其它 LISP 命令）。</summary>
        public static bool IsTakenByOther(string alias)
        {
            if (string.IsNullOrWhiteSpace(alias)) return false;
            try
            {
                if (_registered.ContainsKey(alias)) return false;   // 是本扩展自己注册的，不算冲突
                if (Utils.IsCommandDefined(alias)) return true;
                // IsCommandNameInUse 返回 CommandTypeFlags（枚举，0 = 未使用）
                return Convert.ToInt32(Utils.IsCommandNameInUse(alias)) != 0;
            }
            catch (Exception ex) { Trace.Log("IsCommandDefined 异常 " + alias, ex); return false; }
        }
    }

    // ========================================================================
    //  扩展入口
    // ========================================================================
    public class LispHotkeyClass : IDTExtension, INotifyPropertyChanged
    {
        private static int _live;
        private static LispHotkeyClass _current;
        private ExtensionSettings _settings;
        private readonly string _settingsPath = ExtensionSettings.DefaultPath;

        public string Guid => "3E7B1D54-6C2A-4F0E-A9B8-51D2C6E4F7A3";
        public Version LimitedVersion => new Version("4.0.0.0");
        public Version Version => new Version("1.0.0.0");
        public string Name => "LISP 快捷命令";
        public string Description => "自定义快捷命令 → 执行 AutoLISP 代码";
        public string Author => "OranceTools 移植";
        public string Copyright => "Ⓒ2026";
        public string Url => "";

        public UserControl HeaderView => null;
        public UserControl SettingView => SafeSettingsView();
        // 扩展列表点击 → 关弹层 → 走命令打开执行面板（不在 WPF 回调里直接碰 CAD）
        public RelayCommand Command => new RelayCommand((Action)delegate
        {
            try
            {
                var docWindow = DocumentTab.DocWindow;
                if (docWindow != null)
                    foreach (var popup in XamlTreeHelper.GetChildren<System.Windows.Controls.Primitives.Popup>(docWindow, "")
                             .Where(p => p.Name == "ExtensionListPop"))
                        popup.IsOpen = false;
                CommandClick.SendCommand(HotkeyRegistry.PanelCmd, true);
            }
            catch (Exception ex) { Trace.Log("Command 异常", ex); }
        });

        public ImageSource Icon => IconFactory.Create();
        public DrawingGroup IconDrawing => IconFactory.Drawing;

        private bool _isEnabled = true;
        public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled))); } }
        public string IconText { get; set; } = "";
        public string DxtFilePath { get; set; }
        public string Date { get; set; } = "2026/11/26";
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

        public LispHotkeyClass()
        {
            _live++; _current = this;
            Trace.Log("================ ctor ================");
            try
            {
                _settings = ExtensionSettings.Load(_settingsPath);
                if (DocumentTab.DocWindow != null) DocumentTab.DocWindow.Dispatcher.Invoke(Initial);
                else Initial();
            }
            catch (Exception ex) { Trace.Log("ctor 异常", ex); }
        }

        private void Initial()
        {
            try
            {
                HotkeyRegistry.ShowPanel = () => RunPanel.ShowSingle();
                HotkeyRegistry.RegisterAll(_settings.Items, _settings.PanelAlias, null);
            }
            catch (Exception ex) { Trace.Log("Initial 异常", ex); }
        }

        public void Dispose()
        {
            _live--;
            Trace.Log($"Dispose (_live={_live})");
            if (_live <= 0) { HotkeyRegistry.UnregisterAll(); _current = null; }
        }

        internal static ExtensionSettings CurrentSettings()
            => (_current?._settings ?? ExtensionSettings.Load(ExtensionSettings.DefaultPath));

        /// <summary>保存并重新注册；返回提示文字。</summary>
        internal static string SaveAndApply(List<HotkeyItem> items)
        {
            var s = CurrentSettings();
            s.Items = items.Select(x => x.Clone()).ToList();
            foreach (var it in s.Items) it.Alias = ExtensionSettings.NormalizeAlias(it.Alias);
            s.Save(ExtensionSettings.DefaultPath);
            if (_current != null) _current._settings = s;
            var rep = new List<string>();
            int n = HotkeyRegistry.RegisterAll(s.Items, s.PanelAlias, rep);
            try { RunPanel.RefreshIfOpen(); } catch { }
            try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\nLISP 快捷命令：已生效 {n} 个。"); } catch { }
            return $"已保存，生效 {n} 个命令" + (rep.Count > 0 ? "；" + string.Join("；", rep) : "");
        }

        /// <summary>只改面板快捷命令并立即重新注册；返回规范化后的命令名。</summary>
        internal static string ApplyPanelAlias(string alias)
        {
            var s = CurrentSettings();
            s.PanelAlias = ExtensionSettings.NormalizeAlias(alias);
            s.Save(ExtensionSettings.DefaultPath);
            if (_current != null) _current._settings = s;
            HotkeyRegistry.RegisterAll(s.Items, s.PanelAlias, null);
            try
            {
                Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                    s.PanelAlias == "" ? "\nLISP 快捷命令：面板快捷命令已清空。" : $"\nLISP 快捷命令：面板命令 {s.PanelAlias} 已生效。");
            }
            catch { }
            return s.PanelAlias;
        }

        private UserControl SafeSettingsView()
        {
            try { return new SettingsView(); }
            catch (Exception ex) { Trace.Log("SettingsView 异常", ex); return new UserControl { Content = new TextBlock { Text = "设置页加载失败：" + ex.Message } }; }
        }

        internal static void OpenEditorWindow()
        {
            try
            {
                var w = new Window
                {
                    Title = "LISP 快捷命令",
                    Width = 720, Height = 520,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Content = new SettingsView()
                };
                w.Show();
            }
            catch (Exception ex) { Trace.Log("打开窗口异常", ex); }
        }
    }

    // ========================================================================
    //  基准样式（ui-style-baseline）
    // ========================================================================
    internal static class Ui
    {
        public static readonly SolidColorBrush NormalBackground = F(0xFB, 0xFB, 0xFB);
        public static readonly SolidColorBrush NormalBorder = F(0xE5, 0xE5, 0xE5);
        public static readonly SolidColorBrush Hover = F(0xF6, 0xF6, 0xF6);
        public static readonly SolidColorBrush Pressed = F(0xF0, 0xF0, 0xF0);
        public static readonly SolidColorBrush Blue = F(0x00, 0x63, 0xB1);
        public static readonly SolidColorBrush BlueHover = F(0x00, 0x57, 0x9C);
        public static readonly SolidColorBrush BluePressed = F(0x00, 0x4B, 0x87);
        public static readonly SolidColorBrush Sub = F(0x80, 0x80, 0x80);
        public static readonly SolidColorBrush Red = F(0xD1, 0x34, 0x38);
        public static readonly SolidColorBrush Green = F(0x16, 0x5A, 0x35);

        private static SolidColorBrush F(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

        private static ControlTemplate _t, _tp;
        private static ControlTemplate Template(bool primary)
        {
            if (primary && _tp != null) return _tp;
            if (!primary && _t != null) return _t;
            var bd = new FrameworkElementFactory(typeof(Border), "Bd");
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            var t = new ControlTemplate(typeof(Button)) { VisualTree = bd };
            var h = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            h.Setters.Add(new Setter(Border.BackgroundProperty, primary ? BlueHover : Hover, "Bd")); t.Triggers.Add(h);
            var p = new Trigger { Property = Button.IsPressedProperty, Value = true };
            p.Setters.Add(new Setter(Border.BackgroundProperty, primary ? BluePressed : Pressed, "Bd")); t.Triggers.Add(p);
            var d = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            d.Setters.Add(new Setter(UIElement.OpacityProperty, 0.6)); t.Triggers.Add(d);
            t.Seal();
            return primary ? (_tp = t) : (_t = t);
        }

        public static Button Btn(string text, double w = double.NaN, bool primary = false, string tip = null)
        {
            var b = new Button
            {
                Content = text, Height = 26, Padding = new Thickness(10, 0, 10, 0),
                FocusVisualStyle = null, Template = Template(primary),
                Background = primary ? Blue : NormalBackground,
                BorderBrush = primary ? Blue : NormalBorder,
                Foreground = primary ? Brushes.White : Brushes.Black,
                Margin = new Thickness(0, 0, 6, 0), ToolTip = tip
            };
            if (!double.IsNaN(w)) b.Width = w;
            return b;
        }
    }

    // ========================================================================
    //  设置页：名称 | 快捷命令 | 编辑
    // ========================================================================
    public class SettingsView : UserControl
    {
        private readonly ObservableCollection<HotkeyItem> _items;
        private readonly DataGrid _grid;
        private TextBox _panelBox;
        private readonly TextBlock _feedback = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };

        public SettingsView()
        {
            _items = new ObservableCollection<HotkeyItem>(LispHotkeyClass.CurrentSettings().Items.Select(x => x.Clone()));
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("UI 异常", e.Exception); e.Handled = true; };

            var root = new DockPanel { Margin = new Thickness(4), MinHeight = 320 };

            // top：说明
            var tip = new TextBlock
            {
                Text = "双击单元格编辑名称/快捷命令；点「编辑」修改 LISP 代码。修改后点「保存并应用」即时生效。",
                Foreground = Ui.Sub, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap
            };
            // top：执行面板快捷命令（单独「应用」，即时生效）
            var aliasRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            aliasRow.Children.Add(new TextBlock { Text = "面板快捷命令：", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Sub });
            _panelBox = new TextBox
            {
                Width = 110, Height = 26, VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0), BorderBrush = Ui.NormalBorder, Background = Ui.NormalBackground,
                Text = LispHotkeyClass.CurrentSettings().PanelAlias ?? ""
            };
            aliasRow.Children.Add(_panelBox);
            var pa = Ui.Btn("应用", 64, false, "立即生效：命令行输入该命令打开执行面板（模型/布局空间均可）");
            pa.Click += (s, e) => ApplyPanel();
            aliasRow.Children.Add(pa);
            var openPanel = Ui.Btn("打开面板");
            openPanel.Click += (s, e) => RunPanel.ShowSingle();
            aliasRow.Children.Add(openPanel);
            DockPanel.SetDock(aliasRow, Dock.Top); root.Children.Add(aliasRow);

            DockPanel.SetDock(tip, Dock.Top); root.Children.Add(tip);

            // bottom：按钮 + 反馈
            var bottom = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            var add = Ui.Btn("新增"); add.Click += (s, e) => AddItem();
            var del = Ui.Btn("删除"); del.Click += (s, e) => DeleteSelected();
            var reset = Ui.Btn("恢复默认"); reset.Click += (s, e) => ResetDefault();
            var apply = Ui.Btn("保存并应用", double.NaN, true); apply.Click += (s, e) => SaveApply();
            bar.Children.Add(add); bar.Children.Add(del); bar.Children.Add(reset); bar.Children.Add(apply);
            bottom.Children.Add(bar); bottom.Children.Add(_feedback);
            DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);

            // fill：表格（最后加入，LastChildFill）
            _grid = new DataGrid
            {
                ItemsSource = _items, AutoGenerateColumns = false, CanUserAddRows = false,
                CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
                SelectionMode = DataGridSelectionMode.Single, RowHeight = 28,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = Ui.NormalBorder, BorderBrush = Ui.NormalBorder,
                Background = Brushes.White, FocusVisualStyle = null, MinHeight = 220
            };
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = "名称", Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                Binding = new Binding(nameof(HotkeyItem.Name)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }
            });
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = "快捷命令", Width = 110,
                Binding = new Binding(nameof(HotkeyItem.Alias)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }
            });
            var btnCol = new DataGridTemplateColumn { Header = "编辑", Width = 70 };
            var f = new FrameworkElementFactory(typeof(Button));
            f.SetValue(ContentControl.ContentProperty, "编辑");
            f.SetValue(FrameworkElement.HeightProperty, 22.0);
            f.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 4, 0));
            f.SetValue(Control.BackgroundProperty, Ui.NormalBackground);
            f.SetValue(Control.BorderBrushProperty, Ui.NormalBorder);
            f.SetValue(FrameworkElement.FocusVisualStyleProperty, null);
            f.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                if ((s as FrameworkElement)?.DataContext is HotkeyItem it) EditCode(it);
            }));
            btnCol.CellTemplate = new DataTemplate { VisualTree = f };
            _grid.Columns.Add(btnCol);
            root.Children.Add(_grid);

            Content = root;
        }

        private void ApplyPanel()
        {
            try
            {
                string a = ExtensionSettings.NormalizeAlias(_panelBox.Text);
                var dup = _items.FirstOrDefault(x => a != "" && ExtensionSettings.NormalizeAlias(x.Alias) == a);
                if (dup != null)
                {
                    _feedback.Foreground = Ui.Red;
                    _feedback.Text = $"未应用：{a} 已被「{dup.Name}」占用。";
                    return;
                }
                if (a != "" && HotkeyRegistry.IsTakenByOther(a))
                {
                    _feedback.Foreground = Ui.Red;
                    _feedback.Text = $"未应用：{a} 已被 AutoCAD 或其它插件的同名命令占用，请换一个。";
                    return;
                }
                a = LispHotkeyClass.ApplyPanelAlias(a);
                _panelBox.Text = a;
                _feedback.Foreground = Ui.Blue;
                _feedback.Text = a == "" ? "面板快捷命令已清空（仍可从扩展列表点开面板）。" : $"已生效：命令行输入 {a} 回车打开执行面板。";
            }
            catch (Exception ex)
            {
                Trace.Log("面板快捷命令异常", ex);
                _feedback.Foreground = Ui.Red; _feedback.Text = "应用失败：" + ex.Message;
            }
        }

        private void AddItem()
        {
            var it = new HotkeyItem { Name = "新命令", Alias = "", Code = "(princ \"\\nHello\")" };
            _items.Add(it); _grid.SelectedItem = it; _grid.ScrollIntoView(it);
        }

        private void DeleteSelected()
        {
            if (_grid.SelectedItem is HotkeyItem it) _items.Remove(it);
        }

        private void ResetDefault()
        {
            if (MessageBox.Show("恢复为默认条目？（当前未保存的修改会丢失）", "LISP 快捷命令",
                MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            _items.Clear();
            foreach (var x in ExtensionSettings.DefaultItems()) _items.Add(x);
        }

        private void EditCode(HotkeyItem it)
        {
            try
            {
                var w = new CodeEditorWindow(it.Name, it.Code) { Owner = Window.GetWindow(this) };
                if (w.ShowDialog() == true) it.Code = w.ResultCode;
            }
            catch (Exception ex) { Trace.Log("编辑窗异常", ex); }
        }

        private void SaveApply()
        {
            try
            {
                _grid.CommitEdit(DataGridEditingUnit.Row, true);
                var errs = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var it in _items)
                {
                    string a = ExtensionSettings.NormalizeAlias(it.Alias);
                    if (a == "") continue;   // 空别名 = 不注册
                    if (!seen.Add(a)) errs.Add($"快捷命令 {a} 重复");
                    else if (HotkeyRegistry.IsTakenByOther(a)) errs.Add($"快捷命令 {a} 已被 AutoCAD 或其它插件占用");
                    if (a == ExtensionSettings.NormalizeAlias(_panelBox?.Text)) errs.Add($"快捷命令 {a} 与面板快捷命令冲突");                    var ce = LispChecker.Check(it.Code);
                    if (ce.Count > 0) errs.Add($"「{it.Name}」代码：{ce[0]}");
                }
                if (errs.Count > 0)
                {
                    _feedback.Foreground = Ui.Red;
                    _feedback.Text = "未保存：" + string.Join("；", errs);
                    return;
                }
                string msg = LispHotkeyClass.SaveAndApply(_items.ToList());
                foreach (var it in _items) it.Alias = ExtensionSettings.NormalizeAlias(it.Alias);
                _feedback.Foreground = Ui.Blue;
                _feedback.Text = msg;
            }
            catch (Exception ex)
            {
                Trace.Log("保存异常", ex);
                _feedback.Foreground = Ui.Red; _feedback.Text = "保存失败：" + ex.Message;
            }
        }
    }

    // ========================================================================
    //  代码编辑框：AutoLISP 简易高亮 + 检查
    // ========================================================================
    // 执行面板：名称 | 快捷命令 | 执行（偶尔用、不想设快捷命令的功能点这里）
    public class RunPanel : Window
    {
        private static RunPanel _inst;
        private static bool _autoCloseVal = true;
        private readonly ObservableCollection<HotkeyItem> _all = new ObservableCollection<HotkeyItem>();
        private readonly ICollectionView _view;
        private readonly DataGrid _grid;
        private readonly TextBox _search;

        public static void ShowSingle()
        {
            try
            {
                if (_inst != null)
                {
                    _inst.Reload();
                    if (_inst.WindowState == WindowState.Minimized) _inst.WindowState = WindowState.Normal;
                    _inst.Activate();
                    return;
                }
                _inst = new RunPanel();
                _inst.Closed += (s, e) => _inst = null;
                _inst.Show();
            }
            catch (Exception ex) { Trace.Log("执行面板打开异常", ex); }
        }

        public static void RefreshIfOpen() => _inst?.Reload();

        private RunPanel()
        {
            Title = "LISP 快捷命令 - 执行面板";
            Width = 420; Height = 560; MinWidth = 320; MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false; Topmost = true;
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("执行面板异常", e.Exception); e.Handled = true; };
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; }
            };

            var root = new DockPanel { Margin = new Thickness(8) };

            // top：过滤框（回车执行第一条）
            _search = new TextBox
            {
                Height = 26, VerticalContentAlignment = VerticalAlignment.Center,
                BorderBrush = Ui.NormalBorder, Background = Ui.NormalBackground,
                Margin = new Thickness(0, 0, 0, 6), ToolTip = "按名称 / 快捷命令过滤，回车执行第一条"
            };
            DockPanel.SetDock(_search, Dock.Top); root.Children.Add(_search);

            // bottom：执行后关闭 / 设置 / 关闭
            var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
            var auto = new CheckBox
            {
                Content = "执行后关闭面板", IsChecked = _autoCloseVal,
                VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null
            };
            auto.Click += (s, e) => _autoCloseVal = auto.IsChecked == true;
            DockPanel.SetDock(auto, Dock.Left); bottom.Children.Add(auto);
            var close = Ui.Btn("关闭", 64); close.Margin = new Thickness(6, 0, 0, 0);
            close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Right); bottom.Children.Add(close);
            var set = Ui.Btn("设置", 64); set.Margin = new Thickness(6, 0, 0, 0);
            set.Click += (s, e) => LispHotkeyClass.OpenEditorWindow();
            DockPanel.SetDock(set, Dock.Right); bottom.Children.Add(set);
            DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);

            // fill：列表（最后加入，LastChildFill）
            _view = CollectionViewSource.GetDefaultView(_all);
            _view.Filter = o =>
            {
                string q = _search.Text?.Trim();
                if (string.IsNullOrEmpty(q)) return true;
                var it = (HotkeyItem)o;
                return (it.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || (it.Alias ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            };
            _search.TextChanged += (s, e) => _view.Refresh();
            _search.KeyDown += (s, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Enter) return;
                var first = _view.Cast<HotkeyItem>().FirstOrDefault();
                if (first != null) Run(first);
                e.Handled = true;
            };

            _grid = new DataGrid
            {
                ItemsSource = _view, AutoGenerateColumns = false, IsReadOnly = true,
                CanUserAddRows = false, CanUserDeleteRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                SelectionMode = DataGridSelectionMode.Single, RowHeight = 28,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = Ui.NormalBorder, BorderBrush = Ui.NormalBorder,
                Background = Brushes.White, FocusVisualStyle = null
            };
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = "名称", Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                Binding = new Binding(nameof(HotkeyItem.Name))
            });
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = "快捷命令", Width = 80,
                Binding = new Binding(nameof(HotkeyItem.Alias))
            });
            var col = new DataGridTemplateColumn { Header = "执行", Width = 64 };
            var f = new FrameworkElementFactory(typeof(Button));
            f.SetValue(ContentControl.ContentProperty, "执行");
            f.SetValue(FrameworkElement.HeightProperty, 22.0);
            f.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 4, 0));
            f.SetValue(Control.BackgroundProperty, Ui.NormalBackground);
            f.SetValue(Control.BorderBrushProperty, Ui.NormalBorder);
            f.SetValue(FrameworkElement.FocusVisualStyleProperty, null);
            f.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                if ((s as FrameworkElement)?.DataContext is HotkeyItem it) Run(it);
            }));
            col.CellTemplate = new DataTemplate { VisualTree = f };
            _grid.Columns.Add(col);
            _grid.MouseDoubleClick += (s, e) =>
            {
                if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return;   // 按钮已处理
                if (_grid.SelectedItem is HotkeyItem it) Run(it);
            };
            root.Children.Add(_grid);

            Content = root;
            Reload();
            Loaded += (s, e) => _search.Focus();
        }

        private void Reload()
        {
            _all.Clear();
            foreach (var it in LispHotkeyClass.CurrentSettings().Items) _all.Add(it.Clone());
            _view?.Refresh();
        }

        /// <summary>面板只收集代码 → SendCommand 交回 CAD，在命令回调里执行。</summary>
        private void Run(HotkeyItem it)
        {
            try
            {
                var errs = LispChecker.Check(it.Code);
                if (errs.Count > 0)
                {
                    MessageBox.Show(this, $"「{it.Name}」代码不合格：\n" + string.Join("\n", errs.Take(5)), Title);
                    return;
                }
                HotkeyRegistry.PendingCode = it.Code;
                if (_autoCloseVal) Close();
                CommandClick.SendCommand(HotkeyRegistry.RunCmd, true);
            }
            catch (Exception ex) { Trace.Log("面板执行异常 " + it?.Name, ex); }
        }

        private static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && !(d is T))
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }
    }

    public class CodeEditorWindow : Window
    {
        private readonly RichTextBox _box;
        private readonly TextBlock _status = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        private readonly DispatcherTimer _timer;
        private bool _painting;
        public string ResultCode { get; private set; }

        private static readonly Brush CString = Frz("#FFA31515"), CComment = Frz("#FF008000"),
            CNumber = Frz("#FF098658"), CKeyword = Frz("#FF0000FF"), CQuote = Frz("#FFAF00DB");
        private static readonly Brush[] CParen = { Frz("#FF795E26"), Frz("#FF0261BF"), Frz("#FFAF00DB"), Frz("#FF165A35") };
        private static Brush Frz(string c) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(c); b.Freeze(); return b; }

        public CodeEditorWindow(string name, string code)
        {
            Title = "编辑 LISP 代码 - " + name;
            Width = 680; Height = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Dispatcher.UnhandledException += (s, e) => { Trace.Log("编辑框异常", e.Exception); e.Handled = true; };

            var root = new DockPanel { Margin = new Thickness(10) };

            var bottom = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var fmt = Ui.Btn("检查"); fmt.Click += (s, e) => RunCheck(true);
            var ok = Ui.Btn("确定", 72, true); ok.Click += (s, e) => Confirm();
            var cancel = Ui.Btn("取消", 72); cancel.Click += (s, e) => { DialogResult = false; };
            bar.Children.Add(fmt); bar.Children.Add(ok); bar.Children.Add(cancel);
            bottom.Children.Add(_status); bottom.Children.Add(bar);
            DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);

            _box = new RichTextBox
            {
                FontFamily = new FontFamily("Consolas, JetBrains Mono, 微软雅黑"), FontSize = 14,
                AcceptsReturn = true, AcceptsTab = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderBrush = Ui.NormalBorder, Padding = new Thickness(4), FocusVisualStyle = null
            };
            _box.Document.PageWidth = 4000;   // 不自动换行
            _box.Document.Blocks.Clear();
            _box.Document.Blocks.Add(new Paragraph(new Run(code ?? "")) { Margin = new Thickness(0) });
            root.Children.Add(_box);
            Content = root;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _timer.Tick += (s, e) => { _timer.Stop(); Highlight(); RunCheck(false); };
            _box.TextChanged += (s, e) => { if (!_painting) { _timer.Stop(); _timer.Start(); } };
            Loaded += (s, e) => { Highlight(); RunCheck(false); _box.Focus(); };
        }

        private string GetText()
        {
            var r = new TextRange(_box.Document.ContentStart, _box.Document.ContentEnd);
            string t = r.Text.Replace("\r\n", "\n");
            return t.EndsWith("\n") ? t.Substring(0, t.Length - 1) : t;
        }

        /// <summary>整体重绘：保存光标字符偏移 → 重建单段落 Run → 恢复光标。</summary>
        private void Highlight()
        {
            try
            {
                _painting = true;
                string text = GetText();
                int caret = new TextRange(_box.Document.ContentStart, _box.CaretPosition).Text.Replace("\r\n", "\n").Length;

                var para = new Paragraph { Margin = new Thickness(0) };
                int pos = 0, depth = 0;
                foreach (var t in LispChecker.Tokenize(text))
                {
                    if (t.Start > pos) AddText(para, text.Substring(pos, t.Start - pos), null);
                    string w = text.Substring(t.Start, t.Length);
                    Brush b = null;
                    switch (t.Kind)
                    {
                        case TokKind.String: b = CString; break;
                        case TokKind.Comment: b = CComment; break;
                        case TokKind.Number: b = CNumber; break;
                        case TokKind.Keyword: b = CKeyword; break;
                        case TokKind.Quote: b = CQuote; break;
                        case TokKind.Paren:
                            if (w == "(") { b = CParen[depth % CParen.Length]; depth++; }
                            else { depth = Math.Max(0, depth - 1); b = CParen[depth % CParen.Length]; }
                            break;
                    }
                    AddText(para, w, b);
                    pos = t.Start + t.Length;
                }
                if (pos < text.Length) AddText(para, text.Substring(pos), null);

                _box.Document.Blocks.Clear();
                _box.Document.Blocks.Add(para);
                _box.CaretPosition = PositionAt(caret) ?? _box.Document.ContentEnd;
            }
            catch (Exception ex) { Trace.Log("高亮异常", ex); }
            finally { _painting = false; }
        }

        private static void AddText(Paragraph p, string s, Brush b)
        {
            var parts = s.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) p.Inlines.Add(new LineBreak());
                if (parts[i].Length > 0) { var r = new Run(parts[i]); if (b != null) r.Foreground = b; p.Inlines.Add(r); }
            }
        }

        private TextPointer PositionAt(int offset)
        {
            var nav = _box.Document.ContentStart;
            int count = 0;
            while (nav != null)
            {
                var ctx = nav.GetPointerContext(LogicalDirection.Forward);
                if (ctx == TextPointerContext.Text)
                {
                    string run = nav.GetTextInRun(LogicalDirection.Forward);
                    if (count + run.Length >= offset) return nav.GetPositionAtOffset(offset - count);
                    count += run.Length;
                }
                else if (ctx == TextPointerContext.EmbeddedElement ||
                         (ctx == TextPointerContext.ElementStart && nav.GetAdjacentElement(LogicalDirection.Forward) is LineBreak))
                {
                    if (count + 1 > offset) return nav;
                    count += 1;
                    if (ctx == TextPointerContext.ElementStart)
                    {   // 跳过整个 LineBreak 元素
                        nav = ((LineBreak)nav.GetAdjacentElement(LogicalDirection.Forward)).ElementEnd;
                        continue;
                    }
                }
                if (ctx == TextPointerContext.None) break;
                nav = nav.GetNextContextPosition(LogicalDirection.Forward);
            }
            return null;
        }

        private bool RunCheck(bool verbose)
        {
            var errs = LispChecker.Check(GetText());
            if (errs.Count == 0)
            {
                _status.Foreground = Ui.Green;
                _status.Text = verbose ? "✔ 检查通过：括号配对、字符串闭合均正常。" : "✔ 代码合格";
                return true;
            }
            _status.Foreground = Ui.Red;
            _status.Text = "✘ " + string.Join("\n✘ ", errs.Take(6));
            return false;
        }

        private void Confirm()
        {
            _timer.Stop();
            if (!RunCheck(true)) return;   // 不合格不允许保存
            ResultCode = GetText();
            DialogResult = true;
        }
    }

    // ========================================================================
    //  图标：λ 字形
    // ========================================================================
    internal static class IconFactory
    {
        private static DrawingGroup _g; private static ImageSource _img;
        public static DrawingGroup Drawing { get { Ensure(); return _g; } }
        public static ImageSource Create() { Ensure(); return _img; }
        private static void Ensure()
        {
            if (_g != null) return;
            var g = new DrawingGroup();
            var bg = new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x00, 0x63, 0xB1)), null,
                new RectangleGeometry(new Rect(0, 0, 24, 24), 5, 5));
            g.Children.Add(bg);
            var lam = new GeometryDrawing(null, new Pen(Brushes.White, 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Geometry.Parse("M7,5 L9,5 L17,19 M12,11 L7,19"));
            g.Children.Add(lam);
            g.Freeze(); _g = g;
            var img = new DrawingImage(g); img.Freeze(); _img = img;
        }
    }
}

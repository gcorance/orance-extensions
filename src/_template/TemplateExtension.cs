// ============================================================================
//  TemplateExt —— AutoCAD Duotab 扩展骨架
//  复制本文件后全局替换：TemplateExt / TemplateClass / TEMPLATE_CMD / TPL
//  统一原则详见 docs/开发规范.md（多实例防护 / CommandFlags 0 /
//  回调 try-catch / UI 回调与命令上下文分离 / Trace 日志）
// ============================================================================

using System;
using System.ComponentModel;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Internal;
using Duotab.Class;
using Duotab.DocumentTab;
using Duotab.ViewModel;

namespace TemplateExt
{
    /// <summary>跟踪日志：%TEMP%\TemplateExt_trace.log，每步即写即刷。</summary>
    internal static class Trace
    {
        private static readonly string Path =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TemplateExt_trace.log");

        public static void Log(string msg, Exception ex = null)
        {
            try
            {
                System.IO.File.AppendAllText(Path,
                    $"{DateTime.Now:HH:mm:ss.fff}  {msg}" +
                    (ex != null ? $"\n    {ex}" : "") + "\n",
                    System.Text.Encoding.UTF8);
            }
            catch { /* 日志失败不影响主流程 */ }
        }
    }

    /// <summary>UI 只收集请求；真正动 Editor 的操作必须由命令回调在命令上下文执行。</summary>
    public class PendingRequest
    {
        public string Payload;
    }

    public class TemplateClass : IDTExtension, INotifyPropertyChanged
    {
        // ---- 多实例防护：Duotab 可能重复创建实例，Dispose 不得误删新实例的命令 ----
        private static int _live;
        private static TemplateClass _current;
        private static void ShowCmd() => _current?.ShowPanel();
        private static void RunCmd()  => _current?.RunPending();

        /// <summary>UI 回调塞进来的待执行请求。</summary>
        public static PendingRequest Pending;

        private const string ShowCommand  = "TPLSHOW";    // 面板命令（快捷别名可用 Register 模式）
        private const string ExecCommand  = "TPLEXEC";    // 命令上下文执行命令

        public TemplateClass()
        {
            _live++; _current = this;
            Trace.Log("================ 新实例 ctor ================");
            try
            {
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
                // (CommandFlags)0 = Modal。绝不用 (CommandFlags)64（NoPaperSpace，
                // 布局空间会"未知命令"）。也不用 [CommandMethod] 特性。
                Utils.AddCommand("Duotab", ShowCommand, ShowCommand, (CommandFlags)0,
                    new CommandCallback(ShowCmd));
                Utils.AddCommand("Duotab", ExecCommand, ExecCommand, (CommandFlags)0,
                    new CommandCallback(RunCmd));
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
                try { Utils.RemoveCommand("Duotab", ShowCommand); } catch { }
                try { Utils.RemoveCommand("Duotab", ExecCommand); } catch { }
                _current = null;
            }
        }

        // ---- WPF 回调入口：只收集，不碰 Editor ----
        private void ShowPanel()
        {
            try
            {
                // TODO: 构造/显示 WPF 面板；按钮回调里：
                //   Pending = new PendingRequest { ... };
                //   关窗后 Class.CommandClick.SendCommand(ExecCommand, true);
            }
            catch (Exception ex) { Trace.Log("ShowPanel 异常", ex); }
        }

        // ---- 命令上下文：这里才允许调用 Editor API ----
        private void RunPending()
        {
            var req = Pending; Pending = null;
            if (req == null) return;
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                using (doc.LockDocument())
                {
                    // TODO: Editor.SelectAll / GetSelection / SetImpliedSelection + UpdateScreen
                }
            }
            catch (Exception ex)
            {
                Trace.Log("RunPending 异常", ex);
                try { doc.Editor.WriteMessage("\n执行失败：" + ex.Message); } catch { }
            }
        }

        // ---- IDTExtension 其余成员：给默认实现即可；版本不同接口成员略有差异，
        //      编译器提示缺什么就照 QuickSelectExt 的 QuickSelectClass 补什么 ----
        public ImageSource Icon => null;
        public DrawingGroup IconDrawing => null;
        public string IconText { get; set; } = "TPL";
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
#pragma warning disable 67
        public event PropertyChangedEventHandler PropertyChanged;
#pragma warning restore 67
    }
}

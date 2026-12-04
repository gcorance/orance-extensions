using System;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;

namespace Duotab.CommonTools
{
    /// <summary>
    /// 快捷命令别名注册：把设置里每个功能的"快捷命令"（别名）用动态 LISP
    /// defun 指向固定命令。别名不同于命令名时：
    ///   (defun c:别名 () (c:固定命令))
    /// 在文档激活/命令空闲时自动注入一次；修改设置后调用 RegisterNow。
    /// </summary>
    public static class AliasRegistrar
    {
        static bool _hooked;
        static ConfigStore _store;

        public static void Init(ConfigStore store)
        {
            _store = store;
            if (_hooked) return;
            _hooked = true;
            Application.DocumentManager.DocumentActivated += (s, e) => RegisterPending(e.Document);
            // 对已打开的文档也注册一次
            try
            {
                foreach (Document doc in Application.DocumentManager)
                    RegisterPending(doc);
            }
            catch { }
        }

        static bool _pending = true;

        /// <summary>在文档空闲时注入别名定义（每个文档一次）。</summary>
        static void RegisterPending(Document doc)
        {
            if (!_pending || doc == null) return;
            RegisterIn(doc);
            _pending = false;
        }

        public static void RegisterNow()
        {
            var doc = FeatureHost.Doc;
            if (doc == null) return;
            RegisterIn(doc);
        }

        /// <summary>把别名→固定命令的 LISP defun 发送到文档。</summary>
        static void RegisterIn(Document doc)
        {
            if (_store == null) return;
            try
            {
                var sb = new System.Text.StringBuilder("(progn ");
                int n = 0;
                foreach (var it in _store.Items)
                {
                    var alias = (it.Alias ?? "").Trim().ToUpperInvariant();
                    var cmd = (it.Def.DefaultCommand ?? "").Trim().ToUpperInvariant();
                    if (alias.Length == 0 || alias == cmd || !IsValidSymbol(alias)) continue;
                    sb.Append($"(vl-catch-all-apply '(lambda nil (defun c:{alias} nil (c:{cmd})))) ");
                    n++;
                }
                sb.Append(" (princ)) ");
                if (n > 0)
                    doc.SendStringToExecute(sb.ToString(), true, false, true);
            }
            catch (System.Exception ex)
            {
                FeatureHost.TryWrite("\n[常用功能] 别名注册失败: " + ex.Message);
            }
        }

        static bool IsValidSymbol(string s) =>
            s.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-') && !char.IsDigit(s[0]);
    }
}

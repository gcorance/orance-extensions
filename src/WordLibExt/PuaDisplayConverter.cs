// 内嵌 TSZRein.ttf（钢筋符号字体，私用区 U+E5xx），用作面板显示的回退字体。
// 普通字符仍用微软雅黑，雅黑里没有的私用区字符回退到 TSZRein。
internal static class SymFont
{
    private static System.Windows.Media.FontFamily _ff;
    private static bool _tried;

    public static System.Windows.Media.FontFamily Get()
    {
        if (_tried) return _ff;
        _tried = true;
        try
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WordLibExt_font");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "TSZRein.ttf");
            var asm = typeof(SymFont).Assembly;
            string name = null;
            foreach (var n in asm.GetManifestResourceNames())
                if (n.EndsWith("TSZRein.ttf", System.StringComparison.OrdinalIgnoreCase)) { name = n; break; }
            if (name != null)
            {
                using (var s = asm.GetManifestResourceStream(name))
                using (var ms = new System.IO.MemoryStream())
                {
                    s.CopyTo(ms);
                    var bytes = ms.ToArray();
                    if (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length != bytes.Length)
                        System.IO.File.WriteAllBytes(path, bytes);
                }
                var baseUri = new System.Uri(dir.TrimEnd('\\') + "\\");
                _ff = new System.Windows.Media.FontFamily(baseUri, "Microsoft YaHei, ./#TSZRein");
            }
            else
            {
                // 没打包进来时，退回系统已安装的同名字体
                _ff = new System.Windows.Media.FontFamily("Microsoft YaHei, TSZRein");
            }
        }
        catch { _ff = new System.Windows.Media.FontFamily("Microsoft YaHei, TSZRein"); }
        return _ff;
    }
}

using System;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Media;
using Duotab.FucPackage;
using Duotab.ViewModel;
using Autodesk.AutoCAD.ApplicationServices;

namespace Duotab.CommonTools
{
    /// <summary>
    /// Duotab 扩展：常用功能。
    /// 汇总 orancetools2026.lsp 中"没有 DCL 设置对话框"的功能，全部用 C# 原生实现；
    /// 每个功能有独立 CAD 命令（OT_*），设置页可分别为其配置快捷命令别名。
    /// </summary>
    public class CommonToolsExtension : IDTExtension, INotifyPropertyChanged
    {
        private readonly ConfigStore _store = new ConfigStore();
        private RelayCommand _command;

        public string Guid => "7C2A9E51-4B3D-4F6E-8A1C-9D5E2B7F3A08";
        public Version Version => new Version(2, 0, 0, 0);
        public Version LimitedVersion => new Version(1, 0, 0, 0);

        public string Name => "常用功能";
        public string Description =>
            "OranceTools 无对话框功能的 C# 原生实现（42 项）：绘制/图层/视口/多段线/文字等。" +
            "内置命令 OT_*；设置中可为每项分别配置快捷命令别名。";
        public string Author => "OranceTools";
        public string Copyright => "";
        public string Url => "";

        public UserControl HeaderView => new HeaderPanel(_store);
        public UserControl SettingView => new SettingsPanel(_store);

        public RelayCommand Command
        {
            get
            {
                if (_command == null)
                    _command = new RelayCommand((Action)delegate { FeatureRegistry.Run("OT_PREVSS"); });
                return _command;
            }
        }

        public ImageSource Icon => null;
        public string IconText { get; set; } = "\uE710";

        private bool _isEnabled = true;
        public bool IsEnabled
        {
            get => _isEnabled;
            set { _isEnabled = value; OnPropertyChanged(nameof(IsEnabled)); }
        }

        public string DxtFilePath { get; set; }
        public object DocumentViewModel { get; set; }
        public object DTExtensionAddition { get; set; }

        public CommonToolsExtension()
        {
            _store.Load();
            AliasRegistrar.Init(_store);
            // 选择集缓存：命令结束后记录 implied selection
            Application.DocumentManager.DocumentCreated += (s, e) => HookDoc(e.Document);
            try { foreach (Document d in Application.DocumentManager) HookDoc(d); } catch { }
        }

        static bool _docHooked;
        static void HookDoc(Document doc)
        {
            if (_docHooked || doc == null) return;
            _docHooked = true;
            doc.CommandEnded += (s, e) => PrevSelectionStore.Update(doc.Editor);
            doc.CommandCancelled += (s, e) => PrevSelectionStore.Update(doc.Editor);
        }

        public void Dispose()
        {
            _store.Save();
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged(string prop) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}

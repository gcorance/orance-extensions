using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Web.Script.Serialization;

namespace Duotab.CommonTools
{
    /// <summary>设置项：功能 Id → 自定义快捷命令（别名）。</summary>
    public class FeatureSettingItem
    {
        public string Id { get; set; }
        public string Alias { get; set; }
    }

    /// <summary>
    /// 设置持久化：%APPDATA%\OranceTools\DuotabCommonTools.json
    /// {"items":[{"id":"OT_HIDE","alias":"YCT"}], ...}
    /// </summary>
    public class ConfigStore
    {
        public static readonly string ConfigDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OranceTools");
        public static readonly string ConfigPath = Path.Combine(ConfigDir, "DuotabCommonTools.json");

        public ObservableCollection<FeatureItem> Items { get; } = new ObservableCollection<FeatureItem>();

        public class FeatureItem : System.ComponentModel.INotifyPropertyChanged
        {
            public FeatureDef Def { get; }
            string _alias;
            public string Alias
            {
                get => _alias;
                set { _alias = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Alias))); }
            }
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            public FeatureItem(FeatureDef def, string alias) { Def = def; _alias = alias; }
        }

        public void Load()
        {
            Items.Clear();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var ser = new JavaScriptSerializer();
                    var list = ser.Deserialize<List<FeatureSettingItem>>(File.ReadAllText(ConfigPath));
                    if (list != null)
                        foreach (var it in list) map[it.Id] = it.Alias;
                }
            }
            catch { }
            foreach (var def in FeatureRegistry.All)
                Items.Add(new FeatureItem(def, map.TryGetValue(def.Id, out var a) && !string.IsNullOrWhiteSpace(a) ? a : def.DefaultCommand));
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                var list = new List<FeatureSettingItem>();
                foreach (var it in Items) list.Add(new FeatureSettingItem { Id = it.Def.Id, Alias = it.Alias });
                File.WriteAllText(ConfigPath, new JavaScriptSerializer().Serialize(list));
            }
            catch { }
        }
    }
}

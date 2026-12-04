using System;
using System.ComponentModel;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using Duotab.FucPackage;
using Duotab.ViewModel;

namespace InputControl
{
	/// <summary>
	/// 「输入控制」扩展：在 AutoCAD 里自动处理输入法状态。
	///
	/// 实现 IDTExtension，因此 Duotab 与 orance.store 都能加载它。
	/// 不依赖宿主的任何窗口/标签体系，可完全独立运行。
	/// </summary>
	public sealed class InputControlExtension : IDTExtension
	{
		internal static KeyboardHook Controller;
		private InputControlView _settingView;
		private InputControlSettings _settings;

		public InputControlExtension()
		{
			_settings = InputControlSettings.Load();
			if (Controller == null)
			{
				Controller = new KeyboardHook
				{
					Mode = _settings.Smart ? KeyboardHook.ControlMode.Smart : KeyboardHook.ControlMode.Global,
					Enabled = _settings.Enabled
				};
			}
			else
			{
				// 宿主可能创建第二个实例：复用同一个控制器，避免重复装钩子
				Controller.Enabled = _settings.Enabled;
			}
			Controller.CaptureDocumentWindow();
			Controller.Start();

			// 钩子回调里只入队，日志由这里定时刷盘（绝不在回调里做文件 IO）
			System.Windows.Threading.DispatcherTimer flush =
				new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
			flush.Tick += delegate { KeyboardHook.Flush(); };
			flush.Start();
			Trace.Log("扩展已创建，启用=" + _settings.Enabled + " 模式=" + Controller.Mode);
		}

		internal InputControlSettings Settings { get { return _settings; } }

		internal void ApplySettings()
		{
			Controller.Mode = _settings.Smart ? KeyboardHook.ControlMode.Smart : KeyboardHook.ControlMode.Global;
			Controller.Enabled = _settings.Enabled;
			_settings.Save();
		}

		public void Dispose()
		{
			try
			{
				if (Controller != null)
				{
					Controller.Dispose();
					Controller = null;
				}
			}
			catch (Exception)
			{
			}
		}

		// ---------------- IDTExtension ----------------

		public string Guid { get { return "9C1F5A70-6E3B-4D2A-9E11-7F3C5B8A41D2"; } }
		public Version LimitedVersion { get { return new Version(4, 0, 0, 0); } }
		public Version Version { get { return new Version(1, 0, 0, 0); } }
		public string Name { get { return "输入控制"; } }
		public UserControl HeaderView { get { return null; } }
		public string Description { get { return "命令行输入时自动切英文，文字编辑时保持中文输入法。"; } }
		public string DxtFilePath { get; set; }
		public string Author { get { return "orance.store"; } }
		public string Copyright { get { return "Ⓒ2026"; } }
		public string Url { get { return "https://www.litestudio.cn"; } }

		public RelayCommand Command
		{
			get
			{
				return new RelayCommand(new Action(delegate
				{
					_settings.Enabled = !_settings.Enabled;
					ApplySettings();
					Trace.Log("切换为 " + (_settings.Enabled ? "启用" : "关闭"));
					Notify("Enabled");
				}));
			}
		}

		public UserControl SettingView
		{
			get
			{
				// 每次返回新实例：复用同一个控件会在再次显示时抛
				// "指定的元素已经是另一个元素的逻辑子元素"。
				return new InputControlView(this);
			}
		}

		public ImageSource Icon { get { return null; } }
		public DrawingGroup IconDrawing { get { return null; } }
		public string IconText { get; set; } = "\uE765";
		public bool IsEnabled { get; set; } = true;

		public bool NewVersionAvailabled { get; set; }
		public Version NewVersionVersion { get; set; }
		public string NewVersionUrl { get; set; }
		public string NewVersionDescription { get; set; }
		public bool NewVersionDownloading { get; set; }
		public double NewVersionDownloadPersent { get; set; }
		public bool NewVersionDownloaded { get; set; }
		public string NewVersionMd5 { get; set; }
		public string Date { get; set; } = "2026/12/03";

		public DocumentViewModel DocumentViewModel { get; set; }
		public DTExtensionAddition DTExtensionAddition { get; set; }

		public event PropertyChangedEventHandler PropertyChanged;

		private void Notify(string name)
		{
			PropertyChangedEventHandler handler = PropertyChanged;
			if (handler != null)
			{
				try { handler(this, new PropertyChangedEventArgs(name)); } catch (Exception) { }
			}
		}
	}

	/// <summary>设置持久化（放在用户目录，不依赖宿主配置）。</summary>
	internal sealed class InputControlSettings
	{
		public bool Enabled = false;   // 默认关闭：勾选后才安装键盘钩子，避免意外的崩溃
		public bool Smart = true;

		private static string Path_
		{
			get
			{
				string dir = System.IO.Path.Combine(
					Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
					"orance.store", "plugins");
				Directory.CreateDirectory(dir);
				return System.IO.Path.Combine(dir, "InputControl.xml");
			}
		}

		public static InputControlSettings Load()
		{
			InputControlSettings settings = new InputControlSettings();
			try
			{
				if (!File.Exists(Path_))
				{
					return settings;
				}
				System.Xml.XmlDocument doc = new System.Xml.XmlDocument();
				doc.XmlResolver = null;
				doc.Load(Path_);
				System.Xml.XmlElement root = doc.DocumentElement;
				if (root == null)
				{
					return settings;
				}
				bool parsed;
				if (bool.TryParse(root.GetAttribute("enabled"), out parsed))
				{
					settings.Enabled = parsed;
				}
				if (bool.TryParse(root.GetAttribute("smart"), out parsed))
				{
					settings.Smart = parsed;
				}
			}
			catch (Exception)
			{
			}
			return settings;
		}

		public void Save()
		{
			try
			{
				System.Xml.XmlDocument doc = new System.Xml.XmlDocument();
				System.Xml.XmlElement root = doc.CreateElement("InputControl");
				root.SetAttribute("enabled", Enabled ? "true" : "false");
				root.SetAttribute("smart", Smart ? "true" : "false");
				doc.AppendChild(root);
				doc.Save(Path_);
			}
			catch (Exception)
			{
			}
		}
	}

	/// <summary>插件自己的日志，便于排查（写到 %TEMP%）。</summary>
	internal static class Trace
	{
		/// <summary>直接写原始文本（钩子线程只入队，由 UI 线程调用本方法刷盘）。</summary>
		public static void LogRaw(string text)
		{
			try
			{
				System.IO.File.AppendAllText(
					System.IO.Path.Combine(System.IO.Path.GetTempPath(), "InputControl.log"),
					text);
			}
			catch (Exception)
			{
			}
		}

		public static void Log(string message)
		{
			try
			{
				File.AppendAllText(
					System.IO.Path.Combine(System.IO.Path.GetTempPath(), "InputControl.log"),
					DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + "\r\n");
			}
			catch (Exception)
			{
			}
		}
	}
}

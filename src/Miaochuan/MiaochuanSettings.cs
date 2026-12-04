using System;
using System.IO;
using System.Xml;

namespace Miaochuan
{
	/// <summary>
	/// 妙传设置（与 XTab 的 ClipboardShare.xml 字段一一对应：isused / istextshared）。
	///
	/// 存放位置沿用 orance.store 插件目录：
	///   %APPDATA%\orance.store\plugins\Miaochuan.xml
	/// 不依赖宿主配置，独立商店里显示设置页时也能正确读写。
	/// </summary>
	internal sealed class MiaochuanSettings
	{
		/// <summary>启用妙传（XTab: IsUsed）。默认关闭，需在设置页打开。</summary>
		public bool Enabled = false;

		/// <summary>复制文本（XTab: IsTextShared）：单行/多行文字以文本形式复制。</summary>
		public bool CopyText = false;

		public static string FilePath
		{
			get
			{
				string dir = Path.Combine(
					Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
					"orance.store", "plugins");
				Directory.CreateDirectory(dir);
				return Path.Combine(dir, "Miaochuan.xml");
			}
		}

		public static MiaochuanSettings Load()
		{
			MiaochuanSettings settings = new MiaochuanSettings();
			try
			{
				string path = FilePath;
				if (!File.Exists(path))
				{
					return settings;
				}
				XmlDocument doc = new XmlDocument();
				doc.XmlResolver = null;
				doc.Load(path);
				XmlElement root = doc.DocumentElement;
				if (root == null)
				{
					return settings;
				}
				bool parsed;
				if (bool.TryParse(root.GetAttribute("isused"), out parsed))
				{
					settings.Enabled = parsed;
				}
				if (bool.TryParse(root.GetAttribute("istextshared"), out parsed))
				{
					settings.CopyText = parsed;
				}
			}
			catch (Exception ex)
			{
				Trace.Log("读取设置失败: " + ex.Message);
			}
			return settings;
		}

		public void Save()
		{
			try
			{
				XmlDocument doc = new XmlDocument();
				XmlDeclaration declaration = doc.CreateXmlDeclaration("1.0", "utf-8", null);
				doc.AppendChild(declaration);
				XmlElement root = doc.CreateElement("settings");
				root.SetAttribute("isused", Enabled ? "true" : "false");
				root.SetAttribute("istextshared", CopyText ? "true" : "false");
				doc.AppendChild(root);
				doc.Save(FilePath);
			}
			catch (Exception ex)
			{
				Trace.Log("保存设置失败: " + ex.Message);
			}
		}
	}

	/// <summary>插件日志：%TEMP%\Miaochuan.log，排查"没效果"和"没执行"两种情况。</summary>
	internal static class Trace
	{
		public static void Log(string message)
		{
			try
			{
				File.AppendAllText(
					Path.Combine(Path.GetTempPath(), "Miaochuan.log"),
					DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + "\r\n");
			}
			catch (Exception)
			{
			}
		}
	}
}

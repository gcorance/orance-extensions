using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Miaochuan
{
	/// <summary>
	/// 妙传的 AutoCAD 侧桥接（逐条对应 XTab.FucPackage.ClipboardShare 的行为）。
	///
	/// 为什么要单独一层：
	///   orance.store 独立进程里没有 AutoCAD 程序集；扩展类型必须还能被加载、
	///   设置页必须能显示。这里所有 AutoCAD 类型都只出现在内部方法体内，
	///   外层公开方法只做 try/catch 转发。JIT 在独立进程里编不过内部方法时，
	///   异常在这里被吃掉，扩展其余部分照常可用。
	///
	/// 挂接方式（来自 XTab 源码）：
	///   - DocumentActivated / DocumentToBeDeactivated 管理每个文档的 CommandEnded；
	///   - 命令结束时若全局命令名是 COPYCLIP / COPYBASE，读取剪贴板并"妙传化"；
	///   - 把 AutoCAD.rNN 格式里的临时 DWG 路径写成 FileDrop，聊天软件即可当文件发送；
	///   - 勾选"复制文本"且只选中一个 DBText / MText 时，改为复制文本（MText 另带 RTF）。
	/// </summary>
	internal static class CadBridge
	{
		/// <summary>与 XTab 一致：AutoCAD.rNN，NN 为宿主大版本（不高于当前版本才认）。</summary>
		private static readonly Regex CadFormatRegex = new Regex(
			"^AutoCAD\\.r(?<v>\\d{2})$", RegexOptions.IgnoreCase);

		private static readonly object Sync = new object();

		private static bool _initialized;
		private static bool _available;
		private static bool _enabled;
		private static Func<bool> _enabledSource;

		// 回调必须静态保存，否则会被 GC 回收（规范要求）。
		private static Delegate _docActivatedHandler;
		private static Delegate _docDeactivatedHandler;

		// key 用 object 而不是 Document：字段里出现 AutoCAD 类型会让扩展程序集
		// 在独立商店（无 AutoCAD）里类型加载失败。
		private static readonly Dictionary<object, Delegate> HookedDocs =
			new Dictionary<object, Delegate>();

		/// <summary>
		/// 延迟到界面空闲再碰 AutoCAD：扩展是在非命令上下文里实例化的，
		/// 直接访问 DocumentManager 可能撞上 Autodesk 混合模式模块未初始化。
		/// </summary>
		internal static void Begin(Func<bool> enabledSource)
		{
			_enabledSource = enabledSource;
			try
			{
				Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
				dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(InitGuarded));
			}
			catch (Exception ex)
			{
				Trace.Log("调度初始化失败: " + ex.Message);
			}
		}

		/// <summary>初始化（在 AutoCAD 里挂上事件；不在 AutoCAD 里安静退出）。</summary>
		internal static void InitGuarded()
		{
			try
			{
				InitCore();
			}
			catch (Exception ex)
			{
				// 独立商店进程里 JIT 编译 InitCore 就会失败（缺 AcMgd 等），属于预期情况。
				Trace.Log("未连接 AutoCAD：" + ex.GetType().Name + ": " + ex.Message);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void InitCore()
		{
			if (_initialized)
			{
				return;
			}
			_initialized = true;

			if (AcApp.DocumentManager == null)
			{
				Trace.Log("AutoCAD DocumentManager 不可用，跳过挂接");
				return;
			}

			_available = true;
			_enabled = _enabledSource == null || _enabledSource();
			Trace.Log("已连接 AutoCAD，启用妙传=" + _enabled);
			if (_enabled)
			{
				Subscribe();
			}
		}

		internal static void SetEnabled(bool enabled)
		{
			_enabled = enabled;
			try
			{
				ApplyEnabledCore(enabled);
			}
			catch (Exception ex)
			{
				Trace.Log("应用启用状态失败: " + ex.GetType().Name + ": " + ex.Message);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void ApplyEnabledCore(bool enabled)
		{
			// 初始化可能还没跑（界面空闲才初始化）：先补一次。
			if (!_initialized)
			{
				InitCore();
			}
			if (!_available)
			{
				return;
			}

			if (enabled)
			{
				Subscribe();
			}
			else
			{
				Unsubscribe();
			}
		}

		internal static void Shutdown()
		{
			_enabled = false;
			try
			{
				UnsubscribeCore();
			}
			catch (Exception ex)
			{
				Trace.Log("注销事件失败: " + ex.GetType().Name + ": " + ex.Message);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void UnsubscribeCore()
		{
			if (_docActivatedHandler != null)
			{
				AcApp.DocumentManager.DocumentActivated -=
					(DocumentCollectionEventHandler)_docActivatedHandler;
				_docActivatedHandler = null;
			}
			if (_docDeactivatedHandler != null)
			{
				AcApp.DocumentManager.DocumentToBeDeactivated -=
					(DocumentCollectionEventHandler)_docDeactivatedHandler;
				_docDeactivatedHandler = null;
			}
			UnhookAll();
			_available = false;
			_initialized = false;
		}

		// ---------------- 事件挂接 ----------------

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void Subscribe()
		{
			if (_docActivatedHandler == null)
			{
				DocumentCollectionEventHandler activated = OnDocumentActivated;
				DocumentCollectionEventHandler deactivated = OnDocumentDeactivated;
				AcApp.DocumentManager.DocumentActivated += activated;
				AcApp.DocumentManager.DocumentToBeDeactivated += deactivated;
				_docActivatedHandler = activated;
				_docDeactivatedHandler = deactivated;
				Trace.Log("已挂接文档激活事件");
			}

			HookDocument(AcApp.DocumentManager.MdiActiveDocument);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void Unsubscribe()
		{
			UnsubscribeCore();
			_available = true;   // 只关功能，不断开与 AutoCAD 的连接
			_initialized = true;
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
		{
			try
			{
				if (!_enabled)
				{
					return;
				}
				HookDocument(e.Document);
			}
			catch (Exception ex)
			{
				Trace.Log("文档激活处理失败: " + ex.Message);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void OnDocumentDeactivated(object sender, DocumentCollectionEventArgs e)
		{
			try
			{
				UnhookDocument(e.Document);
			}
			catch (Exception ex)
			{
				Trace.Log("文档停用处理失败: " + ex.Message);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void HookDocument(Document doc)
		{
			if (doc == null)
			{
				return;
			}
			lock (Sync)
			{
				if (HookedDocs.ContainsKey(doc))
				{
					return;
				}
				CommandEventHandler handler = OnCommandEnded;
				doc.CommandEnded += handler;
				HookedDocs[doc] = handler;
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void UnhookDocument(Document doc)
		{
			if (doc == null)
			{
				return;
			}
			Delegate handler;
			lock (Sync)
			{
				if (!HookedDocs.TryGetValue(doc, out handler))
				{
					return;
				}
				HookedDocs.Remove(doc);
			}
			try
			{
				doc.CommandEnded -= (CommandEventHandler)handler;
			}
			catch (Exception)
			{
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void UnhookAll()
		{
			List<object> docs;
			lock (Sync)
			{
				docs = new List<object>(HookedDocs.Keys);
			}
			for (int i = 0; i < docs.Count; i++)
			{
				Document doc = docs[i] as Document;
				if (doc != null)
				{
					UnhookDocument(doc);
				}
			}
		}

		// ---------------- 命令结束：抓取剪贴板 ----------------

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void OnCommandEnded(object sender, CommandEventArgs e)
		{
			if (!_enabled)
			{
				return;
			}
			try
			{
				string name = e.GlobalCommandName;
				if (!string.Equals(name, "COPYCLIP", StringComparison.OrdinalIgnoreCase)
					&& !string.Equals(name, "COPYBASE", StringComparison.OrdinalIgnoreCase))
				{
					return;
				}

				Document doc = sender as Document;
				if (doc == null)
				{
					doc = AcApp.DocumentManager.MdiActiveDocument;
				}
				if (doc == null)
				{
					return;
				}

				Capture(doc);
			}
			catch (Exception ex)
			{
				Trace.Log("命令结束处理失败: " + ex.GetType().Name + ": " + ex.Message);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void Capture(Document doc)
		{
			IDataObject source = ReadClipboard();
			if (source == null)
			{
				Trace.Log("读取剪贴板失败：可能被其它程序占用");
				return;
			}

			bool copyText = ClipboardShareExtension.Current != null
				&& ClipboardShareExtension.Current.Settings.CopyText;

			DataObject target = BuildSharedData(source, doc, copyText);
			SetClipboard(target);

			try
			{
				doc.Editor.WriteMessage("\n**已经复制到妙传**\n");
			}
			catch (Exception)
			{
			}
		}

		/// <summary>
		/// 把源剪贴板转换成"妙传"数据（不碰剪贴板本身，便于独立验证）：
		///   1) 原样复制全部格式，保证粘贴回 CAD 仍然可用；
		///   2) 勾选复制文本且只选中一个文字对象时，改为文本（MText 另加 RTF）；
		///   3) 否则从 AutoCAD.rNN 里取临时 DWG 路径，写成 FileDrop。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		private static DataObject BuildSharedData(IDataObject source, Document doc, bool copyText)
		{
			string[] formats = source.GetFormats();
			string cadFormat = FindCadFormat(formats);

			// 1) 先把原剪贴板的所有格式原样搬进新 DataObject（保证粘贴回 CAD 仍然可用）。
			DataObject target = new DataObject();
			for (int i = 0; i < formats.Length; i++)
			{
				string format = formats[i];
				try
				{
					object data = source.GetData(format);
					if (data != null)
					{
						target.SetData(format, data);
					}
				}
				catch (Exception)
				{
					// 个别格式取不出来不影响其它格式
				}
			}

			// 2) 勾选"复制文本"且只选中一个文字对象时，复制文本而不是文件。
			bool textShared = false;
			if (copyText)
			{
				textShared = TryShareText(doc, target);
			}

			// 3) 否则把 AutoCAD.rNN 里的临时 DWG 路径写成 FileDrop。
			if (!textShared && !string.IsNullOrEmpty(cadFormat))
			{
				MemoryStream stream = source.GetData(cadFormat) as MemoryStream;
				if (stream != null)
				{
					string path = ReadPath(stream);
					if (IsUsablePath(path))
					{
						target.SetData(DataFormats.FileDrop, new string[] { path });
					}
				}
			}

			return target;
		}

		/// <summary>读剪贴板：被占用时短暂重试（WPF 自身也会重试，这里再兜一层）。</summary>
		private static IDataObject ReadClipboard()
		{
			for (int attempt = 0; attempt < 2; attempt++)
			{
				try
				{
					return System.Windows.Clipboard.GetDataObject();
				}
				catch (System.Runtime.InteropServices.COMException ex)
				{
					Trace.Log("剪贴板被占用（第 " + (attempt + 1) + " 次）：" + ex.Message);
					Thread.Sleep(200);
				}
				catch (Exception ex)
				{
					Trace.Log("读取剪贴板异常: " + ex.GetType().Name + ": " + ex.Message);
					return null;
				}
			}
			return null;
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static string FindCadFormat(string[] formats)
		{
			if (formats == null)
			{
				return null;
			}
			int major = AcApp.Version.Major;
			for (int i = 0; i < formats.Length; i++)
			{
				Match match = CadFormatRegex.Match(formats[i]);
				if (!match.Success)
				{
					continue;
				}
				int version;
				if (int.TryParse(match.Groups["v"].Value, out version) && version <= major)
				{
					return formats[i];
				}
			}
			return null;
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static bool TryShareText(Document doc, DataObject target)
		{
			PromptSelectionResult selection = doc.Editor.SelectImplied();
			if (selection.Status != PromptStatus.OK || selection.Value == null)
			{
				return false;
			}
			ObjectId[] ids = selection.Value.GetObjectIds();
			if (ids == null || ids.Length != 1)
			{
				return false;
			}

			using (Transaction transaction = doc.TransactionManager.StartTransaction())
			{
				try
				{
					DBObject entity = transaction.GetObject(ids[0], OpenMode.ForRead, false);

					DBText text = entity as DBText;
					if (text != null)
					{
						target.SetData(DataFormats.UnicodeText, text.TextString);
						transaction.Commit();
						return true;
					}

					MText mtext = entity as MText;
					if (mtext != null)
					{
						target.SetData(DataFormats.UnicodeText, mtext.Contents);
						target.SetData(DataFormats.Rtf, mtext.ContentsRTF);
						transaction.Commit();
						return true;
					}
				}
				catch (Exception ex)
				{
					try { transaction.Abort(); } catch (Exception) { }
					Trace.Log("读取文字对象失败: " + ex.Message);
				}
			}
			return false;
		}

		/// <summary>
		/// 从 AutoCAD.rNN 的 MemoryStream 里读出剪贴板临时文件路径：
		/// 按 XTab 的做法按 UTF-16LE 双字节读取，遇到 0x0000 即停止。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		private static string ReadPath(MemoryStream stream)
		{
			byte[] bytes = new byte[stream.Length];
			stream.Position = 0;
			int read = 0;
			while (read < bytes.Length)
			{
				int chunk = stream.Read(bytes, read, bytes.Length - read);
				if (chunk <= 0)
				{
					break;
				}
				read += chunk;
			}

			StringBuilder builder = new StringBuilder(read / 2);
			for (int i = 0; i + 1 < read; i += 2)
			{
				byte low = bytes[i];
				byte high = bytes[i + 1];
				if (low == 0 && high == 0)
				{
					break;
				}
				builder.Append((char)(low | (high << 8)));
			}
			return builder.ToString().TrimEnd();
		}

		private static bool IsUsablePath(string path)
		{
			if (string.IsNullOrEmpty(path) || path.Length < 4)
			{
				return false;
			}
			string trimmed = path.Trim();
			if (trimmed.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			try
			{
				return File.Exists(trimmed);
			}
			catch (Exception)
			{
				return false;
			}
		}

		/// <summary>
		/// 写回剪贴板。剪贴板可能被别的进程短暂占用（COMException 0x800401D0），
		/// 重试几次比直接失败稳妥。
		/// </summary>
		private static void SetClipboard(DataObject data)
		{
			Exception last = null;
			for (int attempt = 0; attempt < 5; attempt++)
			{
				try
				{
					System.Windows.Clipboard.SetDataObject(data);
					return;
				}
				catch (System.Runtime.InteropServices.COMException ex)
				{
					last = ex;
					Thread.Sleep(60);
				}
				catch (Exception ex)
				{
					last = ex;
					break;
				}
			}
			Trace.Log("写入剪贴板失败: "
				+ (last == null ? "未知原因" : last.GetType().Name + ": " + last.Message));
		}
	}
}

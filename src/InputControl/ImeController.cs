using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace InputControl
{
	/// <summary>
	/// 输入控制引擎：让 AutoCAD 里"该打英文的时候不用切输入法，该打中文的时候还能打中文"。
	///
	/// 做法：定时检测**当前焦点控件**，据此切换 IME 关联上下文：
	///   - 焦点在绘图区 / 命令行 → 解除 IME 关联（等于强制英文）
	///   - 焦点在文字编辑类控件 → 恢复原来的 IME 上下文（可以打中文）
	///
	/// 两种控制模式（与原版一致）：
	///   Global  —— 对整个 AutoCAD 主窗口解除 IME 关联，覆盖最广
	///   Smart   —— 只对当前获得焦点的窗口做处理，遇到文字编辑器立刻恢复，更稳
	/// </summary>
	public sealed class ImeController : IDisposable
	{
		public enum ControlMode
		{
			Global = 0,
			Smart = 1
		}

		private readonly System.Windows.Threading.DispatcherTimer _timer;
		private readonly Dictionary<IntPtr, IntPtr> _saved = new Dictionary<IntPtr, IntPtr>();
		private IntPtr _lockedWindow = IntPtr.Zero;
		private bool _restored = true;

		public ControlMode Mode { get; set; } = ControlMode.Smart;
		public bool Enabled { get; set; }

		/// <summary>状态变化回调（用于界面刷新）。</summary>
		public event Action<string> StateChanged;

		public ImeController()
		{
			_timer = new System.Windows.Threading.DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(150)
			};
			_timer.Tick += (s, e) => Tick();
		}

		public void Start()
		{
			if (!_timer.IsEnabled)
			{
				_timer.Start();
			}
		}

		public void Dispose()
		{
			try { _timer.Stop(); } catch (Exception) { }
			ReleaseAll();
		}

		private void Tick()
		{
			try
			{
				IntPtr foreground = GetForegroundWindow();
				if (foreground == IntPtr.Zero || !IsAutoCadWindow(foreground))
				{
					ReleaseAll();
					StateChangedSafe("未在 AutoCAD");
					return;
				}

				IntPtr focus = GetFocusedWindow(foreground);
				if (focus == IntPtr.Zero)
				{
					focus = foreground;
				}

				if (!Enabled)
				{
					ReleaseAll();
					StateChangedSafe("已关闭");
					return;
				}

				if (IsTextEditor(focus))
				{
					// 文字编辑：恢复 IME，允许打中文
					ReleaseAll();
					StateChangedSafe("文字编辑：已恢复输入法");
					return;
				}

				// 关键安全约束：只对 AutoCAD 自己的绘图窗口操作。
				// WPF 承载的窗口（类名 HwndWrapper* / TextBox 等）绝不能断 IME 关联：
				// 那会破坏 WPF 的 TextStore，轻则输入失效，重则 FailFast 直接杀进程。
				if (!IsSafeTarget(focus))
				{
					ReleaseAll();
					StateChangedSafe("当前窗口不是绘图窗口，不处理");
					return;
				}

				Lock(focus);
				StateChangedSafe("命令输入：英文");
			}
			catch (Exception ex)
			{
				StateChangedSafe("异常：" + ex.GetBaseException().Message);
			}
		}

		/// <summary>
		/// 让指定窗口进入英文输入：**只关闭 IME 的打开状态**，不解除 IME 关联。
		///
		/// 早期实现用 ImmAssociateContext(hwnd, IntPtr.Zero) 直接断开关联，
		/// 在 WPF 承载的窗口上会破坏 WPF TextStore，触发
		/// TextStore.VerifyTextStoreConsistency → Environment.FailFast（进程直接退出，
		/// catch 不住）。现在改为开关 IME 状态，安全得多。
		/// </summary>
		private void Lock(IntPtr hwnd)
		{
			if (_lockedWindow == hwnd)
			{
				return;
			}
			ReleaseAll();
			try
			{
				IntPtr himc = ImmGetContext(hwnd);
				if (himc == IntPtr.Zero)
				{
					return;
				}
				bool opened = ImmGetOpenStatus(himc);
				_saved[hwnd] = opened ? new IntPtr(1) : IntPtr.Zero;
				ImmSetOpenStatus(himc, false);
				ImmReleaseContext(hwnd, himc);
				_lockedWindow = hwnd;
				_restored = false;
			}
			catch (Exception)
			{
			}
		}

		private void ReleaseAll()
		{
			if (_restored && _saved.Count == 0)
			{
				return;
			}
			foreach (KeyValuePair<IntPtr, IntPtr> pair in _saved)
			{
				try
				{
					IntPtr himc = ImmGetContext(pair.Key);
					if (himc != IntPtr.Zero)
					{
						ImmSetOpenStatus(himc, pair.Value != IntPtr.Zero);
						ImmReleaseContext(pair.Key, himc);
					}
				}
				catch (Exception)
				{
				}
			}
			_saved.Clear();
			_lockedWindow = IntPtr.Zero;
			_restored = true;
		}

		private void StateChangedSafe(string text)
		{
			Action<string> handler = StateChanged;
			if (handler != null)
			{
				try { handler(text); } catch (Exception) { }
			}
		}

		// ---------------- 窗口判定 ----------------

		private static bool IsAutoCadWindow(IntPtr hwnd)
		{
			try
			{
				StringBuilder sb = new StringBuilder(256);
				GetClassName(hwnd, sb, sb.Capacity);
				string cls = sb.ToString();
				if (cls.IndexOf("AfxFrameOrView", StringComparison.OrdinalIgnoreCase) >= 0
					|| cls.IndexOf("Acad", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return true;
				}

				GetWindowThreadProcessId(hwnd, out uint pid);
				if (pid != 0 && pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id)
				{
					return true;
				}
				return false;
			}
			catch (Exception)
			{
				return false;
			}
		}

		/// <summary>
		/// 判断焦点控件是否为文字输入类。
		/// AutoCAD 的行内文字编辑器、对话框里的 Edit/RichEdit、WPF 文本框都算。
		/// </summary>
		/// <summary>
		/// 只允许对"纯原生绘图窗口"断开 IME。
		/// 判定依据：类名属于 AutoCAD 绘图视图（AfxFrameOrView / Acad*），
		/// 且明确排除 WPF（HwndWrapper*）、WinForms 与文本控件。
		/// </summary>
		private static bool IsSafeTarget(IntPtr hwnd)
		{
			try
			{
				StringBuilder sb = new StringBuilder(256);
				GetClassName(hwnd, sb, sb.Capacity);
				string cls = sb.ToString();
				if (cls.Length == 0)
				{
					return false;
				}
				if (cls.StartsWith("HwndWrapper", StringComparison.OrdinalIgnoreCase)
					|| cls.IndexOf("WPF", StringComparison.OrdinalIgnoreCase) >= 0
					|| cls.IndexOf("WindowsForms", StringComparison.OrdinalIgnoreCase) >= 0
					|| cls.IndexOf("TextBox", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return false;
				}
				return cls.IndexOf("AfxFrameOrView", StringComparison.OrdinalIgnoreCase) >= 0
					|| cls.IndexOf("Acad", StringComparison.OrdinalIgnoreCase) >= 0;
			}
			catch (Exception)
			{
				return false;
			}
		}

		private static bool IsTextEditor(IntPtr hwnd)
		{
			try
			{
				StringBuilder sb = new StringBuilder(256);
				GetClassName(hwnd, sb, sb.Capacity);
				string cls = sb.ToString();
				if (cls.Length == 0)
				{
					return false;
				}

				string[] textClasses =
				{
					"Edit", "RichEdit", "RICHEDIT", "Scintilla",
					"TextBox", "HwndWrapper", "WindowsForms10"
				};
				for (int i = 0; i < textClasses.Length; i++)
				{
					if (cls.IndexOf(textClasses[i], StringComparison.OrdinalIgnoreCase) >= 0)
					{
						return true;
					}
				}

				// AutoCAD 的行内文字编辑器窗口类名里带 MText / Inplace
				if (cls.IndexOf("MText", StringComparison.OrdinalIgnoreCase) >= 0
					|| cls.IndexOf("Inplace", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return true;
				}
				return false;
			}
			catch (Exception)
			{
				return false;
			}
		}

		private static IntPtr GetFocusedWindow(IntPtr foreground)
		{
			try
			{
				uint threadId = GetWindowThreadProcessId(foreground, out uint pid);
				GUITHREADINFO info = new GUITHREADINFO();
				info.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
				if (GetGUIThreadInfo(threadId, ref info))
				{
					return info.hwndFocus;
				}
			}
			catch (Exception)
			{
			}
			return IntPtr.Zero;
		}

		// ---------------- Win32 ----------------

		[StructLayout(LayoutKind.Sequential)]
		private struct GUITHREADINFO
		{
			public int cbSize;
			public int flags;
			public IntPtr hwndActive;
			public IntPtr hwndFocus;
			public IntPtr hwndCapture;
			public IntPtr hwndMenuOwner;
			public IntPtr hwndMoveSize;
			public IntPtr hwndCaret;
			public RECT rcCaret;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct RECT
		{
			public int Left;
			public int Top;
			public int Right;
			public int Bottom;
		}

		[DllImport("user32.dll")]
		private static extern IntPtr GetForegroundWindow();

		[DllImport("user32.dll", CharSet = CharSet.Auto)]
		private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

		[DllImport("user32.dll")]
		private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

		[DllImport("user32.dll")]
		private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

		[DllImport("imm32.dll")]
		private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

		[DllImport("imm32.dll")]
		private static extern IntPtr ImmGetContext(IntPtr hWnd);

		[DllImport("imm32.dll")]
		private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

		[DllImport("imm32.dll")]
		private static extern bool ImmGetOpenStatus(IntPtr hIMC);

		[DllImport("imm32.dll")]
		private static extern bool ImmSetOpenStatus(IntPtr hIMC, bool fOpen);
	}
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace InputControl
{
	/// <summary>
	/// 输入控制：按原版 Duotab 的**实际实现**复刻。
	///
	/// 原版关键点（从 ILSpy 反编译的 KeyboardController 读出）：
	///   1. 钩子：ImeStyle=0 用 WH_KEYBOARD_LL（模块句柄=exe），ImeStyle=1 用 WH_KEYBOARD（线程级）；
	///   2. 目标窗口：类名以 hwndwrapper 开头、窗口标题为 "CLI Palette"（命令行浮动面板），
	///      并且其父窗口等于当前文档窗口句柄；
	///   3. 只在无修饰键（Ctrl/Alt/Shift 单独轮询）时接管；
	///   4. 字符用 ToUnicodeEx + GetKeyboardLayout 转换（正确处理 Shift / CapsLock）；
	///   5. PostMessage(focus, WM_CHAR, ch, IntPtr.Zero) 后返回 1 吞掉原按键。
	///
	/// 安全约束（血泪教训）：
	///   - 回调里**绝不**做文件 IO、绝不调用 AutoCAD 托管 API、绝不碰 WPF 对象；
	///   - 只做 Win32 调用，日志先入内存队列，由 UI 定时器刷盘。
	/// </summary>
	public sealed class KeyboardHook : IDisposable
	{
		public enum ControlMode
		{
			Global = 0,
			Smart = 1
		}

		private const int WH_KEYBOARD_LL = 13;
		private const int WH_KEYBOARD = 2;
		private const int WM_KEYDOWN = 0x0100;
		private const int WM_CHAR = 0x0102;

		private static IntPtr _hook = IntPtr.Zero;
		private static LowLevelProc _proc;
		private static KeyboardHook _current;
		private static KeyboardHook _installer;

		private readonly int _acadPid = Process.GetCurrentProcess().Id;
		private IntPtr _docWindowHandle = IntPtr.Zero;
		private uint _uiThreadId;
		private System.Threading.Thread _hookThread;
		private static uint _hookThreadId;
		private static readonly Queue<string> _pending = new Queue<string>();
		private static int _callbackCount;
		private static int _decisionLog;

		public bool Enabled { get; set; }
		public ControlMode Mode { get; set; } = ControlMode.Global;
		public event Action<string> StateChanged;

		/// <summary>文档窗口句柄（构造时在 UI 线程取好，回调里不再调 AutoCAD API）。</summary>
		public void CaptureDocumentWindow()
		{
			try
			{
				Autodesk.AutoCAD.Windows.Window main = Autodesk.AutoCAD.ApplicationServices.Application.MainWindow;
				if (main != null)
				{
					_docWindowHandle = main.Handle;
					_uiThreadId = GetWindowThreadProcessId(_docWindowHandle, out uint _);
					Log("文档窗口线程=" + _uiThreadId);
				}
			}
			catch (Exception)
			{
			}
		}

		public void Start()
		{
			Log("Start() 调用，已有钩子=" + (_hook != IntPtr.Zero));
			if (_hookThread != null)
			{
				return;
			}
			try
			{
				// 低级键盘钩子（WH_KEYBOARD_LL）的回调在**安装它的线程**上派发，
				// 该线程必须有消息循环。扩展是在普通线程里创建的，没有消息泵，
				// 所以这里单独起一个 STA 线程：装钩子 + 跑 GetMessage 循环。
				_hookThread = new System.Threading.Thread(HookThreadProc)
				{
					IsBackground = true,
					Name = "InputControlHook"
				};
				_hookThread.SetApartmentState(System.Threading.ApartmentState.STA);
				_installer = this;
				_current = this;      // 回调里靠它找到实例；漏了这句钩子等于空转
				_hookThread.Start();
			}
			catch (Exception ex)
			{
				Log("钩子线程启动失败：" + ex.GetBaseException().Message);
			}
			Flush();
		}

		private static void HookThreadProc()
		{
			try
			{
				_hookThreadId = GetCurrentThreadId();
				_proc = HookCallback;
				using (Process p = Process.GetCurrentProcess())
				using (ProcessModule m = p.MainModule)
				{
					_hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(m.ModuleName), 0);
				}
				Enqueue("HookThread 已启动，线程=" + _hookThreadId + " 钩子=" + (_hook != IntPtr.Zero)
					+ " 错误码=" + Marshal.GetLastWin32Error());

				MSG msg;
				while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
				{
					TranslateMessage(ref msg);
					DispatchMessage(ref msg);
				}
				if (_hook != IntPtr.Zero)
				{
					UnhookWindowsHookEx(_hook);
					_hook = IntPtr.Zero;
				}
				Enqueue("HookThread 结束");
			}
			catch (Exception ex)
			{
				Enqueue("HookThread 异常: " + ex.GetBaseException().Message);
			}
		}

		public void Dispose()
		{
			// 宿主可能创建多个实例；只有真正装钩子的那个实例销毁时才停钩子
			if (_installer != null && !ReferenceEquals(_installer, this))
			{
				return;
			}
			try
			{
				if (_hookThreadId != 0)
				{
					PostThreadMessage(_hookThreadId, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
				}
				if (_hook != IntPtr.Zero)
				{
					UnhookWindowsHookEx(_hook);
					_hook = IntPtr.Zero;
				}
			}
			catch (Exception)
			{
			}
			_hookThread = null;
			_installer = null;
			Flush();
		}

		// ---------------- 钩子回调（只做 Win32） ----------------

		private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
		{
			try
			{
				KeyboardHook self = _current;
				if (self != null && self.Enabled && nCode >= 0 && wParam == (IntPtr)WM_KEYDOWN)
				{
					// 每 20 次记一条，用来确认回调确实被调用（避免刷屏）
					_callbackCount++;
					if (_callbackCount <= 200)
					{
						KBDLLHOOKSTRUCT kb =
							(KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
						Enqueue("回调 #" + _callbackCount + " vk=" + kb.vkCode);
					}
					if (self.TryHandle(lParam))
					{
						return (IntPtr)1;
					}
				}
			}
			catch (Exception)
			{
			}
			return CallNextHookEx(_hook, nCode, wParam, lParam);
		}

		private bool TryHandle(IntPtr lParam)
		{
			KBDLLHOOKSTRUCT data = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));

			// 修饰键按下时不接管（原版：Keyboard.Modifiers == ModifierKeys.None）
			if (IsDown(0x11) || IsDown(0x12) || IsDown(0x10))
			{
				return false;
			}

			IntPtr foreground = GetForegroundWindow();
			if (foreground == IntPtr.Zero)
			{
				return false;
			}
			GetWindowThreadProcessId(foreground, out uint pid);
			if (pid != (uint)_acadPid)
			{
				return false;
			}

			IntPtr focus = GetFocusedWindow(foreground);
			if (focus == IntPtr.Zero)
			{
				return false;
			}

			if (!IsCommandLineWindow(focus))
			{
				if (_decisionLog < 200)
				{
					_decisionLog++;
					Enqueue("未命中：类=" + ClassOf(focus) + " 标题=" + TitleOf(focus));
				}
				return false;
			}
			if (_decisionLog < 200)
			{
				_decisionLog++;
				Enqueue("命中命令行窗口：" + ClassOf(focus));
			}

			char ch;
			if (!TryTranslate(data, out ch))
			{
				return false;
			}

			// 与原版一致：lParam 为 0
			PostMessage(focus, WM_CHAR, new IntPtr(ch), IntPtr.Zero);
			Enqueue("已转投英文：" + ch);
			return true;
		}

		/// <summary>
		/// 是否命令行窗口：类名以 hwndwrapper 开头 + 标题含 "CLI Palette"，
		/// 或其父窗口就是我们记录的文档窗口句柄。二者满足其一即可。
		/// </summary>
		private bool IsCommandLineWindow(IntPtr hwnd)
		{
			string cls = ClassOf(hwnd).ToLowerInvariant();
			string title = TitleOf(hwnd).ToLowerInvariant();

			// 明确的文字编辑窗口：绝对不接管
			if (cls.Contains("richedit") || cls.Contains("mtext") || cls.Contains("cadeditor")
				|| title.Contains("mtext") || title.Contains("多行文字"))
			{
				return false;
			}

			// 1) 浮动命令行面板（原版判定：hwndwrapper + CLI Palette）
			if (cls.StartsWith("hwndwrapper") && (title.Contains("cli") || title.Contains("命令行")))
			{
				return true;
			}

			// 2) 原生停靠命令行 / 绘图区：AutoCAD 的 MFC 窗口类以 Afx: 开头。
			//    实测用户环境焦点窗口就是 Afx:00007FF7... 这种，标题为空。
			if (cls.StartsWith("afx"))
			{
				return true;
			}

			// 3) 父窗口是文档窗口（命令行挂在绘图框架下）
			if (_docWindowHandle != IntPtr.Zero)
			{
				IntPtr parent = GetParent(hwnd);
				if (parent == _docWindowHandle)
				{
					return true;
				}
				IntPtr grand = GetParent(parent);
				if (grand != IntPtr.Zero && grand == _docWindowHandle)
				{
					return true;
				}
			}

			// 4) 兜底：原生 edit 控件
			return cls.Contains("edit");
		}

		/// <summary>用 ToUnicodeEx 转换（与原版 KeysToChar.Convert 相同思路）。</summary>
		private static bool TryTranslate(KBDLLHOOKSTRUCT data, out char ch)
		{
			ch = '\0';
			try
			{
				byte[] state = new byte[256];
				if (IsDown(0x10)) state[0x10] = 0x80;                 // Shift
				if (IsDown(0x14)) state[0x14] = 0x01;                 // CapsLock（低比特）
				IntPtr layout = GetKeyboardLayout(0);
				StringBuilder sb = new StringBuilder(8);
				int result = ToUnicodeEx((uint)data.vkCode, (uint)data.scanCode, state, sb, sb.Capacity, 0, layout);
				if (result > 0 && sb.Length > 0)
				{
					ch = sb[0];
					return true;
				}
			}
			catch (Exception)
			{
			}

			int vk = data.vkCode;
			if (vk >= 0x41 && vk <= 0x5A)
			{
				ch = (char)(vk + 32);
				return true;
			}
			if (vk >= 0x30 && vk <= 0x39)
			{
				ch = (char)vk;
				return true;
			}
			return false;
		}

		private static bool IsDown(int vk)
		{
			return (GetAsyncKeyState(vk) & 0x8000) != 0;
		}

		// ---------------- 日志（回调只入队，UI 线程刷盘） ----------------

		private static void Enqueue(string text)
		{
			if (_pending.Count < 200)
			{
				_pending.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + "  [钩子] " + text);
			}
		}

		private void Log(string text)
		{
			Enqueue(text);
			Action<string> handler = StateChanged;
			if (handler != null)
			{
				try { handler(text); } catch (Exception) { }
			}
		}

		/// <summary>把队列里的日志刷到文件（在 UI 线程定时调用，绝不在回调里做）。</summary>
		public static void Flush()
		{
			try
			{
				if (_pending.Count == 0)
				{
					return;
				}
				StringBuilder sb = new StringBuilder();
				while (_pending.Count > 0)
				{
					sb.AppendLine(_pending.Dequeue());
				}
				Trace.LogRaw(sb.ToString());
			}
			catch (Exception)
			{
			}
		}

		// ---------------- Win32 ----------------

		private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

		[StructLayout(LayoutKind.Sequential)]
		private struct KBDLLHOOKSTRUCT
		{
			public int vkCode;
			public int scanCode;
			public int flags;
			public int time;
			public IntPtr dwExtraInfo;
		}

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

		private static string ClassOf(IntPtr hwnd)
		{
			try
			{
				StringBuilder sb = new StringBuilder(256);
				GetClassName(hwnd, sb, sb.Capacity);
				return sb.ToString();
			}
			catch (Exception)
			{
				return "";
			}
		}

		private static string TitleOf(IntPtr hwnd)
		{
			try
			{
				StringBuilder sb = new StringBuilder(256);
				GetWindowText(hwnd, sb, sb.Capacity);
				return sb.ToString();
			}
			catch (Exception)
			{
				return "";
			}
		}

		[DllImport("user32.dll", SetLastError = true)]
		private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);

		[DllImport("user32.dll", SetLastError = true)]
		private static extern bool UnhookWindowsHookEx(IntPtr hhk);

		[DllImport("user32.dll")]
		private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

		[DllImport("kernel32.dll", CharSet = CharSet.Auto)]
		private static extern IntPtr GetModuleHandle(string lpModuleName);

		[DllImport("user32.dll")]
		private static extern IntPtr GetForegroundWindow();

		[DllImport("user32.dll")]
		private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

		[DllImport("user32.dll")]
		private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

		[DllImport("user32.dll", CharSet = CharSet.Auto)]
		private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

		[DllImport("user32.dll", CharSet = CharSet.Auto)]
		private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

		[DllImport("user32.dll")]
		private static extern IntPtr GetParent(IntPtr hWnd);

		[DllImport("user32.dll")]
		private static extern short GetAsyncKeyState(int vKey);

		[StructLayout(LayoutKind.Sequential)]
		private struct MSG
		{
			public IntPtr hwnd;
			public int message;
			public IntPtr wParam;
			public IntPtr lParam;
			public int time;
			public int ptX;
			public int ptY;
		}

		[DllImport("user32.dll")]
		private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

		[DllImport("user32.dll")]
		private static extern bool TranslateMessage(ref MSG lpMsg);

		[DllImport("user32.dll")]
		private static extern IntPtr DispatchMessage(ref MSG lpMsg);

		[DllImport("user32.dll")]
		private static extern bool PostThreadMessage(uint idThread, int msg, IntPtr wParam, IntPtr lParam);

		[DllImport("user32.dll")]
		private static extern IntPtr PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

		[DllImport("kernel32.dll")]
		private static extern uint GetCurrentThreadId();

		[DllImport("user32.dll")]
		private static extern IntPtr GetKeyboardLayout(uint idThread);

		[DllImport("user32.dll")]
		private static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
			[Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);
	}
}

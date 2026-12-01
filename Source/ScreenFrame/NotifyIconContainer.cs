using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;

using ScreenFrame.Helper;
using ScreenFrame.Watcher;

namespace ScreenFrame;

/// <summary>
/// Container of <see cref="System.Windows.Forms.NotifyIcon"/>
/// </summary>
public class NotifyIconContainer : IDisposable
{
	#region Type

	private class NotifyIconWindowListener : NativeWindow
	{
		public static NotifyIconWindowListener Create(NotifyIconContainer container)
		{
			if (!NotifyIconHelper.TryGetNotifyIconWindow(container.NotifyIcon, out NativeWindow window)
				|| (window.Handle == IntPtr.Zero))
			{
				return null;
			}
			return new NotifyIconWindowListener(container, window);
		}

		private readonly NotifyIconContainer _container;

		private NotifyIconWindowListener(NotifyIconContainer container, NativeWindow window)
		{
			this._container = container;
			this.AssignHandle(window.Handle);
		}

		protected override void WndProc(ref Message m)
		{
			_container.WndProc(ref m);

			base.WndProc(ref m);
		}

		public void Close() => this.ReleaseHandle();
	}

	/// <summary>
	/// Encapsulates a method that has a single ref parameter and does not return a value.
	/// </summary>
	/// <typeparam name="T">The parameter of the method that this delegate encapsulates</typeparam>
	/// <param name="obj">The method that this delegate encapsulates</param>
	public delegate void RefAction<T>(ref T obj);

	#endregion

	/// <summary>
	/// NotifyIcon instance
	/// </summary>
	public NotifyIcon NotifyIcon { get; }

	private NotifyIconWindowListener _listener;

	/// <summary>
	/// NotifyIcon window handle (available only after ShowIcon method is called)
	/// </summary>
	public IntPtr NotifyIconHandle => _listener?.Handle ?? IntPtr.Zero;

	/// <summary>
	/// Windows message handlers
	/// </summary>
	/// <remarks>
	/// Key: ID number for windows message
	/// Value: Action to be called when the specified windows message is sent to NotifyIcon
	/// </remarks>
	public IDictionary<int, RefAction<Message>> Handlers { get; } = new Dictionary<int, RefAction<Message>>();

	/// <summary>
	/// Constructor
	/// </summary>
	public NotifyIconContainer()
	{
		NotifyIcon = new NotifyIcon();
		NotifyIcon.MouseClick += OnMouseClick;
		NotifyIcon.MouseDoubleClick += OnMouseDoubleClick;

		// The internal window of NotifyIcon seems to belong to the primary monitor and
		// its DPI information cannot be used as is taking into account the primary taskbar which
		// contains the notification area can be located in a monitor other than the primary one.
		Handlers[WM_DPICHANGED] = (ref Message m) =>
		{
			CheckDpiChanged();
			m.Result = IntPtr.Zero;
		};
	}

	/// <summary>
	/// NotifyIcon text
	/// </summary>
	public string Text
	{
		get => NotifyIcon.Text;
		set => NotifyIcon.Text = value;
	}

	#region Icon

	private System.Drawing.Icon _icon;
	private DpiScale _dpi;

	/// <summary>
	/// Shows NotifyIcon.
	/// </summary>
	/// <param name="iconPath">Path to icon for NotifyIcon</param>
	public void ShowIcon(string iconPath) => ShowIcon(iconPath, Text);

	/// <summary>
	/// Shows NotifyIcon.
	/// </summary>
	/// <param name="iconPath">Path to icon for NotifyIcon</param>
	/// <param name="iconText">Text for NotifyIcon</param>
	public void ShowIcon(string iconPath, string iconText)
	{
		if (string.IsNullOrWhiteSpace(iconPath))
			throw new ArgumentNullException(nameof(iconPath));

		var iconResource = System.Windows.Application.GetResourceStream(new Uri(iconPath));
		if (iconResource is not null)
		{
			using var iconStream = iconResource.Stream;
			var icon = new System.Drawing.Icon(iconStream);
			ShowIcon(icon, iconText);
		}
	}

	/// <summary>
	/// Shows NotifyIcon.
	/// </summary>
	/// <param name="icon">Icon for NotifyIcon</param>
	/// <param name="iconText">Text for NotifyIcon</param>
	public void ShowIcon(System.Drawing.Icon icon, string iconText)
	{
		this._icon = icon ?? throw new ArgumentNullException(nameof(icon));
		_dpi = VisualTreeHelperAddition.GetNotificationAreaDpi();
		Text = iconText;

		NotifyIcon.Icon = GetIcon(this._icon, _dpi);
		NotifyIcon.Visible = true;

		_listener ??= NotifyIconWindowListener.Create(this);
	}

	/// <summary>
	/// Gets the rectangle of NotifyIcon.
	/// </summary>
	/// <returns>Rectangle of NotifyIcon</returns>
	public Rect GetIconRect()
	{
		NotifyIconHelper.TryGetNotifyIconRect(NotifyIcon, out Rect iconRect);
		return iconRect;
	}

	/// <summary>
	/// Processes windows messages sent to NotifyIcon.
	/// </summary>
	/// <param name="m">Windows message</param>
	protected virtual void WndProc(ref Message m)
	{
		if (Handlers.TryGetValue(m.Msg, out RefAction<Message> action))
			action.Invoke(ref m);
	}

	private const int WM_DPICHANGED = 0x02E0;

	private void HandleDpiChanged(ref Message m)
	{
		var oldDpi = _dpi;
		_dpi = VisualTreeHelperAddition.ConvertToDpiScale(m.WParam);
		if (!oldDpi.TypesafeEquals(_dpi))
		{
			OnDpiChanged(oldDpi, _dpi);
		}
		m.Result = IntPtr.Zero;
	}

	private void CheckDpiChanged()
	{
		if (!NotifyIconHelper.TryGetNotifyIconRect(NotifyIcon, out Rect iconRect))
			return;

		var oldDpi = _dpi;
		_dpi = VisualTreeHelperAddition.GetDpi(iconRect.Location);
		if (!oldDpi.TypesafeEquals(_dpi))
		{
			OnDpiChanged(oldDpi, _dpi);
		}
	}

	/// <summary>
	/// Called when DPI of the monitor to which NotifyIcon belongs changed.
	/// </summary>
	/// <param name="oldDpi">Old DPI information</param>
	/// <param name="newDpi">New DPI information</param>
	protected virtual void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
	{
		if (_icon is not null)
		{
			NotifyIcon.Icon = GetIcon(_icon, newDpi);
		}
	}

	private static System.Drawing.Icon GetIcon(System.Drawing.Icon icon, DpiScale dpi)
	{
		var iconSize = GetIconSize(dpi);
		return new System.Drawing.Icon(icon, iconSize);
	}

	private const double Limit16 = 1.1; // Upper limit (110%) for 16x16
	private const double Limit32 = 1.5; // Upper limit (150%) for 32x32
	private const double Limit40 = 2.0; // Upper limit (200%) for 40x40

	private static System.Drawing.Size GetIconSize(DpiScale dpi)
	{
		return dpi.DpiScaleX switch
		{
			<= Limit16 => new System.Drawing.Size(16, 16),
			<= Limit32 => new System.Drawing.Size(32, 32),
			<= Limit40 => new System.Drawing.Size(40, 40),
			_ => new System.Drawing.Size(48, 48)
		};
	}

	#endregion

	#region Click

	/// <summary>
	/// Occurs when mouse left button is clicked while mouse pointer is over NotifyIcon.
	/// </summary>
	public event EventHandler MouseLeftButtonClick;

	/// <summary>
	/// Occurs when mouse right button is clicked while mouse pointer is over NotifyIcon.
	/// </summary>
	public event EventHandler<Point> MouseRightButtonClick;

	private void OnMouseClick(object sender, MouseEventArgs e)
	{
		NotifyIconHelper.SetNotifyIconWindowForeground(NotifyIcon);

		switch (e.Button)
		{
			case MouseButtons.Left:
				MouseLeftButtonClick?.Invoke(sender, EventArgs.Empty);
				break;

			case MouseButtons.Right:
				// Retrieve cursor location because MouseEventArgs.Location property of MouseClick event
				// does not contain data.
				if (CursorHelper.TryGetCursorLocation(out Point location))
					MouseRightButtonClick?.Invoke(sender, location);

				break;
		}

		CheckDpiChanged();
	}

	private void OnMouseDoubleClick(object sender, MouseEventArgs e)
	{
		MouseLeftButtonClick?.Invoke(sender, EventArgs.Empty);

		CheckDpiChanged();
	}

	#endregion

	#region Hover

	private const int WH_MOUSE_LL = 14;
	private const int WM_MOUSEWHEEL = 0x020A;
	private const uint GA_ROOT = 2;

	private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

	[StructLayout(LayoutKind.Sequential)]
	private struct MSLLHOOKSTRUCT
	{
		public POINT pt;
		public uint mouseData;
		public uint flags;
		public uint time;
		public IntPtr dwExtraInfo;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct POINT
	{
		public int x;
		public int y;
	}

	[DllImport("User32.dll", SetLastError = true)]
	private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

	[DllImport("User32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool UnhookWindowsHookEx(IntPtr hhk);

	[DllImport("User32.dll")]
	private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

	[DllImport("User32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetCursorPos(out POINT lpPoint);

	[DllImport("User32.dll")]
	private static extern IntPtr WindowFromPoint(POINT point);

	[DllImport("User32.dll")]
	private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

	[DllImport("User32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

	[DllImport("Kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern IntPtr GetModuleHandle(string lpModuleName);

	private readonly object _lock = new();
	private IntPtr _mouseHookHandle = IntPtr.Zero;
	private LowLevelMouseProc _mouseHookProc;
	private Dispatcher _hookDispatcher;
	private DispatcherTimer _hookReleaseTimer;

	/// <summary>
	/// Occurs when mouse wheel is rotated while mouse pointer is over NotifyIcon.
	/// </summary>
	public event EventHandler<int> MouseWheel
	{
		add
		{
			lock (_lock)
			{
				RegisterMouseWheelHook();
				_mouseWheel += value;
			}
		}
		remove
		{
			lock (_lock)
			{
				_mouseWheel -= value;
				UnregisterMouseWheelHook();
			}
		}
	}
	private event EventHandler<int> _mouseWheel;

	private void RegisterMouseWheelHook()
	{
		if (_mouseWheel is null)
		{
			_hookDispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
			NotifyIcon.MouseMove += OnNotifyIconMouseMove;
		}
	}

	private void UnregisterMouseWheelHook()
	{
		if (_mouseWheel is null)
		{
			NotifyIcon.MouseMove -= OnNotifyIconMouseMove;
			RemoveMouseWheelHook();
		}
	}

	private void EnsureMouseWheelHookInstalled()
	{
		if (_mouseHookHandle == IntPtr.Zero)
		{
			_mouseHookProc = MouseHookCallback;
			_mouseHookHandle = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, GetModuleHandle(null), 0);
		}

		if (_hookReleaseTimer is null)
		{
			_hookReleaseTimer = new DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(800)
			};
			_hookReleaseTimer.Tick += OnHookReleaseTimerTick;
		}
		if (!_hookReleaseTimer.IsEnabled)
		{
			_hookReleaseTimer.Start();
		}
	}

	private void OnHookReleaseTimerTick(object sender, EventArgs e)
	{
		// Keep hook active only while cursor remains over the Monitorian tray icon.
		if (GetCursorPos(out POINT pt)
			&& IsPointOverTaskbarOrOverflow(pt)
			&& NotifyIconHelper.TryGetNotifyIconRect(NotifyIcon, out Rect iconRect)
			&& iconRect.Width > 0 && iconRect.Height > 0
			&& pt.x >= iconRect.Left - 4 && pt.x <= iconRect.Right + 4
			&& pt.y >= iconRect.Top - 4 && pt.y <= iconRect.Bottom + 4)
		{
			return;
		}

		RemoveMouseWheelHook();
	}

	private void RemoveMouseWheelHook()
	{
		_hookReleaseTimer?.Stop();

		if (_mouseHookHandle != IntPtr.Zero)
		{
			UnhookWindowsHookEx(_mouseHookHandle);
			_mouseHookHandle = IntPtr.Zero;
			_mouseHookProc = null;
		}
	}

	private void OnNotifyIconMouseMove(object sender, MouseEventArgs e)
	{
		EnsureMouseWheelHookInstalled();
	}

	private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
	{
		// Fast path: immediately pass through all non-wheel events (mouse moves, clicks, drags) with zero allocations.
		if (nCode < 0 || wParam != (IntPtr)WM_MOUSEWHEEL)
			return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);

		var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
		if (IsPointOverTaskbarOrOverflow(info.pt)
			&& NotifyIconHelper.TryGetNotifyIconRect(NotifyIcon, out Rect iconRect)
			&& iconRect.Width > 0 && iconRect.Height > 0
			&& info.pt.x >= iconRect.Left && info.pt.x <= iconRect.Right
			&& info.pt.y >= iconRect.Top && info.pt.y <= iconRect.Bottom)
		{
			int delta = (short)((info.mouseData >> 16) & 0xFFFF);
			if (delta != 0)
			{
				_hookDispatcher?.BeginInvoke(() => _mouseWheel?.Invoke(this, delta));
				return (IntPtr)1;
			}
		}

		return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
	}

	private static bool IsPointOverTaskbarOrOverflow(POINT pt)
	{
		var hwnd = WindowFromPoint(pt);
		if (hwnd == IntPtr.Zero)
			return false;

		var root = GetAncestor(hwnd, GA_ROOT);
		if (root == IntPtr.Zero)
			root = hwnd;

		var sb = new StringBuilder(64);
		if (GetClassName(root, sb, sb.Capacity) <= 0)
			return false;

		string cls = sb.ToString();
		return cls is "Shell_TrayWnd"
			or "Shell_SecondaryTrayWnd"
			or "NotifyIconOverflowWindow"
			or "TopLevelWindowForOverflowXamlIsland";
	}

	#endregion

	#region IDisposable

	private bool _isDisposed = false;

	/// <summary>
	/// Public implementation of Dispose pattern
	/// </summary>
	public void Dispose()
	{
		Dispose(true);
		GC.SuppressFinalize(this);
	}

	/// <summary>
	/// Protected implementation of Dispose pattern
	/// </summary>
	protected virtual void Dispose(bool disposing)
	{
		if (_isDisposed)
			return;

		if (disposing)
		{
			RemoveMouseWheelHook();
			_listener?.Close();
			NotifyIcon.Dispose();
		}

		_isDisposed = true;
	}

	#endregion
}
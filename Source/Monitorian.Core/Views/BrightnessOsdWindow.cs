using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

using ScreenFrame;
using ScreenFrame.Painter;

namespace Monitorian.Core.Views;

internal sealed class BrightnessOsdWindow : Window
{
	#region Win32

	private const int GWL_EXSTYLE = -20;
	private const int WS_EX_TRANSPARENT = 0x00000020;
	private const int WS_EX_TOOLWINDOW = 0x00000080;
	private const int WS_EX_NOACTIVATE = 0x08000000;

	private const uint SWP_NOSIZE = 0x0001;
	private const uint SWP_NOACTIVATE = 0x0010;
	private const uint SWP_SHOWWINDOW = 0x0040;
	private static readonly IntPtr HWND_TOPMOST = new(-1);

	[DllImport("User32.dll", SetLastError = true)]
	private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

	[DllImport("User32.dll", SetLastError = true)]
	private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

	[DllImport("User32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetWindowPos(
		IntPtr hWnd,
		IntPtr hWndInsertAfter,
		int x,
		int y,
		int cx,
		int cy,
		uint uFlags);

	#endregion

	private const double CardWidth = 238;
	private const double ShadowMargin = 10;
	private const double BarWidth = 128;

	private readonly Border _cardBorder;
	private readonly TextBlock _nameText;
	private readonly TextBlock _iconText;
	private readonly Border _barTrack;
	private readonly Border _barFill;
	private readonly TextBlock _valueText;
	private readonly DispatcherTimer _hideTimer;
	private bool _isClosingFade;
	private ColorTheme? _appliedTheme;
	private Color? _appliedAccent;

	public bool IsClosed { get; private set; }

	public BrightnessOsdWindow()
	{
		WindowStyle = WindowStyle.None;
		AllowsTransparency = true;
		Background = Brushes.Transparent;
		ResizeMode = ResizeMode.NoResize;
		SizeToContent = SizeToContent.WidthAndHeight;
		Topmost = true;
		ShowActivated = false;
		ShowInTaskbar = false;
		Focusable = false;
		IsHitTestVisible = false;
		SnapsToDevicePixels = true;
		UseLayoutRounding = true;

		_nameText = new TextBlock
		{
			FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
			FontSize = 11,
			Margin = new Thickness(2, 0, 2, 5),
			TextTrimming = TextTrimming.CharacterEllipsis,
			Visibility = Visibility.Collapsed
		};

		_iconText = new TextBlock
		{
			Text = "\uE706", // Brightness sun glyph in Segoe Fluent Icons / Segoe MDL2 Assets
			FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
			FontSize = 16,
			VerticalAlignment = VerticalAlignment.Center,
			HorizontalAlignment = HorizontalAlignment.Center,
			Width = 22
		};

		_barFill = new Border
		{
			Height = 4,
			Width = 0,
			CornerRadius = new CornerRadius(2),
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Center
		};

		_barTrack = new Border
		{
			Width = BarWidth,
			Height = 4,
			CornerRadius = new CornerRadius(2),
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(10, 0, 12, 0),
			Child = _barFill
		};

		_valueText = new TextBlock
		{
			FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
			FontSize = 14,
			FontWeight = FontWeights.SemiBold,
			VerticalAlignment = VerticalAlignment.Center,
			HorizontalAlignment = HorizontalAlignment.Right,
			TextAlignment = TextAlignment.Right,
			Width = 34
		};
		Typography.SetNumeralAlignment(_valueText, FontNumeralAlignment.Tabular);

		var row = new Grid();
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		Grid.SetColumn(_iconText, 0);
		Grid.SetColumn(_barTrack, 1);
		Grid.SetColumn(_valueText, 2);
		row.Children.Add(_iconText);
		row.Children.Add(_barTrack);
		row.Children.Add(_valueText);

		var stack = new StackPanel
		{
			Orientation = Orientation.Vertical
		};
		stack.Children.Add(_nameText);
		stack.Children.Add(row);

		_cardBorder = new Border
		{
			Width = CardWidth,
			CornerRadius = new CornerRadius(8),
			BorderThickness = new Thickness(1),
			Padding = new Thickness(14, 12, 14, 12),
			Margin = new Thickness(ShadowMargin),
			Child = stack,
			Effect = new DropShadowEffect
			{
				BlurRadius = 14,
				ShadowDepth = 2,
				Opacity = 0.28,
				Color = Colors.Black
			}
		};

		Content = _cardBorder;

		_hideTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(1500)
		};
		_hideTimer.Tick += OnHideTimerTick;
	}

	protected override void OnSourceInitialized(EventArgs e)
	{
		base.OnSourceInitialized(e);

		if (PresentationSource.FromVisual(this) is HwndSource hwndSource &&
			hwndSource.CompositionTarget is HwndTarget hwndTarget)
		{
			// Software rendering on this tiny layered OSD window avoids D3D9/DWM layered-surface
			// freezes after S3 sleep resume or HDR <-> SDR mode switches on GPU drivers.
			hwndTarget.RenderMode = RenderMode.SoftwareOnly;
		}

		var hwnd = new WindowInteropHelper(this).Handle;
		if (hwnd != IntPtr.Zero)
		{
			int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
			SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW);
		}
	}

	protected override void OnClosed(EventArgs e)
	{
		_hideTimer.Stop();
		_isClosingFade = false;
		IsClosed = true;
		base.OnClosed(e);
	}

	public void ShowBrightness(string monitorName, int brightness, bool showMonitorName, Rect iconRect, ColorTheme theme)
	{
		if (IsClosed)
			return;

		int clamped = Math.Max(0, Math.Min(100, brightness));

		ApplyTheme(theme);

		if (showMonitorName && !string.IsNullOrWhiteSpace(monitorName))
		{
			_nameText.Text = monitorName;
			_nameText.Visibility = Visibility.Visible;
		}
		else
		{
			_nameText.Visibility = Visibility.Collapsed;
		}

		_valueText.Text = clamped.ToString();
		_barFill.Width = BarWidth * clamped / 100.0;

		// Cancel any active fade-out animation and keep full opacity.
		_isClosingFade = false;
		BeginAnimation(OpacityProperty, null);
		Opacity = 1.0;

		if (!IsVisible)
		{
			Visibility = Visibility.Visible;
			Show();
		}

		UpdateLayout();
		PositionAboveIcon(iconRect);
		InvalidateVisual();

		_hideTimer.Stop();
		_hideTimer.Start();
	}

	public void HideImmediate()
	{
		_hideTimer.Stop();
		_isClosingFade = false;
		if (!IsClosed)
		{
			BeginAnimation(OpacityProperty, null);
			Close();
		}
	}

	private void OnHideTimerTick(object sender, EventArgs e)
	{
		_hideTimer.Stop();
		if (IsClosed)
			return;

		_isClosingFade = true;
		var anim = new DoubleAnimation(Opacity, 0.0, new Duration(TimeSpan.FromMilliseconds(180)))
		{
			FillBehavior = FillBehavior.Stop
		};
		anim.Completed += (_, _) =>
		{
			if (_isClosingFade && !IsClosed)
			{
				_isClosingFade = false;
				Close();
			}
		};
		BeginAnimation(OpacityProperty, anim);
	}

	private void ApplyTheme(ColorTheme theme)
	{
		bool isLight = (theme == ColorTheme.Light);
		Color accentColor = ResolveAccentColor(isLight);

		if (_appliedTheme == theme && _appliedAccent == accentColor)
			return;

		_appliedTheme = theme;
		_appliedAccent = accentColor;

		if (isLight)
		{
			_cardBorder.Background = new SolidColorBrush(Color.FromArgb(0xF8, 0xF3, 0xF3, 0xF3));
			_cardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00));
			_iconText.Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
			_valueText.Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
			_nameText.Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x5C, 0x5C));
			_barTrack.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00));
		}
		else
		{
			_cardBorder.Background = new SolidColorBrush(Color.FromArgb(0xF8, 0x24, 0x24, 0x24));
			_cardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
			_iconText.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF5));
			_valueText.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF5));
			_nameText.Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xB8));
			_barTrack.Background = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
		}

		_barFill.Background = new SolidColorBrush(accentColor);
	}

	private static Color ResolveAccentColor(bool isLight)
	{
		try
		{
			if (Application.Current?.TryFindResource("App.Background.Accent.StaticColor") is Color c)
				return c;
		}
		catch
		{
			// Fallback to default Windows blue accent.
		}
		return isLight ? Color.FromRgb(0x00, 0x67, 0xC0) : Color.FromRgb(0x60, 0xCD, 0xFF);
	}

	private void PositionAboveIcon(Rect iconRect)
	{
		var hwnd = new WindowInteropHelper(this).Handle;
		if (hwnd == IntPtr.Zero)
			return;

		var dpi = VisualTreeHelper.GetDpi(this);
		double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
		double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

		double winW = ActualWidth * scaleX;
		double winH = ActualHeight * scaleY;
		if (winW <= 0 || winH <= 0)
			return;

		Rect workRect;
		if (!iconRect.IsEmpty && WindowHelper.TryGetMonitorRect(iconRect, out _, out Rect wr))
		{
			workRect = wr;
		}
		else
		{
			workRect = new Rect(
				SystemParameters.WorkArea.Left * scaleX,
				SystemParameters.WorkArea.Top * scaleY,
				SystemParameters.WorkArea.Width * scaleX,
				SystemParameters.WorkArea.Height * scaleY);
		}

		double shadowPxX = ShadowMargin * scaleX;
		double shadowPxY = ShadowMargin * scaleY;
		double edgeGapX = 12 * scaleX;
		double edgeGapY = 12 * scaleY;

		double x;
		double y;

		if (!iconRect.IsEmpty)
		{
			x = iconRect.Left + (iconRect.Width - winW) / 2.0;

			// If icon is near top edge (top taskbar), place below workArea.Top; otherwise above workArea.Bottom.
			if (iconRect.Bottom <= workRect.Top + (4 * scaleY))
			{
				y = workRect.Top + edgeGapY - shadowPxY;
			}
			else
			{
				y = workRect.Bottom - winH - edgeGapY + shadowPxY;
			}
		}
		else
		{
			x = workRect.Right - winW - edgeGapX + shadowPxX;
			y = workRect.Bottom - winH - edgeGapY + shadowPxY;
		}

		double minX = workRect.Left + edgeGapX - shadowPxX;
		double maxX = workRect.Right - winW - edgeGapX + shadowPxX;
		double minY = workRect.Top + edgeGapY - shadowPxY;
		double maxY = workRect.Bottom - winH - edgeGapY + shadowPxY;

		if (maxX >= minX) x = Math.Max(minX, Math.Min(maxX, x));
		if (maxY >= minY) y = Math.Max(minY, Math.Min(maxY, y));

		SetWindowPos(
			hwnd,
			HWND_TOPMOST,
			(int)Math.Round(x),
			(int)Math.Round(y),
			0,
			0,
			SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
	}
}

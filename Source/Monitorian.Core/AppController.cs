using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;

using Monitorian.Core.Helper;
using Monitorian.Core.Models;
using Monitorian.Core.Models.Monitor;
using Monitorian.Core.Models.Watcher;
using Monitorian.Core.ViewModels;
using Monitorian.Core.Views;
using ScreenFrame;
using StartupAgency;

namespace Monitorian.Core;

public abstract class AppController
{
	protected readonly Application _current = Application.Current;

	protected readonly AppKeeper _keeper;
	protected internal StartupAgent StartupAgent => _keeper.StartupAgent;

	protected internal Settings Settings { get; }

	public ObservableCollection<MonitorViewModel> Monitors { get; }
	protected readonly object _monitorsLock = new();

	public WindowPainter WindowPainter { get; }
	public NotifyIconContainer NotifyIconContainer { get; }
	private BrightnessOsdWindow _brightnessOsdWindow;

	private readonly SessionWatcher _sessionWatcher;
	private readonly PowerWatcher _powerWatcher;
	private readonly DisplaySettingsWatcher _displaySettingsWatcher;
	private readonly DisplayInformationWatcher _displayInformationWatcher;
	private readonly BrightnessWatcher _brightnessWatcher;
	private readonly BrightnessConnector _brightnessConnector;

	public AppController(AppKeeper keeper, Settings settings)
	{
		this._keeper = keeper ?? throw new ArgumentNullException(nameof(keeper));
		this.Settings = settings ?? throw new ArgumentNullException(nameof(settings));

		LanguageService.SwitchDefault();

		Monitors = new ObservableCollection<MonitorViewModel>();
		BindingOperations.EnableCollectionSynchronization(Monitors, _monitorsLock);

		WindowPainter = new WindowPainter();
		NotifyIconContainer = new NotifyIconContainer();

		_sessionWatcher = new SessionWatcher();
		_powerWatcher = new PowerWatcher();
		_displaySettingsWatcher = new DisplaySettingsWatcher();
		_displayInformationWatcher = new DisplayInformationWatcher();
		_brightnessWatcher = new BrightnessWatcher();
		_brightnessConnector = new BrightnessConnector();
	}

	public virtual async Task InitiateAsync()
	{
		await Settings.InitiateAsync();
		Settings.MonitorCustomizations.AbsoluteCapacity = MaxKnownMonitorsCount;
		Settings.PropertyChanged += OnSettingsChanged;

		OnSettingsInitiated();
		OperationRecorder.Record($"Connectable by named pipes: {StartupAgent.IsConnectable}");

		WindowPainter.ApplyInitialTheme();
		NotifyIconContainer.ShowIcon(WindowPainter.GetIconPath(), ProductInfo.Title);
		WindowPainter.ThemeChanged += (_, _) =>
		{
			NotifyIconContainer.ShowIcon(WindowPainter.GetIconPath());
		};

		var mainWindow = new MainWindow(this);
		_current.MainWindow = mainWindow;

		if (StartupAgent.IsWindowShowExpected())
		{
			mainWindow.CursorLocation = CursorHelper.GetCursorLocation();
			mainWindow.Show();
		}

		await ScanAsync();

		StartupAgent.HandleRequestAsync = HandleRequestAsync;

		NotifyIconContainer.MouseLeftButtonClick += OnMainWindowShowRequestedBySelf;
		NotifyIconContainer.MouseRightButtonClick += OnMenuWindowShowRequested;

		if (ViewManager.IsIconWheelEnabled())
			NotifyIconContainer.MouseWheel += (_, delta) => ReflectMouseWheel(delta);

		_sessionWatcher.Subscribe((e) => OnMonitorsChangeInferred(nameof(SessionWatcher), e));
		_powerWatcher.Subscribe((e) => OnMonitorsChangeInferred(nameof(PowerWatcher), e), StartupAgent.IsStartedOnSignIn());
		_displaySettingsWatcher.Subscribe((e) =>
		{
			if (!_powerWatcher.IsDisplayOff)
			{
				OnMonitorsChangeInferred(nameof(DisplaySettingsWatcher), e);
			}
		});

		_displayInformationWatcher.Subscribe((deviceInstanceId, sdrWhiteLevel) =>
		{
			if (!_sessionWatcher.IsLocked)
				Update(deviceInstanceId, sdrWhiteLevel);
		});

		if (Monitors.Any(x => x.IsInternal))
		{
			_brightnessWatcher.Subscribe((instanceName, brightness) =>
			{
				if (!_sessionWatcher.IsLocked)
					Update(instanceName, brightness);
			},
			(message) => OperationRecorder.Record(message));

			if (_brightnessConnector.IsEnabled)
			{
				await _brightnessConnector.InitiateAsync((brightness) =>
				{
					if (!_sessionWatcher.IsLocked)
						Update(null, brightness);
				},
				(message) => OperationRecorder.Record(message),
				() => _current.Dispatcher.Invoke(() => _current.MainWindow.Visibility is Visibility.Visible));
			}
		}

		await CleanAsync();
	}

	public virtual void End()
	{
		_isEnded = true;
		CancelEmptyRecovery(resetAttempts: true);

		CloseBrightnessOsd();

		MonitorsDispose();

		NotifyIconContainer.Dispose();
		WindowPainter.Dispose();

		_sessionWatcher.Dispose();
		_powerWatcher.Dispose();
		_displaySettingsWatcher.Dispose();
		_displayInformationWatcher.Dispose();
		_brightnessWatcher.Dispose();
		_brightnessConnector.Dispose();
	}

	protected virtual Task<string> HandleRequestAsync(IReadOnlyCollection<string> args)
	{
		OnMainWindowShowRequestedByOther(null, EventArgs.Empty);
		return Task.FromResult<string>(null);
	}

	protected async void OnMainWindowShowRequestedBySelf(object sender, EventArgs e)
	{
		ShowMainWindow();
		await CheckUpdateAsync();

		if (_brightnessConnector.IsEnabled)
			await _brightnessConnector.ConnectAsync(true);
	}

	protected async void OnMainWindowShowRequestedByOther(object sender, EventArgs e)
	{
		_current.Dispatcher.Invoke(() => ShowMainWindow(true));
		await CheckUpdateAsync();

		if (_brightnessConnector.IsEnabled)
			await _brightnessConnector.ConnectAsync(true);
	}

	protected void OnMenuWindowShowRequested(object sender, Point e)
	{
		ShowMenuWindow(e);
	}

	protected virtual void ShowMainWindow(bool useCursorLocation = false)
	{
		CloseBrightnessOsd();

		var window = (MainWindow)_current.MainWindow;
		if (window is { CanBeShown: false } or { Visibility: Visibility.Visible, IsForeground: true })
			return;

		window.CursorLocation = useCursorLocation ? CursorHelper.GetCursorLocation() : null;
		window.ShowForeground();
		window.Activate();
	}

	protected virtual void HideMainWindow()
	{
		var window = (MainWindow)_current.MainWindow;
		if (window is { Visibility: Visibility.Hidden })
			return;

		window.ClearHide();
	}

	protected virtual void ShowMenuWindow(Point pivot)
	{
		var window = new MenuWindow(this, pivot);
		window.ViewModel.CloseAppRequested += (_, _) => _current.Shutdown();
		window.MenuSectionTop.Add(new DevSection(this));
		window.Show();
	}

	protected virtual async void OnSettingsInitiated()
	{
		if (Settings.UsesAccentColor)
			WindowPainter.AttachAccentColors();

		if (Settings.AdjustsSdrContent)
			_displayInformationWatcher.TryEnable();

		ViewManager.InvertsScrollDirection = Settings.InvertsScrollDirection;

		if (Settings.RecordsOperationLog)
			await OperationRecorder.EnableAsync("Initiated");
	}

	protected virtual async void OnSettingsChanged(object sender, PropertyChangedEventArgs e)
	{
		switch (e.PropertyName)
		{
			case nameof(Settings.UsesAccentColor):
				if (Settings.UsesAccentColor)
					WindowPainter.AttachAccentColors();
				else
					WindowPainter.DetachAccentColors();

				break;

			case nameof(Settings.AdjustsSdrContent):
				var isChanged = Settings.AdjustsSdrContent
					? _displayInformationWatcher.TryEnable()
					: _displayInformationWatcher.Disable();

				if (isChanged)
					OnMonitorsChangeInferred($"SettingsChanged {nameof(Settings.AdjustsSdrContent)}");

				break;

			case nameof(Settings.InvertsScrollDirection):
				ViewManager.InvertsScrollDirection = Settings.InvertsScrollDirection;
				break;

			case nameof(Settings.EnablesUnison) when !Settings.EnablesUnison:
				foreach (var m in Monitors)
					m.IsUnison = false;

				break;

			case nameof(Settings.EnablesRange) when !Settings.EnablesRange:
				foreach (var m in Monitors)
					m.IsRangeChanging = false;

				break;

			case nameof(Settings.EnablesContrast) when !Settings.EnablesContrast:
				foreach (var m in Monitors)
					m.IsContrastChanging = false;

				break;

			case nameof(Settings.EnablesIdentity) when !Settings.EnablesIdentity:
				foreach (var m in Monitors)
					m.IsIdentityShown = false;

				break;

			case nameof(Settings.RecordsOperationLog):
				if (Settings.RecordsOperationLog)
					await OperationRecorder.EnableAsync("Enabled");
				else
					OperationRecorder.Disable();

				break;
		}
	}

	#region Monitors

	protected virtual async void OnMonitorsChangeInferred(object sender, ICountEventArgs e = null)
	{
		OperationRecorder.Record($"{nameof(OnMonitorsChangeInferred)} ({sender}{e?.Description})");

		await ProceedScanAsync(e);
	}

	private static readonly int[] EmptyRecoveryIntervalsSeconds = [5, 10, 15, 30, 30];
	private CancellationTokenSource _emptyRecoveryCts;
	private int _emptyRecoveryAttempt = 0;
	private volatile bool _isEnded = false;

	private bool HasControllableMonitor()
	{
		lock (_monitorsLock)
		{
			return Monitors.Any(x => x.IsControllable);
		}
	}

	private bool HasUnresponsiveHdrMonitor()
	{
		lock (_monitorsLock)
		{
			return Monitors.Any(x => x.IsHdr && !x.IsResponding);
		}
	}

	private void CancelEmptyRecovery(bool resetAttempts = false)
	{
		var cts = Interlocked.Exchange(ref _emptyRecoveryCts, null);
		if (cts is not null)
		{
			cts.Cancel();
			cts.Dispose();
		}
		if (resetAttempts)
		{
			Interlocked.Exchange(ref _emptyRecoveryAttempt, 0);
		}
	}

	private void ScheduleEmptyRecoveryIfNeeded()
	{
		if (_isEnded)
			return;

		if (HasControllableMonitor())
		{
			CancelEmptyRecovery(resetAttempts: true);
			return;
		}

		if (_powerWatcher.IsDisplayOff || _sessionWatcher.IsLocked)
		{
			CancelEmptyRecovery(resetAttempts: false);
			return;
		}

		int attempt = Interlocked.Increment(ref _emptyRecoveryAttempt) - 1;
		if (attempt >= EmptyRecoveryIntervalsSeconds.Length)
			return;

		var cts = new CancellationTokenSource();
		var previous = Interlocked.Exchange(ref _emptyRecoveryCts, cts);
		if (previous is not null)
		{
			previous.Cancel();
			previous.Dispose();
		}

		var delay = TimeSpan.FromSeconds(EmptyRecoveryIntervalsSeconds[attempt]);
		_ = Task.Run(async () =>
		{
			try
			{
				await Task.Delay(delay, cts.Token).ConfigureAwait(false);
				if (!cts.IsCancellationRequested && !_isEnded && !_powerWatcher.IsDisplayOff && !_sessionWatcher.IsLocked && !HasControllableMonitor())
				{
					await ScanAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
				}
			}
			catch (OperationCanceledException)
			{
			}
		});
	}

	protected virtual async Task ProceedScanAsync(ICountEventArgs e)
	{
		if (e is DisplayStateChangedCountEventArgs { Data: DisplayStates.Off }
			or PowerModeChangedCountEventArgs { Data: Microsoft.Win32.PowerModes.Suspend }
			or SessionSwitchCountEventArgs { Data: Microsoft.Win32.SessionSwitchReason.SessionLock })
		{
			CancelEmptyRecovery(resetAttempts: false);
			ReleaseDdcHandles(hideOsd: true);
			return;
		}

		if (e is { Count: 0 })
		{
			// New wake / unlock event: reset empty-list recovery budget so slow DP wakes get full retries.
			CancelEmptyRecovery(resetAttempts: true);
			return;
		}

		if (e is (DisplayStateChangedCountEventArgs { Count: >= 3 } or SessionSwitchCountEventArgs { Count: >= 3 })
			&& HasControllableMonitor())
		{
			return;
		}

		await ScanAsync(TimeSpan.FromSeconds(3));
	}

	private void ReleaseDdcHandles(bool hideOsd)
	{
		if (hideOsd)
		{
			CloseBrightnessOsd();
		}

		MonitorViewModel[] snapshot;
		lock (_monitorsLock)
		{
			snapshot = Monitors.ToArray();
		}

		foreach (var m in snapshot)
		{
			m.ReleaseDdcHandle();
		}

		if (hideOsd)
		{
			OperationRecorder.Record($"{nameof(ReleaseDdcHandles)} (Count: {snapshot.Length})");
		}
	}

	protected internal virtual void OnMonitorAccessFailed(AccessResult result)
	{
		OperationRecorder.Record($"{nameof(OnMonitorAccessFailed)}" + Environment.NewLine
			+ $"Status: {result.Status}" + Environment.NewLine
			+ $"Message: {result.Message}");
	}

	protected internal virtual void OnMonitorsChangeFound()
	{
		OperationRecorder.Record($"{nameof(OnMonitorsChangeFound)}");

		if (_current.Dispatcher.CheckAccess())
		{
			_displaySettingsWatcher.RaiseDisplaySettingsChanged();
		}
		else
		{
			_current.Dispatcher.BeginInvoke(() => _displaySettingsWatcher.RaiseDisplaySettingsChanged());
		}
	}

	internal event EventHandler<bool> ScanningChanged;

	protected virtual Task<byte> GetMaxMonitorsCountAsync() => Task.FromResult<byte>(4);
	protected const int MaxKnownMonitorsCount = 64;

	protected virtual MonitorViewModel GetMonitor(IMonitor monitorItem) => new MonitorViewModel(this, monitorItem);
	protected virtual void DisposeMonitor(MonitorViewModel monitor) => monitor?.Dispose();

	private int _scanCount = 0;
	private int _updateCount = 0;

	internal Task ScanAsync() => ScanAsync(TimeSpan.Zero);
	internal Task ScanAsync(TimeSpan interval) => ScanAsync(interval, TimeSpan.FromMinutes(5));

	protected virtual async Task ScanAsync(TimeSpan interval, TimeSpan timeout)
	{
		var isEntered = false;
		try
		{
			isEntered = (Interlocked.Increment(ref _scanCount) == 1);
			if (isEntered)
			{
				ScanningChanged?.Invoke(this, true);

				var intervalTask = (interval > TimeSpan.Zero) ? Task.Delay(interval) : Task.CompletedTask;

				OperationRecorder.StartGroupRecord($"{nameof(ScanAsync)}");

				int maxMonitorsCount = await GetMaxMonitorsCountAsync();
				int monitorsCount = 0;
				var controllableMonitorExists = false;

				async Task CheckUpdateAsync(MonitorViewModel m)
				{
					if (m.IsReachable &&
						Interlocked.Increment(ref monitorsCount) <= maxMonitorsCount)
					{
						if (await Task.Run(() => m.UpdateBrightness()))
							m.IsTarget = true;

						if (m.IsControllable)
							controllableMonitorExists = true;
					}
					else
					{
						m.IsTarget = false;
					}
				}

				// Release any cached DDC/CI physical monitor handles before enumerating fresh handles.
				ReleaseDdcHandles(hideOsd: false);

				var sources = await MonitorManager.GetMonitorsAsync();

				var oldMonitorIndices = Enumerable.Range(0, Monitors.Count).ToList();
				var newMonitorSources = new List<IMonitorSource>(sources.Count);
				var sourceTasks = new List<Task>(sources.Count);

				foreach (var source in sources)
				{
					var oldMonitorExists = false;

					foreach (int index in oldMonitorIndices)
					{
						var oldMonitor = Monitors[index];
						if (string.Equals(oldMonitor.DeviceInstanceId, source.DeviceInstanceId, StringComparison.OrdinalIgnoreCase))
						{
							oldMonitorExists = true;
							oldMonitorIndices.Remove(index);

							sourceTasks.Add(source.GetMonitorAsync(timeout).ContinueWith(x =>
							{
								oldMonitor.Replace(x.Result);
								return CheckUpdateAsync(oldMonitor);
							}).Unwrap());
							break;
						}
					}

					if (!oldMonitorExists)
						newMonitorSources.Add(source);
				}

				if (oldMonitorIndices.Count > 0)
				{
					// Reverse indices to start removing from the tail.
					oldMonitorIndices.Reverse();
					foreach (int index in oldMonitorIndices)
					{
						DisposeMonitor(Monitors[index]);
						lock (_monitorsLock)
						{
							Monitors.RemoveAt(index);
						}
					}
				}

				if (newMonitorSources.Count > 0)
				{
					foreach (var source in newMonitorSources)
					{
						sourceTasks.Add(source.GetMonitorAsync(timeout).ContinueWith(async x =>
						{
							var newMonitor = GetMonitor(x.Result);
							lock (_monitorsLock)
							{
								Monitors.Add(newMonitor);
							}
							await CheckUpdateAsync(newMonitor);
						}).Unwrap());
					}
				}

				// Wait for the interval to elapse and for source tasks to complete.
				await Task.WhenAll([intervalTask, .. sourceTasks]);

				foreach (var source in sources)
				{
					OperationRecorder.AddGroupRecordItem("Sources", new UnquotedValue(source.ToString()));
					source.Dispose();
				}

				foreach (var m in Monitors.Where(x => !x.IsControllable))
					m.IsTarget = !controllableMonitorExists;

				OperationRecorder.AddGroupRecordItems(nameof(Monitors), Monitors.Select(x => new UnquotedValue(x.ToString())));
				OperationRecorder.FlushGroupRecord();
			}
		}
		finally
		{
			if (isEntered)
			{
				ScanningChanged?.Invoke(this, false);

				Interlocked.Exchange(ref _scanCount, 0);

				ScheduleEmptyRecoveryIfNeeded();
			}
		}
	}

	protected virtual async Task CheckUpdateAsync()
	{
		if (_scanCount > 0)
			return;

		var isEntered = false;
		try
		{
			isEntered = (Interlocked.Increment(ref _updateCount) == 1);
			if (isEntered)
			{
				if (!HasControllableMonitor()
					|| HasUnresponsiveHdrMonitor()
					|| await Task.Run(() => MonitorManager.CheckMonitorsChanged()))
				{
					CancelEmptyRecovery(resetAttempts: true);
					await ScanAsync();
					if (!HasControllableMonitor() || HasUnresponsiveHdrMonitor())
					{
						OnMonitorsChangeFound();
					}
				}
				else
				{
					await Task.WhenAll(Monitors
						.Where(x => x.IsTarget)
						.SelectMany(x => new[]
						{
							Task.Run(() => x.UpdateBrightness()),
							(x.IsContrastChanging ? Task.Run(() => x.UpdateContrast()) : Task.CompletedTask),
						}));
				}
			}
		}
		finally
		{
			if (isEntered)
			{
				Interlocked.Exchange(ref _updateCount, 0);
			}
		}
	}

	protected virtual void Update(string instanceName, int brightness)
	{
		var monitor = !string.IsNullOrEmpty(instanceName)
			? Monitors.FirstOrDefault(x => instanceName.StartsWith(x.DeviceInstanceId, StringComparison.OrdinalIgnoreCase))
			: Monitors.FirstOrDefault(x => x.IsInternal);

		EnsureUnisonWorkable(monitor);
		monitor?.UpdateBrightness(brightness);
	}

	protected virtual void Update(string deviceInstanceId, float sdrWhiteLevel)
	{
		MonitorViewModel monitor;
		lock (_monitorsLock)
		{
			monitor = Monitors.FirstOrDefault(x => deviceInstanceId == x.DeviceInstanceId);
		}
		if (monitor is null)
			return;

		bool isNowHdr = (sdrWhiteLevel >= 0);
		if (isNowHdr != monitor.IsHdr)
		{
			CancelEmptyRecovery(resetAttempts: true);
			OnMonitorsChangeFound();
			return;
		}

		if (!isNowHdr)
			return;

		EnsureUnisonWorkable(monitor);
		monitor.UpdateBrightness((int)sdrWhiteLevel);
	}

	private DateTimeOffset _lastEmptyRescanTime = DateTimeOffset.MinValue;

	private void ReflectMouseWheel(int delta)
	{
		var monitors = Monitors.Where(x => x.IsTarget && x.IsControllable).ToArray();
		var monitor = monitors.FirstOrDefault(x => ReferenceEquals(x, SelectedMonitor))
			?? monitors.FirstOrDefault(); // Fallback
		if (monitor is null || !monitor.IsResponding)
		{
			var now = DateTimeOffset.UtcNow;
			if (now - _lastEmptyRescanTime >= TimeSpan.FromSeconds(5))
			{
				_lastEmptyRescanTime = now;
				CancelEmptyRecovery(resetAttempts: true);
				_ = ScanAsync();
			}
			if (monitor is null)
				return;
		}

		EnsureUnisonWorkable(monitor);

		bool increase = ViewManager.InvertsMouseVerticalWheel ? (delta < 0) : (delta > 0);
		if (increase)
		{
			monitor.IncrementBrightness(ViewManager.WheelFactor, false);
		}
		else
		{
			monitor.DecrementBrightness(ViewManager.WheelFactor, false);
		}

		ShowBrightnessOsd(monitor, monitors.Length > 1);
	}

	private void CloseBrightnessOsd()
	{
		void CloseCore()
		{
			var osd = _brightnessOsdWindow;
			_brightnessOsdWindow = null;
			osd?.HideImmediate();
		}

		if (_current?.Dispatcher is null || _current.Dispatcher.CheckAccess())
		{
			CloseCore();
		}
		else
		{
			_current.Dispatcher.BeginInvoke(CloseCore);
		}
	}

	private void ShowBrightnessOsd(MonitorViewModel monitor, bool showMonitorName)
	{
		if (_current.MainWindow is { Visibility: Visibility.Visible })
			return;

		if (_brightnessOsdWindow is null || _brightnessOsdWindow.IsClosed)
		{
			var osd = new BrightnessOsdWindow();
			osd.Closed += (_, _) =>
			{
				if (ReferenceEquals(_brightnessOsdWindow, osd))
					_brightnessOsdWindow = null;
			};
			_brightnessOsdWindow = osd;
		}

		_brightnessOsdWindow.ShowBrightness(
			monitor.Name,
			monitor.Brightness,
			showMonitorName,
			NotifyIconContainer.GetIconRect(),
			WindowPainter.CurrentTheme);
	}

	protected internal MonitorViewModel SelectedMonitor
	{
		get => _selectedMonitor ??= Monitors.FirstOrDefault(x => string.Equals(x.DeviceInstanceId, Settings.SelectedDeviceInstanceId));
		set
		{
			if ((value is null) || ReferenceEquals(_selectedMonitor, value))
				return;

			_selectedMonitor = value;
			Settings.SelectedDeviceInstanceId = value.DeviceInstanceId;
		}
	}
	private MonitorViewModel _selectedMonitor;

	private void MonitorsDispose()
	{
		foreach (var m in Monitors)
			m.Dispose();
	}

	#endregion

	#region Customization

	protected internal virtual bool TryLoadCustomization(string deviceInstanceId, ref string name, ref bool isUnison, ref byte lowest, ref byte highest, ref long changed)
	{
		if (Settings.MonitorCustomizations.TryGetValue(deviceInstanceId, out MonitorCustomizationItem m)
			&& m.IsValid)
		{
			name = m.Name;
			isUnison = m.IsUnison && Settings.EnablesUnison;
			lowest = m.Lowest;
			highest = m.Highest;
			changed = m.Changed;
			return true;
		}
		return false;
	}

	protected internal virtual void SaveCustomization(string deviceInstanceId, string name, bool isUnison, byte lowest, byte highest, long changed)
	{
		MonitorCustomizationItem m = new(name, isUnison, lowest, highest, changed);
		if (m.IsValid && !m.IsDefault)
		{
			Settings.MonitorCustomizations.Add(deviceInstanceId, m);
		}
		else
		{
			Settings.MonitorCustomizations.Remove(deviceInstanceId);
		}
	}

	private bool _isUnisonWorkable;

	protected virtual void EnsureUnisonWorkable(MonitorViewModel monitor)
	{
		if (_isUnisonWorkable || (monitor is not { IsUnison: true }))
			return;

		_current.Dispatcher.Invoke(() =>
		{
			if (!_current.MainWindow.IsLoaded)
			{
				((MainWindow)_current.MainWindow).ShowUnnoticed();
			}
			_isUnisonWorkable = true;
		});
	}

	#endregion

	#region Clean

	protected virtual Task CleanAsync()
	{
		var orphanFilePath = Path.Combine(Path.GetTempPath(), "License.html");
		if (!File.Exists(orphanFilePath))
			return Task.CompletedTask;

		return Task.Run(() => File.Delete(orphanFilePath));
	}

	#endregion
}
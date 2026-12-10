using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Monitorian.Core.Models.Monitor;

/// <summary>
/// Physical monitor controlled by DDC/CI (external monitor)
/// </summary>
internal class DdcMonitorItem : MonitorItem
{
	private static readonly TimeSpan IdleReleaseDelay = TimeSpan.FromSeconds(8);

	private readonly object _handleLock = new();
	private readonly Timer _idleTimer;
	private readonly string _physicalDescription;
	private readonly bool _isDisplayInfoRegistered;
	private SafePhysicalMonitorHandle _handle;
	private readonly MonitorCapability _capability;

	public override bool IsBrightnessSupported => _capability.IsBrightnessSupported;
	public override bool IsContrastSupported => _capability.IsContrastSupported;
	public override bool IsPrecleared => _capability.IsPrecleared;

	public DdcMonitorItem(
		string deviceInstanceId,
		string description,
		byte displayIndex,
		byte monitorIndex,
		Rect monitorRect,
		ConnectionType connection,
		SafePhysicalMonitorHandle handle,
		MonitorCapability capability,
		string physicalDescription = null,
		IntPtr monitorHandle = default) : base(
			deviceInstanceId: deviceInstanceId,
			description: description,
			displayIndex: displayIndex,
			monitorIndex: monitorIndex,
			monitorRect: monitorRect,
			connection: connection,
			isInternal: false,
			isReachable: true)
	{
		this._handle = handle ?? throw new ArgumentNullException(nameof(handle));
		this._capability = capability ?? throw new ArgumentNullException(nameof(capability));
		this._physicalDescription = physicalDescription;
		this._idleTimer = new Timer(_ => ReleaseHandle(), null, IdleReleaseDelay, Timeout.InfiniteTimeSpan);

		if (Watcher.DisplayInformationWatcher.IsEnabled && (monitorHandle != IntPtr.Zero))
		{
			DisplayInformationProvider.RegisterMonitor(DeviceInstanceId, monitorHandle);
			this._isDisplayInfoRegistered = true;
		}
	}

	/// <summary>
	/// Immediately releases the underlying Win32 physical monitor handle while keeping this item intact
	/// so it can transparently re-acquire a fresh handle on the next brightness/contrast operation.
	/// </summary>
	public void ReleaseHandle()
	{
		lock (_handleLock)
		{
			if (_handle is not null)
			{
				_handle.Dispose();
				_handle = null;
			}
			if (!_isDisposed)
			{
				_idleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
			}
		}
	}

	private SafePhysicalMonitorHandle AcquireHandle()
	{
		var handleItem = DeviceContext.GetMonitorHandles()
			.FirstOrDefault(x => x.DisplayIndex == DisplayIndex);
		if (handleItem is null)
			return null;

		SafePhysicalMonitorHandle matched = null;
		foreach (var physicalItem in MonitorConfiguration.EnumeratePhysicalMonitors(handleItem.MonitorHandle))
		{
			if ((matched is null) &&
				(physicalItem.MonitorIndex == MonitorIndex) &&
				(string.IsNullOrEmpty(_physicalDescription) ||
				 string.Equals(physicalItem.Description, _physicalDescription, StringComparison.OrdinalIgnoreCase)))
			{
				matched = physicalItem.Handle;
			}
			else
			{
				physicalItem.Handle.Dispose();
			}
		}
		return matched;
	}

	private static bool ShouldReacquire(AccessStatus status) =>
		status is AccessStatus.Failed
			or AccessStatus.HandleClosed
			or AccessStatus.NoLongerExist
			or AccessStatus.TransmissionFailed;

	private T ExecuteWithHandle<T>(
		Func<SafePhysicalMonitorHandle, T> operation,
		Func<T, bool> shouldReacquire,
		T unavailableResult)
	{
		lock (_handleLock)
		{
			if (_isDisposed)
				return unavailableResult;

			_idleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

			bool wasFresh = false;
			if (_handle is null)
			{
				_handle = AcquireHandle();
				wasFresh = true;
				if (_handle is null)
					return unavailableResult;
			}

			try
			{
				var result = operation(_handle);
				if (!wasFresh && shouldReacquire(result))
				{
					// Cached handle may have gone stale after a display glitch; re-acquire once.
					_handle.Dispose();
					_handle = AcquireHandle();
					if (_handle is not null)
					{
						result = operation(_handle);
					}
					else
					{
						return unavailableResult;
					}
				}
				return result;
			}
			finally
			{
				if (!_isDisposed && (_handle is not null))
				{
					_idleTimer.Change(IdleReleaseDelay, Timeout.InfiniteTimeSpan);
				}
			}
		}
	}

	private uint _minimumBrightness = 0; // Raw minimum brightness (not always 0)
	private uint _maximumBrightness = 100; // Raw maximum brightness (not always 100)

	public override AccessResult UpdateBrightness(int value = -1)
	{
		var (result, minimum, current, maximum) = ExecuteWithHandle(
			h => MonitorConfiguration.GetBrightness(h, _capability.IsHighLevelBrightnessSupported),
			r => ShouldReacquire(r.Item1.Status),
			(result: AccessResult.HandleClosed, minimum: 0U, current: 0U, maximum: 0U));

		if ((result.Status is AccessStatus.Succeeded) && (minimum < maximum) && (minimum <= current) && (current <= maximum))
		{
			this.Brightness = (int)Math.Round((double)(current - minimum) / (maximum - minimum) * 100D, MidpointRounding.AwayFromZero);
			this._minimumBrightness = minimum;
			this._maximumBrightness = maximum;
		}
		else
		{
			this.Brightness = -1; // Default
		}
		return result;
	}

	public override AccessResult SetBrightness(int brightness)
	{
		if (brightness is < 0 or > 100)
			throw new ArgumentOutOfRangeException(nameof(brightness), brightness, "The brightness must be from 0 to 100.");

		var buffer = (uint)Math.Round(brightness / 100D * (_maximumBrightness - _minimumBrightness) + _minimumBrightness, MidpointRounding.AwayFromZero);
		var result = ExecuteWithHandle(
			h => MonitorConfiguration.SetBrightness(h, buffer, _capability.IsHighLevelBrightnessSupported),
			r => ShouldReacquire(r.Status),
			AccessResult.HandleClosed);

		if (result.Status is AccessStatus.Succeeded)
		{
			this.Brightness = brightness;
		}
		return result;
	}

	private uint _minimumContrast = 0; // Raw minimum contrast (0)
	private uint _maximumContrast = 100; // Raw maximum contrast (not always 100)

	public override AccessResult UpdateContrast()
	{
		var (result, minimum, current, maximum) = ExecuteWithHandle(
			h => MonitorConfiguration.GetContrast(h),
			r => ShouldReacquire(r.Item1.Status),
			(result: AccessResult.HandleClosed, minimum: 0U, current: 0U, maximum: 0U));

		if ((result.Status is AccessStatus.Succeeded) && (minimum < maximum) && (minimum <= current) && (current <= maximum))
		{
			this.Contrast = (int)Math.Round((double)(current - minimum) / (maximum - minimum) * 100D, MidpointRounding.AwayFromZero);
			this._minimumContrast = minimum;
			this._maximumContrast = maximum;
		}
		else
		{
			this.Contrast = -1; // Default
		}
		return result;
	}

	public override AccessResult SetContrast(int contrast)
	{
		if (contrast is < 0 or > 100)
			throw new ArgumentOutOfRangeException(nameof(contrast), contrast, "The contrast must be from 0 to 100.");

		var buffer = (uint)Math.Round(contrast / 100D * (_maximumContrast - _minimumContrast) + _minimumContrast, MidpointRounding.AwayFromZero);
		var result = ExecuteWithHandle(
			h => MonitorConfiguration.SetContrast(h, buffer),
			r => ShouldReacquire(r.Status),
			AccessResult.HandleClosed);

		if (result.Status is AccessStatus.Succeeded)
		{
			this.Contrast = contrast;
		}
		return result;
	}

	public override (AccessResult result, ValueData data) GetValue(byte code)
	{
		if ((_capability.CapabilitiesCodes is null)
			|| !_capability.CapabilitiesCodes.TryGetValue(code, out var values))
			return (AccessResult.NotSupported, null);

		var (result, _, current, _) = ExecuteWithHandle(
			h => MonitorConfiguration.GetValue(h, code),
			r => ShouldReacquire(r.Item1.Status),
			(result: AccessResult.HandleClosed, minimum: 0U, current: 0U, maximum: 0U));

		if (result.Status is AccessStatus.Succeeded)
		{
			return (result, new ValueData((byte)current, values));
		}
		return (result, null);
	}

	public override (AccessResult result, ValueData data) SetValue(byte code, int value)
	{
		if ((_capability.CapabilitiesCodes is null)
			|| !_capability.CapabilitiesCodes.TryGetValue(code, out var values))
			return (AccessResult.NotSupported, null);

		if ((value is < byte.MinValue or > byte.MaxValue)
			|| (values?.Contains((byte)value) is false))
			return (AccessResult.ParameterInvalid, new ValueData(default, values));

		var result = ExecuteWithHandle(
			h => MonitorConfiguration.SetValue(h, code, (uint)value),
			r => ShouldReacquire(r.Status),
			AccessResult.HandleClosed);

		if (result.Status is AccessStatus.Succeeded)
		{
			return (result, new ValueData((byte)value, values));
		}
		return (result, null);
	}

	#region IDisposable

	private bool _isDisposed = false;

	protected override void Dispose(bool disposing)
	{
		if (_isDisposed)
			return;

		if (disposing)
		{
			if (_isDisplayInfoRegistered)
			{
				DisplayInformationProvider.UnregisterMonitor(DeviceInstanceId);
			}

			lock (_handleLock)
			{
				_isDisposed = true;
				_idleTimer.Dispose();
				_handle?.Dispose();
				_handle = null;
			}
		}
		else
		{
			_isDisposed = true;
		}

		base.Dispose(disposing);
	}

	#endregion
}

internal class SafePhysicalMonitorHandle : SafeHandle
{
#if DEBUG
	private static int _latest = 0;
	public int Serial { get; } = Interlocked.Increment(ref _latest);
#endif

	public SafePhysicalMonitorHandle(IntPtr handle) : base(IntPtr.Zero, true)
	{
		this.handle = handle; // IntPtr.Zero may be a valid handle.
	}

	public override bool IsInvalid => false; // The validity cannot be checked by the handle.

	protected override bool ReleaseHandle()
	{
		return MonitorConfiguration.DestroyPhysicalMonitor(handle);
	}
}
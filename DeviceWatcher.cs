using System.Runtime.InteropServices;
using System.Text.Json;

namespace TBT5Star
{
    /// <summary>
    /// Listens for Windows device arrivals and removals (CM_Register_Notification, every device instance) and
    /// announces when the USB picture actually changed. Windows fires a burst of events per plug, for every
    /// function, driver and volume of the device, so they are gathered for a moment, the tree is read again,
    /// and only a real difference is announced: unrelated devices (a printer waking up) cause no refresh.
    /// </summary>
    public sealed class DeviceWatcher(TBT5StarCollector collector, LiveEvents live, ILogger<DeviceWatcher> logger) : BackgroundService
    {
        private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(600);

        private readonly SemaphoreSlim _signal = new(0);
        private NativeMethods.NotifyCallback? _callback; // kept alive while Windows holds a pointer to it
        private string? _fingerprint;

        /// <summary>Counts the USB changes seen; goes up by one each time.</summary>
        public long Version => Interlocked.Read(ref _version);

        private long _version;

        /// <summary>Raised (on a worker thread) after the USB devices changed.</summary>
        public event Action? Changed;

        /// <summary>Raised (on a worker thread) with the new device tree after the USB devices changed.</summary>
        public event Action<UsbReport>? ReportChanged;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield(); // don't hold up the app's start with the first read of the tree
            try
            {
                _fingerprint = Fingerprint(collector.Collect());
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Reading the device tree at startup failed");
            }

            IntPtr handle = Register();
            if (handle == IntPtr.Zero)
            {
                return;
            }

            try
            {
                while (true)
                {
                    await _signal.WaitAsync(stoppingToken);
                    await Task.Delay(Settle, stoppingToken);   // let the rest of the burst arrive
                    while (_signal.CurrentCount > 0)
                    {
                        _signal.Wait(0);
                    }

                    try
                    {
                        UsbReport report = collector.Collect();
                        string fingerprint = Fingerprint(report);
                        if (fingerprint == _fingerprint)
                        {
                            continue;
                        }

                        _fingerprint = fingerprint;
                        Announce();
                        ReportChanged?.Invoke(report);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Reading the device tree after a device change failed");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // shutting down
            }
            finally
            {
                _ = NativeMethods.CM_Unregister_Notification(handle);
                _callback = null;
            }
        }

#if DEBUG
        /// <summary>Debug builds only: act as if a device came or went, to try the live refresh without hardware.</summary>
        public void SimulateChange() => Announce();
#endif

        private void Announce()
        {
            long version = Interlocked.Increment(ref _version);
            live.Publish("devices", version.ToString(System.Globalization.CultureInfo.InvariantCulture));
            logger.LogInformation("USB devices changed (version {Version})", Version);
            Changed?.Invoke();
        }

        private IntPtr Register()
        {
            if (!OperatingSystem.IsWindows())
            {
                return IntPtr.Zero;
            }

            _callback = OnNotification;
            NativeMethods.CmNotifyFilter filter = new()
            {
                Size = Marshal.SizeOf<NativeMethods.CmNotifyFilter>(),
                Flags = NativeMethods.FilterFlagAllDeviceInstances,
                FilterType = NativeMethods.FilterTypeDeviceInstance,
            };
            uint cr = NativeMethods.CM_Register_Notification(ref filter, IntPtr.Zero, _callback, out IntPtr handle);
            if (cr != 0)
            {
                logger.LogWarning("CM_Register_Notification failed (CR {Code}); devices won't refresh live", cr);
                _callback = null;
                return IntPtr.Zero;
            }

            return handle;
        }

        // Called by Windows on its own thread pool: just wake the loop above.
        private int OnNotification(IntPtr notify, IntPtr context, int action, IntPtr eventData, int eventDataSize)
        {
            if (action is NativeMethods.ActionInstanceEnumerated or NativeMethods.ActionInstanceStarted or NativeMethods.ActionInstanceRemoved)
            {
                _signal.Release();
            }

            return 0;
        }

        /// <summary>Everything the pages show about the devices, without the time it was read.</summary>
        private static string Fingerprint(UsbReport report) => JsonSerializer.Serialize(report with { CollectedAt = default });

        public override void Dispose()
        {
            base.Dispose();
            _signal.Dispose();
        }

        private static class NativeMethods
        {
            public const int FilterTypeDeviceInstance = 2;          // CM_NOTIFY_FILTER_TYPE_DEVICEINSTANCE
            public const int FilterFlagAllDeviceInstances = 0x2;    // CM_NOTIFY_FILTER_FLAG_ALL_DEVICE_INSTANCES
            public const int ActionInstanceEnumerated = 7;          // CM_NOTIFY_ACTION_DEVICEINSTANCEENUMERATED
            public const int ActionInstanceStarted = 8;             // CM_NOTIFY_ACTION_DEVICEINSTANCESTARTED
            public const int ActionInstanceRemoved = 9;             // CM_NOTIFY_ACTION_DEVICEINSTANCEREMOVED

            /// <summary>CM_NOTIFY_FILTER: four DWORDs, then a union whose largest member is WCHAR[200].</summary>
            [StructLayout(LayoutKind.Sequential, Size = 416)]
            public struct CmNotifyFilter
            {
                public int Size;
                public int Flags;
                public int FilterType;
                public int Reserved;
            }

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate int NotifyCallback(IntPtr notify, IntPtr context, int action, IntPtr eventData, int eventDataSize);

            [DllImport("CfgMgr32.dll", ExactSpelling = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            public static extern uint CM_Register_Notification(
                ref CmNotifyFilter filter, IntPtr context, NotifyCallback callback, out IntPtr notifyContext);

            [DllImport("CfgMgr32.dll", ExactSpelling = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            public static extern uint CM_Unregister_Notification(IntPtr notifyContext);
        }
    }
}

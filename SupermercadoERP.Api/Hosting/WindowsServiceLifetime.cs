using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SupermercadoERP.Api.Hosting;

/// <summary>
/// Integración liviana y sin dependencias externas con Windows Service Control Manager (SCM).
/// Permite ejecutar SupermercadoERP.Api.exe --windows-service como servicio nativo de Windows.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsServiceLifetime : IHostLifetime, IDisposable
{
    public const string DefaultServiceName = "SafiePOS-Api";

    private const uint ServiceWin32OwnProcess = 0x00000010;
    private const uint ServiceStartPending = 0x00000002;
    private const uint ServiceStopPending = 0x00000003;
    private const uint ServiceRunning = 0x00000004;
    private const uint ServiceStopped = 0x00000001;
    private const uint ServiceAcceptStop = 0x00000001;
    private const uint ServiceAcceptShutdown = 0x00000004;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceControlInterrogate = 0x00000004;
    private const uint ServiceControlShutdown = 0x00000005;

    private readonly IHostApplicationLifetime _appLifetime;
    private readonly ILogger<WindowsServiceLifetime> _logger;
    private readonly string _serviceName;

    private readonly TaskCompletionSource<object?> _delayStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _stopSignal = new(false);

    private IntPtr _statusHandle;
    private ServiceStatus _status;
    private ServiceMainProc? _serviceMainDelegate;
    private ServiceControlHandlerEx? _controlHandlerDelegate;

    public WindowsServiceLifetime(
        IHostApplicationLifetime appLifetime,
        ILogger<WindowsServiceLifetime> logger,
        string serviceName = DefaultServiceName)
    {
        _appLifetime = appLifetime;
        _logger = logger;
        _serviceName = serviceName;
    }

    public static bool DebeUsarServicioWindows(string[] args)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        if (args.Any(a => string.Equals(a, "--windows-service", StringComparison.OrdinalIgnoreCase)))
            return true;

        return !Environment.UserInteractive;
    }

    public Task WaitForStartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.Register(() => _delayStart.TrySetCanceled(cancellationToken));

        _appLifetime.ApplicationStarted.Register(() =>
        {
            ReportStatus(ServiceRunning, ServiceAcceptStop | ServiceAcceptShutdown);
        });

        _appLifetime.ApplicationStopped.Register(() =>
        {
            ReportStatus(ServiceStopped, 0);
            _stopSignal.Set();
        });

        var thread = new Thread(RunServiceDispatcher)
        {
            IsBackground = true,
            Name = "WindowsServiceDispatcher"
        };
        thread.Start();

        return _delayStart.Task;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        ReportStatus(ServiceStopPending, 0);
        return Task.CompletedTask;
    }

    private void RunServiceDispatcher()
    {
        try
        {
            _serviceMainDelegate = ServiceMain;
            var serviceNamePtr = Marshal.StringToHGlobalUni(_serviceName);
            try
            {
                var table = new ServiceTableEntry[]
                {
                    new() { ServiceName = serviceNamePtr, ServiceProc = _serviceMainDelegate },
                    new() { ServiceName = IntPtr.Zero, ServiceProc = null }
                };

                if (!StartServiceCtrlDispatcherW(table))
                {
                    var err = Marshal.GetLastWin32Error();
                    var ex = new InvalidOperationException(
                        $"StartServiceCtrlDispatcherW falló con error Win32 {err}. Ejecutá la API mediante el servicio de Windows o sin --windows-service.");
                    _logger.LogError(ex, "Error al iniciar WindowsServiceLifetime.");
                    _delayStart.TrySetException(ex);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(serviceNamePtr);
            }
        }
        catch (Exception ex)
        {
            _delayStart.TrySetException(ex);
        }
    }

    private void ServiceMain(uint argc, IntPtr argv)
    {
        _controlHandlerDelegate = ServiceControlHandler;
        _statusHandle = RegisterServiceCtrlHandlerExW(_serviceName, _controlHandlerDelegate, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero)
        {
            _delayStart.TrySetException(new InvalidOperationException(
                $"RegisterServiceCtrlHandlerExW falló con error Win32 {Marshal.GetLastWin32Error()}."));
            return;
        }

        _status = new ServiceStatus
        {
            ServiceType = ServiceWin32OwnProcess,
            CurrentState = ServiceStartPending,
            ControlsAccepted = 0,
            WaitHint = 30_000
        };
        SetServiceStatus(_statusHandle, ref _status);

        _delayStart.TrySetResult(null);
        _stopSignal.Wait();
    }

    private uint ServiceControlHandler(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        switch (control)
        {
            case ServiceControlStop:
            case ServiceControlShutdown:
                ReportStatus(ServiceStopPending, 0);
                _appLifetime.StopApplication();
                return 0;
            case ServiceControlInterrogate:
                SetServiceStatus(_statusHandle, ref _status);
                return 0;
            default:
                return 0;
        }
    }

    private void ReportStatus(uint state, uint acceptedControls)
    {
        if (_statusHandle == IntPtr.Zero) return;
        _status.CurrentState = state;
        _status.ControlsAccepted = acceptedControls;
        _status.WaitHint = state is ServiceStartPending or ServiceStopPending ? 15_000u : 0u;
        SetServiceStatus(_statusHandle, ref _status);
    }

    public void Dispose()
    {
        _stopSignal.Dispose();
    }

    private delegate void ServiceMainProc(uint argc, IntPtr argv);
    private delegate uint ServiceControlHandlerEx(uint control, uint eventType, IntPtr eventData, IntPtr context);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceTableEntry
    {
        public IntPtr ServiceName;
        public ServiceMainProc? ServiceProc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcherW([In] ServiceTableEntry[] serviceTable);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(
        string serviceName, ServiceControlHandlerEx handlerProc, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr statusHandle, ref ServiceStatus serviceStatus);
}

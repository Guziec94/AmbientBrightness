using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AmbientBrightness.Platform;

/// <summary>
/// Nasłuchuje zdarzeń systemowych związanych z podłączeniem/odłączeniem monitorów
/// oraz wybudzeniem ze stanu uśpienia, grupując serie zdarzeń z opóźnieniem (debounce).
/// Windows: ukryte okno Win32 (WM_DISPLAYCHANGE / WM_POWERBROADCAST).
/// Linux: udevadm (DRM hotplug) + gdbus (login1 PrepareForSleep oraz KDE DisplaysDBusNames).
/// </summary>
public sealed class DisplayChangeWatcher : IDisposable
{
    internal const int DebounceMs = 1500;

    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Process> _processes = new();
    private readonly Timer _debounceTimer;
    private bool _started;
    private bool _disposed;

    // Stan Windows (ukryte okno odbierające komunikaty rozgłaszane WM_DISPLAYCHANGE / WM_POWERBROADCAST)
    private Thread? _winThread;
    private nint _winHwnd;
    private readonly ManualResetEventSlim _winReady = new(false);

    public event Action? DisplaysChanged;

    public DisplayChangeWatcher()
    {
        _debounceTimer = new Timer(_ =>
        {
            if (Volatile.Read(ref _disposed)) return;
            DisplaysChanged?.Invoke();
        }, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_started || _disposed) return;
            _started = true;
        }

        if (OperatingSystem.IsLinux())
        {
            StartLinuxWatchers();
        }
        else if (OperatingSystem.IsWindows())
        {
            StartWindowsWatcher();
        }
    }

    private void ScheduleNotify()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _debounceTimer.Change(DebounceMs, Timeout.Infinite);
        }
    }

    private void StartLinuxWatchers()
    {
        StartProcessWatcher("udevadm", new[] { "monitor", "--udev", "--subsystem-match=drm" }, IsUdevDrmEvent);
        StartProcessWatcher("gdbus", new[] { "monitor", "--system", "--dest", "org.freedesktop.login1", "--object-path", "/org/freedesktop/login1" }, IsPrepareForSleepResume);

        string? desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP");
        if (!string.IsNullOrEmpty(desktop) && desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
        {
            StartProcessWatcher("gdbus", new[] { "monitor", "--user", "--dest", "org.kde.ScreenBrightness", "--object-path", "/org/kde/ScreenBrightness" }, IsKdeDisplaysChanged);
        }
    }

    private void StartProcessWatcher(string fileName, IReadOnlyList<string> args, Func<string, bool> matches)
    {
        _ = Task.Run(() =>
        {
            Process? proc = null;
            try
            {
                var psi = new ProcessStartInfo(fileName)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (string arg in args)
                    psi.ArgumentList.Add(arg);

                lock (_lock)
                {
                    if (_disposed) return;
                    proc = Process.Start(psi);
                    if (proc == null) return;
                    _processes.Add(proc);
                }

                // Odrzucamy stderr, aby proces nigdy nie zablokował się na przepełnionym buforze.
                _ = Task.Run(async () =>
                {
                    try { await proc.StandardError.ReadToEndAsync(_cts.Token); }
                    catch { }
                });

                while (!_cts.IsCancellationRequested)
                {
                    string? line = proc.StandardOutput.ReadLine();
                    if (line == null) break;
                    if (matches(line))
                        ScheduleNotify();
                }
            }
            catch { /* narzędzie niedostępne lub proces zakończony podczas zamykania */ }
            finally
            {
                if (proc != null)
                {
                    lock (_lock)
                        _processes.Remove(proc);
                    TryKill(proc);
                    proc.Dispose();
                }
            }
        });
    }

    internal static bool IsUdevDrmEvent(string? line) =>
        !string.IsNullOrWhiteSpace(line) && line.StartsWith("UDEV", StringComparison.Ordinal);

    internal static bool IsPrepareForSleepResume(string? line) =>
        !string.IsNullOrWhiteSpace(line)
        && line.Contains("PrepareForSleep", StringComparison.Ordinal)
        && line.Contains("false", StringComparison.OrdinalIgnoreCase);

    internal static bool IsKdeDisplaysChanged(string? line) =>
        !string.IsNullOrWhiteSpace(line) && line.Contains("DisplaysDBusNames", StringComparison.Ordinal);

    private static void TryKill(Process proc)
    {
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch { }
    }

    // ---- Windows: ukryte okno top-level dla WM_DISPLAYCHANGE / WM_POWERBROADCAST ----

    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private const uint WM_POWERBROADCAST = 0x0218;
    private const nuint PBT_APMRESUMESUSPEND = 0x0007;
    private const nuint PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const uint WS_OVERLAPPED = 0x00000000;

    private static DisplayChangeWatcher? _activeWinWatcher;

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public nint lpszMenuName;
        public nint lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [SupportedOSPlatform("windows")]
    private void StartWindowsWatcher()
    {
        _activeWinWatcher = this;
        _winThread = new Thread(WindowsMessageLoop)
        {
            IsBackground = true,
            Name = "AmbientBrightness.DisplayWatcher",
        };
        _winThread.Start();
        _winReady.Wait(1000);
    }

    [SupportedOSPlatform("windows")]
    private unsafe void WindowsMessageLoop()
    {
        const string className = "AmbientBrightnessDisplayWatcher";
        nint hInstance = GetModuleHandleW(null);
        nint classNamePtr = Marshal.StringToHGlobalUni(className);
        nint hwnd = 0;

        try
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WinWndProc,
                hInstance = hInstance,
                lpszClassName = classNamePtr,
            };

            RegisterClassExW(ref wc);
            // Nie używamy HWND_MESSAGE, ponieważ komunikaty rozgłaszane (WM_DISPLAYCHANGE, WM_POWERBROADCAST)
            // trafiają wyłącznie do ukrytych okien top-level.
            hwnd = CreateWindowExW(0, className, "", WS_OVERLAPPED, 0, 0, 0, 0, 0, 0, hInstance, 0);
            lock (_lock)
                _winHwnd = hwnd;
            _winReady.Set();

            if (hwnd == 0) return;

            while (GetMessageW(out MSG msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch { /* ignoruj błędy Win32 podczas zamykania lub inicjalizacji */ }
        finally
        {
            _winReady.Set();
            lock (_lock)
                _winHwnd = 0;
            Marshal.FreeHGlobal(classNamePtr);
            if (hInstance != 0)
                UnregisterClassW(className, hInstance);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static nint WinWndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        if (OperatingSystem.IsWindows())
        {
            if (msg == WM_DISPLAYCHANGE ||
                (msg == WM_POWERBROADCAST && (wParam == PBT_APMRESUMEAUTOMATIC || wParam == PBT_APMRESUMESUSPEND)))
            {
                Volatile.Read(ref _activeWinWatcher)?.ScheduleNotify();
            }
            else if (msg == WM_CLOSE)
            {
                DestroyWindow(hWnd);
                return 0;
            }
            else if (msg == WM_DESTROY)
            {
                PostQuitMessage(0);
                return 0;
            }

            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        return 0;
    }

    public void Dispose()
    {
        Process[] procs;
        nint hwnd;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            procs = _processes.ToArray();
            _processes.Clear();
            hwnd = _winHwnd;
            _winHwnd = 0;
            _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        _cts.Cancel();
        foreach (var proc in procs)
            TryKill(proc);

        if (OperatingSystem.IsWindows() && hwnd != 0)
        {
            try { PostMessageW(hwnd, WM_CLOSE, 0, 0); } catch { }
        }

        if (_winThread is { IsAlive: true } t)
            t.Join(1000);

        if (ReferenceEquals(_activeWinWatcher, this))
            _activeWinWatcher = null;

        _debounceTimer.Dispose();
        _winReady.Dispose();
        _cts.Dispose();
    }
}

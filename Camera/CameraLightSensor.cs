using System.Diagnostics;
using System.Runtime.Versioning;

namespace AmbientBrightness.Camera;

/// <summary>
/// Odczyt jasności otoczenia (0-255) z kamery wyłącznie w trybie odczytu (bez modyfikowania
/// ekspozycji/gain ani innych ustawień kamery w systemie) z opcjonalnym cache uchwytu.
/// Windows: natywny Media Foundation. Linux: natywny V4L2.
/// </summary>
public static class CameraLightSensor
{
    private static volatile bool _captureDebug;
    private static volatile bool _previewActive;
    private static volatile bool _handleOpen;
    private static int _activeOps;
    private static int _lastNotifiedActive;
    private static CameraDebugInfo? _lastDebugInfo;

    public static bool CaptureDebug { get => _captureDebug; set => _captureDebug = value; }
    public static bool PreviewActive
    {
        get => _previewActive;
        set
        {
            _previewActive = value;
            NotifyActiveChanged();
        }
    }
    public static bool IsActive => Volatile.Read(ref _activeOps) > 0 || _handleOpen || _previewActive;
    public static event Action<bool>? ActiveChanged;
    public static CameraDebugInfo? LastDebugInfo { get => Volatile.Read(ref _lastDebugInfo); private set => Volatile.Write(ref _lastDebugInfo, value); }
    internal static void ClearDebugInfo() => LastDebugInfo = null;

    private static void NotifyActiveChanged()
    {
        int current = IsActive ? 1 : 0;
        if (Interlocked.Exchange(ref _lastNotifiedActive, current) == current)
            return;
        ActiveChanged?.Invoke(current != 0);
    }

    internal const int ColdWarmupFrames = 4; // pierwsze klatki po otwarciu bywają czarne lub prześwietlone
    internal const int MaxColdWarmupFrames = 20;
    internal const int MaxColdWarmupMs = 2500;
    private const double SettleDeltaLuma = 2.0;
    private const int SettleStableFrames = 2;

    internal static readonly object CacheLock = new();
    private static MediaFoundationCapture? _cachedWinCap;
    private static LinuxV4l2Capture? _cachedLinuxCap;
    private static int _cachedIndex = -1;
    private static int _cachedWidth;
    private static int _cachedHeight;
    private static int _cachedFps;

    public static List<CameraResolution> ListResolutions(int cameraIndex)
    {
        Dictionary<(int W, int H), HashSet<int>> found;
        lock (CacheLock)
        {
            Release();
            found = CameraPlatform.ListResolutions(cameraIndex);
        }

        var result = new List<CameraResolution> { new(0, 0, Array.Empty<int>()) };
        result.AddRange(found
            .OrderBy(kv => kv.Key.W * kv.Key.H)
            .ThenBy(kv => kv.Key.W)
            .Select(kv => new CameraResolution(kv.Key.W, kv.Key.H, kv.Value.OrderBy(f => f).ToArray())));
        return result;
    }

    public static void Release()
    {
        lock (CacheLock)
        {
            if (OperatingSystem.IsWindows())
                _cachedWinCap?.Dispose();
            _cachedWinCap = null;
            _cachedLinuxCap?.Dispose();
            _cachedLinuxCap = null;
            _cachedIndex = -1;
            _handleOpen = false;
        }
        NotifyActiveChanged();
    }

    public static double? Measure(
        int cameraIndex,
        int width,
        int height,
        int fps,
        bool keepOpen = false)
    {
        if (OperatingSystem.IsWindows())
            return MeasureWindows(cameraIndex, width, height, fps, keepOpen);

        if (OperatingSystem.IsLinux())
        {
            return MeasureCore(
                cameraIndex, width, height, fps, keepOpen,
                getCached: () => _cachedLinuxCap,
                setCached: c => _cachedLinuxCap = c,
                isOpened: c => c.IsOpened,
                open: LinuxV4l2Capture.Open,
                tryReadLuma: (LinuxV4l2Capture c, out double v) => c.TryReadLuma(out v),
                processFrame: (c, luma, readMs, reused, framesRead) =>
                {
                    int? exposure = c.ReadExposure();
                    int? gain = c.ReadGain();
                    if (CaptureDebug)
                        LastDebugInfo = c.ReadDebugInfo(readMs, reused, exposure, framesRead);
                    return c.NormalizeLuma(luma, exposure, gain);
                });
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static double? MeasureWindows(int cameraIndex, int width, int height, int fps, bool keepOpen) =>
        MeasureCore(
            cameraIndex, width, height, fps, keepOpen,
            getCached: () => _cachedWinCap,
            setCached: c => _cachedWinCap = c,
            isOpened: c => c.IsOpened,
            open: MediaFoundationCapture.Open,
            tryReadLuma: (MediaFoundationCapture c, out double v) => c.TryReadLuma(out v),
            processFrame: (c, luma, readMs, reused, framesRead) =>
            {
                var expCtrl = c.ReadExposureControl();
                var gain = c.ReadGain();
                if (CaptureDebug)
                    LastDebugInfo = c.ReadDebugInfo(readMs, reused, expCtrl, framesRead);
                return c.NormalizeLuma(luma, expCtrl, gain);
            });

    private delegate bool TryReadCapLumaFn<in TCap>(TCap cap, out double luma);
    internal delegate bool TryReadLumaFn(out double luma);

    private static double? MeasureCore<TCap>(
        int cameraIndex,
        int width,
        int height,
        int fps,
        bool keepOpen,
        Func<TCap?> getCached,
        Action<TCap?> setCached,
        Func<TCap, bool> isOpened,
        Func<int, int, int, int, TCap?> open,
        TryReadCapLumaFn<TCap> tryReadLuma,
        Func<TCap, double, double, bool, int, double> processFrame) where TCap : class, IDisposable
    {
        Interlocked.Increment(ref _activeOps);
        NotifyActiveChanged();
        try
        {
            lock (CacheLock)
            {
                try
                {
                    if (LastDebugInfo is { } prevDebug && prevDebug.Index != cameraIndex)
                        LastDebugInfo = null;

                    var cached = getCached();
                    bool reused = cached != null
                                  && isOpened(cached)
                                  && _cachedIndex == cameraIndex
                                  && _cachedWidth == width
                                  && _cachedHeight == height
                                  && _cachedFps == fps;

                    TCap cap;
                    if (reused)
                    {
                        cap = cached!;
                    }
                    else
                    {
                        Release();
                        var opened = open(cameraIndex, width, height, fps);
                        if (opened is null)
                        {
                            LastDebugInfo = null;
                            return null;
                        }
                        cap = opened;
                    }

                    try
                    {
                        long t0 = Stopwatch.GetTimestamp();
                        double luma = 0;
                        int framesRead = 1;
                        if (reused)
                        {
                            if (!tryReadLuma(cap, out luma))
                            {
                                LastDebugInfo = null;
                                ClearFailedHandle(cap, reused, setCached);
                                return null;
                            }
                        }
                        else if (!TryReadColdStartLuma((out double v) => tryReadLuma(cap, out v), null, out luma, out framesRead))
                        {
                            LastDebugInfo = null;
                            ClearFailedHandle(cap, reused, setCached);
                            return null;
                        }

                        double readMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                        double normalized = processFrame(cap, luma, readMs, reused, framesRead);

                        if (keepOpen)
                        {
                            setCached(cap);
                            _cachedIndex = cameraIndex;
                            _cachedWidth = width;
                            _cachedHeight = height;
                            _cachedFps = fps;
                            _handleOpen = true;
                        }
                        else
                        {
                            ClearFailedHandle(cap, reused, setCached);
                        }

                        return normalized;
                    }
                    catch
                    {
                        LastDebugInfo = null;
                        ClearFailedHandle(cap, reused, setCached);
                        return null;
                    }
                }
                catch
                {
                    LastDebugInfo = null;
                    Release();
                    return null;
                }
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeOps);
            NotifyActiveChanged();
        }
    }

    // Na zimnym starcie auto-ekspozycja (szczególnie przy 10 FPS) potrzebuje zwykle więcej niż 4 klatki,
    // żeby zbiec z prześwietlonego obrazu startowego. Budżet czasu na stabilizację liczymy dopiero po
    // odrzuceniu klatek rozgrzewki, aby wolne kamery nie wychodziły przed czasem.
    internal static bool TryReadColdStartLuma(
        TryReadLumaFn readFrame,
        Func<double>? settleElapsedMs,
        out double luma,
        out int framesRead)
    {
        luma = 0;
        framesRead = 0;
        for (int i = 0; i < ColdWarmupFrames; i++)
        {
            if (!readFrame(out luma))
                return false;
            framesRead++;
        }

        if (!readFrame(out double prev))
            return false;
        framesRead++;

        long settleStart = settleElapsedMs == null ? Stopwatch.GetTimestamp() : 0;
        double GetSettleElapsedMs() => settleElapsedMs?.Invoke() ?? Stopwatch.GetElapsedTime(settleStart).TotalMilliseconds;

        int stable = 0;
        while (framesRead < MaxColdWarmupFrames)
        {
            if (GetSettleElapsedMs() >= MaxColdWarmupMs)
                break;

            if (!readFrame(out double cur))
                return false;
            framesRead++;

            if (Math.Abs(cur - prev) <= SettleDeltaLuma)
            {
                if (++stable >= SettleStableFrames)
                {
                    luma = cur;
                    return true;
                }
            }
            else
            {
                stable = 0;
            }

            prev = cur;
        }

        luma = prev;
        return true;
    }

    private static void ClearFailedHandle<TCap>(TCap cap, bool reused, Action<TCap?> setCached) where TCap : class, IDisposable
    {
        cap.Dispose();
        if (reused)
        {
            setCached(null);
            _cachedIndex = -1;
            _handleOpen = false;
        }
    }
}

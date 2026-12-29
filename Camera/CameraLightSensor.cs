using System.Diagnostics;

namespace AmbientBrightness.Camera;

/// <summary>
/// Odczyt jasności otoczenia (0-255) z kamery wyłącznie w trybie odczytu (bez modyfikowania
/// ekspozycji/gain ani innych ustawień kamery w systemie) z opcjonalnym cache uchwytu.
/// Windows: natywny Media Foundation. Linux: natywny V4L2 (zero zależności od OpenCvSharp).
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

    private static void NotifyActiveChanged()
    {
        int current = IsActive ? 1 : 0;
        if (Interlocked.Exchange(ref _lastNotifiedActive, current) == current)
            return;
        ActiveChanged?.Invoke(current != 0);
    }

    private const int ColdWarmupFrames = 4; // pierwsze klatki po otwarciu bywają czarne lub prześwietlone
    private const int MaxColdWarmupFrames = 20;
    private const int MaxColdWarmupMs = 2500;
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
            return MeasureLinux(cameraIndex, width, height, fps, keepOpen);
        return null;
    }

    private static double? MeasureWindows(int cameraIndex, int width, int height, int fps, bool keepOpen)
    {
        if (!OperatingSystem.IsWindows()) return null;

        Interlocked.Increment(ref _activeOps);
        NotifyActiveChanged();
        try
        {
            lock (CacheLock)
            {
                try
                {
                    bool reused = _cachedWinCap is { IsOpened: true }
                                  && _cachedIndex == cameraIndex
                                  && _cachedWidth == width
                                  && _cachedHeight == height
                                  && _cachedFps == fps;

                    MediaFoundationCapture cap;
                    if (reused)
                    {
                        cap = _cachedWinCap!;
                    }
                    else
                    {
                        Release();
                        var opened = MediaFoundationCapture.Open(cameraIndex, width, height, fps);
                        if (opened is null) return null;
                        cap = opened;
                    }

                    try
                    {
                        long t0 = Stopwatch.GetTimestamp();
                        double luma = 0;
                        if (reused)
                        {
                            if (!cap.TryReadLuma(out luma))
                            {
                                ClearFailedWinHandle(cap, reused);
                                return null;
                            }
                        }
                        else if (!TryReadColdStartLuma(cap.TryReadLuma, t0, out luma))
                        {
                            ClearFailedWinHandle(cap, reused);
                            return null;
                        }

                        double readMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                        var expCtrl = cap.ReadExposureControl();
                        if (CaptureDebug)
                            LastDebugInfo = cap.ReadDebugInfo(readMs, reused, expCtrl);

                        if (keepOpen)
                        {
                            _cachedWinCap = cap;
                            _cachedIndex = cameraIndex;
                            _cachedWidth = width;
                            _cachedHeight = height;
                            _cachedFps = fps;
                            _handleOpen = true;
                        }
                        else
                        {
                            ClearFailedWinHandle(cap, reused);
                        }

                        return cap.NormalizeLuma(luma, expCtrl);
                    }
                    catch
                    {
                        ClearFailedWinHandle(cap, reused);
                        return null;
                    }
                }
                catch
                {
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

    private static double? MeasureLinux(int cameraIndex, int width, int height, int fps, bool keepOpen)
    {
        Interlocked.Increment(ref _activeOps);
        NotifyActiveChanged();
        try
        {
            lock (CacheLock)
            {
                try
                {
                    bool reused = _cachedLinuxCap is { IsOpened: true }
                                  && _cachedIndex == cameraIndex
                                  && _cachedWidth == width
                                  && _cachedHeight == height
                                  && _cachedFps == fps;

                    LinuxV4l2Capture cap;
                    if (reused)
                    {
                        cap = _cachedLinuxCap!;
                    }
                    else
                    {
                        Release();
                        var opened = LinuxV4l2Capture.Open(cameraIndex, width, height, fps);
                        if (opened is null) return null;
                        cap = opened;
                    }

                    try
                    {
                        long t0 = Stopwatch.GetTimestamp();
                        double luma = 0;
                        if (reused)
                        {
                            if (!cap.TryReadLuma(out luma))
                            {
                                ClearFailedLinuxHandle(cap, reused);
                                return null;
                            }
                        }
                        else if (!TryReadColdStartLuma((out double v) => cap.TryReadLuma(out v), t0, out luma))
                        {
                            ClearFailedLinuxHandle(cap, reused);
                            return null;
                        }

                        double readMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                        int? exposure = cap.ReadExposure();
                        if (CaptureDebug)
                            LastDebugInfo = cap.ReadDebugInfo(readMs, reused, exposure);

                        if (keepOpen)
                        {
                            _cachedLinuxCap = cap;
                            _cachedIndex = cameraIndex;
                            _cachedWidth = width;
                            _cachedHeight = height;
                            _cachedFps = fps;
                            _handleOpen = true;
                        }
                        else
                        {
                            ClearFailedLinuxHandle(cap, reused);
                        }

                        return cap.NormalizeLuma(luma, exposure);
                    }
                    catch
                    {
                        ClearFailedLinuxHandle(cap, reused);
                        return null;
                    }
                }
                catch
                {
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

    private delegate bool TryReadLumaFn(out double luma);

    // Na zimnym starcie auto-ekspozycja (szczególnie przy 10 FPS) potrzebuje zwykle więcej niż 4 klatki,
    // żeby zbiec z prześwietlonego obrazu startowego. Czytamy do ustabilizowania kolejnych klatek
    // albo do limitu klatek/czasu.
    private static bool TryReadColdStartLuma(TryReadLumaFn readFrame, long startTimestamp, out double luma)
    {
        luma = 0;
        for (int i = 0; i < ColdWarmupFrames; i++)
        {
            if (!readFrame(out luma))
                return false;
        }

        if (!readFrame(out double prev))
            return false;

        int stable = 0;
        for (int i = ColdWarmupFrames + 1; i < MaxColdWarmupFrames; i++)
        {
            if (Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds >= MaxColdWarmupMs)
                break;

            if (!readFrame(out double cur))
                return false;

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

    private static void ClearFailedWinHandle(MediaFoundationCapture cap, bool reused)
    {
        if (OperatingSystem.IsWindows())
            cap.Dispose();
        if (reused)
        {
            _cachedWinCap = null;
            _cachedIndex = -1;
            _handleOpen = false;
        }
    }

    private static void ClearFailedLinuxHandle(LinuxV4l2Capture cap, bool reused)
    {
        cap.Dispose();
        if (reused)
        {
            _cachedLinuxCap = null;
            _cachedIndex = -1;
            _handleOpen = false;
        }
    }
}

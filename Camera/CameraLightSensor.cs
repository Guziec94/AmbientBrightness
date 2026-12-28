using System.Diagnostics;
using OpenCvSharp;

namespace AmbientBrightness.Camera;

/// <summary>
/// Odczyt jasności otoczenia (0-255) z kamery z tymczasową stałą ekspozycją/gain na czas pomiaru
/// (przywracaną przy zwalnianiu uchwytu) i opcjonalnym cache uchwytu.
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

    private const int ColdWarmupFrames = 4; // pierwsze klatki po otwarciu bywają czarne

    private static readonly (int W, int H)[] CandidateResolutions =
    {
        (160, 120), (176, 144), (320, 180), (320, 240), (352, 288),
        (424, 240), (640, 360), (640, 480), (800, 600), (848, 480),
        (960, 540), (1024, 576), (1280, 720), (1280, 960), (1600, 900), (1920, 1080),
    };

    internal static readonly object CacheLock = new();
    private static VideoCapture? _cachedCap;
    private static Mat? _cachedFrame;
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
            if (found.Count == 0 && !OperatingSystem.IsLinux())
                ProbeResolutionsFallback(cameraIndex, found);
        }

        var result = new List<CameraResolution> { new(0, 0, Array.Empty<int>()) };
        result.AddRange(found
            .OrderBy(kv => kv.Key.W * kv.Key.H)
            .ThenBy(kv => kv.Key.W)
            .Select(kv => new CameraResolution(kv.Key.W, kv.Key.H, kv.Value.OrderBy(f => f).ToArray())));
        return result;
    }

    // Wywoływane wyłącznie spod CacheLock po wcześniejszym Release().
    private static void ProbeResolutionsFallback(int cameraIndex, Dictionary<(int W, int H), HashSet<int>> found)
    {
        try
        {
            using var cap = new VideoCapture(cameraIndex, CameraPlatform.CaptureApi);
            if (!cap.IsOpened()) return;
            foreach (var (w, h) in CandidateResolutions)
            {
                cap.Set(VideoCaptureProperties.FrameWidth, w);
                cap.Set(VideoCaptureProperties.FrameHeight, h);
                int aw = (int)Math.Round(cap.Get(VideoCaptureProperties.FrameWidth));
                int ah = (int)Math.Round(cap.Get(VideoCaptureProperties.FrameHeight));
                if (aw > 0 && ah > 0) found.TryAdd((aw, ah), new HashSet<int>());
            }
        }
        catch { /* kamera zajęta / brak dostępu */ }
    }

    public static void Release()
    {
        lock (CacheLock)
        {
            _cachedCap?.Dispose();
            _cachedCap = null;
            _cachedFrame?.Dispose();
            _cachedFrame = null;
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
        if (OperatingSystem.IsLinux())
            return MeasureLinux(cameraIndex, width, height, fps, keepOpen);

        Interlocked.Increment(ref _activeOps);
        NotifyActiveChanged();
        try
        {
            lock (CacheLock)
        {
            try
            {
                bool reused = _cachedCap is { } existing
                              && existing.IsOpened()
                              && _cachedIndex == cameraIndex
                              && _cachedWidth == width
                              && _cachedHeight == height
                              && _cachedFps == fps;

                VideoCapture cap;
                if (reused)
                {
                    cap = _cachedCap!;
                }
                else
                {
                    Release();
                    cap = new VideoCapture(cameraIndex, CameraPlatform.CaptureApi);
                    if (!cap.IsOpened())
                    {
                        cap.Dispose();
                        return null;
                    }

                    if (width > 0 && height > 0)
                    {
                        cap.Set(VideoCaptureProperties.FrameWidth, width);
                        cap.Set(VideoCaptureProperties.FrameHeight, height);
                    }
                    if (fps > 0)
                        cap.Set(VideoCaptureProperties.Fps, fps);

                    // Na czas pomiaru ustawiamy domyślną stałą ekspozycję DirectShow (środek zakresu -13..0)
                    cap.Set(VideoCaptureProperties.AutoExposure, 0.25);
                    cap.Set(VideoCaptureProperties.Exposure, -6);
                }

                try
                {
                    long t0 = Stopwatch.GetTimestamp();
                    var frame = _cachedFrame ??= new Mat();
                    int skip = reused ? 0 : ColdWarmupFrames;
                    for (int i = 0; i < skip; i++)
                    {
                        if (!cap.Read(frame))
                        {
                            ClearFailedHandle(cap, reused);
                            return null;
                        }
                    }

                    if (!cap.Read(frame) || frame.Empty())
                    {
                        ClearFailedHandle(cap, reused);
                        return null;
                    }

                    // Rec.601 z średniej BGR (liniowość średniej — bez CvtColor i bez dodatkowego Mat)
                    var mean = Cv2.Mean(frame);
                    double luma = frame.Channels() == 1
                        ? mean.Val0
                        : 0.114 * mean.Val0 + 0.587 * mean.Val1 + 0.299 * mean.Val2;
                    double readMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

                    if (CaptureDebug)
                        LastDebugInfo = ReadDebugInfo(cap, cameraIndex, readMs, reused);

                    if (keepOpen)
                    {
                        _cachedCap = cap;
                        _cachedIndex = cameraIndex;
                        _cachedWidth = width;
                        _cachedHeight = height;
                        _cachedFps = fps;
                        _handleOpen = true;
                    }
                    else
                    {
                        ClearFailedHandle(cap, reused);
                    }

                    return luma;
                }
                catch
                {
                    ClearFailedHandle(cap, reused);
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

    private static double? MeasureLinux(
        int cameraIndex,
        int width,
        int height,
        int fps,
        bool keepOpen)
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
                    cap.ApplyFixedMeasurementExposure();
                }

                try
                {
                    long t0 = Stopwatch.GetTimestamp();
                    int skip = reused ? 0 : ColdWarmupFrames;
                    double luma = 0;
                    for (int i = 0; i < skip; i++)
                    {
                        if (!cap.TryReadLuma(out luma))
                        {
                            ClearFailedLinuxHandle(cap, reused);
                            return null;
                        }
                    }

                    if (!cap.TryReadLuma(out luma))
                    {
                        ClearFailedLinuxHandle(cap, reused);
                        return null;
                    }

                    double readMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    if (CaptureDebug)
                        LastDebugInfo = cap.ReadDebugInfo(readMs, reused);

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

                    return luma;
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

    private static void ClearFailedHandle(VideoCapture cap, bool reused)
    {
        try { cap.Set(VideoCaptureProperties.AutoExposure, 0.75); } catch { }
        cap.Dispose();
        _cachedFrame?.Dispose();
        _cachedFrame = null;
        if (reused)
        {
            _cachedCap = null;
            _cachedIndex = -1;
            _handleOpen = false;
        }
    }

    private static CameraDebugInfo ReadDebugInfo(VideoCapture cap, int cameraIndex, double readMs, bool reused) =>
        new(
            cameraIndex,
            cap.Get(VideoCaptureProperties.FrameWidth),
            cap.Get(VideoCaptureProperties.FrameHeight),
            cap.Get(VideoCaptureProperties.Fps),
            cap.Get(VideoCaptureProperties.Brightness),
            cap.Get(VideoCaptureProperties.Contrast),
            cap.Get(VideoCaptureProperties.AutoExposure),
            cap.Get(VideoCaptureProperties.Exposure),
            cap.Get(VideoCaptureProperties.Gain),
            DecodeFourCc((int)cap.Get(VideoCaptureProperties.FourCC)),
            readMs,
            reused);

    private static string DecodeFourCc(int code)
    {
        if (code == 0) return "–";
        Span<char> chars = stackalloc char[4];
        for (int i = 0; i < 4; i++)
        {
            int b = (code >> (i * 8)) & 0xFF;
            if (b < 32 || b > 126) return "–";
            chars[i] = (char)b;
        }
        return new string(chars);
    }
}

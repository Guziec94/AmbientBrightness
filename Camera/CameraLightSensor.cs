using System.Diagnostics;
using OpenCvSharp;

namespace AmbientBrightness.Camera;

/// <summary>
/// Odczyt jasności otoczenia (0-255) z kamery ze stałą ekspozycją i opcjonalnym cache uchwytu.
/// </summary>
public static class CameraLightSensor
{
    public static bool CaptureDebug { get; set; }
    public static bool PreviewActive { get; set; }
    public static CameraDebugInfo? LastDebugInfo { get; private set; }

    private const int ColdWarmupFrames = 4; // pierwsze klatki po otwarciu bywają czarne

    private static readonly (int W, int H)[] CandidateResolutions =
    {
        (160, 120), (176, 144), (320, 180), (320, 240), (352, 288),
        (424, 240), (640, 360), (640, 480), (800, 600), (848, 480),
        (960, 540), (1024, 576), (1280, 720), (1280, 960), (1600, 900), (1920, 1080),
    };

    internal static readonly object CacheLock = new();
    private static VideoCapture? _cachedCap;
    private static int _cachedIndex = -1;
    private static int _cachedWidth;
    private static int _cachedHeight;
    private static int _cachedFps;
    private static double _cachedExpVal;

    public static List<CameraResolution> ListResolutions(int cameraIndex)
    {
        Dictionary<(int W, int H), HashSet<int>> found;
        lock (CacheLock)
        {
            Release();
            found = CameraPlatform.ListResolutions(cameraIndex);
            if (found.Count == 0)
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
            _cachedIndex = -1;
        }
    }

    internal static void ApplyFixedExposure(VideoCapture cap, double exposureValue) =>
        CameraPlatform.ApplyFixedExposure(cap, exposureValue);

    public static double? Measure(
        int cameraIndex,
        int width,
        int height,
        int fps,
        double exposureValue,
        bool keepOpen = false)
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
                              && _cachedFps == fps
                              && Math.Abs(_cachedExpVal - exposureValue) < 0.001;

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

                    ApplyFixedExposure(cap, exposureValue);
                }

                try
                {
                    long t0 = Stopwatch.GetTimestamp();
                    using var frame = new Mat();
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
                        _cachedExpVal = exposureValue;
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

    private static void ClearFailedHandle(VideoCapture cap, bool reused)
    {
        cap.Dispose();
        if (reused)
        {
            _cachedCap = null;
            _cachedIndex = -1;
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

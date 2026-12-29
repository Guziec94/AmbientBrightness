using System.Diagnostics;
using System.Runtime.Versioning;
using AmbientBrightness.Resources;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AmbientBrightness.Camera;

/// <summary>
/// Strumień podglądu na żywo z kamery (Avalonia WriteableBitmap) z pomiarem rzeczywistego FPS.
/// Windows: Media Foundation. Linux: V4L2.
/// </summary>
public sealed class CameraPreviewService
{
    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private readonly object _spareLock = new();
    private WriteableBitmap? _spareBitmap;
    private bool _acceptingSpare;

    public void ReturnBitmap(WriteableBitmap bmp)
    {
        WriteableBitmap? toDispose;
        lock (_spareLock)
        {
            if (!_acceptingSpare)
            {
                toDispose = bmp;
            }
            else
            {
                toDispose = ReferenceEquals(_spareBitmap, bmp) ? null : _spareBitmap;
                _spareBitmap = bmp;
            }
        }
        toDispose?.Dispose();
    }

    private void ClearSpareBitmap(bool stopAccepting)
    {
        WriteableBitmap? toDispose;
        lock (_spareLock)
        {
            if (stopAccepting)
                _acceptingSpare = false;
            toDispose = _spareBitmap;
            _spareBitmap = null;
        }
        toDispose?.Dispose();
    }

    private WriteableBitmap AcquireBitmap(int width, int height)
    {
        WriteableBitmap? spare;
        lock (_spareLock)
        {
            spare = _spareBitmap;
            _spareBitmap = null;
        }
        if (spare != null && spare.PixelSize.Width == width && spare.PixelSize.Height == height)
            return spare;

        spare?.Dispose();
        return new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
    }

    public async Task StartAsync(
        int cameraIndex,
        int width,
        int height,
        int fps,
        Action<WriteableBitmap, int, int, double> onFrame,
        Action<string> onStatus)
    {
        await StopAsync();

        lock (_spareLock)
            _acceptingSpare = true;

        var cts = new CancellationTokenSource();
        _cts = cts;
        _task = OperatingSystem.IsLinux()
            ? Task.Run(() => RunLoop(
                () => LinuxV4l2Capture.Open(cameraIndex, width, height, fps),
                (LinuxV4l2Capture cap, out WriteableBitmap? bmp, out int w, out int h) => cap.TryReadBgra(AcquireBitmap, out bmp, out w, out h, timeoutMs: 500),
                maxFailStreak: int.MaxValue,
                cts.Token, onFrame, onStatus))
            : OperatingSystem.IsWindows()
                ? StartWindowsLoop(cameraIndex, width, height, fps, cts.Token, onFrame, onStatus)
                : Task.CompletedTask;
    }

    public bool IsRunning => _cts != null;

    public async Task StopAsync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { await _task; } catch { }
        _cts.Dispose();
        _cts = null;
        ClearSpareBitmap(stopAccepting: true);
    }

    private delegate bool TryReadFrameFn<in TCap>(TCap cap, out WriteableBitmap? bitmap, out int width, out int height);

    [SupportedOSPlatform("windows")]
    private Task StartWindowsLoop(
        int cameraIndex,
        int width,
        int height,
        int fps,
        CancellationToken ct,
        Action<WriteableBitmap, int, int, double> onFrame,
        Action<string> onStatus) =>
        Task.Run(() => RunLoop(
            () => MediaFoundationCapture.Open(cameraIndex, width, height, fps),
            (MediaFoundationCapture cap, out WriteableBitmap? bmp, out int w, out int h) => cap.TryReadBgra(AcquireBitmap, out bmp, out w, out h),
            maxFailStreak: 10,
            ct, onFrame, onStatus));

    private static void RunLoop<TCap>(
        Func<TCap?> open,
        TryReadFrameFn<TCap> tryReadFrame,
        int maxFailStreak,
        CancellationToken ct,
        Action<WriteableBitmap, int, int, double> onFrame,
        Action<string> onStatus) where TCap : class, IDisposable
    {
        TCap? cap = null;
        try
        {
            for (int attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
            {
                if (attempt > 0) ct.WaitHandle.WaitOne(250);
                if (ct.IsCancellationRequested) return;
                lock (CameraLightSensor.CacheLock)
                {
                    CameraLightSensor.Release();
                    cap = open();
                    if (cap is not null) break;
                }
            }

            if (cap is null || ct.IsCancellationRequested)
            {
                if (!ct.IsCancellationRequested) onStatus(Strings.CameraSettings_PreviewUnavailable);
                return;
            }

            long fpsStart = Stopwatch.GetTimestamp();
            int frames = 0;
            int failStreak = 0;
            double actualFps = 0;

            while (!ct.IsCancellationRequested)
            {
                if (!tryReadFrame(cap, out WriteableBitmap? bmp, out int w, out int h) || bmp is null)
                {
                    if (++failStreak >= maxFailStreak)
                    {
                        onStatus(Strings.CameraSettings_PreviewUnavailable);
                        return;
                    }
                    if (maxFailStreak != int.MaxValue)
                        ct.WaitHandle.WaitOne(25);
                    continue;
                }
                failStreak = 0;

                frames++;
                double elapsed = Stopwatch.GetElapsedTime(fpsStart).TotalSeconds;
                if (elapsed >= 0.5)
                {
                    actualFps = frames / elapsed;
                    frames = 0;
                    fpsStart = Stopwatch.GetTimestamp();
                }

                onFrame(bmp, w, h, actualFps);
            }
        }
        catch
        {
            onStatus(Strings.CameraSettings_PreviewError);
        }
        finally
        {
            if (cap != null)
            {
                lock (CameraLightSensor.CacheLock)
                    cap.Dispose();
            }
        }
    }
}

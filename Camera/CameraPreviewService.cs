using System.Diagnostics;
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
    private WriteableBitmap? _spareBitmap;

    public void ReturnBitmap(WriteableBitmap bmp)
    {
        var previous = Interlocked.Exchange(ref _spareBitmap, bmp);
        if (previous != null && !ReferenceEquals(previous, bmp))
            previous.Dispose();
    }

    private void ClearSpareBitmap()
    {
        Interlocked.Exchange(ref _spareBitmap, null)?.Dispose();
    }

    private WriteableBitmap AcquireBitmap(int width, int height)
    {
        var spare = Interlocked.Exchange(ref _spareBitmap, null);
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

        var cts = new CancellationTokenSource();
        _cts = cts;
        _task = OperatingSystem.IsLinux()
            ? Task.Run(() => RunLoopLinux(cameraIndex, width, height, fps, cts.Token, onFrame, onStatus))
            : Task.Run(() => RunLoopWindows(cameraIndex, width, height, fps, cts.Token, onFrame, onStatus));
    }

    public bool IsRunning => _cts != null;

    public async Task StopAsync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { await _task; } catch { }
        _cts.Dispose();
        _cts = null;
        ClearSpareBitmap();
    }

    private void RunLoopWindows(
        int cameraIndex,
        int width,
        int height,
        int fps,
        CancellationToken ct,
        Action<WriteableBitmap, int, int, double> onFrame,
        Action<string> onStatus)
    {
        if (!OperatingSystem.IsWindows()) return;

        MediaFoundationCapture? cap = null;
        try
        {
            for (int attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
            {
                if (attempt > 0) ct.WaitHandle.WaitOne(250);
                if (ct.IsCancellationRequested) return;
                lock (CameraLightSensor.CacheLock)
                {
                    CameraLightSensor.Release();
                    cap = MediaFoundationCapture.Open(cameraIndex, width, height, fps);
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
                if (!cap.TryReadBgra(AcquireBitmap, out WriteableBitmap? bmp, out int w, out int h) || bmp is null)
                {
                    if (++failStreak >= 10)
                    {
                        onStatus(Strings.CameraSettings_PreviewUnavailable);
                        return;
                    }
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

    private void RunLoopLinux(
        int cameraIndex,
        int width,
        int height,
        int fps,
        CancellationToken ct,
        Action<WriteableBitmap, int, int, double> onFrame,
        Action<string> onStatus)
    {
        LinuxV4l2Capture? cap = null;
        try
        {
            for (int attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
            {
                if (attempt > 0) ct.WaitHandle.WaitOne(250);
                if (ct.IsCancellationRequested) return;
                lock (CameraLightSensor.CacheLock)
                {
                    CameraLightSensor.Release();
                    cap = LinuxV4l2Capture.Open(cameraIndex, width, height, fps);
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
            double actualFps = 0;

            while (!ct.IsCancellationRequested)
            {
                if (!cap.TryReadBgra(AcquireBitmap, out WriteableBitmap? bmp, out int w, out int h, timeoutMs: 500) || bmp is null)
                    continue;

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

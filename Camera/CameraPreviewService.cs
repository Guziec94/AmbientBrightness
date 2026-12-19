using System.Diagnostics;
using System.Runtime.InteropServices;
using AmbientBrightness.Resources;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenCvSharp;

namespace AmbientBrightness.Camera;

/// <summary>
/// Strumień podglądu na żywo z kamery (Avalonia WriteableBitmap) z pomiarem rzeczywistego FPS.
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
            : Task.Run(() => RunLoop(cameraIndex, width, height, fps, cts.Token, onFrame, onStatus));
    }

    public async Task StopAsync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { await _task; } catch { }
        _cts.Dispose();
        _cts = null;
        ClearSpareBitmap();
    }

    public void StopSync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { _task.Wait(); } catch { }
        _cts.Dispose();
        _cts = null;
        ClearSpareBitmap();
    }

    private void RunLoop(
        int cameraIndex,
        int width,
        int height,
        int fps,
        CancellationToken ct,
        Action<WriteableBitmap, int, int, double> onFrame,
        Action<string> onStatus)
    {
        VideoCapture? cap = null;
        try
        {
            for (int attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
            {
                if (attempt > 0) ct.WaitHandle.WaitOne(250);
                if (ct.IsCancellationRequested) return;
                lock (CameraLightSensor.CacheLock)
                {
                    CameraLightSensor.Release();
                    try
                    {
                        var candidate = new VideoCapture(cameraIndex, CameraPlatform.CaptureApi);
                        if (candidate.IsOpened())
                        {
                            cap = candidate;
                            break;
                        }
                        candidate.Dispose();
                    }
                    catch { /* filtr DirectShow/V4L2 bywa jeszcze w trakcie zwalniania */ }
                }
            }

            if (cap is null || ct.IsCancellationRequested)
            {
                if (!ct.IsCancellationRequested) onStatus(Strings.CameraSettings_PreviewUnavailable);
                return;
            }

            lock (CameraLightSensor.CacheLock)
            {
                if (ct.IsCancellationRequested) return;
                if (width > 0 && height > 0)
                {
                    cap.Set(VideoCaptureProperties.FrameWidth, width);
                    if (ct.IsCancellationRequested) return;
                    cap.Set(VideoCaptureProperties.FrameHeight, height);
                }
                if (fps > 0 && !ct.IsCancellationRequested)
                    cap.Set(VideoCaptureProperties.Fps, fps);
            }

            using var frame = new Mat();
            using var bgra = new Mat();
            byte[] rowBuf = Array.Empty<byte>();
            long fpsStart = Stopwatch.GetTimestamp();
            int frames = 0;
            double actualFps = 0;

            while (!ct.IsCancellationRequested)
            {
                if (!cap.Read(frame) || frame.Empty() || frame.Channels() != 3) continue;

                frames++;
                double elapsed = Stopwatch.GetElapsedTime(fpsStart).TotalSeconds;
                if (elapsed >= 0.5)
                {
                    actualFps = frames / elapsed;
                    frames = 0;
                    fpsStart = Stopwatch.GetTimestamp();
                }

                Cv2.CvtColor(frame, bgra, ColorConversionCodes.BGR2BGRA);
                onFrame(MatBgraToBitmap(bgra, ref rowBuf), frame.Cols, frame.Rows, actualFps);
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
                if (!cap.TryReadBgra(out byte[] bgra, out int w, out int h, timeoutMs: 500))
                    continue;

                frames++;
                double elapsed = Stopwatch.GetElapsedTime(fpsStart).TotalSeconds;
                if (elapsed >= 0.5)
                {
                    actualFps = frames / elapsed;
                    frames = 0;
                    fpsStart = Stopwatch.GetTimestamp();
                }

                onFrame(BgraBytesToBitmap(bgra, w, h), w, h, actualFps);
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

    private WriteableBitmap BgraBytesToBitmap(byte[] bgra, int width, int height)
    {
        var bmp = AcquireBitmap(width, height);

        using var fb = bmp.Lock();
        int rowBytes = width * 4;
        int dstStride = fb.RowBytes;
        if (dstStride == rowBytes)
        {
            Marshal.Copy(bgra, 0, fb.Address, rowBytes * height);
        }
        else
        {
            for (int y = 0; y < height; y++)
                Marshal.Copy(bgra, y * rowBytes, fb.Address + y * dstStride, rowBytes);
        }

        return bmp;
    }

    private WriteableBitmap MatBgraToBitmap(Mat bgra, ref byte[] rowBuf)
    {
        var bmp = AcquireBitmap(bgra.Cols, bgra.Rows);

        using var fb = bmp.Lock();
        int rowBytes = bgra.Cols * 4;
        long srcStep = bgra.Step();
        int dstStride = fb.RowBytes;

        if (srcStep == rowBytes && dstStride == rowBytes)
        {
            if (rowBuf.Length < rowBytes * bgra.Rows) rowBuf = new byte[rowBytes * bgra.Rows];
            Marshal.Copy(bgra.Data, rowBuf, 0, rowBytes * bgra.Rows);
            Marshal.Copy(rowBuf, 0, fb.Address, rowBytes * bgra.Rows);
        }
        else
        {
            if (rowBuf.Length < rowBytes) rowBuf = new byte[rowBytes];
            for (int y = 0; y < bgra.Rows; y++)
            {
                Marshal.Copy(bgra.Data + (nint)(y * srcStep), rowBuf, 0, rowBytes);
                Marshal.Copy(rowBuf, 0, fb.Address + y * dstStride, rowBytes);
            }
        }

        return bmp;
    }
}

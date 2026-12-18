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
    private double _exposure;

    public double Exposure
    {
        get => Volatile.Read(ref _exposure);
        set => Volatile.Write(ref _exposure, value);
    }

    public async Task StartAsync(
        int cameraIndex,
        int width,
        int height,
        int fps,
        double exposure,
        Action<WriteableBitmap, int, int, double> onFrame,
        Action<string> onStatus)
    {
        await StopAsync();
        Exposure = exposure;

        var cts = new CancellationTokenSource();
        _cts = cts;
        _task = Task.Run(() => RunLoop(cameraIndex, width, height, fps, cts.Token, onFrame, onStatus));
    }

    public async Task StopAsync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { await _task; } catch { }
        _cts.Dispose();
        _cts = null;
    }

    public void StopSync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { _task.Wait(); } catch { }
        _cts.Dispose();
        _cts = null;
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

            double appliedExp;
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

                if (ct.IsCancellationRequested) return;
                appliedExp = Exposure;
                CameraLightSensor.ApplyFixedExposure(cap, appliedExp);
            }

            using var frame = new Mat();
            using var bgra = new Mat();
            byte[] rowBuf = Array.Empty<byte>();
            long fpsStart = Stopwatch.GetTimestamp();
            int frames = 0;
            double actualFps = 0;

            while (!ct.IsCancellationRequested)
            {
                double desiredExp = Exposure;
                if (Math.Abs(desiredExp - appliedExp) > 0.001)
                {
                    appliedExp = desiredExp;
                    lock (CameraLightSensor.CacheLock)
                        CameraLightSensor.ApplyFixedExposure(cap, appliedExp);
                }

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

    private static WriteableBitmap MatBgraToBitmap(Mat bgra, ref byte[] rowBuf)
    {
        var bmp = new WriteableBitmap(
            new PixelSize(bgra.Cols, bgra.Rows),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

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

using AmbientBrightness.Brightness;
using AmbientBrightness.Configuration;
using Avalonia.Threading;

namespace AmbientBrightness.Camera;

/// <summary>
/// Wspólna pętla pomiaru jasności otoczenia (0-255) z kamery.
/// Wykorzystywana jednocześnie do sterowania jasnością ekranu oraz podglądu na żywo w ustawieniach.
/// </summary>
public sealed class AmbientLightService : IDisposable
{
    private readonly AppSettings _s;
    private readonly Func<bool> _shouldMeasure;
    private readonly CancellationTokenSource _cts = new();
    private CancellationTokenSource _delayCts = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    private int _resolvedCameraIndex;
    private bool _cameraDirty;
    private bool _started;
    private bool _disposed;

    public double? LastValue { get; private set; }
    public event Action<double?>? Measured;

    public AmbientLightService(AppSettings settings, Func<bool> shouldMeasure)
    {
        _s = settings;
        _shouldMeasure = shouldMeasure;
        _resolvedCameraIndex = CameraPlatform.ResolveCameraIndex(_s.CameraName, _s.CameraIndex);
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        Dispatcher.UIThread.Post(() => _ = RunLoopAsync(), DispatcherPriority.Background);
    }

    public void Wake()
    {
        if (_disposed) return;
        var old = _delayCts;
        _delayCts = new CancellationTokenSource();
        old.Cancel();
        old.Dispose();
    }

    public void NotifySettingsChanged(bool cameraChanged)
    {
        if (cameraChanged)
            _cameraDirty = true;
        Wake();
    }

    public async Task<double?> MeasureNowAsync()
    {
        if (_disposed || CameraLightSensor.PreviewActive || BrightnessController.BenchmarkActive)
            return null;

        await _gate.WaitAsync();
        try
        {
            return await MeasureInternalAsync(keepOpen: _s.IntervalSeconds <= 1.0);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RunLoopAsync()
    {
        bool wasActive = false;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (!_shouldMeasure() || CameraLightSensor.PreviewActive || BrightnessController.BenchmarkActive)
                {
                    if (wasActive)
                    {
                        wasActive = false;
                        _ = Task.Run(CameraLightSensor.Release);
                    }
                    await DelayInterruptibleAsync(TimeSpan.FromMilliseconds(300));
                    continue;
                }

                wasActive = true;

                if (!await _gate.WaitAsync(0))
                {
                    await DelayInterruptibleAsync(TimeSpan.FromMilliseconds(100));
                    continue;
                }

                double? raw;
                try
                {
                    bool keepOpen = _s.IntervalSeconds <= 1.0;
                    raw = await MeasureInternalAsync(keepOpen);
                }
                finally
                {
                    _gate.Release();
                }

                if (_cts.IsCancellationRequested) break;
                Measured?.Invoke(raw);

                double interval = Math.Max(0, _s.IntervalSeconds);
                if (interval > 0)
                    await DelayInterruptibleAsync(TimeSpan.FromSeconds(interval));
                else if (raw is null)
                    await DelayInterruptibleAsync(TimeSpan.FromSeconds(3));
                else
                    await DelayInterruptibleAsync(TimeSpan.FromMilliseconds(20));
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
    }

    private async Task<double?> MeasureInternalAsync(bool keepOpen)
    {
        bool reResolve = _cameraDirty;
        _cameraDirty = false;

        double? raw = await Task.Run(() =>
        {
            if (reResolve)
                _resolvedCameraIndex = CameraPlatform.ResolveCameraIndex(_s.CameraName, _s.CameraIndex);
            return CameraLightSensor.Measure(_resolvedCameraIndex, _s.CameraWidth, _s.CameraHeight, _s.CameraFps, keepOpen);
        });

        if (raw is null)
        {
            _resolvedCameraIndex = CameraPlatform.ResolveCameraIndex(_s.CameraName, _s.CameraIndex);
        }

        LastValue = raw;
        return raw;
    }

    private async Task DelayInterruptibleAsync(TimeSpan delay)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, _delayCts.Token);
        try { await Task.Delay(delay, linked.Token); }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _delayCts.Cancel();
        Task.Run(CameraLightSensor.Release).Wait(500);
        _delayCts.Dispose();
        _cts.Dispose();
        _gate.Dispose();
    }
}

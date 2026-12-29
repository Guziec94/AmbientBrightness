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
    private readonly object _stateLock = new();
    private CancellationTokenSource? _activeDelayCts;
    private bool _wakePending;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private int _resolvedCameraIndex;
    private int _cameraDirty;
    private bool _started;
    private volatile bool _disposed;
    private volatile bool _pauseReading;
    private double? _lastValue;

    /// <summary>
    /// Tymczasowo wstrzymuje odczyt kolejnych klatek bez zwalniania uchwytu kamery
    /// (np. podczas trwającego zapisu DDC/CI przy interwale 0 s).
    /// </summary>
    public bool PauseReading { get => _pauseReading; set => _pauseReading = value; }

    public void NotifyApplyFinished()
    {
        _pauseReading = false;
        if (_s.IntervalSeconds <= 0)
            Wake();
    }

    public double? LastValue
    {
        get { lock (_stateLock) return _lastValue; }
        private set { lock (_stateLock) _lastValue = value; }
    }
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
        lock (_stateLock)
        {
            if (_disposed) return;
            if (_activeDelayCts is { } active)
            {
                try { active.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            else
            {
                _wakePending = true;
            }
        }
    }

    public void NotifySettingsChanged(bool cameraChanged)
    {
        if (cameraChanged)
            Interlocked.Exchange(ref _cameraDirty, 1);
        Wake();
    }

    public async Task<double?> MeasureNowAsync()
    {
        if (_disposed || CameraLightSensor.PreviewActive || BrightnessController.BenchmarkActive)
            return null;

        await _gate.WaitAsync();
        try
        {
            if (_disposed || CameraLightSensor.PreviewActive || BrightnessController.BenchmarkActive)
                return null;
            return await MeasureInternalAsync(keepOpen: _shouldMeasure() && _s.IntervalSeconds <= 1.0);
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

                if (_pauseReading)
                {
                    await DelayInterruptibleAsync(TimeSpan.FromMilliseconds(50));
                    continue;
                }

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
        bool reResolve = Interlocked.Exchange(ref _cameraDirty, 0) != 0;

        double? raw = await Task.Run(() =>
        {
            if (reResolve)
                _resolvedCameraIndex = CameraPlatform.ResolveCameraIndex(_s.CameraName, _s.CameraIndex);
            return CameraLightSensor.Measure(_resolvedCameraIndex, _s.CameraWidth, _s.CameraHeight, _s.CameraFps, keepOpen);
        });

        if (raw is null)
        {
            _resolvedCameraIndex = await Task.Run(() => CameraPlatform.ResolveCameraIndex(_s.CameraName, _s.CameraIndex));
        }

        LastValue = raw;
        return raw;
    }

    private async Task DelayInterruptibleAsync(TimeSpan delay)
    {
        CancellationTokenSource delayCts;
        lock (_stateLock)
        {
            if (_disposed || _cts.IsCancellationRequested) return;
            if (_wakePending)
            {
                _wakePending = false;
                return;
            }
            delayCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _activeDelayCts = delayCts;
        }

        try
        {
            await Task.Delay(delay, delayCts.Token);
        }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeDelayCts, delayCts))
                    _activeDelayCts = null;
                delayCts.Dispose();
            }
        }
    }

    private bool TryBeginShutdown()
    {
        lock (_stateLock)
        {
            if (_disposed) return false;
            _disposed = true;
            _cts.Cancel();
            if (_activeDelayCts is { } active)
            {
                try { active.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            return true;
        }
    }

    public async Task StopAsync()
    {
        if (!TryBeginShutdown()) return;
        await Task.WhenAny(Task.Run(CameraLightSensor.Release), Task.Delay(500));
    }

    public void Dispose()
    {
        if (!TryBeginShutdown()) return;
        Task.Run(CameraLightSensor.Release).Wait(500);
    }
}

using System.Diagnostics;
using AmbientBrightness.Brightness;
using AmbientBrightness.Camera;
using AmbientBrightness.Configuration;
using AmbientBrightness.Resources;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace AmbientBrightness.UI;

public sealed class TrayApp : IDisposable
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly AppSettings _s;
    private readonly TrayIcon _tray;
    private readonly NativeMenuItem _autoItem;
    private readonly NativeMenuItem _busyItem;
    private readonly NativeMenuItem _applyNowItem;
    private readonly NativeMenuItem _settingsItem;
    private readonly NativeMenuItem _aboutItem;
    private readonly NativeMenuItem _exitItem;
    private readonly CancellationTokenSource _cts = new();
    private CancellationTokenSource _delayCts = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly WindowIcon _icon = TrayIconFactory.Gold();
    private readonly WindowIcon _iconBusy = TrayIconFactory.Gray();

    private int _resolvedCameraIndex;
    private bool _cameraDirty;
    private List<CurvePoint> _effectiveCurve;
    private double? _smoothed;
    private int _lastApplied = -1;
    private bool _isBusyIcon;
    private bool _disposed;
    private SettingsWindow? _window;
    private AboutWindow? _aboutWindow;

    public TrayApp(IClassicDesktopStyleApplicationLifetime desktop, AppSettings settings)
    {
        _desktop = desktop;
        _s = settings;
        _effectiveCurve = BrightnessMapper.GetEffectiveCurve(_s);

        _autoItem = new NativeMenuItem(Strings.Tray_Auto)
        {
            ToggleType = NativeMenuItemToggleType.CheckBox,
            IsChecked = _s.Enabled,
        };
        _autoItem.Click += (_, _) =>
        {
            _s.Enabled = !_s.Enabled;
            _autoItem.IsChecked = _s.Enabled;
            _s.Save();
        };

        _busyItem = new NativeMenuItem(Strings.Tray_CameraBusyDetails) { IsVisible = false };
        _busyItem.Click += async (_, _) => await ShowCameraUnavailableDialogAsync();

        _applyNowItem = new NativeMenuItem(Strings.Tray_ApplyNow);
        _applyNowItem.Click += (_, _) => _ = CycleAsync(force: true);

        _settingsItem = new NativeMenuItem(Strings.Tray_Settings);
        _settingsItem.Click += (_, _) => ShowSettings();

        _aboutItem = new NativeMenuItem(Strings.Tray_About);
        _aboutItem.Click += (_, _) => ShowAbout();

        _exitItem = new NativeMenuItem(Strings.Tray_Exit);
        _exitItem.Click += (_, _) => Exit();

        var menu = new NativeMenu();
        menu.Add(_autoItem);
        menu.Add(_busyItem);
        menu.Add(_applyNowItem);
        menu.Add(_settingsItem);
        menu.Add(_aboutItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_exitItem);

        _tray = new TrayIcon
        {
            Icon = _icon,
            ToolTipText = Strings.Tray_Starting,
            Menu = menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => ShowSettings();

        _resolvedCameraIndex = CameraPlatform.ResolveCameraIndex(_s.CameraName, _s.CameraIndex);
        Dispatcher.UIThread.Post(() => _ = RunLoopAsync(), DispatcherPriority.Background);
    }

    private async Task RunLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                bool ok = false;
                if (_s.Enabled) ok = await CycleAsync();

                int interval = Math.Max(0, _s.IntervalSeconds);
                if (interval > 0)
                    await DelayInterruptibleAsync(TimeSpan.FromSeconds(interval));
                else if (!_s.Enabled)
                    await DelayInterruptibleAsync(TimeSpan.FromMilliseconds(500));
                else if (!ok)
                    await DelayInterruptibleAsync(TimeSpan.FromSeconds(3));
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
    }

    private async Task DelayInterruptibleAsync(TimeSpan delay)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, _delayCts.Token);
        try { await Task.Delay(delay, linked.Token); }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { }
    }

    private void WakeLoop()
    {
        var old = _delayCts;
        _delayCts = new CancellationTokenSource();
        old.Cancel();
        old.Dispose();
    }

    private async Task<bool> CycleAsync(bool force = false)
    {
        if (CameraLightSensor.PreviewActive) return true;
        if (!await _gate.WaitAsync(force ? -1 : 0)) return true;
        try
        {
            bool keepOpen = _s.Enabled && _s.IntervalSeconds == 0;
            bool reResolve = _cameraDirty;
            _cameraDirty = false;
            double? raw = await Task.Run(() =>
            {
                if (reResolve)
                    _resolvedCameraIndex = CameraPlatform.ResolveCameraIndex(_s.CameraName, _s.CameraIndex);
                return CameraLightSensor.Measure(_resolvedCameraIndex, _s.CameraWidth, _s.CameraHeight, _s.CameraFps, _s.ExposureValue, keepOpen);
            });
            if (raw is null)
            {
                _resolvedCameraIndex = CameraPlatform.ResolveCameraIndex(_s.CameraName, _s.CameraIndex);
                SetBusyState(true);
                SetTip(_lastApplied >= 0 ? Strings.Tray_CameraBusyTip(_lastApplied) : Strings.Tray_CameraUnavailable);
                return false;
            }

            SetBusyState(false);

            double w = Math.Clamp(_s.Smoothing, 0.05, 1.0);
            _smoothed = _smoothed is null ? raw : _smoothed * (1 - w) + raw * w;

            int target = (int)Math.Round(BrightnessMapper.EvaluateCurve(_effectiveCurve, _smoothed.Value));
            int hysteresis = Math.Clamp(_s.Hysteresis, 0, 20);

            if (force || _lastApplied < 0 || Math.Abs(target - _lastApplied) >= hysteresis)
            {
                int n = await Task.Run(() => BrightnessController.Apply(target, _s.SelectedMonitor));
                if (n > 0) _lastApplied = target;
            }

            SetTip(Strings.Tray_StatusTip(_smoothed.Value, _lastApplied >= 0 ? _lastApplied : target));
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<double?> MeasureRawAsync(int cameraIndex, bool keepOpen)
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
                CameraLightSensor.Measure(cameraIndex, _s.CameraWidth, _s.CameraHeight, _s.CameraFps, _s.ExposureValue, keepOpen));
        }
        finally { _gate.Release(); }
    }

    private void ShowSettings()
    {
        if (_window != null)
        {
            ActivateWindow(_window);
            return;
        }

        _window = new SettingsWindow(_s, MeasureRawAsync, reloadWindow =>
        {
            _autoItem.IsChecked = _s.Enabled;
            RefreshMenuStrings();
            _effectiveCurve = BrightnessMapper.GetEffectiveCurve(_s);
            _cameraDirty = true;
            _smoothed = null;
            _lastApplied = -1;
            WakeLoop();
            if (reloadWindow)
            {
                _window?.ForceClose();
                Dispatcher.UIThread.Post(ShowSettings);
            }
        }, _icon);
        _window.Closed += (_, _) => _window = null;
        _window.Show();
    }

    private void RefreshMenuStrings()
    {
        _autoItem.Header = Strings.Tray_Auto;
        _busyItem.Header = Strings.Tray_CameraBusyDetails;
        _applyNowItem.Header = Strings.Tray_ApplyNow;
        _settingsItem.Header = Strings.Tray_Settings;
        _aboutItem.Header = Strings.Tray_About;
        _exitItem.Header = Strings.Tray_Exit;
    }

    private void ShowAbout()
    {
        if (_aboutWindow != null)
        {
            ActivateWindow(_aboutWindow);
            return;
        }

        _aboutWindow = new AboutWindow(_icon);
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        _aboutWindow.Show();
    }

    private static void ActivateWindow(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void SetTip(string text)
    {
        _tray.ToolTipText = text.Length > 120 ? text[..120] : text;
    }

    private void SetBusyState(bool busy)
    {
        if (_isBusyIcon == busy) return;
        _isBusyIcon = busy;
        _tray.Icon = busy ? _iconBusy : _icon;
        _busyItem.IsVisible = busy;
    }

    private async Task ShowCameraUnavailableDialogAsync()
    {
        bool hasMultiAppSettings = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        string msg = Strings.Tray_CameraUnavailableMessage;

        if (!hasMultiAppSettings)
        {
            await DialogWindow.ShowInfoAsync(_window, Strings.Tray_CameraUnavailableTitle, msg, _icon);
            return;
        }

        msg += Strings.Tray_CameraMultiAppHint;
        bool open = await DialogWindow.ConfirmAsync(_window, Strings.Tray_CameraUnavailableTitle, msg, _icon);
        if (!open) return;

        try { Process.Start(new ProcessStartInfo("ms-settings:camera") { UseShellExecute = true }); }
        catch
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:privacy-webcam") { UseShellExecute = true }); }
            catch { /* brak możliwości otwarcia ustawień */ }
        }
    }

    private void Exit()
    {
        Dispose();
        _desktop.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _delayCts.Cancel();
        _tray.IsVisible = false;
        _tray.Dispose();
        _window?.ForceClose();
        _aboutWindow?.Close();
        Task.Run(CameraLightSensor.Release).Wait(500);
        _delayCts.Dispose();
        _cts.Dispose();
    }
}

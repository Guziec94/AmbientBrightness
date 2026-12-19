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
    private int _lastCameraIndex;
    private string _lastCameraName = "";
    private bool _cameraDirty;
    private List<(string Id, bool Enabled, List<CurvePoint> Curve)> _activeProfiles = new();
    private readonly Dictionary<string, int> _lastAppliedByMonitor = new(StringComparer.Ordinal);
    private double? _smoothed;
    private int _lastAppliedSummary = -1;
    private bool _isBusyIcon;
    private bool _disposed;
    private SettingsWindow? _window;
    private AboutWindow? _aboutWindow;
    private bool _openingSettings;

    public TrayApp(IClassicDesktopStyleApplicationLifetime desktop, AppSettings settings)
    {
        _desktop = desktop;
        _s = settings;
        RefreshActiveProfiles();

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
        _lastCameraIndex = _s.CameraIndex;
        _lastCameraName = _s.CameraName;
        Dispatcher.UIThread.Post(() => _ = RunLoopAsync(), DispatcherPriority.Background);
    }

    private async Task RunLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (!_s.Enabled || CameraLightSensor.PreviewActive || BrightnessController.BenchmarkActive)
                {
                    await DelayInterruptibleAsync(TimeSpan.FromMilliseconds(500));
                    continue;
                }

                if (_gate.CurrentCount == 0)
                {
                    await DelayInterruptibleAsync(TimeSpan.FromMilliseconds(100));
                    continue;
                }

                bool ok = await CycleAsync();

                int interval = Math.Max(0, _s.IntervalSeconds);
                if (interval > 0)
                    await DelayInterruptibleAsync(TimeSpan.FromSeconds(interval));
                else if (!ok)
                    await DelayInterruptibleAsync(TimeSpan.FromSeconds(3));
                else
                    await DelayInterruptibleAsync(TimeSpan.FromMilliseconds(20));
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
        if (CameraLightSensor.PreviewActive || BrightnessController.BenchmarkActive) return true;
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
                SetTip(_lastAppliedSummary >= 0 ? Strings.Tray_CameraBusyTip(_lastAppliedSummary) : Strings.Tray_CameraUnavailable);
                return false;
            }

            SetBusyState(false);

            double w = Math.Clamp(_s.Smoothing, 0.05, 1.0);
            _smoothed = _smoothed is null ? raw : _smoothed * (1 - w) + raw * w;

            int hysteresis = Math.Clamp(_s.Hysteresis, 0, 20);
            var enabledProfiles = _activeProfiles.Where(p => p.Enabled).ToList();
            if (enabledProfiles.Count == 0)
            {
                SetTip(Strings.Tray_StatusTip(_smoothed.Value, _lastAppliedSummary >= 0 ? _lastAppliedSummary : 0));
                return true;
            }

            var appliedPercents = new List<int>(enabledProfiles.Count);
            foreach (var (id, _, curve) in enabledProfiles)
            {
                int target = (int)Math.Round(BrightnessMapper.EvaluateCurve(curve, _smoothed.Value));
                bool hasLast = _lastAppliedByMonitor.TryGetValue(id, out int last);

                if (force || !hasLast || Math.Abs(target - last) >= hysteresis)
                {
                    int n = await Task.Run(() => BrightnessController.Apply(target, id));
                    if (n > 0)
                    {
                        _lastAppliedByMonitor[id] = target;
                        last = target;
                        hasLast = true;
                    }
                }

                appliedPercents.Add(hasLast ? last : target);
            }

            _lastAppliedSummary = appliedPercents[0];
            if (appliedPercents.Count == 1)
                SetTip(Strings.Tray_StatusTip(_smoothed.Value, appliedPercents[0]));
            else
                SetTip($"{_smoothed:F0}/255 → {string.Join(" / ", appliedPercents.Select(p => $"{p}%"))}");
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
        if (_openingSettings) return;

        var existing = _window ?? _desktop.Windows.OfType<SettingsWindow>().FirstOrDefault();
        if (existing != null)
        {
            _window = existing;
            ActivateWindow(existing);
            return;
        }

        _openingSettings = true;
        try
        {
            var win = new SettingsWindow(_s, MeasureRawAsync, reloadWindow =>
            {
                _autoItem.IsChecked = _s.Enabled;
                RefreshMenuStrings();
                RefreshActiveProfiles();
                if (_lastCameraIndex != _s.CameraIndex || !string.Equals(_lastCameraName, _s.CameraName, StringComparison.OrdinalIgnoreCase))
                {
                    _lastCameraIndex = _s.CameraIndex;
                    _lastCameraName = _s.CameraName;
                    _cameraDirty = true;
                }
                _smoothed = null;
                _lastAppliedByMonitor.Clear();
                _lastAppliedSummary = -1;
                WakeLoop();
                if (reloadWindow)
                {
                    var old = _window;
                    _window = null;
                    old?.ForceClose();
                    Dispatcher.UIThread.Post(ShowSettings);
                }
            }, _icon);
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_window, win))
                    _window = null;
            };
            _window = win;
            win.Show();
        }
        finally
        {
            _openingSettings = false;
        }
    }

    private void RefreshActiveProfiles()
    {
        var monitors = BrightnessController.ListIndividualMonitors();
        _activeProfiles = monitors
            .Select(m =>
            {
                var profile = _s.GetMonitorProfile(m.Id);
                return (m.Id, profile.Enabled, BrightnessMapper.GetEffectiveCurve(profile.Curve));
            })
            .ToList();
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

        var about = new AboutWindow(_icon);
        about.Closed += (_, _) =>
        {
            if (ReferenceEquals(_aboutWindow, about))
                _aboutWindow = null;
        };
        _aboutWindow = about;
        about.Show();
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

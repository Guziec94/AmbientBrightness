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
    private readonly AmbientLightService _lightService;
    private readonly WindowIcon _icon = TrayIconFactory.Gold();
    private readonly WindowIcon _iconBusy = TrayIconFactory.Gray();

    private int _lastCameraIndex;
    private string _lastCameraName = "";
    private readonly object _monitorsLock = new();
    private List<MonitorOption> _cachedMonitors = new();
    private bool _monitorsInitialized;
    private List<(string Id, string DisplayName, bool Enabled, List<CurvePoint> Curve)> _activeProfiles = new();
    private readonly Dictionary<string, int> _lastAppliedByMonitor = new(StringComparer.Ordinal);
    private double? _smoothed;
    private int _lastAppliedSummary = -1;
    private bool _isBusyIcon;
    private bool _isGrayIcon;
    private bool _disposed;
    private SettingsWindow? _window;
    private AboutWindow? _aboutWindow;
    private bool _openingSettings;
    private bool _applying;

    public TrayApp(IClassicDesktopStyleApplicationLifetime desktop, AppSettings settings)
    {
        _desktop = desktop;
        _s = settings;

        _autoItem = new NativeMenuItem(Strings.Settings_AutoAdjust)
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = _s.Enabled,
        };
        _autoItem.Click += (_, _) =>
        {
            _s.Enabled = !_s.Enabled;
            _autoItem.IsChecked = _s.Enabled;
            _s.Save();
            _window?.SyncAutoAdjust(_s.Enabled);
            UpdateTrayIcon();
            _lightService?.Wake();
        };

        _busyItem = new NativeMenuItem(Strings.Tray_CameraBusyDetails) { IsVisible = false };
        _busyItem.Click += async (_, _) => await ShowCameraUnavailableDialogAsync();

        _applyNowItem = new NativeMenuItem(Strings.Tray_ApplyNow);
        _applyNowItem.Click += (_, _) => _ = ApplyNowAsync();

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

        _isGrayIcon = !_s.Enabled;
        _tray = new TrayIcon
        {
            Icon = _isGrayIcon ? _iconBusy : _icon,
            ToolTipText = Strings.Tray_Starting,
            Menu = menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => ShowSettings();
        if (Avalonia.Application.Current is { } app)
            TrayIcon.SetIcons(app, new TrayIcons { _tray });

        _lastCameraIndex = _s.CameraIndex;
        _lastCameraName = _s.CameraName;

        _lightService = new AmbientLightService(_s, () => _s.Enabled);
        _lightService.Measured += OnLightMeasured;
        _lightService.Start();

        _ = RefreshActiveProfilesAsync(reloadMonitors: true);

        if (OperatingSystem.IsLinux())
            Dispatcher.UIThread.Post(() => _ = EnsureLinuxI2cPermissionsAsync(), DispatcherPriority.Background);
    }

    private async Task EnsureLinuxI2cPermissionsAsync()
    {
        if (_disposed) return;

        bool needsSetup = await Task.Run(LinuxI2cPermissions.NeedsPermissionSetup);
        if (!needsSetup || _disposed) return;

        bool confirmed = await DialogWindow.ConfirmAsync(
            _window,
            Strings.LinuxI2c_Title,
            Strings.LinuxI2c_Prompt,
            _icon);

        if (!confirmed || _disposed) return;

        bool ok = await Task.Run(LinuxI2cPermissions.TryGrantAccess);
        if (_disposed) return;

        await DialogWindow.ShowInfoAsync(
            _window,
            Strings.LinuxI2c_Title,
            ok ? Strings.LinuxI2c_Success : Strings.LinuxI2c_Failed,
            _icon);
    }

    private void OnLightMeasured(double? raw)
    {
        if (raw is null)
        {
            SetBusyState(true);
            SetTip(_lastAppliedSummary >= 0 ? Strings.Tray_CameraBusyTip(_lastAppliedSummary) : Strings.Tray_CameraUnavailable);
            return;
        }

        SetBusyState(false);
        if (!_s.Enabled || _applying) return;
        _ = ApplyReadingAsync(raw.Value, force: false);
    }

    private async Task ApplyNowAsync()
    {
        double? raw = await _lightService.MeasureNowAsync();
        if (raw is null)
        {
            SetBusyState(true);
            SetTip(_lastAppliedSummary >= 0 ? Strings.Tray_CameraBusyTip(_lastAppliedSummary) : Strings.Tray_CameraUnavailable);
            return;
        }

        SetBusyState(false);
        await ApplyReadingAsync(raw.Value, force: true);
    }

    private async Task ApplyReadingAsync(double raw, bool force)
    {
        if (_disposed || CameraLightSensor.PreviewActive || BrightnessController.BenchmarkActive) return;
        _applying = true;
        try
        {
            double w = Math.Clamp(_s.Smoothing, 0.05, 1.0);
            _smoothed = _smoothed is null ? raw : _smoothed * (1 - w) + raw * w;

            int hysteresis = Math.Clamp(_s.Hysteresis, 0, 20);
            if (!_monitorsInitialized)
                await RefreshActiveProfilesAsync(reloadMonitors: true);

            var enabledProfiles = _activeProfiles.Where(p => p.Enabled).ToList();
            if (enabledProfiles.Count == 0)
            {
                SetTip(Strings.Tray_StatusTip(_smoothed.Value, _lastAppliedSummary >= 0 ? _lastAppliedSummary : 0));
                return;
            }

            var appliedEntries = new List<(string DisplayName, int? Percent)>(enabledProfiles.Count);
            foreach (var (id, displayName, _, curve) in enabledProfiles)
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

                appliedEntries.Add((displayName, hasLast ? last : null));
            }

            if (appliedEntries.FirstOrDefault(e => e.Percent.HasValue).Percent is { } summary)
                _lastAppliedSummary = summary;

            if (appliedEntries.Count == 1)
            {
                var entry = appliedEntries[0];
                SetTip(entry.Percent is { } pct
                    ? Strings.Tray_StatusTip(_smoothed.Value, pct)
                    : $"{_smoothed.Value:F0}/255 → –");
            }
            else
            {
                SetTip(string.Join('\n', appliedEntries.Select(e =>
                {
                    string shortName = ShortenMonitorName(e.DisplayName);
                    string val = e.Percent is { } pct ? $"{pct}%" : "–";
                    return $"{shortName}: {_smoothed.Value:F0}/255 → {val}";
                })));
            }
        }
        finally
        {
            _applying = false;
        }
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
            var win = new SettingsWindow(_s, _lightService, reloadWindow =>
            {
                _autoItem.IsChecked = _s.Enabled;
                UpdateTrayIcon();
                RefreshMenuStrings();
                if (reloadWindow)
                    _ = RefreshActiveProfilesAsync(reloadMonitors: true);
                else
                    RebuildActiveProfiles();
                bool cameraChanged = _lastCameraIndex != _s.CameraIndex || !string.Equals(_lastCameraName, _s.CameraName, StringComparison.OrdinalIgnoreCase);
                if (cameraChanged)
                {
                    _lastCameraIndex = _s.CameraIndex;
                    _lastCameraName = _s.CameraName;
                }
                _smoothed = null;
                _lastAppliedByMonitor.Clear();
                _lastAppliedSummary = -1;
                _lightService.NotifySettingsChanged(cameraChanged);
                if (reloadWindow)
                {
                    var old = _window;
                    _window = null;
                    old?.ForceClose();
                    Dispatcher.UIThread.Post(ShowSettings);
                }
            }, _icon);
            win.MonitorsLoaded += monitors =>
            {
                if (_disposed) return;
                SetCachedMonitors(monitors);
            };
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_window, win))
                    _window = null;
            };
            _window = win;
            win.Show();
            _lightService?.Wake();
        }
        finally
        {
            _openingSettings = false;
        }
    }

    private void SetCachedMonitors(List<MonitorOption> monitors)
    {
        lock (_monitorsLock)
        {
            _cachedMonitors = monitors;
            _monitorsInitialized = true;
        }
        RebuildActiveProfiles();
    }

    private void RebuildActiveProfiles()
    {
        List<MonitorOption> snapshot;
        lock (_monitorsLock)
            snapshot = _cachedMonitors.ToList();

        _activeProfiles = snapshot
            .Select(m =>
            {
                var profile = _s.GetMonitorProfile(m.Id);
                return (m.Id, m.DisplayName, m.IsActive && m.IsSupported && profile.Enabled, BrightnessMapper.GetEffectiveCurve(profile.Curve));
            })
            .ToList();
    }

    private async Task RefreshActiveProfilesAsync(bool reloadMonitors)
    {
        if (reloadMonitors || !_monitorsInitialized)
        {
            var monitors = await Task.Run(BrightnessController.ListIndividualMonitors);
            if (_disposed) return;
            SetCachedMonitors(monitors);
            return;
        }

        RebuildActiveProfiles();
    }

    internal static string ShortenMonitorName(string name, int maxLength = 12)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string trimmed = name.Trim();
        if (trimmed.Length <= maxLength) return trimmed;
        return trimmed[..maxLength].TrimEnd() + "…";
    }

    private void RefreshMenuStrings()
    {
        _autoItem.Header = Strings.Settings_AutoAdjust;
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
        _tray.ToolTipText = OperatingSystem.IsWindows() && text.Length > 120 ? text[..120] : text;
    }

    private void SetBusyState(bool busy)
    {
        if (_isBusyIcon == busy) return;
        _isBusyIcon = busy;
        _busyItem.IsVisible = busy;
        UpdateTrayIcon();
    }

    private void UpdateTrayIcon()
    {
        bool gray = !_s.Enabled || _isBusyIcon;
        if (_isGrayIcon == gray) return;
        _isGrayIcon = gray;
        _tray.Icon = gray ? _iconBusy : _icon;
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
        _lightService.Measured -= OnLightMeasured;
        _lightService.Dispose();
        _tray.IsVisible = false;
        _tray.Dispose();
        _window?.ForceClose();
        _aboutWindow?.Close();
    }
}

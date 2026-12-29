using AmbientBrightness.Brightness;
using AmbientBrightness.Camera;
using AmbientBrightness.Configuration;
using AmbientBrightness.Platform;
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
    private readonly NativeMenu _applyNowMenu = new();
    private readonly NativeMenuItem _settingsItem;
    private readonly NativeMenuItem _aboutItem;
    private readonly NativeMenuItem _exitItem;
    private readonly AmbientLightService _lightService;
    private readonly DisplayChangeWatcher _displayWatcher = new();
    internal enum TrayIconState { Gold, Orange, Red, Gray }

    private readonly WindowIcon _icon = TrayIconFactory.Gold();
    private readonly WindowIcon _iconOrange = TrayIconFactory.Orange();
    private readonly WindowIcon _iconRed = TrayIconFactory.Red();
    private readonly WindowIcon _iconGray = TrayIconFactory.Gray();

    private int _lastCameraIndex;
    private string _lastCameraName = "";
    private bool _lastEnabled;
    private double _lastInterval;
    private double _lastSmoothing;
    private int _lastHysteresis;
    private readonly object _monitorsLock = new();
    private List<MonitorOption> _cachedMonitors = new();
    private bool _monitorsInitialized;
    private List<(string Id, string DisplayName, bool Enabled, List<CurvePoint> Curve)> _activeProfiles = new();
    private readonly Dictionary<string, int> _lastAppliedByMonitor = new(StringComparer.Ordinal);
    private double? _smoothed;
    private int _lastAppliedSummary = -1;
    internal const int BusyFailureThreshold = 2;
    private int _consecutiveCameraFailures;
    private bool _isBusyIcon;
    private TrayIconState _iconState;
    private bool _manualApplying;
    private bool _disposed;
    private bool _exiting;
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
            if (!_s.Enabled)
            {
                _consecutiveCameraFailures = 0;
                SetBusyState(false);
            }
            UpdateTrayIcon();
            _lightService?.Wake();
        };

        _busyItem = new NativeMenuItem(Strings.Tray_CameraBusyDetails) { IsVisible = false, Icon = TrayIconFactory.RedBitmap() };
        _busyItem.Click += async (_, _) => await ShowCameraUnavailableDialogAsync();

        _applyNowItem = new NativeMenuItem(Strings.Tray_ApplyNow)
        {
            Menu = _applyNowMenu,
        };
        RebuildApplyNowMenu();

        _settingsItem = new NativeMenuItem(Strings.Tray_Settings);
        _settingsItem.Click += (_, _) => ShowSettings();

        _aboutItem = new NativeMenuItem(Strings.Tray_About);
        _aboutItem.Click += (_, _) => ShowAbout();

        _exitItem = new NativeMenuItem(Strings.Tray_Exit);
        _exitItem.Click += async (_, _) => await ExitAsync();

        var menu = new NativeMenu();
        menu.Add(_busyItem);
        menu.Add(_autoItem);
        menu.Add(_applyNowItem);
        menu.Add(_settingsItem);
        menu.Add(_aboutItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_exitItem);

        _iconState = _s.Enabled ? TrayIconState.Gold : TrayIconState.Gray;
        _tray = new TrayIcon
        {
            Icon = _iconState == TrayIconState.Gray ? _iconGray : _icon,
            ToolTipText = Strings.Tray_Starting,
            Menu = menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => ShowSettings();
        if (Avalonia.Application.Current is { } app)
            TrayIcon.SetIcons(app, new TrayIcons { _tray });

        _lastCameraIndex = _s.CameraIndex;
        _lastCameraName = _s.CameraName;
        _lastEnabled = _s.Enabled;
        _lastInterval = _s.IntervalSeconds;
        _lastSmoothing = _s.Smoothing;
        _lastHysteresis = _s.Hysteresis;

        _lightService = new AmbientLightService(_s, () => _s.Enabled);
        _lightService.Measured += OnLightMeasured;
        _lightService.Start();

        _ = RefreshActiveProfilesAsync(reloadMonitors: true);

        _displayWatcher.DisplaysChanged += OnDisplaysChanged;
        _displayWatcher.Start();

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

    internal static bool ShouldMarkBusy(bool hasReading, ref int consecutiveFailures, int threshold = BusyFailureThreshold)
    {
        if (hasReading)
        {
            consecutiveFailures = 0;
            return false;
        }
        consecutiveFailures++;
        return consecutiveFailures >= threshold;
    }

    private void OnLightMeasured(double? raw)
    {
        if (!_s.Enabled)
        {
            _consecutiveCameraFailures = 0;
            SetBusyState(false);
            return;
        }

        if (raw is null)
        {
            if (ShouldMarkBusy(hasReading: false, ref _consecutiveCameraFailures))
            {
                SetBusyState(true);
                SetTip(_lastAppliedSummary >= 0 ? Strings.Tray_CameraBusyTip(_lastAppliedSummary) : Strings.Tray_CameraUnavailable);
            }
            return;
        }

        ShouldMarkBusy(hasReading: true, ref _consecutiveCameraFailures);
        SetBusyState(false);
        if (_applying) return;
        _ = ApplyReadingAsync(raw.Value, force: false);
    }

    private async Task ApplyNowAsync(string? targetMonitorId = null)
    {
        if (_manualApplying) return;
        _manualApplying = true;
        UpdateTrayIcon();
        try
        {
            double? raw = await _lightService.MeasureNowAsync();
            if (raw is null)
            {
                _consecutiveCameraFailures = BusyFailureThreshold;
                SetBusyState(true);
                SetTip(_lastAppliedSummary >= 0 ? Strings.Tray_CameraBusyTip(_lastAppliedSummary) : Strings.Tray_CameraUnavailable);
                return;
            }

            _consecutiveCameraFailures = 0;
            SetBusyState(false);
            await ApplyReadingAsync(raw.Value, force: true, targetMonitorId);
        }
        finally
        {
            _manualApplying = false;
            UpdateTrayIcon();
        }
    }

    private async Task ApplyReadingAsync(double raw, bool force, string? targetMonitorId = null)
    {
        if (_disposed || CameraLightSensor.PreviewActive || BrightnessController.BenchmarkActive) return;
        _applying = true;
        _lightService.PauseReading = true;
        try
        {
            double w = Math.Clamp(_s.Smoothing, 0.05, 1.0);
            _smoothed = _smoothed is null ? raw : _smoothed * (1 - w) + raw * w;

            int hysteresis = Math.Clamp(_s.Hysteresis, 0, 20);
            if (!_monitorsInitialized)
                await RefreshActiveProfilesAsync(reloadMonitors: true);

            var targetProfiles = targetMonitorId is null
                ? _activeProfiles.Where(p => p.Enabled).ToList()
                : _activeProfiles.Where(p => string.Equals(p.Id, targetMonitorId, StringComparison.Ordinal)).ToList();
            if (targetProfiles.Count == 0)
            {
                SetTip(Strings.Tray_StatusTip(_smoothed.Value, _lastAppliedSummary >= 0 ? _lastAppliedSummary : 0));
                return;
            }

            var appliedEntries = new List<(string DisplayName, int? Percent)>(targetProfiles.Count);
            foreach (var (id, displayName, _, curve) in targetProfiles)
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
            _lightService.NotifyApplyFinished();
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
                if (!_s.Enabled)
                {
                    _consecutiveCameraFailures = 0;
                    SetBusyState(false);
                }
                UpdateTrayIcon();
                RefreshMenuStrings();
                var prevProfiles = _activeProfiles;
                if (reloadWindow)
                    _ = RefreshActiveProfilesAsync(reloadMonitors: true);
                else
                    RebuildActiveProfiles();
                bool cameraChanged = _lastCameraIndex != _s.CameraIndex || !string.Equals(_lastCameraName, _s.CameraName, StringComparison.OrdinalIgnoreCase);
                bool profilesChanged = !ProfilesEqual(prevProfiles, _activeProfiles);
                bool controlChanged = _lastEnabled != _s.Enabled
                                      || Math.Abs(_lastInterval - _s.IntervalSeconds) > 0.001
                                      || Math.Abs(_lastSmoothing - _s.Smoothing) > 0.001
                                      || _lastHysteresis != _s.Hysteresis;
                if (cameraChanged)
                {
                    _lastCameraIndex = _s.CameraIndex;
                    _lastCameraName = _s.CameraName;
                    _consecutiveCameraFailures = 0;
                    CameraLightSensor.ClearDebugInfo();
                }
                _lastEnabled = _s.Enabled;
                _lastInterval = _s.IntervalSeconds;
                _lastSmoothing = _s.Smoothing;
                _lastHysteresis = _s.Hysteresis;

                if (cameraChanged || profilesChanged || controlChanged)
                {
                    _smoothed = null;
                    _lastAppliedByMonitor.Clear();
                    _lastAppliedSummary = -1;
                    _lightService.NotifySettingsChanged(cameraChanged);
                }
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
        RebuildApplyNowMenu();
    }

    private void RebuildApplyNowMenu()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RebuildApplyNowMenu);
            return;
        }

        _applyNowMenu.Items.Clear();
        var allItem = new NativeMenuItem(Strings.Monitor_All);
        allItem.Click += (_, _) => _ = ApplyNowAsync(null);
        _applyNowMenu.Add(allItem);

        List<MonitorOption> available;
        lock (_monitorsLock)
            available = _cachedMonitors.Where(m => m.IsActive && m.IsSupported).ToList();

        if (available.Count > 0)
        {
            _applyNowMenu.Add(new NativeMenuItemSeparator());
            foreach (var mon in available)
            {
                string id = mon.Id;
                var item = new NativeMenuItem(mon.DisplayName);
                item.Click += (_, _) => _ = ApplyNowAsync(id);
                _applyNowMenu.Add(item);
            }
        }
    }

    private void OnDisplaysChanged()
    {
        if (_disposed || BrightnessController.BenchmarkActive) return;
        Dispatcher.UIThread.Post(async () =>
        {
            if (_disposed || BrightnessController.BenchmarkActive) return;
            if (_window is { IsVisible: true } win && win.TryRefreshMonitors())
                return;
            await RefreshActiveProfilesAsync(reloadMonitors: true);
        });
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

    private static bool ProfilesEqual(
        List<(string Id, string DisplayName, bool Enabled, List<CurvePoint> Curve)> a,
        List<(string Id, string DisplayName, bool Enabled, List<CurvePoint> Curve)> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Id != b[i].Id || a[i].Enabled != b[i].Enabled || !a[i].Curve.SequenceEqual(b[i].Curve))
                return false;
        }
        return true;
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
        RebuildApplyNowMenu();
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

    internal static TrayIconState SelectIconState(bool enabled, bool manualApplying, bool busy) =>
        manualApplying
            ? TrayIconState.Orange
            : (!enabled ? TrayIconState.Gray : (busy ? TrayIconState.Red : TrayIconState.Gold));

    private void UpdateTrayIcon()
    {
        TrayIconState next = SelectIconState(_s.Enabled, _manualApplying, _isBusyIcon);
        if (_iconState == next) return;
        _iconState = next;
        _tray.Icon = next switch
        {
            TrayIconState.Orange => _iconOrange,
            TrayIconState.Red => _iconRed,
            TrayIconState.Gray => _iconGray,
            _ => _icon,
        };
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

        CameraPlatform.TryOpenSystemSettings(_s.CameraIndex);
    }

    private async Task ExitAsync()
    {
        if (_exiting || _disposed) return;
        _exiting = true;
        _tray.IsVisible = false;
        _lightService.Measured -= OnLightMeasured;
        await _lightService.StopAsync();
        Dispose();
        _desktop.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _displayWatcher.DisplaysChanged -= OnDisplaysChanged;
        _displayWatcher.Dispose();
        _lightService.Measured -= OnLightMeasured;
        _lightService.Dispose();
        _tray.IsVisible = false;
        _tray.Dispose();
        _window?.ForceClose();
        _aboutWindow?.Close();
    }
}

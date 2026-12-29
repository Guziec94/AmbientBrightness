using AmbientBrightness.Brightness;
using AmbientBrightness.Camera;
using AmbientBrightness.Configuration;
using AmbientBrightness.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AmbientBrightness.UI;

public sealed class SettingsWindow : Window
{
    private sealed record ThemeOption(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class MonitorTabState
    {
        public required string Id { get; init; }
        public required string DisplayName { get; init; }
        public required bool IsDisplayActive { get; init; }
        public required bool IsSupported { get; init; }
        public required CheckBox EnabledCheckBox { get; init; }
        public required CurveEditorControl Curve { get; init; }
    }

    private static readonly ThemeOption[] LanguageOptions =
    {
        new("pl", "Polski"),
        new("en", "English"),
    };

    private readonly AppSettings _s;
    private readonly AmbientLightService _lightService;
    private readonly Action<bool> _onChanged;

    private readonly CheckBox _chkAuto = new() { Content = Strings.Settings_AutoAdjust };
    private readonly CheckBox _chkStartup = new() { Content = Strings.Settings_StartWithSystem };
    private readonly Slider _sldInterval = new()
    {
        Minimum = 0,
        Maximum = UiHelpers.IntervalSteps.Length - 1,
        TickFrequency = 1,
        IsSnapToTickEnabled = true,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly TextBlock _lblIntervalValue = new()
    {
        MinWidth = 64,
        TextAlignment = TextAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0),
    };
    private readonly Button _btnBenchmark = new()
    {
        Content = new PathIcon
        {
            Width = 16,
            Height = 16,
            Data = Geometry.Parse("M13,2L3,14H12L11,22L21,10H12L13,2Z"),
        },
        Width = 34,
        Height = 32,
        Padding = new Thickness(0),
        Margin = new Thickness(6, 0, 0, 0),
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    private readonly NumericUpDown _numSmoothing = new() { Minimum = 0.05m, Maximum = 1.0m, Increment = 0.05m, FormatString = "0.00", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly NumericUpDown _numHysteresis = new() { Minimum = 0, Maximum = 20, Increment = 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _cmbCamera = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _btnCameraSettings = new()
    {
        Content = new PathIcon
        {
            Width = 16,
            Height = 16,
            Data = Geometry.Parse("M19.14,12.94c0.04-0.3,0.06-0.61,0.06-0.94c0-0.32-0.02-0.64-0.07-0.94l2.03-1.58c0.18-0.14,0.23-0.41,0.12-0.61l-1.92-3.32c-0.12-0.22-0.37-0.29-0.59-0.22l-2.39,0.96c-0.5-0.38-1.03-0.7-1.62-0.94L14.4,2.81c-0.04-0.24-0.24-0.41-0.48-0.41h-3.84c-0.24,0-0.43,0.17-0.47,0.41L9.25,5.35C8.66,5.59,8.12,5.92,7.63,6.29L5.24,5.33c-0.22-0.08-0.47,0-0.59,0.22L2.74,8.87C2.62,9.08,2.66,9.34,2.86,9.48l2.03,1.58C4.84,11.36,4.8,11.69,4.8,12s0.02,0.64,0.07,0.94l-2.03,1.58c-0.18,0.14-0.23,0.41-0.12,0.61l1.92,3.32c0.12,0.22,0.37,0.29,0.59,0.22l2.39-0.96c0.5,0.38,1.03,0.7,1.62,0.94l0.36,2.54c0.05,0.24,0.24,0.41,0.48,0.41h3.84c0.24,0,0.44-0.17,0.47-0.41l0.36-2.54c0.59-0.24,1.13-0.56,1.62-0.94l2.39,0.96c0.22,0.08,0.47,0,0.59-0.22l1.92-3.32c0.12-0.22,0.07-0.47-0.12-0.61L19.14,12.94z M12,15.6c-1.98,0-3.6-1.62-3.6-3.6s1.62-3.6,3.6-3.6s3.6,1.62,3.6,3.6S13.98,15.6,12,15.6z"),
        },
        Width = 34,
        Height = 32,
        Padding = new Thickness(0),
        Margin = new Thickness(6, 0, 0, 0),
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    private static readonly Geometry EyeIconData = Geometry.Parse("M12,9A3,3 0 0,0 9,12A3,3 0 0,0 12,15A3,3 0 0,0 15,12A3,3 0 0,0 12,9M12,17A5,5 0 0,1 7,12A5,5 0 0,1 12,7A5,5 0 0,1 17,12A5,5 0 0,1 12,17M12,4.5C7,4.5 2.73,7.61 1,12C2.73,16.39 7,19.5 12,19.5C17,19.5 21.27,16.39 23,12C21.27,7.61 17,4.5 12,4.5Z");
    private static readonly Geometry EyeOffIconData = Geometry.Parse("M11.83,9L15,12.16C15,12.11 15,12.05 15,12A3,3 0 0,0 12,9C11.94,9 11.89,9 11.83,9M7.53,9.8L9.08,11.35C9.03,11.56 9,11.77 9,12A3,3 0 0,0 12,15C12.22,15 12.44,14.97 12.65,14.92L14.2,16.47C13.53,16.8 12.79,17 12,17A5,5 0 0,1 7,12C7,11.21 7.2,10.47 7.53,9.8M2,4.27L4.28,6.55L4.73,7C3.08,8.3 1.78,10 1,12C2.73,16.39 7,19.5 12,19.5C13.55,19.5 15.03,19.2 16.38,18.66L16.81,19.08L19.73,22L21,20.73L3.27,3M12,7A5,5 0 0,1 17,12C17,12.64 16.87,13.26 16.64,13.82L19.57,16.75C21.07,15.5 22.27,13.86 23,12C21.27,7.61 17,4.5 12,4.5C10.6,4.5 9.26,4.75 8,5.2L10.17,7.35C10.74,7.13 11.35,7 12,7Z");

    private readonly ToggleButton _btnShowUnsupported = new()
    {
        Content = new PathIcon
        {
            Width = 14,
            Height = 14,
            Data = EyeOffIconData,
        },
        Width = 30,
        Height = 26,
        Padding = new Thickness(0),
        Margin = new Thickness(0, 0, 6, 0),
        IsChecked = false,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    private readonly Button _btnRefreshMonitors = new()
    {
        Content = new PathIcon
        {
            Width = 14,
            Height = 14,
            Data = Geometry.Parse("M17.65,6.35C16.2,4.9 14.21,4 12,4A8,8 0 0,0 4,12A8,8 0 0,0 12,20C15.73,20 18.84,17.45 19.73,14H17.65C16.83,16.33 14.61,18 12,18A6,6 0 0,1 6,12A6,6 0 0,1 12,6C13.66,6 15.14,6.69 16.22,7.78L13,11H20V4L17.65,6.35Z"),
        },
        Width = 30,
        Height = 26,
        Padding = new Thickness(0),
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    private readonly TabControl _tabsMonitors = new();
    private readonly List<MonitorTabState> _monitorTabs = new();
    private List<MonitorOption> _lastMonitors = new();
    private int _monitorLoadGen;
    private bool _refreshingMonitors;
    private readonly TextBlock _lblNoMonitors = new() { Text = Strings.Settings_NoMonitors, Opacity = 0.75, IsVisible = false };
    private readonly ComboBox _cmbTheme = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _cmbLanguage = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = LanguageOptions };
    private readonly TextBlock _lblReading = new() { Text = Strings.Settings_ReadingEmpty };
    private readonly CheckBox _chkDebug = new() { Content = Strings.Settings_Debug, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _lblDebug = new() { IsVisible = false, Opacity = 0.72, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _btnFixI2cPermissions = new()
    {
        Content = Strings.LinuxI2c_FixButton,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(12, 6),
        IsVisible = OperatingSystem.IsLinux(),
    };
    private readonly Button _btnReset = new()
    {
        Content = Strings.Settings_Reset,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(12, 6),
    };
    private readonly Button _btnAbout = new()
    {
        Content = Strings.Settings_AboutTooltip,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(12, 6),
    };

    private double? _lastMeasured;
    private bool _loading = true;
    private CancellationTokenSource? _benchmarkCts;
    private static readonly IBrush CameraLedOnBrush = new SolidColorBrush(Color.FromRgb(34, 197, 94));
    private static readonly IBrush CameraLedOffBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
    private readonly Ellipse _cameraLed = new()
    {
        Width = 9,
        Height = 9,
        Fill = CameraLedOffBrush,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private bool? _lastCameraActive;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _hasPendingSave;

    internal event Action<List<MonitorOption>>? MonitorsLoaded;

    public SettingsWindow(AppSettings s, AmbientLightService lightService, Action<bool> onChanged, WindowIcon? icon)
    {
        _s = s;
        _lightService = lightService;
        _onChanged = onChanged;

        Title = Strings.Settings_Title;
        Icon = icon;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new Grid
        {
            Margin = new Thickness(16),
            ColumnDefinitions = new ColumnDefinitions("430,14,560"),
        };

        var leftColumn = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Top };
        var rightColumn = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        // Grupa 1: Wygląd i język
        var appearanceBody = new StackPanel { Spacing = 8 };
        appearanceBody.Children.Add(new TextBlock
        {
            Text = Strings.Settings_GroupAppearance,
            FontWeight = FontWeight.SemiBold,
        });

        var appearanceGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
        };
        UiHelpers.AddRow(appearanceGrid, 0, Strings.Settings_Language, _cmbLanguage, bottomMargin: 8);
        UiHelpers.AddRow(appearanceGrid, 1, Strings.Settings_Theme, _cmbTheme, bottomMargin: 0);
        appearanceBody.Children.Add(appearanceGrid);
        appearanceBody.Children.Add(_chkStartup);
        leftColumn.Children.Add(UiHelpers.MakeGroup(appearanceBody));

        // Grupa 2: Regulacja jasności
        var brightnessBody = new StackPanel { Spacing = 8 };
        brightnessBody.Children.Add(new TextBlock
        {
            Text = Strings.Settings_GroupBrightness,
            FontWeight = FontWeight.SemiBold,
        });
        brightnessBody.Children.Add(_chkAuto);

        var brightnessGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
        };
        ToolTip.SetTip(_btnBenchmark, Strings.Settings_BenchmarkTooltip);
        var intervalRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        intervalRow.Children.Add(_sldInterval);
        Grid.SetColumn(_lblIntervalValue, 1);
        intervalRow.Children.Add(_lblIntervalValue);
        Grid.SetColumn(_btnBenchmark, 2);
        intervalRow.Children.Add(_btnBenchmark);
        UiHelpers.AddRow(brightnessGrid, 0, Strings.Settings_Interval, intervalRow, bottomMargin: 8, tooltip: Strings.Settings_IntervalTooltip);
        UiHelpers.AddRow(brightnessGrid, 1, Strings.Settings_Smoothing, _numSmoothing, bottomMargin: 8, tooltip: Strings.Settings_SmoothingTooltip);
        UiHelpers.AddRow(brightnessGrid, 2, Strings.Settings_Hysteresis, _numHysteresis, bottomMargin: 8, tooltip: Strings.Settings_HysteresisTooltip);

        var camLabel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        camLabel.Children.Add(new TextBlock { Text = Strings.Settings_Camera, VerticalAlignment = VerticalAlignment.Center });
        camLabel.Children.Add(_cameraLed);
        Grid.SetRow(camLabel, 3);
        Grid.SetColumn(camLabel, 0);
        brightnessGrid.Children.Add(camLabel);

        var camRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        camRow.Children.Add(_cmbCamera);
        Grid.SetColumn(_btnCameraSettings, 1);
        camRow.Children.Add(_btnCameraSettings);
        Grid.SetRow(camRow, 3);
        Grid.SetColumn(camRow, 1);
        brightnessGrid.Children.Add(camRow);
        brightnessBody.Children.Add(brightnessGrid);
        leftColumn.Children.Add(UiHelpers.MakeGroup(brightnessBody));
        UpdateFixI2cButtonState();
        leftColumn.Children.Add(_btnFixI2cPermissions);
        var footerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        footerRow.Children.Add(_btnReset);
        Grid.SetColumn(_btnAbout, 2);
        footerRow.Children.Add(_btnAbout);
        leftColumn.Children.Add(footerRow);

        // Kolumna 2: Krzywe monitorów + odczyt bieżących warunków
        ToolTip.SetTip(_btnShowUnsupported, Strings.Settings_ShowUnsupportedTooltip);
        _btnShowUnsupported.IsCheckedChanged += (_, _) =>
        {
            if (_btnShowUnsupported.Content is PathIcon icon)
                icon.Data = _btnShowUnsupported.IsChecked == true ? EyeIconData : EyeOffIconData;
            ApplyMonitorTabsFromCache();
        };
        ToolTip.SetTip(_btnRefreshMonitors, Strings.Settings_RefreshMonitorsTooltip);
        _btnRefreshMonitors.Click += async (_, _) => await LoadMonitorsAsync();
        var monitorsHeaderRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            Margin = new Thickness(0, 0, 0, 4),
        };
        monitorsHeaderRow.Children.Add(new TextBlock
        {
            Text = Strings.Settings_MonitorsHeader,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(_btnShowUnsupported, 1);
        monitorsHeaderRow.Children.Add(_btnShowUnsupported);
        Grid.SetColumn(_btnRefreshMonitors, 2);
        monitorsHeaderRow.Children.Add(_btnRefreshMonitors);
        Grid.SetRow(monitorsHeaderRow, 0);
        rightColumn.Children.Add(monitorsHeaderRow);

        _tabsMonitors.Padding = new Thickness(0);
        _tabsMonitors.HorizontalAlignment = HorizontalAlignment.Stretch;
        _tabsMonitors.VerticalAlignment = VerticalAlignment.Stretch;
        _tabsMonitors.SelectionChanged += (_, _) =>
        {
            SyncSelectedTabLuma();
            UpdateReadingLabel();
        };
        Grid.SetRow(_tabsMonitors, 1);
        Grid.SetRow(_lblNoMonitors, 1);
        rightColumn.Children.Add(_tabsMonitors);
        rightColumn.Children.Add(_lblNoMonitors);

        var measureGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,12,*"),
        };
        var measureLeft = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
        measureLeft.Children.Add(new TextBlock
        {
            Text = Strings.Settings_MeasureHeader.TrimEnd(':'),
            FontWeight = FontWeight.SemiBold,
        });
        measureLeft.Children.Add(_lblReading);
        measureLeft.Children.Add(_chkDebug);
        Grid.SetColumn(measureLeft, 0);
        measureGrid.Children.Add(measureLeft);

        _lblDebug.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_lblDebug, 2);
        measureGrid.Children.Add(_lblDebug);
        var measureGroup = UiHelpers.MakeGroup(measureGrid);
        measureGroup.Margin = new Thickness(0, 10, 0, 0);
        Grid.SetRow(measureGroup, 2);
        rightColumn.Children.Add(measureGroup);

        Grid.SetColumn(leftColumn, 0);
        Grid.SetColumn(rightColumn, 2);
        root.Children.Add(leftColumn);
        root.Children.Add(rightColumn);

        Content = root;

        _chkAuto.IsChecked = _s.Enabled;
        _chkStartup.IsChecked = Autostart.IsEnabled;
        int intervalIdx = UiHelpers.FindNearestIntervalIndex(_s.IntervalSeconds);
        _sldInterval.Value = intervalIdx;
        _lblIntervalValue.Text = UiHelpers.FormatInterval(UiHelpers.IntervalSteps[intervalIdx]);
        _numSmoothing.Value = (decimal)Math.Clamp(_s.Smoothing, 0.05, 1.0);
        _numHysteresis.Value = Math.Clamp(_s.Hysteresis, 0, 20);
        LoadDevices();
        var themeOptions = new[]
        {
            new ThemeOption("system", Strings.Settings_ThemeSystem),
            new ThemeOption("light", Strings.Settings_ThemeLight),
            new ThemeOption("dark", Strings.Settings_ThemeDark),
        };
        _cmbTheme.ItemsSource = themeOptions;
        int themeIdx = Array.FindIndex(themeOptions, t => string.Equals(t.Id, _s.Theme, StringComparison.OrdinalIgnoreCase));
        _cmbTheme.SelectedIndex = themeIdx >= 0 ? themeIdx : 0;
        int langIdx = Array.FindIndex(LanguageOptions, l => string.Equals(l.Id, _s.Language, StringComparison.OrdinalIgnoreCase));
        _cmbLanguage.SelectedIndex = langIdx >= 0 ? langIdx : 0;
        _loading = false;

        _chkAuto.IsCheckedChanged += (_, _) => SaveAndNotify();
        _chkStartup.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            try { Autostart.Set(_chkStartup.IsChecked == true); } catch { /* brak dostępu do rejestru */ }
        };
        _saveTimer.Tick += (_, _) => FlushPendingSave();

        _sldInterval.ValueChanged += (_, _) =>
        {
            _lblIntervalValue.Text = UiHelpers.FormatInterval(SelectedIntervalSeconds());
            ScheduleSaveAndNotify();
        };
        _numSmoothing.ValueChanged += (_, _) => SaveAndNotify();
        _numHysteresis.ValueChanged += (_, _) => SaveAndNotify();
        _cmbCamera.SelectionChanged += (_, _) => SaveAndNotify();
        _cmbTheme.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if (_cmbTheme.SelectedItem is ThemeOption opt)
                App.ApplyTheme(opt.Id);
            SaveAndNotify();
        };
        _cmbLanguage.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if (_cmbLanguage.SelectedItem is ThemeOption opt)
            {
                Strings.SetLanguage(opt.Id);
                SaveAndNotify(reloadWindow: true);
            }
        };

        _chkDebug.IsCheckedChanged += (_, _) => ToggleDebug();
        _btnBenchmark.Click += async (_, _) => await RunBenchmarkAsync();
        _btnCameraSettings.Click += async (_, _) => await OpenCameraSettingsAsync();
        _btnFixI2cPermissions.Click += async (_, _) => await FixI2cPermissionsAsync();
        _btnReset.Click += async (_, _) => await ResetSettingsAsync();
        _btnAbout.Click += async (_, _) =>
        {
            var about = new AboutWindow(Icon);
            await about.ShowDialog(this);
        };

        _lightService.Measured += OnLightMeasured;
        if (_lightService.LastValue is { } initial)
            OnLightMeasured(initial);

        UpdateCameraLed(CameraLightSensor.IsActive);
        CameraLightSensor.ActiveChanged += OnCameraActiveChanged;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        Closed += (_, _) =>
        {
            _benchmarkCts?.Cancel();
            FlushPendingSave();
            _saveTimer.Stop();
            CameraLightSensor.ActiveChanged -= OnCameraActiveChanged;
            _lightService.Measured -= OnLightMeasured;
            CameraLightSensor.CaptureDebug = false;
        };
        Opened += async (_, _) =>
        {
            await Task.WhenAll(LoadCamerasAsync(), LoadMonitorsAsync());
        };
    }

    private async Task ResetSettingsAsync()
    {
        bool confirmed = await DialogWindow.ConfirmAsync(
            this,
            Strings.Settings_ResetTitle,
            Strings.Settings_ResetConfirm,
            Icon);
        if (!confirmed || !IsVisible) return;

        _saveTimer.Stop();
        _hasPendingSave = false;
        _loading = true;
        _s.ResetToDefaults();
        _s.Save();
        try { Autostart.Set(false); } catch { /* brak dostępu do rejestru / autostartu */ }
        Strings.SetLanguage(_s.Language);
        App.ApplyTheme(_s.Theme);
        _onChanged(true);
    }

    private void OnCameraActiveChanged(bool active) =>
        Dispatcher.UIThread.Post(() => UpdateCameraLed(active));

    private void UpdateCameraLed(bool active)
    {
        if (_lastCameraActive == active) return;
        _lastCameraActive = active;
        _cameraLed.Fill = active ? CameraLedOnBrush : CameraLedOffBrush;
        ToolTip.SetTip(_cameraLed, active ? Strings.Settings_CameraActive : Strings.Settings_CameraInactive);
    }

    private void LoadDevices()
    {
        _cmbCamera.IsEnabled = false;
        _btnCameraSettings.IsEnabled = false;

        _monitorTabs.Clear();
        _tabsMonitors.Items.Clear();
        _tabsMonitors.IsVisible = true;
        _lblNoMonitors.IsVisible = false;
        _btnBenchmark.IsEnabled = false;
    }

    private async Task LoadCamerasAsync()
    {
        var cameras = await Task.Run(CameraPlatform.ListCameras);
        if (!IsVisible) return;

        bool prevLoading = _loading;
        _loading = true;
        try
        {
            if (cameras.Count == 0)
            {
                _cmbCamera.ItemsSource = new[] { Strings.Settings_NoCameras };
                _cmbCamera.SelectedIndex = 0;
                _cmbCamera.IsEnabled = false;
                _btnCameraSettings.IsEnabled = false;
            }
            else
            {
                _cmbCamera.ItemsSource = cameras;
                int camIdx = !string.IsNullOrWhiteSpace(_s.CameraName)
                    ? cameras.FindIndex(c => string.Equals(c.Name, _s.CameraName, StringComparison.OrdinalIgnoreCase))
                    : -1;
                if (camIdx < 0) camIdx = cameras.FindIndex(c => c.Index == _s.CameraIndex);
                _cmbCamera.SelectedIndex = camIdx >= 0 ? camIdx : 0;
                _cmbCamera.IsEnabled = true;
                _btnCameraSettings.IsEnabled = true;
            }
        }
        finally
        {
            _loading = prevLoading;
        }
    }

    internal bool TryRefreshMonitors()
    {
        if (!IsVisible || _refreshingMonitors || _benchmarkCts != null || BrightnessController.BenchmarkActive)
            return false;
        _ = LoadMonitorsAsync();
        return true;
    }

    private async Task LoadMonitorsAsync()
    {
        FlushPendingSave();
        int gen = ++_monitorLoadGen;
        _refreshingMonitors = true;
        _btnRefreshMonitors.IsEnabled = false;
        _btnBenchmark.IsEnabled = false;
        try
        {
            var monitors = await Task.Run(BrightnessController.ListIndividualMonitors);
            if (!IsVisible || gen != _monitorLoadGen) return;

            _lastMonitors = monitors;
            ApplyMonitorTabsFromCache();

            MonitorsLoaded?.Invoke(monitors);
        }
        finally
        {
            if (gen == _monitorLoadGen)
                _refreshingMonitors = false;
            if (IsVisible && gen == _monitorLoadGen)
                _btnRefreshMonitors.IsEnabled = true;
        }
    }

    private void ApplyMonitorTabsFromCache()
    {
        bool showUnsupported = _btnShowUnsupported.IsChecked == true;
        var visibleMonitors = showUnsupported
            ? _lastMonitors
            : _lastMonitors.Where(m => m.IsSupported).ToList();

        string? prevSelectedId = _tabsMonitors.SelectedIndex >= 0 && _tabsMonitors.SelectedIndex < _monitorTabs.Count
            ? _monitorTabs[_tabsMonitors.SelectedIndex].Id
            : null;

        bool prevLoading = _loading;
        _loading = true;
        try
        {
            PopulateMonitorTabs(visibleMonitors, prevSelectedId);
        }
        finally
        {
            _loading = prevLoading;
        }

        if (_lastMeasured is not null)
        {
            SyncSelectedTabLuma();
            UpdateReadingLabel();
        }
    }

    private void PopulateMonitorTabs(List<MonitorOption> monitors, string? preferredId = null)
    {
        _monitorTabs.Clear();
        _tabsMonitors.Items.Clear();

        if (monitors.Count == 0)
        {
            _tabsMonitors.IsVisible = false;
            _lblNoMonitors.IsVisible = true;
            _btnBenchmark.IsEnabled = false;
            return;
        }

        _tabsMonitors.IsVisible = true;
        _lblNoMonitors.IsVisible = false;
        _btnBenchmark.IsEnabled = monitors.Any(m => m.IsActive && m.IsSupported);

        foreach (var mon in monitors)
        {
            var profile = _s.GetMonitorProfile(mon.Id);
            bool controllable = mon.IsSupported && mon.IsActive;
            var curve = new CurveEditorControl();
            if (mon.IsSupported)
                curve.SetPoints(BrightnessMapper.GetEffectiveCurve(profile.Curve));

            var chk = new CheckBox
            {
                Content = Strings.Settings_MonitorEnabled,
                IsChecked = controllable && profile.Enabled,
                IsEnabled = controllable,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (!mon.IsSupported)
            {
                ToolTip.SetTip(chk, Strings.Settings_MonitorUnsupportedHint);
                ToolTip.SetShowOnDisabled(chk, true);
            }
            else if (!mon.IsActive)
            {
                ToolTip.SetTip(chk, Strings.Settings_MonitorDisabledHint);
                ToolTip.SetShowOnDisabled(chk, true);
            }

            Button MakePresetButton(string label, Func<List<CurvePoint>> factory)
            {
                var btn = new Button
                {
                    Content = label,
                    FontSize = 11,
                    Padding = new Thickness(7, 2),
                    MinHeight = 24,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTip.SetTip(btn, Strings.Settings_PresetsTooltip);
                btn.Click += (_, _) =>
                {
                    curve.SetPoints(factory());
                    curve.CurrentLuma = _lastMeasured;
                    UpdateReadingLabel();
                    ScheduleSaveAndNotify();
                };
                return btn;
            }

            Button? btnSoft = null, btnBalanced = null, btnBright = null;
            if (mon.IsSupported)
            {
                btnSoft = MakePresetButton(Strings.Settings_PresetSoft, BrightnessMapper.SoftPreset);
                btnBalanced = MakePresetButton(Strings.Settings_PresetBalanced, BrightnessMapper.BalancedPreset);
                btnBright = MakePresetButton(Strings.Settings_PresetBright, BrightnessMapper.BrightPreset);
            }

            var tabState = new MonitorTabState
            {
                Id = mon.Id,
                DisplayName = mon.DisplayName,
                IsDisplayActive = mon.IsActive,
                IsSupported = mon.IsSupported,
                EnabledCheckBox = chk,
                Curve = curve,
            };

            curve.CurveChanged += () =>
            {
                UpdateReadingLabel();
                ScheduleSaveAndNotify();
            };

            void ApplyEnabledVisual()
            {
                bool on = controllable && chk.IsChecked == true;
                curve.IsEnabled = on;
                curve.Opacity = on ? 1.0 : 0.45;
                if (btnSoft != null) btnSoft.IsEnabled = on;
                if (btnBalanced != null) btnBalanced.IsEnabled = on;
                if (btnBright != null) btnBright.IsEnabled = on;
            }
            chk.IsCheckedChanged += (_, _) =>
            {
                ApplyEnabledVisual();
                SaveAndNotify();
            };
            ApplyEnabledVisual();

            var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            if (mon.IsSupported && btnSoft != null && btnBalanced != null && btnBright != null)
            {
                var headerBar = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Margin = new Thickness(0, 0, 0, 6),
                };
                Grid.SetColumn(chk, 0);
                headerBar.Children.Add(chk);
                var presets = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                presets.Children.Add(btnSoft);
                presets.Children.Add(btnBalanced);
                presets.Children.Add(btnBright);
                Grid.SetColumn(presets, 1);
                headerBar.Children.Add(presets);
                Grid.SetRow(headerBar, 0);
                body.Children.Add(headerBar);

                ToolTip.SetTip(curve, Strings.Settings_CurveLabel);
                curve.HorizontalAlignment = HorizontalAlignment.Stretch;
                curve.VerticalAlignment = VerticalAlignment.Stretch;
                Grid.SetRow(curve, 1);
                body.Children.Add(curve);
            }
            else
            {
                chk.Margin = new Thickness(0, 0, 0, 6);
                Grid.SetRow(chk, 0);
                body.Children.Add(chk);

                var unsupportedText = new TextBlock
                {
                    Text = Strings.Settings_MonitorUnsupported,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0.78,
                    Margin = new Thickness(16),
                };
                Grid.SetRow(unsupportedText, 1);
                body.Children.Add(unsupportedText);
            }

            var framedBody = UiHelpers.MakeGroup(body);
            framedBody.Margin = new Thickness(0, 4, 0, 0);
            framedBody.HorizontalAlignment = HorizontalAlignment.Stretch;
            framedBody.VerticalAlignment = VerticalAlignment.Stretch;

            var headerText = new TextBlock
            {
                Text = mon.DisplayName,
                FontSize = 13,
                FontWeight = FontWeight.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 170,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(headerText, mon.DisplayName);

            _tabsMonitors.Items.Add(new TabItem
            {
                Header = headerText,
                Content = framedBody,
                FontSize = 13,
                MinHeight = 30,
                Padding = new Thickness(10, 4),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            });
            _monitorTabs.Add(tabState);
        }

        int preferredIdx = preferredId != null
            ? _monitorTabs.FindIndex(t => string.Equals(t.Id, preferredId, StringComparison.Ordinal))
            : -1;
        _tabsMonitors.SelectedIndex = preferredIdx >= 0 ? preferredIdx : 0;
    }

    private void UpdateReadingLabel()
    {
        if (_lastMeasured is not { } v) return;
        int idx = _tabsMonitors.SelectedIndex;
        var selectedTab = idx >= 0 && idx < _monitorTabs.Count ? _monitorTabs[idx] : null;
        var curve = selectedTab is { IsSupported: true }
            ? selectedTab.Curve
            : _monitorTabs.FirstOrDefault(t => t.IsSupported)?.Curve;
        if (curve == null) return;
        _lblReading.Text = Strings.Settings_ReadingValue(v, Math.Round(BrightnessMapper.EvaluateCurve(curve.Points, v)));
    }

    private void SyncSelectedTabLuma()
    {
        int idx = _tabsMonitors.SelectedIndex;
        if (idx >= 0 && idx < _monitorTabs.Count)
            _monitorTabs[idx].Curve.CurrentLuma = _lastMeasured;
    }

    private void OnLightMeasured(double? val)
    {
        if (!IsVisible && _lastMeasured is not null) return;

        _lastMeasured = val;
        if (IsVisible)
            SyncSelectedTabLuma();

        if (val is null)
        {
            _lblReading.Text = Strings.Settings_ReadingUnavailable;
            if (_chkDebug.IsChecked == true) UpdateDebugLabel();
            return;
        }

        UpdateReadingLabel();
        if (_chkDebug.IsChecked == true) UpdateDebugLabel();
    }

    private void ToggleDebug()
    {
        bool enabled = _chkDebug.IsChecked == true;
        CameraLightSensor.CaptureDebug = enabled;
        if (enabled) UpdateDebugLabel();
        _lblDebug.IsVisible = enabled;
    }

    private void UpdateFixI2cButtonState()
    {
        if (!OperatingSystem.IsLinux())
        {
            _btnFixI2cPermissions.IsVisible = false;
            return;
        }

        bool hasAccess = LinuxI2cPermissions.HasI2cAccess();
        _btnFixI2cPermissions.IsVisible = true;
        _btnFixI2cPermissions.IsEnabled = !hasAccess;
        ToolTip.SetTip(_btnFixI2cPermissions, hasAccess
            ? Strings.LinuxI2c_FixButtonTooltipOk
            : Strings.LinuxI2c_FixButtonTooltipMissing);
    }

    private async Task FixI2cPermissionsAsync()
    {
        bool confirmed = await DialogWindow.ConfirmAsync(
            this,
            Strings.LinuxI2c_Title,
            Strings.LinuxI2c_Prompt,
            Icon);
        if (!confirmed) return;

        _btnFixI2cPermissions.IsEnabled = false;
        bool ok = await Task.Run(LinuxI2cPermissions.TryGrantAccess);
        if (!IsVisible) return;
        await DialogWindow.ShowInfoAsync(
            this,
            Strings.LinuxI2c_Title,
            ok ? Strings.LinuxI2c_Success : Strings.LinuxI2c_Failed,
            Icon);
        if (!IsVisible) return;
        UpdateFixI2cButtonState();
    }

    private void UpdateDebugLabel()
    {
        _lblDebug.Text = CameraLightSensor.LastDebugInfo?.ToDisplayText()
                         ?? Strings.Settings_DebugNoData;
    }

    private async Task RunBenchmarkAsync()
    {
        var activeTabs = _monitorTabs.Where(t => t.IsDisplayActive && t.IsSupported).ToList();
        if (activeTabs.Count == 0 || BrightnessController.BenchmarkActive || _benchmarkCts != null)
            return;

        bool confirmed = await DialogWindow.ConfirmAsync(
            this,
            Strings.Settings_BenchmarkTitle,
            Strings.Settings_BenchmarkWarning,
            Icon);
        if (!confirmed || !IsVisible || BrightnessController.BenchmarkActive || _benchmarkCts != null)
            return;

        var tabs = _monitorTabs.Where(t => t.IsDisplayActive && t.IsSupported).ToList();
        if (tabs.Count == 0) return;
        var cts = new CancellationTokenSource();
        _benchmarkCts = cts;
        _btnBenchmark.IsEnabled = false;
        try
        {
            var results = new List<(string DisplayName, BrightnessBenchmarkResult Result)>(tabs.Count);
            foreach (var tab in tabs)
            {
                if (cts.IsCancellationRequested || !IsVisible) return;
                var res = await Task.Run(() => BrightnessController.RunBenchmark(tab.Id, cts.Token));
                if (cts.IsCancellationRequested || !IsVisible) return;
                results.Add((tab.DisplayName, res));
            }

            var successful = results.Where(r => r.Result.Success).ToList();
            if (successful.Count == 0)
            {
                await DialogWindow.ShowInfoAsync(this, Strings.Settings_BenchmarkTitle, Strings.Settings_BenchmarkFailed, Icon);
                return;
            }

            var slowest = successful.MaxBy(r => r.Result.MaxMs);
            string msg;
            if (results.Count == 1)
            {
                var res = slowest.Result;
                msg = Strings.Settings_BenchmarkResult(
                    slowest.DisplayName, res.AvgMs, res.MaxMs, res.VerifiedSteps, res.TotalSteps, res.RecommendedIntervalSeconds);
            }
            else
            {
                string lines = string.Join('\n', results.Select(r => r.Result.Success
                    ? Strings.Settings_BenchmarkLineOk(r.DisplayName, r.Result.AvgMs, r.Result.MaxMs, r.Result.VerifiedSteps, r.Result.TotalSteps)
                    : Strings.Settings_BenchmarkLineFailed(r.DisplayName)));
                msg = Strings.Settings_BenchmarkSummaryAll(lines, slowest.DisplayName, slowest.Result.RecommendedIntervalSeconds);
            }

            bool apply = await DialogWindow.ConfirmAsync(this, Strings.Settings_BenchmarkTitle, msg, Icon);
            if (apply && IsVisible)
                _sldInterval.Value = UiHelpers.FindNearestIntervalIndex(slowest.Result.RecommendedIntervalSeconds);
        }
        finally
        {
            if (ReferenceEquals(_benchmarkCts, cts))
                _benchmarkCts = null;
            cts.Dispose();
            if (IsVisible && _monitorTabs.Any(t => t.IsDisplayActive && t.IsSupported))
                _btnBenchmark.IsEnabled = true;
        }
    }

    private async Task OpenCameraSettingsAsync()
    {
        if (_cmbCamera.SelectedItem is not CameraDevice cam) return;

        CameraLightSensor.PreviewActive = true;
        try
        {
            var dlg = new CameraSettingsWindow(_s, cam, Icon, () => _ = Task.Run(CameraLightSensor.Release));
            await dlg.ShowDialog(this);
        }
        finally
        {
            CameraLightSensor.PreviewActive = false;
            _lightService.Wake();
        }
    }

    private double SelectedIntervalSeconds()
    {
        int idx = Math.Clamp((int)Math.Round(_sldInterval.Value), 0, UiHelpers.IntervalSteps.Length - 1);
        return UiHelpers.IntervalSteps[idx];
    }

    internal void SyncAutoAdjust(bool enabled)
    {
        bool prev = _loading;
        _loading = true;
        try { _chkAuto.IsChecked = enabled; }
        finally { _loading = prev; }
    }

    internal void ForceClose() => Close();

    private void ScheduleSaveAndNotify()
    {
        if (_loading) return;
        _hasPendingSave = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushPendingSave()
    {
        if (!_hasPendingSave) return;
        _hasPendingSave = false;
        _saveTimer.Stop();
        SaveAndNotify();
    }

    private void SaveAndNotify(bool reloadWindow = false)
    {
        if (_loading) return;
        _hasPendingSave = false;
        _saveTimer.Stop();

        _s.Enabled = _chkAuto.IsChecked == true;
        _s.IntervalSeconds = SelectedIntervalSeconds();
        _s.Smoothing = Math.Round((double)(_numSmoothing.Value ?? 0.5m), 2);
        _s.Hysteresis = (int)Math.Round(_numHysteresis.Value ?? 2);
        if (_cmbCamera.SelectedItem is CameraDevice cam)
        {
            _s.CameraIndex = cam.Index;
            _s.CameraName = cam.Name;
        }
        if (_cmbTheme.SelectedItem is ThemeOption theme)
            _s.Theme = theme.Id;
        if (_cmbLanguage.SelectedItem is ThemeOption lang)
            _s.Language = lang.Id;
        foreach (var tab in _monitorTabs)
        {
            if (!tab.IsSupported) continue;
            var pts = tab.Curve.Points.OrderBy(p => p.Luma).ToList();
            bool valid = pts.Count >= 2 && pts[^1].Luma - pts[0].Luma >= 5;
            if (valid)
            {
                // Nie nadpisuj zapisanego stanu Enabled dla chwilowo wyłączonego ekranu.
                bool savedEnabled = tab.IsDisplayActive
                    ? tab.EnabledCheckBox.IsChecked == true
                    : _s.GetMonitorProfile(tab.Id).Enabled;
                _s.MonitorProfiles[tab.Id] = new MonitorProfile
                {
                    Enabled = savedEnabled,
                    Curve = pts,
                };
            }
            else if (tab.IsDisplayActive && _s.MonitorProfiles.TryGetValue(tab.Id, out var existing))
            {
                existing.Enabled = tab.EnabledCheckBox.IsChecked == true;
            }
        }
        _s.Save();
        _onChanged(reloadWindow);
    }
}

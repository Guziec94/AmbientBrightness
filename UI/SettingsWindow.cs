using AmbientBrightness.Brightness;
using AmbientBrightness.Camera;
using AmbientBrightness.Configuration;
using AmbientBrightness.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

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
        public required CheckBox EnabledCheckBox { get; init; }
        public required CurveEditorControl Curve { get; init; }
    }

    private static readonly ThemeOption[] LanguageOptions =
    {
        new("pl", "Polski"),
        new("en", "English"),
    };

    private readonly AppSettings _s;
    private readonly Func<int, bool, Task<double?>> _measure;
    private readonly Action<bool> _onChanged;

    private readonly CheckBox _chkAuto = new() { Content = Strings.Settings_AutoAdjust };
    private readonly CheckBox _chkStartup = new() { Content = Strings.Settings_StartWithSystem };
    private readonly NumericUpDown _numInterval = new() { Minimum = 0, Maximum = 600, Increment = 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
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
    private readonly TabControl _tabsMonitors = new();
    private readonly List<MonitorTabState> _monitorTabs = new();
    private readonly TextBlock _lblNoMonitors = new() { Text = Strings.Settings_NoMonitors, Opacity = 0.75, IsVisible = false };
    private readonly ComboBox _cmbTheme = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _cmbLanguage = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = LanguageOptions };
    private readonly Button _btnMeasure = new() { Content = Strings.Settings_Measure, MinWidth = 76, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly CheckBox _chkContinuous = new() { Content = Strings.Settings_Continuous, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _lblReading = new() { Text = Strings.Settings_ReadingEmpty };
    private readonly CheckBox _chkDebug = new() { Content = Strings.Settings_Debug, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _lblDebug = new() { IsVisible = false, Opacity = 0.72, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _btnAbout = new() { Content = "?", Width = 28, Height = 28, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _btnToggleMeasure = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5) };
    private readonly StackPanel _measureContent = new() { Spacing = 8, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
    private bool _measureExpanded;

    private double? _lastMeasured;
    private CancellationTokenSource? _liveCts;
    private bool _loading = true;

    public SettingsWindow(AppSettings s, Func<int, bool, Task<double?>> measure, Action<bool> onChanged, WindowIcon? icon)
    {
        _s = s;
        _measure = measure;
        _onChanged = onChanged;

        Title = Strings.Settings_Title;
        Icon = icon;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new StackPanel { Margin = new Thickness(16), Spacing = 10, Width = 432 };

        // Grupa 1: Wygląd i język
        var appearanceBody = new StackPanel { Spacing = 8 };
        var appearanceHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        appearanceHeader.Children.Add(new TextBlock
        {
            Text = Strings.Settings_GroupAppearance,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        ToolTip.SetTip(_btnAbout, Strings.Settings_AboutTooltip);
        _btnAbout.Width = 26;
        _btnAbout.Height = 26;
        Grid.SetColumn(_btnAbout, 1);
        appearanceHeader.Children.Add(_btnAbout);
        appearanceBody.Children.Add(appearanceHeader);

        var appearanceGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
        };
        UiHelpers.AddRow(appearanceGrid, 0, Strings.Settings_Language, _cmbLanguage, bottomMargin: 8);
        UiHelpers.AddRow(appearanceGrid, 1, Strings.Settings_Theme, _cmbTheme, bottomMargin: 0);
        appearanceBody.Children.Add(appearanceGrid);
        appearanceBody.Children.Add(_chkStartup);
        root.Children.Add(UiHelpers.MakeGroup(appearanceBody));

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
        var intervalRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        intervalRow.Children.Add(_numInterval);
        Grid.SetColumn(_btnBenchmark, 1);
        intervalRow.Children.Add(_btnBenchmark);
        UiHelpers.AddRow(brightnessGrid, 0, Strings.Settings_Interval, intervalRow, bottomMargin: 8);
        UiHelpers.AddRow(brightnessGrid, 1, Strings.Settings_Smoothing, _numSmoothing, bottomMargin: 8, tooltip: Strings.Settings_SmoothingTooltip);
        UiHelpers.AddRow(brightnessGrid, 2, Strings.Settings_Hysteresis, _numHysteresis, bottomMargin: 8, tooltip: Strings.Settings_HysteresisTooltip);

        var camRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        camRow.Children.Add(_cmbCamera);
        Grid.SetColumn(_btnCameraSettings, 1);
        camRow.Children.Add(_btnCameraSettings);
        UiHelpers.AddRow(brightnessGrid, 3, Strings.Settings_Camera, camRow, bottomMargin: 0);
        brightnessBody.Children.Add(brightnessGrid);

        _tabsMonitors.Margin = new Thickness(0, 6, 0, 0);
        _tabsMonitors.SelectionChanged += (_, _) => UpdateReadingLabel();
        brightnessBody.Children.Add(_tabsMonitors);
        brightnessBody.Children.Add(_lblNoMonitors);
        root.Children.Add(UiHelpers.MakeGroup(brightnessBody));

        // Sekcja zwijana: Pomiar bieżących warunków (domyślnie ukryta)
        UpdateMeasureToggleText();
        _btnToggleMeasure.Click += (_, _) =>
        {
            _measureExpanded = !_measureExpanded;
            _measureContent.IsVisible = _measureExpanded;
            UpdateMeasureToggleText();
        };
        var measureRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        measureRow.Children.Add(_btnMeasure);
        measureRow.Children.Add(_chkContinuous);
        _measureContent.Children.Add(measureRow);
        _measureContent.Children.Add(_lblReading);
        _measureContent.Children.Add(_chkDebug);
        _measureContent.Children.Add(_lblDebug);

        root.Children.Add(_btnToggleMeasure);
        root.Children.Add(_measureContent);

        Content = root;

        _chkAuto.IsChecked = _s.Enabled;
        _chkStartup.IsChecked = Autostart.IsEnabled;
        _numInterval.Value = Math.Clamp(_s.IntervalSeconds, 0, 600);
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
        _numInterval.ValueChanged += (_, _) => SaveAndNotify();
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

        _btnMeasure.Click += async (_, _) => await DoMeasure();
        _chkContinuous.IsCheckedChanged += (_, _) => ToggleContinuous();
        _chkDebug.IsCheckedChanged += (_, _) => ToggleDebug();
        _btnBenchmark.Click += async (_, _) => await RunBenchmarkAsync();
        _btnCameraSettings.Click += async (_, _) => await OpenCameraSettingsAsync();
        _btnAbout.Click += async (_, _) =>
        {
            var about = new AboutWindow(Icon);
            await about.ShowDialog(this);
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        Closed += (_, _) =>
        {
            StopContinuous();
            CameraLightSensor.CaptureDebug = false;
        };
    }

    private void UpdateMeasureToggleText()
    {
        string arrow = _measureExpanded ? "▾" : "▸";
        _btnToggleMeasure.Content = $"{arrow}  {Strings.Settings_MeasureHeader.TrimEnd(':')}";
    }

    private void LoadDevices()
    {
        var cameras = CameraPlatform.ListCameras();
        if (cameras.Count == 0)
        {
            _cmbCamera.ItemsSource = new[] { Strings.Settings_NoCameras };
            _cmbCamera.SelectedIndex = 0;
            _cmbCamera.IsEnabled = false;
            _btnCameraSettings.IsEnabled = false;
            _btnMeasure.IsEnabled = false;
            _chkContinuous.IsEnabled = false;
        }
        else
        {
            _cmbCamera.ItemsSource = cameras;
            int camIdx = !string.IsNullOrWhiteSpace(_s.CameraName)
                ? cameras.FindIndex(c => string.Equals(c.Name, _s.CameraName, StringComparison.OrdinalIgnoreCase))
                : -1;
            if (camIdx < 0) camIdx = cameras.FindIndex(c => c.Index == _s.CameraIndex);
            _cmbCamera.SelectedIndex = camIdx >= 0 ? camIdx : 0;
        }

        var monitors = BrightnessController.ListIndividualMonitors();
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
        _btnBenchmark.IsEnabled = true;

        foreach (var mon in monitors)
        {
            var profile = _s.GetMonitorProfile(mon.Id);
            var curve = new CurveEditorControl();
            curve.SetPoints(BrightnessMapper.GetEffectiveCurve(profile.Curve));
            curve.CurveChanged += () =>
            {
                UpdateReadingLabel();
                SaveAndNotify();
            };

            var chk = new CheckBox
            {
                Content = Strings.Settings_MonitorEnabled,
                IsChecked = profile.Enabled,
            };
            void ApplyEnabledVisual()
            {
                bool on = chk.IsChecked == true;
                curve.IsEnabled = on;
                curve.Opacity = on ? 1.0 : 0.45;
            }
            chk.IsCheckedChanged += (_, _) =>
            {
                ApplyEnabledVisual();
                SaveAndNotify();
            };
            ApplyEnabledVisual();

            ToolTip.SetTip(curve, Strings.Settings_CurveLabel);

            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(chk);
            body.Children.Add(curve);

            var framedBody = UiHelpers.MakeGroup(body);
            framedBody.Margin = new Thickness(0, 4, 0, 0);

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
            });
            _monitorTabs.Add(new MonitorTabState
            {
                Id = mon.Id,
                DisplayName = mon.DisplayName,
                EnabledCheckBox = chk,
                Curve = curve,
            });
        }

        _tabsMonitors.SelectedIndex = 0;
    }

    private void UpdateReadingLabel()
    {
        if (_lastMeasured is not { } v) return;
        int idx = _tabsMonitors.SelectedIndex;
        var curve = idx >= 0 && idx < _monitorTabs.Count ? _monitorTabs[idx].Curve : _monitorTabs.FirstOrDefault()?.Curve;
        if (curve == null) return;
        _lblReading.Text = Strings.Settings_ReadingValue(v, Math.Round(BrightnessMapper.EvaluateCurve(curve.Points, v)));
    }

    private async Task<bool> MeasureOnceAsync(bool keepOpen)
    {
        int cameraIndex = _cmbCamera.SelectedItem is CameraDevice cam ? cam.Index : _s.CameraIndex;
        if (_lastMeasured is null) _lblReading.Text = Strings.Settings_ReadingMeasuring;
        double? val = await _measure(cameraIndex, keepOpen);
        if (!IsVisible) return false;

        _lastMeasured = val;
        foreach (var tab in _monitorTabs)
            tab.Curve.CurrentLuma = val;
        if (val is null)
        {
            _lblReading.Text = Strings.Settings_ReadingUnavailable;
            return false;
        }

        UpdateReadingLabel();
        if (_chkDebug.IsChecked == true) UpdateDebugLabel();
        return true;
    }

    private void ToggleDebug()
    {
        bool enabled = _chkDebug.IsChecked == true;
        CameraLightSensor.CaptureDebug = enabled;
        if (enabled) UpdateDebugLabel();
        _lblDebug.IsVisible = enabled;
    }

    private void UpdateDebugLabel()
    {
        _lblDebug.Text = CameraLightSensor.LastDebugInfo?.ToDisplayText()
                         ?? Strings.Settings_DebugNoData;
    }

    private async Task DoMeasure()
    {
        _btnMeasure.IsEnabled = false;
        _lblReading.Text = Strings.Settings_ReadingMeasuring;
        try { await MeasureOnceAsync(keepOpen: false); }
        finally { if (IsVisible && _chkContinuous.IsChecked != true) _btnMeasure.IsEnabled = true; }
    }

    private async Task RunBenchmarkAsync()
    {
        int idx = _tabsMonitors.SelectedIndex;
        var tab = idx >= 0 && idx < _monitorTabs.Count ? _monitorTabs[idx] : _monitorTabs.FirstOrDefault();
        if (tab == null) return;

        _btnBenchmark.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => BrightnessController.RunBenchmark(tab.Id));
            if (!IsVisible) return;

            if (!res.Success)
            {
                await DialogWindow.ShowInfoAsync(this, Strings.Settings_BenchmarkTitle, Strings.Settings_BenchmarkFailed, Icon);
                return;
            }

            string msg = Strings.Settings_BenchmarkResult(
                tab.DisplayName, res.AvgMs, res.MaxMs, res.VerifiedSteps, res.TotalSteps, res.RecommendedIntervalSeconds);
            bool apply = await DialogWindow.ConfirmAsync(this, Strings.Settings_BenchmarkTitle, msg, Icon);
            if (apply)
                _numInterval.Value = res.RecommendedIntervalSeconds;
        }
        finally
        {
            if (IsVisible && _monitorTabs.Count > 0)
                _btnBenchmark.IsEnabled = true;
        }
    }

    private void ToggleContinuous()
    {
        if (_chkContinuous.IsChecked == true)
        {
            StopContinuous();
            _liveCts = new CancellationTokenSource();
            _btnMeasure.IsEnabled = false;
            _ = RunContinuousAsync(_liveCts.Token);
        }
        else
        {
            StopContinuous();
            if (_cmbCamera.IsEnabled) _btnMeasure.IsEnabled = true;
        }
    }

    private async Task RunContinuousAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && IsVisible)
            {
                bool ok = await MeasureOnceAsync(keepOpen: true);
                if (ct.IsCancellationRequested || !IsVisible) break;
                if (!ok) await Task.Delay(500, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void StopContinuous()
    {
        if (_liveCts is null) return;
        _liveCts.Cancel();
        _liveCts.Dispose();
        _liveCts = null;
        _ = Task.Run(CameraLightSensor.Release);
    }

    private async Task OpenCameraSettingsAsync()
    {
        if (_cmbCamera.SelectedItem is not CameraDevice cam) return;
        bool wasLive = _chkContinuous.IsChecked == true;
        if (wasLive) _chkContinuous.IsChecked = false;

        CameraLightSensor.PreviewActive = true;
        try
        {
            var dlg = new CameraSettingsWindow(_s, cam, Icon, () => _ = Task.Run(CameraLightSensor.Release));
            await dlg.ShowDialog(this);
        }
        finally
        {
            CameraLightSensor.PreviewActive = false;
        }

        if (wasLive && IsVisible) _chkContinuous.IsChecked = true;
    }

    internal void ForceClose() => Close();

    private void SaveAndNotify(bool reloadWindow = false)
    {
        if (_loading) return;

        _s.Enabled = _chkAuto.IsChecked == true;
        _s.IntervalSeconds = (int)Math.Round(_numInterval.Value ?? 0);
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
        {
            _s.Language = lang.Id;
            Strings.SetLanguage(lang.Id);
        }
        foreach (var tab in _monitorTabs)
        {
            var pts = tab.Curve.Points.OrderBy(p => p.Luma).ToList();
            bool valid = pts.Count >= 2 && pts[^1].Luma - pts[0].Luma >= 5;
            if (valid)
            {
                _s.MonitorProfiles[tab.Id] = new MonitorProfile
                {
                    Enabled = tab.EnabledCheckBox.IsChecked == true,
                    Curve = pts,
                };
            }
            else if (_s.MonitorProfiles.TryGetValue(tab.Id, out var existing))
            {
                existing.Enabled = tab.EnabledCheckBox.IsChecked == true;
            }
        }
        _s.Save();
        _onChanged(reloadWindow);
    }
}

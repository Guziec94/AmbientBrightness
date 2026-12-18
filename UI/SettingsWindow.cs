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

    private static readonly ThemeOption[] LanguageOptions =
    {
        new("pl", "Polski"),
        new("en", "English"),
    };

    private readonly AppSettings _s;
    private readonly Func<int, bool, Task<double?>> _measure;
    private readonly Action<bool> _onSaved;

    private readonly CheckBox _chkAuto = new() { Content = Strings.Settings_AutoAdjust };
    private readonly CheckBox _chkStartup = new() { Content = Strings.Settings_StartWithSystem };
    private readonly NumericUpDown _numInterval = new() { Minimum = 0, Maximum = 600, Increment = 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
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
    private readonly ComboBox _cmbMonitor = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _cmbTheme = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _cmbLanguage = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = LanguageOptions };
    private readonly CurveEditorControl _curve = new();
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
    private bool _saved;
    private bool _forceClose;
    private bool _initialStartup;
    private int _initialCameraIndex;
    private string _initialCameraName = "";
    private string _initialMonitorId = "";
    private string _initialTheme = "system";
    private string _initialLanguage = "pl";
    private List<CurvePoint> _initialCurve = new();

    public SettingsWindow(AppSettings s, Func<int, bool, Task<double?>> measure, Action<bool> onSaved, WindowIcon? icon)
    {
        _s = s;
        _measure = measure;
        _onSaved = onSaved;

        Title = Strings.Settings_Title;
        Icon = icon;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new StackPanel { Margin = new Thickness(16), Spacing = 10, Width = 432 };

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
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"),
        };
        UiHelpers.AddRow(brightnessGrid, 0, Strings.Settings_Interval, _numInterval, bottomMargin: 8);
        UiHelpers.AddRow(brightnessGrid, 1, Strings.Settings_Smoothing, _numSmoothing, bottomMargin: 8);
        UiHelpers.AddRow(brightnessGrid, 2, Strings.Settings_Hysteresis, _numHysteresis, bottomMargin: 8);

        var camRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        camRow.Children.Add(_cmbCamera);
        Grid.SetColumn(_btnCameraSettings, 1);
        camRow.Children.Add(_btnCameraSettings);
        UiHelpers.AddRow(brightnessGrid, 3, Strings.Settings_Camera, camRow, bottomMargin: 8);

        UiHelpers.AddRow(brightnessGrid, 4, Strings.Settings_Monitor, _cmbMonitor, bottomMargin: 0);
        brightnessBody.Children.Add(brightnessGrid);

        brightnessBody.Children.Add(new TextBlock
        {
            Text = Strings.Settings_CurveLabel,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });
        brightnessBody.Children.Add(_curve);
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

        var footerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0),
        };
        ToolTip.SetTip(_btnAbout, Strings.Settings_AboutTooltip);
        _btnAbout.Width = 32;
        _btnAbout.Height = 32;
        var apply = new Button { Content = Strings.Common_Apply, MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
        apply.Click += async (_, _) => await SaveAsync(closeAfter: false);
        var save = new Button { Content = Strings.Common_Save, MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
        save.Click += async (_, _) => await SaveAsync(closeAfter: true);
        footerActions.Children.Add(_btnAbout);
        footerActions.Children.Add(apply);
        footerActions.Children.Add(save);
        root.Children.Add(footerActions);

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
        _curve.SetPoints(BrightnessMapper.GetEffectiveCurve(_s));
        CaptureInitialSnapshot();

        _cmbTheme.SelectionChanged += (_, _) =>
        {
            if (_cmbTheme.SelectedItem is ThemeOption opt)
                App.ApplyTheme(opt.Id);
        };

        _curve.CurveChanged += UpdateReadingLabel;
        _btnMeasure.Click += async (_, _) => await DoMeasure();
        _chkContinuous.IsCheckedChanged += (_, _) => ToggleContinuous();
        _chkDebug.IsCheckedChanged += (_, _) => ToggleDebug();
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
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            StopContinuous();
            CameraLightSensor.CaptureDebug = false;
            if (!_saved) App.ApplyTheme(_initialTheme);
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

        var monitors = BrightnessController.ListMonitors();
        _cmbMonitor.ItemsSource = monitors;
        int monIdx = monitors.FindIndex(m => string.Equals(m.Id, _s.SelectedMonitor, StringComparison.Ordinal));
        _cmbMonitor.SelectedIndex = monIdx >= 0 ? monIdx : 0;
    }

    private void UpdateReadingLabel()
    {
        if (_lastMeasured is { } v)
            _lblReading.Text = Strings.Settings_ReadingValue(v, Math.Round(BrightnessMapper.EvaluateCurve(_curve.Points, v)));
    }

    private async Task<bool> MeasureOnceAsync(bool keepOpen)
    {
        int cameraIndex = _cmbCamera.SelectedItem is CameraDevice cam ? cam.Index : _s.CameraIndex;
        if (_lastMeasured is null) _lblReading.Text = Strings.Settings_ReadingMeasuring;
        double? val = await _measure(cameraIndex, keepOpen);
        if (!IsVisible) return false;

        _lastMeasured = val;
        _curve.CurrentLuma = val;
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

    private bool HasUnsavedChanges()
    {
        if ((_chkAuto.IsChecked == true) != _s.Enabled) return true;
        if ((_chkStartup.IsChecked == true) != _initialStartup) return true;
        if ((int)Math.Round(_numInterval.Value ?? 0) != Math.Clamp(_s.IntervalSeconds, 0, 600)) return true;
        if (Math.Abs((double)(_numSmoothing.Value ?? 0.5m) - Math.Clamp(_s.Smoothing, 0.05, 1.0)) > 0.001) return true;
        if ((int)Math.Round(_numHysteresis.Value ?? 0) != Math.Clamp(_s.Hysteresis, 0, 20)) return true;

        int camIdx = _cmbCamera.SelectedItem is CameraDevice c ? c.Index : _initialCameraIndex;
        string camName = _cmbCamera.SelectedItem is CameraDevice c2 ? c2.Name : _initialCameraName;
        if (camIdx != _initialCameraIndex || !string.Equals(camName, _initialCameraName, StringComparison.OrdinalIgnoreCase))
            return true;

        string monId = _cmbMonitor.SelectedItem is MonitorOption m ? m.Id : _initialMonitorId;
        if (!string.Equals(monId, _initialMonitorId, StringComparison.Ordinal))
            return true;

        string themeId = _cmbTheme.SelectedItem is ThemeOption t ? t.Id : _initialTheme;
        if (!string.Equals(themeId, _initialTheme, StringComparison.OrdinalIgnoreCase))
            return true;

        string langId = _cmbLanguage.SelectedItem is ThemeOption l ? l.Id : _initialLanguage;
        if (!string.Equals(langId, _initialLanguage, StringComparison.OrdinalIgnoreCase))
            return true;

        return !_curve.Points.OrderBy(p => p.Luma).SequenceEqual(_initialCurve);
    }

    internal void ForceClose()
    {
        _forceClose = true;
        Close();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_forceClose && !_saved && HasUnsavedChanges())
        {
            e.Cancel = true;
            bool discard = await DialogWindow.ConfirmAsync(
                this,
                Title ?? Strings.Settings_Title,
                Strings.Common_UnsavedChanges,
                Icon);
            if (!discard) return;
            _forceClose = true;
            Close();
        }
    }

    private void CaptureInitialSnapshot()
    {
        _initialStartup = _chkStartup.IsChecked == true;
        _initialCameraIndex = _cmbCamera.SelectedItem is CameraDevice ic ? ic.Index : _s.CameraIndex;
        _initialCameraName = _cmbCamera.SelectedItem is CameraDevice ic2 ? ic2.Name : _s.CameraName;
        _initialMonitorId = _cmbMonitor.SelectedItem is MonitorOption im ? im.Id : _s.SelectedMonitor;
        _initialTheme = _s.Theme;
        _initialLanguage = _s.Language;
        _initialCurve = _curve.Points.OrderBy(p => p.Luma).ToList();
    }

    private async Task SaveAsync(bool closeAfter)
    {
        bool validCurve = _curve.Points.Count >= 2 && _curve.Points[^1].Luma - _curve.Points[0].Luma >= 5;
        if (!validCurve)
        {
            if (closeAfter)
            {
                // Błąd konfiguracji: odrzuć zmianę i mimo to zamknij okno (przywróci też podgląd motywu).
                _saved = false;
                _forceClose = true;
                StopContinuous();
                Close();
                return;
            }

            await DialogWindow.ShowInfoAsync(
                this,
                Title ?? Strings.Settings_Title,
                Strings.Settings_CurveTooClose,
                Icon);
            return;
        }

        string prevLang = _initialLanguage;
        _s.Enabled = _chkAuto.IsChecked == true;
        _s.IntervalSeconds = (int)Math.Round(_numInterval.Value ?? 0);
        _s.Smoothing = Math.Round((double)(_numSmoothing.Value ?? 0.5m), 2);
        _s.Hysteresis = (int)Math.Round(_numHysteresis.Value ?? 2);
        if (_cmbCamera.SelectedItem is CameraDevice cam)
        {
            _s.CameraIndex = cam.Index;
            _s.CameraName = cam.Name;
        }
        if (_cmbMonitor.SelectedItem is MonitorOption mon)
            _s.SelectedMonitor = mon.Id;
        if (_cmbTheme.SelectedItem is ThemeOption theme)
            _s.Theme = theme.Id;
        if (_cmbLanguage.SelectedItem is ThemeOption lang)
        {
            _s.Language = lang.Id;
            Strings.SetLanguage(lang.Id);
        }
        _s.Curve = _curve.Points.OrderBy(p => p.Luma).ToList();
        _s.Save();

        try { Autostart.Set(_chkStartup.IsChecked == true); } catch { /* brak dostępu do rejestru */ }

        bool langChanged = !string.Equals(prevLang, _s.Language, StringComparison.OrdinalIgnoreCase);
        CaptureInitialSnapshot();

        if (closeAfter)
        {
            _saved = true;
            _forceClose = true;
            StopContinuous();
            Close();
            try { _onSaved(false); } catch { /* okno już zamknięte */ }
        }
        else
        {
            _onSaved(langChanged);
        }
    }
}

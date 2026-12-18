using AmbientBrightness.Camera;
using AmbientBrightness.Configuration;
using AmbientBrightness.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AmbientBrightness.UI;

public sealed class CameraSettingsWindow : Window
{
    private sealed record FpsOption(int Fps)
    {
        public override string ToString() => Fps > 0 ? $"{Fps} fps" : Strings.Common_Default;
    }

    private readonly AppSettings _s;
    private readonly CameraDevice _camera;
    private readonly Action _onSaved;
    private readonly CameraPreviewService _previewService = new();

    private readonly ComboBox _cmbRes = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _cmbFps = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Slider _sldExposure = new() { Minimum = -13, Maximum = 0, TickFrequency = 1, IsSnapToTickEnabled = true };
    private readonly TextBlock _lblExposureVal = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 26, TextAlignment = TextAlignment.Right };
    private readonly CheckBox _chkPreview = new() { Content = Strings.CameraSettings_LivePreview, IsChecked = false };
    private readonly Border _previewHost = new()
    {
        Width = 320,
        Height = 240,
        Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        ClipToBounds = true,
        IsVisible = false,
    };
    private readonly Image _previewImage = new() { Stretch = Stretch.Uniform };
    private readonly ProgressBar _previewLoader = new()
    {
        IsIndeterminate = true,
        Width = 120,
        Height = 4,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };
    private readonly TextBlock _lblPreviewInfo = new() { Text = Strings.CameraSettings_PreviewEmpty, Opacity = 0.7, IsVisible = false };
    private readonly TextBlock _lblStatus = new() { Text = Strings.CameraSettings_Scanning, Opacity = 0.8 };
    private readonly Button _btnSave = new() { Content = Strings.Common_Save, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = false, IsDefault = true };

    private List<CameraResolution> _resolutions = new();
    private int _previewGen;
    private bool _ready;
    private bool _syncing;
    private bool _saved;
    private bool _forceClose;
    private int _initialWidth;
    private int _initialHeight;
    private int _initialFps;
    private int _initialExposure;

    public CameraSettingsWindow(AppSettings s, CameraDevice camera, WindowIcon? icon, Action onSaved)
    {
        _s = s;
        _camera = camera;
        _onSaved = onSaved;

        Title = Strings.CameraSettings_Title;
        Icon = icon;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var previewOverlay = new Grid();
        previewOverlay.Children.Add(_previewImage);
        previewOverlay.Children.Add(_previewLoader);
        _previewHost.Child = previewOverlay;

        var root = new StackPanel { Margin = new Thickness(16), Spacing = 10, MinWidth = 320 };
        root.Children.Add(new TextBlock { Text = camera.ToString(), FontWeight = FontWeight.SemiBold });

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
        };

        UiHelpers.AddRow(grid, 0, Strings.CameraSettings_Resolution, _cmbRes);
        UiHelpers.AddRow(grid, 1, Strings.CameraSettings_Fps, _cmbFps);

        int expInit = Math.Clamp((int)Math.Round(_s.ExposureValue), -13, 0);
        _sldExposure.Value = expInit;
        _previewService.Exposure = expInit;
        _lblExposureVal.Text = expInit.ToString();
        _lblExposureVal.MinWidth = 42;

        var expGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        expGrid.Children.Add(_sldExposure);
        _lblExposureVal.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_lblExposureVal, 1);
        expGrid.Children.Add(_lblExposureVal);
        UiHelpers.AddRow(grid, 2, Strings.CameraSettings_Exposure, expGrid);

        root.Children.Add(grid);
        root.Children.Add(_chkPreview);
        root.Children.Add(_previewHost);
        root.Children.Add(_lblPreviewInfo);
        root.Children.Add(_lblStatus);
        root.Children.Add(_btnSave);

        Content = root;

        _cmbRes.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            _syncing = true;
            PopulateFps(_cmbFps.SelectedItem is FpsOption opt ? opt.Fps : _s.CameraFps);
            _syncing = false;
            if (_ready && _chkPreview.IsChecked == true) _ = RestartPreviewAsync();
        };
        _cmbFps.SelectionChanged += (_, _) =>
        {
            if (_syncing || !_ready || _chkPreview.IsChecked != true) return;
            _ = RestartPreviewAsync();
        };
        _sldExposure.ValueChanged += (_, _) =>
        {
            int val = (int)Math.Round(_sldExposure.Value);
            _lblExposureVal.Text = val.ToString();
            _previewService.Exposure = val;
        };
        _chkPreview.IsCheckedChanged += (_, _) =>
        {
            if (!_ready) return;
            _ = RestartPreviewAsync();
        };
        _btnSave.Click += (_, _) => Save();

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        Opened += async (_, _) => await LoadResolutionsAsync();
        Closing += OnClosing;
    }

    private async Task LoadResolutionsAsync()
    {
        var (list, expRange) = await Task.Run(() => (
            CameraLightSensor.ListResolutions(_camera.Index),
            CameraPlatform.GetExposureRange(_camera.Index)));
        if (!IsVisible) return;

        _resolutions = list;
        _syncing = true;
        _cmbRes.ItemsSource = _resolutions;
        int idx = _resolutions.FindIndex(r => r.Width == _s.CameraWidth && r.Height == _s.CameraHeight);
        _cmbRes.SelectedIndex = idx >= 0 ? idx : 0;
        PopulateFps(_s.CameraFps);

        _sldExposure.Minimum = expRange.Min;
        _sldExposure.Maximum = expRange.Max;
        int expVal = Math.Clamp((int)Math.Round(_s.ExposureValue), expRange.Min, expRange.Max);
        _sldExposure.Value = expVal;
        _previewService.Exposure = expVal;
        _lblExposureVal.Text = expVal.ToString();
        _syncing = false;

        _initialWidth = _cmbRes.SelectedItem is CameraResolution ir ? ir.Width : _s.CameraWidth;
        _initialHeight = _cmbRes.SelectedItem is CameraResolution ir2 ? ir2.Height : _s.CameraHeight;
        _initialFps = _cmbFps.SelectedItem is FpsOption ifps ? ifps.Fps : _s.CameraFps;
        _initialExposure = (int)Math.Round(_sldExposure.Value);

        _lblStatus.Text = _resolutions.Count > 1
            ? Strings.CameraSettings_DetectedCount(_resolutions.Count - 1)
            : Strings.CameraSettings_NoModes;
        _btnSave.IsEnabled = true;
        _ready = true;
    }

    private void PopulateFps(int preferredFps)
    {
        var fpsList = _cmbRes.SelectedItem is CameraResolution res && res.Width > 0
            ? res.SupportedFps
            : _resolutions.SelectMany(r => r.SupportedFps).Distinct().OrderBy(f => f).ToArray();

        var options = new List<FpsOption> { new(0) };
        options.AddRange(fpsList.Select(f => new FpsOption(f)));
        _cmbFps.ItemsSource = options;

        int idx = Array.IndexOf(fpsList, preferredFps);
        _cmbFps.SelectedIndex = idx >= 0 ? idx + 1 : 0;
    }

    private async Task RestartPreviewAsync()
    {
        int gen = ++_previewGen;
        await _previewService.StopAsync();
        if (gen != _previewGen) return;
        if (!IsVisible || _chkPreview.IsChecked != true)
        {
            ClearPreviewImage();
            _previewLoader.IsVisible = false;
            _previewHost.IsVisible = false;
            _lblPreviewInfo.IsVisible = false;
            _lblPreviewInfo.Text = Strings.CameraSettings_PreviewOff;
            return;
        }

        _previewHost.IsVisible = true;
        _previewLoader.IsVisible = true;
        _lblPreviewInfo.IsVisible = true;
        int width = _cmbRes.SelectedItem is CameraResolution res ? res.Width : 0;
        int height = _cmbRes.SelectedItem is CameraResolution res2 ? res2.Height : 0;
        int fps = _cmbFps.SelectedItem is FpsOption opt ? opt.Fps : 0;

        _lblPreviewInfo.Text = Strings.CameraSettings_PreviewStarting;
        await _previewService.StartAsync(
            _camera.Index,
            width,
            height,
            fps,
            _sldExposure.Value,
            (bmp, fw, fh, shownFps) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (gen != _previewGen || _chkPreview.IsChecked != true || !IsVisible)
                    {
                        bmp.Dispose();
                        return;
                    }
                    _previewLoader.IsVisible = false;
                    var old = _previewImage.Source as Bitmap;
                    _previewImage.Source = bmp;
                    old?.Dispose();
                    _lblPreviewInfo.Text = shownFps > 0
                        ? Strings.CameraSettings_PreviewInfoFps(fw, fh, shownFps)
                        : Strings.CameraSettings_PreviewInfo(fw, fh);
                });
            },
            status => Dispatcher.UIThread.Post(() =>
            {
                if (gen != _previewGen) return;
                _previewLoader.IsVisible = false;
                _lblPreviewInfo.Text = status;
            }));
    }

    private void ClearPreviewImage()
    {
        var old = _previewImage.Source as Bitmap;
        _previewImage.Source = null;
        old?.Dispose();
    }

    private bool HasUnsavedChanges()
    {
        if (!_ready) return false;
        int w = _cmbRes.SelectedItem is CameraResolution r ? r.Width : _initialWidth;
        int h = _cmbRes.SelectedItem is CameraResolution r2 ? r2.Height : _initialHeight;
        int fps = _cmbFps.SelectedItem is FpsOption f ? f.Fps : _initialFps;
        return w != _initialWidth || h != _initialHeight || fps != _initialFps || (int)Math.Round(_sldExposure.Value) != _initialExposure;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_forceClose && !_saved && HasUnsavedChanges())
        {
            e.Cancel = true;
            bool discard = await DialogWindow.ConfirmAsync(
                this,
                Title ?? Strings.CameraSettings_Title,
                Strings.Common_UnsavedChanges,
                Icon);
            if (!discard) return;
            _forceClose = true;
            Close();
            return;
        }

        _previewGen++;
        _previewService.StopSync();
        ClearPreviewImage();
    }

    private void Save()
    {
        _previewGen++;
        _previewService.StopSync();
        ClearPreviewImage();

        if (_cmbRes.SelectedItem is CameraResolution res)
        {
            _s.CameraWidth = res.Width;
            _s.CameraHeight = res.Height;
        }
        if (_cmbFps.SelectedItem is FpsOption fps)
            _s.CameraFps = fps.Fps;
        _s.ExposureValue = Math.Round(_sldExposure.Value);

        _s.Save();
        _saved = true;
        _forceClose = true;
        Close();
        _onSaved();
    }
}

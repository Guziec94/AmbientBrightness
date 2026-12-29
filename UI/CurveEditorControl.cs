using System.Globalization;
using AmbientBrightness.Brightness;
using AmbientBrightness.Configuration;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace AmbientBrightness.UI;

/// <summary>
/// Interaktywny wykres krzywej (Avalonia): oś X = jasność z kamery (0-255), oś Y = jasność monitora (0-100%).
/// LPM: przesuń lub dodaj punkt. PPM na punkcie: usuń punkt (min. 2 punkty).
/// </summary>
public sealed class CurveEditorControl : Control
{
    private const double PadLeft = 38;
    private const double PadRight = 14;
    private const double PadTop = 12;
    private const double PadBottom = 26;
    private const double HitRadius = 9.0;

    private static readonly Typeface DefaultTypeface = new(FontFamily.Default);
    private static readonly int[] YTicks = { 0, 25, 50, 75, 100 };
    private static readonly int[] XTicks = { 0, 64, 128, 192, 255 };
    private static CultureInfo? _cachedTextCulture;
    private static FormattedText[]? _yTickTexts;
    private static FormattedText[]? _xTickTexts;

    private static readonly IBrush PlotBg = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.FromRgb(140, 140, 140));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.FromRgb(0, 120, 212));
    private static readonly IBrush ActiveBrush = new SolidColorBrush(Color.FromRgb(0, 90, 170));
    private static readonly IBrush SelectedBrush = new SolidColorBrush(Color.FromRgb(230, 110, 0));
    private static readonly IBrush CurBrush = new SolidColorBrush(Color.FromRgb(220, 120, 0));
    private static readonly IBrush TipBg = new SolidColorBrush(Color.FromArgb(230, 32, 32, 32));
    private static readonly IBrush TipText = Brushes.White;

    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromArgb(55, 128, 128, 128)), 1);
    private static readonly Pen BorderPen = new(new SolidColorBrush(Color.FromArgb(120, 128, 128, 128)), 1);
    private static readonly Pen CurvePen = new(AccentBrush, 2.2);
    private static readonly Pen TailPen = new(new SolidColorBrush(Color.FromArgb(140, 0, 120, 212)), 1.6, DashStyle.Dash);
    private static readonly Pen GuidePen = new(CurBrush, 1.2, DashStyle.Dash);
    private static readonly Pen RingPen = new(AccentBrush, 2);
    private static readonly Pen SelectedRingPen = new(SelectedBrush, 2.5);

    private readonly List<CurvePoint> _points = new();
    private int _dragIndex = -1;
    private int _hoverIndex = -1;
    private int _selectedIndex = -1;
    private double? _currentLuma;

    public event Action? CurveChanged;

    public CurveEditorControl()
    {
        MinWidth = 360;
        MinHeight = 180;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        ClipToBounds = true;
    }

    public IReadOnlyList<CurvePoint> Points => _points;

    public double? CurrentLuma
    {
        get => _currentLuma;
        set
        {
            if (Nullable.Equals(_currentLuma, value)) return;
            _currentLuma = value;
            InvalidateVisual();
        }
    }

    public void SetPoints(IEnumerable<CurvePoint> points)
    {
        _points.Clear();
        _points.AddRange(points
            .Select(p => new CurvePoint(Math.Clamp(p.Luma, 0, 255), Math.Clamp(p.Brightness, 0, 100)))
            .OrderBy(p => p.Luma));
        _dragIndex = -1;
        _hoverIndex = -1;
        _selectedIndex = -1;
        InvalidateVisual();
    }

    private Rect PlotRect => new(
        PadLeft, PadTop,
        Math.Max(10, Bounds.Width - PadLeft - PadRight),
        Math.Max(10, Bounds.Height - PadTop - PadBottom));

    private Point ToScreen(double luma, double brightness)
    {
        var r = PlotRect;
        double x = r.Left + Math.Clamp(luma, 0, 255) / 255.0 * r.Width;
        double y = r.Bottom - Math.Clamp(brightness, 0, 100) / 100.0 * r.Height;
        return new Point(x, y);
    }

    private CurvePoint FromScreen(Point p)
    {
        var r = PlotRect;
        double luma = Math.Clamp((p.X - r.Left) / r.Width * 255.0, 0, 255);
        double brightness = Math.Clamp((r.Bottom - p.Y) / r.Height * 100.0, 0, 100);
        return new CurvePoint(Math.Round(luma), Math.Round(brightness));
    }

    private int FindPointAt(Point p)
    {
        for (int i = 0; i < _points.Count; i++)
        {
            var sp = ToScreen(_points[i].Luma, _points[i].Brightness);
            double dx = sp.X - p.X, dy = sp.Y - p.Y;
            if (dx * dx + dy * dy <= HitRadius * HitRadius) return i;
        }
        return -1;
    }

    private void SortPoints(int trackIndex, out int newIndex)
    {
        // Stabilne sortowanie z unikalnym znacznikiem — zachowuje zaznaczenie przy równym Luma/Brightness
        var tagged = _points
            .Select((p, idx) => (Point: p, OriginalIndex: idx))
            .OrderBy(x => x.Point.Luma)
            .ThenBy(x => x.OriginalIndex)
            .ToList();

        _points.Clear();
        newIndex = -1;
        for (int i = 0; i < tagged.Count; i++)
        {
            _points.Add(tagged[i].Point);
            if (tagged[i].OriginalIndex == trackIndex)
                newIndex = i;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var props = e.GetCurrentPoint(this).Properties;
        var pos = e.GetPosition(this);
        int hit = FindPointAt(pos);

        if (props.IsRightButtonPressed)
        {
            if (hit >= 0 && _points.Count > 2)
            {
                _points.RemoveAt(hit);
                _hoverIndex = -1;
                if (_selectedIndex == hit) _selectedIndex = -1;
                else if (_selectedIndex > hit) _selectedIndex--;
                InvalidateVisual();
                CurveChanged?.Invoke();
            }
            return;
        }

        if (!props.IsLeftButtonPressed) return;

        if (hit >= 0)
        {
            _dragIndex = hit;
            _selectedIndex = hit;
        }
        else if (PlotRect.Contains(pos))
        {
            _points.Add(FromScreen(pos));
            SortPoints(_points.Count - 1, out _dragIndex);
            _selectedIndex = _dragIndex;
            CurveChanged?.Invoke();
        }
        else
        {
            _selectedIndex = -1;
            InvalidateVisual();
            return;
        }

        Focus();
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_selectedIndex < 0 || _selectedIndex >= _points.Count) return;

        if (e.Key is Key.Delete or Key.Back)
        {
            if (_points.Count > 2)
            {
                _points.RemoveAt(_selectedIndex);
                _hoverIndex = -1;
                _selectedIndex = -1;
                InvalidateVisual();
                CurveChanged?.Invoke();
            }
            e.Handled = true;
            return;
        }

        int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 5 : 1;
        var p = _points[_selectedIndex];
        CurvePoint? updated = e.Key switch
        {
            Key.Left => p with { Luma = Math.Clamp(p.Luma - step, 0, 255) },
            Key.Right => p with { Luma = Math.Clamp(p.Luma + step, 0, 255) },
            Key.Up => p with { Brightness = Math.Clamp(p.Brightness + step, 0, 100) },
            Key.Down => p with { Brightness = Math.Clamp(p.Brightness - step, 0, 100) },
            _ => null,
        };

        if (updated is null) return;
        _points[_selectedIndex] = updated;
        SortPoints(_selectedIndex, out _selectedIndex);
        InvalidateVisual();
        CurveChanged?.Invoke();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        if (_dragIndex >= 0)
        {
            _points[_dragIndex] = FromScreen(pos);
            SortPoints(_dragIndex, out _dragIndex);
            _selectedIndex = _dragIndex;
            InvalidateVisual();
            CurveChanged?.Invoke();
            return;
        }

        int hit = FindPointAt(pos);
        if (hit != _hoverIndex)
        {
            _hoverIndex = hit;
            Cursor = new Cursor(hit >= 0 ? StandardCursorType.Hand : StandardCursorType.Cross);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragIndex >= 0)
        {
            _dragIndex = -1;
            e.Pointer.Capture(null);
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        var r = PlotRect;

        ctx.FillRectangle(PlotBg, r);

        EnsureTickTexts();
        for (int i = 0; i < YTicks.Length; i++)
        {
            double y = r.Bottom - YTicks[i] / 100.0 * r.Height;
            ctx.DrawLine(GridPen, new Point(r.Left, y), new Point(r.Right, y));
            var ft = _yTickTexts![i];
            ctx.DrawText(ft, new Point(r.Left - ft.Width - 5, y - ft.Height / 2));
        }

        for (int i = 0; i < XTicks.Length; i++)
        {
            double x = r.Left + XTicks[i] / 255.0 * r.Width;
            ctx.DrawLine(GridPen, new Point(x, r.Top), new Point(x, r.Bottom));
            var ft = _xTickTexts![i];
            ctx.DrawText(ft, new Point(x - ft.Width / 2, r.Bottom + 4));
        }

        ctx.DrawRectangle(null, BorderPen, r);

        if (_points.Count > 0)
        {
            var first = ToScreen(_points[0].Luma, _points[0].Brightness);
            var last = ToScreen(_points[^1].Luma, _points[^1].Brightness);
            ctx.DrawLine(TailPen, new Point(r.Left, first.Y), first);
            ctx.DrawLine(TailPen, last, new Point(r.Right, last.Y));

            for (int i = 0; i < _points.Count - 1; i++)
                ctx.DrawLine(CurvePen, ToScreen(_points[i].Luma, _points[i].Brightness), ToScreen(_points[i + 1].Luma, _points[i + 1].Brightness));
        }

        if (_currentLuma is { } luma)
        {
            double pct = BrightnessMapper.EvaluateCurve(_points, luma);
            var pt = ToScreen(luma, pct);
            ctx.DrawLine(GuidePen, pt, new Point(pt.X, r.Bottom));
            ctx.DrawLine(GuidePen, pt, new Point(r.Left, pt.Y));
            ctx.DrawEllipse(CurBrush, null, pt, 4, 4);
        }

        for (int i = 0; i < _points.Count; i++)
        {
            var pt = ToScreen(_points[i].Luma, _points[i].Brightness);
            bool selected = i == _selectedIndex;
            bool active = i == _dragIndex || i == _hoverIndex;
            double rad = (selected || active) ? 6 : 4.5;
            IBrush fill = selected ? SelectedBrush : (active ? ActiveBrush : Brushes.White);
            Pen ring = selected ? SelectedRingPen : RingPen;
            ctx.DrawEllipse(fill, ring, pt, rad, rad);

            if (selected || active)
            {
                var ft = MakeText($"({_points[i].Luma:F0}, {_points[i].Brightness:F0}%)", DefaultTypeface, 10, TipText);
                double tx = Math.Clamp(pt.X - ft.Width / 2 - 3, r.Left, r.Right - ft.Width - 6);
                double ty = pt.Y - rad - ft.Height - 6;
                if (ty < r.Top) ty = pt.Y + rad + 4;
                ctx.FillRectangle(TipBg, new Rect(tx, ty, ft.Width + 6, ft.Height + 2), 3);
                ctx.DrawText(ft, new Point(tx + 3, ty + 1));
            }
        }
    }

    private static void EnsureTickTexts()
    {
        var culture = CultureInfo.CurrentCulture;
        if (_yTickTexts != null && _xTickTexts != null && Equals(_cachedTextCulture, culture))
            return;

        _cachedTextCulture = culture;
        _yTickTexts = YTicks.Select(pct => MakeText($"{pct}%", DefaultTypeface, 10, TextBrush)).ToArray();
        _xTickTexts = XTicks.Select(lx => MakeText(lx.ToString(culture), DefaultTypeface, 10, TextBrush)).ToArray();
    }

    private static FormattedText MakeText(string text, Typeface tf, double size, IBrush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, size, brush);
}

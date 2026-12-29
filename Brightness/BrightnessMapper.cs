using AmbientBrightness.Configuration;

namespace AmbientBrightness.Brightness;

public static class BrightnessMapper
{
    public static List<CurvePoint> SoftPreset() => new() { new(25, 15), new(128, 35), new(230, 60) };
    public static List<CurvePoint> BalancedPreset() => new() { new(25, 25), new(230, 75) };
    public static List<CurvePoint> BrightPreset() => new() { new(25, 35), new(128, 65), new(230, 90) };

    /// <summary>Zwraca posortowane punkty krzywej (domyślna 2-punktowa linia gdy brak zapisanych punktów).</summary>
    public static List<CurvePoint> GetEffectiveCurve(IReadOnlyList<CurvePoint>? curve)
    {
        if (curve is { Count: >= 2 })
        {
            return curve
                .Select(p => new CurvePoint(Math.Clamp(p.Luma, 0, 255), Math.Clamp(p.Brightness, 0, 100)))
                .OrderBy(p => p.Luma)
                .ToList();
        }

        return new List<CurvePoint> { new(25, 25), new(230, 75) };
    }

    public static List<CurvePoint> GetEffectiveCurve(AppSettings s) => GetEffectiveCurve(s.Curve);

    /// <summary>Interpolacja liniowa po posortowanych punktach krzywej.</summary>
    public static double EvaluateCurve(IReadOnlyList<CurvePoint> points, double luma)
    {
        if (points.Count == 0) return 50;
        if (points.Count == 1) return Math.Clamp(points[0].Brightness, 0, 100);

        luma = Math.Clamp(luma, 0, 255);
        if (luma <= points[0].Luma) return Math.Clamp(points[0].Brightness, 0, 100);
        if (luma >= points[^1].Luma) return Math.Clamp(points[^1].Brightness, 0, 100);

        for (int i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            if (luma > b.Luma) continue;

            double span = b.Luma - a.Luma;
            if (span < 0.001) return Math.Clamp(b.Brightness, 0, 100);
            double t = (luma - a.Luma) / span;
            return Math.Clamp(a.Brightness + t * (b.Brightness - a.Brightness), 0, 100);
        }

        return Math.Clamp(points[^1].Brightness, 0, 100);
    }
}

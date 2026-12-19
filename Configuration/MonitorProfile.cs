namespace AmbientBrightness.Configuration;

public sealed class MonitorProfile
{
    public bool Enabled { get; set; } = true;
    public List<CurvePoint> Curve { get; set; } = new() { new(25, 10), new(140, 100) };
}

namespace AmbientBrightness.Brightness;

public interface IBrightnessBackend
{
    string Prefix { get; }
    IEnumerable<MonitorOption> ListMonitors();
    int Apply(int percent, string? targetKey);
    int? GetBrightness(string targetKey);
}

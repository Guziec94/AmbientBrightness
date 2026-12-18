namespace AmbientBrightness.Brightness;

public sealed record MonitorOption(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

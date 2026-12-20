namespace AmbientBrightness.Brightness;

public sealed record MonitorOption(string Id, string DisplayName, bool IsActive = true, bool IsSupported = true)
{
    public override string ToString() => DisplayName;
}

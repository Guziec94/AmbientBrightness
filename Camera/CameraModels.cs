using AmbientBrightness.Resources;

namespace AmbientBrightness.Camera;

public sealed record CameraDevice(int Index, string Name)
{
    public override string ToString() => $"{Index}: {Name}";
}

public sealed record CameraResolution(int Width, int Height, int[] SupportedFps)
{
    public override string ToString()
    {
        if (Width <= 0 || Height <= 0) return Strings.Common_DefaultFem;
        if (SupportedFps.Length == 0) return $"{Width}×{Height}";
        return SupportedFps.Length == 1
            ? $"{Width}×{Height} ({SupportedFps[0]} fps)"
            : $"{Width}×{Height} ({SupportedFps[0]}–{SupportedFps[^1]} fps)";
    }
}

public sealed record CameraExposureRange(int Min, int Max);

public sealed record CameraDebugInfo(
    int Index,
    double Width,
    double Height,
    double Fps,
    double Brightness,
    double Contrast,
    double AutoExposure,
    double Exposure,
    double Gain,
    string FourCc,
    double ReadMs,
    bool Reused,
    int FramesRead = 1)
{
    public string ToDisplayText() => Strings.Camera_DebugFormat(
        Index,
        Reused ? Strings.Camera_DebugModeOpen : Strings.Camera_DebugModeCold,
        ReadMs,
        Width, Height, Fps, FourCc,
        AutoExposure, Exposure, Gain,
        Brightness, Contrast, FramesRead);
}

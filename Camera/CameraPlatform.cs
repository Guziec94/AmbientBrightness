using OpenCvSharp;

namespace AmbientBrightness.Camera;

/// <summary>
/// Fasada platformowa dla enumeracji kamer i konfiguracji backendu VideoCapture (DirectShow na Windows, V4L2 na Linuxie).
/// </summary>
public static class CameraPlatform
{
    public static VideoCaptureAPIs CaptureApi =>
        OperatingSystem.IsWindows() ? VideoCaptureAPIs.DSHOW
        : OperatingSystem.IsLinux() ? VideoCaptureAPIs.V4L2
        : VideoCaptureAPIs.ANY;

    public static List<CameraDevice> ListCameras()
    {
        if (OperatingSystem.IsWindows()) return DirectShowInterop.ListCameras();
        if (OperatingSystem.IsLinux()) return LinuxV4l2Interop.ListCameras();
        return new List<CameraDevice>();
    }

    public static int ResolveCameraIndex(string? cameraName, int fallbackIndex)
    {
        if (string.IsNullOrWhiteSpace(cameraName)) return fallbackIndex;
        var match = ListCameras()
            .FirstOrDefault(c => string.Equals(c.Name, cameraName, StringComparison.OrdinalIgnoreCase));
        return match?.Index ?? fallbackIndex;
    }

    public static Dictionary<(int W, int H), HashSet<int>> ListResolutions(int cameraIndex)
    {
        if (OperatingSystem.IsWindows()) return DirectShowInterop.ListResolutions(cameraIndex);
        if (OperatingSystem.IsLinux()) return LinuxV4l2Interop.ListResolutions(cameraIndex);
        return new Dictionary<(int W, int H), HashSet<int>>();
    }

    public static CameraExposureRange GetExposureRange(int cameraIndex)
    {
        if (OperatingSystem.IsLinux()) return LinuxV4l2Interop.GetExposureRange(cameraIndex);
        return new CameraExposureRange(-13, 0);
    }

    internal static void ApplyFixedExposure(VideoCapture cap, double exposureValue)
    {
        // DirectShow: 0.25 = manual (0.75 = auto); V4L2: 1 = V4L2_EXPOSURE_MANUAL (3 = auto)
        double manualMode = OperatingSystem.IsLinux() ? 1.0 : 0.25;
        cap.Set(VideoCaptureProperties.AutoExposure, manualMode);
        cap.Set(VideoCaptureProperties.Exposure, exposureValue);
    }
}

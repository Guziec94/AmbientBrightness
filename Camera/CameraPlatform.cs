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

    /// <summary>
    /// Normalizuje średnią luminancję klatki (0–255) z użyciem bieżącej ekspozycji i wzmocnienia (tylko do odczytu),
    /// dzięki czemu pomiar działa bez przełączania kamery w tryb manualny i bez modyfikowania rejestrów sprzętowych.
    /// </summary>
    internal static double NormalizeLuma(
        double rawLuma,
        double exposure,
        double gain,
        double exposureRef = 0,
        double gainRef = 0,
        bool exposureIsLog2 = false)
    {
        double luma = rawLuma;

        if (exposureIsLog2)
        {
            if (!double.IsNaN(exposure) && exposure is <= 0 and >= -20)
            {
                double refExp = exposureRef != 0 ? exposureRef : -6.0;
                luma *= Math.Pow(2.0, refExp - exposure);
            }
        }
        else if (!double.IsNaN(exposure) && exposure > 0)
        {
            double refExp = exposureRef > 0 ? exposureRef : 156.0;
            luma *= refExp / exposure;
        }

        if (!double.IsNaN(gain) && gain > 0)
        {
            double refGain = gainRef > 0 ? gainRef : 1.0;
            double gainFactor = Math.Max(0.25, gain / refGain);
            luma /= gainFactor;
        }

        return Math.Clamp(luma, 0.0, 255.0);
    }
}

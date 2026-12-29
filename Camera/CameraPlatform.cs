using System.Diagnostics;

namespace AmbientBrightness.Camera;

/// <summary>
/// Fasada platformowa dla enumeracji kamer i konfiguracji backendu przechwytywania (Media Foundation na Windows, V4L2 na Linuxie).
/// </summary>
public static class CameraPlatform
{
    public static List<CameraDevice> ListCameras()
    {
        if (OperatingSystem.IsWindows()) return MediaFoundationCapture.ListCameras();
        if (OperatingSystem.IsLinux()) return LinuxV4l2Interop.ListCameras();
        return new List<CameraDevice>();
    }

    public static int ResolveCameraIndex(string? cameraName, int fallbackIndex) =>
        ResolveCameraIndex(ListCameras(), cameraName, fallbackIndex);

    internal static int ResolveCameraIndex(IReadOnlyList<CameraDevice> cameras, string? cameraName, int fallbackIndex)
    {
        if (string.IsNullOrWhiteSpace(cameraName)) return fallbackIndex;
        int? firstMatch = null;
        foreach (var cam in cameras)
        {
            if (!string.Equals(cam.Name, cameraName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (cam.Index == fallbackIndex)
                return fallbackIndex;
            firstMatch ??= cam.Index;
        }
        return firstMatch ?? fallbackIndex;
    }

    public static Dictionary<(int W, int H), HashSet<int>> ListResolutions(int cameraIndex)
    {
        if (OperatingSystem.IsWindows()) return MediaFoundationCapture.ListResolutions(cameraIndex);
        if (OperatingSystem.IsLinux()) return LinuxV4l2Interop.ListResolutions(cameraIndex);
        return new Dictionary<(int W, int H), HashSet<int>>();
    }

    public static CameraExposureRange GetExposureRange(int cameraIndex)
    {
        if (OperatingSystem.IsLinux()) return LinuxV4l2Interop.GetExposureRange(cameraIndex);
        return new CameraExposureRange(-13, 0);
    }

    /// <summary>
    /// Otwiera systemowe ustawienia kamery (Windows: ms-settings:camera, Linux: qv4l2 lub guvcview).
    /// Zwraca false, jeśli nie udało się uruchomić żadnego narzędzia.
    /// </summary>
    public static bool TryOpenSystemSettings(int cameraIndex)
    {
        if (OperatingSystem.IsWindows())
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
                && MediaFoundationCapture.GetSymbolicLink(cameraIndex) is { } symLink)
            {
                if (TryShellOpen($"ms-settings:camera?cameraId={Uri.EscapeDataString(symLink)}"))
                    return true;
            }
            return TryShellOpen("ms-settings:camera") || TryShellOpen("ms-settings:privacy-webcam");
        }

        if (OperatingSystem.IsLinux())
        {
            string dev = $"/dev/video{cameraIndex}";
            return TryStartTool("qv4l2", "-d", dev) || TryStartTool("guvcview", "-d", dev);
        }

        return false;
    }

    private static bool TryShellOpen(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private static bool TryStartTool(string exe, string arg1, string arg2)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add(arg1);
            psi.ArgumentList.Add(arg2);
            return Process.Start(psi) != null;
        }
        catch { return false; }
    }

    /// <summary>
    /// Normalizuje średnią luminancję klatki (0–255) z użyciem bieżącej ekspozycji i wzmocnienia (tylko do odczytu),
    /// dzięki czemu pomiar działa bez przełączania kamery w tryb manualny i bez modyfikowania rejestrów sprzętowych.
    /// </summary>
    internal static double NormalizeLuma(
        double rawLuma,
        double exposure,
        double gain,
        double exposureRef = double.NaN,
        double gainRef = 0,
        bool exposureIsLog2 = false)
    {
        double luma = rawLuma;

        if (exposureIsLog2)
        {
            if (!double.IsNaN(exposure) && exposure is <= 0 and >= -20)
            {
                double refExp = !double.IsNaN(exposureRef) ? exposureRef : -6.0;
                luma *= Math.Pow(2.0, refExp - exposure);
            }
        }
        else if (!double.IsNaN(exposure) && exposure > 0)
        {
            double refExp = !double.IsNaN(exposureRef) && exposureRef > 0 ? exposureRef : 156.0;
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

    internal static uint PackYuvBgra(int y, int u, int v)
    {
        int r = Math.Clamp(y + ((359 * v) >> 8), 0, 255);
        int g = Math.Clamp(y - ((88 * u + 183 * v) >> 8), 0, 255);
        int b = Math.Clamp(y + ((454 * u) >> 8), 0, 255);
        return (uint)b | ((uint)g << 8) | ((uint)r << 16) | 0xFF000000u;
    }

    internal static bool TryComputeBgraLuma(ReadOnlySpan<byte> bgra, int width, int height, out double luma)
    {
        luma = 0;
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return false;

        int step = Math.Max(1, Math.Min(width, height) / 160);
        long sumB = 0, sumG = 0, sumR = 0, count = 0;
        for (int y = 0; y < height; y += step)
        {
            int rowOffset = y * width * 4;
            for (int x = 0; x < width; x += step)
            {
                int o = rowOffset + x * 4;
                sumB += bgra[o];
                sumG += bgra[o + 1];
                sumR += bgra[o + 2];
                count++;
            }
        }
        if (count == 0) return false;
        luma = (0.114 * sumB + 0.587 * sumG + 0.299 * sumR) / count;
        return true;
    }
}

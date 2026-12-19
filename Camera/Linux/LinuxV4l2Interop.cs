using System.Globalization;
using System.Text.RegularExpressions;
using AmbientBrightness.Platform;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Camera;

/// <summary>
/// Enumeracja kamer V4L2 na Linuxie (/sys/class/video4linux + opcjonalnie v4l2-ctl).
/// </summary>
public static partial class LinuxV4l2Interop
{
    private const string VideoClassRoot = "/sys/class/video4linux";

    [GeneratedRegex(@"Size:\s+Discrete\s+(\d+)x(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"\((\d+(?:\.\d+)?)\s*fps\)", RegexOptions.IgnoreCase)]
    private static partial Regex FpsRegex();

    [GeneratedRegex(@"exposure(?:_time)?_absolute\b.*\bmin=(-?\d+)\b.*\bmax=(-?\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ExposureCtrlRegex();

    public static List<CameraDevice> ListCameras()
    {
        var result = new List<CameraDevice>();
        if (!Directory.Exists(VideoClassRoot)) return result;

        try
        {
            foreach (string dir in Directory.GetDirectories(VideoClassRoot))
            {
                string node = Path.GetFileName(dir); // np. video0
                if (!node.StartsWith("video", StringComparison.Ordinal)) continue;
                if (!int.TryParse(node.AsSpan(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                    continue;

                // Linux 4.16+ tworzy osobny węzeł metadanych (index != 0) obok właściwego węzła przechwytywania (index == 0)
                string indexPath = Path.Combine(dir, "index");
                if (File.Exists(indexPath) && File.ReadAllText(indexPath).Trim() != "0")
                    continue;

                string namePath = Path.Combine(dir, "name");
                string name = File.Exists(namePath) ? File.ReadAllText(namePath).Trim() : "";
                if (string.IsNullOrWhiteSpace(name)) name = Strings.Camera_FallbackName(idx);
                result.Add(new CameraDevice(idx, name));
            }
        }
        catch { /* brak dostępu do /sys/class/video4linux */ }

        result.Sort((a, b) => a.Index.CompareTo(b.Index));
        return result;
    }

    public static Dictionary<(int W, int H), HashSet<int>> ListResolutions(int cameraIndex)
    {
        var native = LinuxV4l2Capture.ListResolutions(cameraIndex);
        if (native.Count > 0) return native;

        string? output = ProcessRunner.Run("v4l2-ctl", new[] { "-d", $"/dev/video{cameraIndex}", "--list-formats-ext" }, timeoutMs: 3000);
        return string.IsNullOrEmpty(output)
            ? new Dictionary<(int W, int H), HashSet<int>>()
            : ParseResolutions(output);
    }

    internal static Dictionary<(int W, int H), HashSet<int>> ParseResolutions(string output)
    {
        var found = new Dictionary<(int W, int H), HashSet<int>>();
        (int W, int H)? current = null;
        foreach (string rawLine in output.Split('\n'))
        {
            var sizeMatch = SizeRegex().Match(rawLine);
            if (sizeMatch.Success)
            {
                int w = int.Parse(sizeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                int h = int.Parse(sizeMatch.Groups[2].Value, CultureInfo.InvariantCulture);
                if (w > 0 && h > 0)
                {
                    current = (w, h);
                    if (!found.ContainsKey(current.Value))
                        found[current.Value] = new HashSet<int>();
                }
                continue;
            }

            if (current is { } res)
            {
                var fpsMatch = FpsRegex().Match(rawLine);
                if (fpsMatch.Success &&
                    double.TryParse(fpsMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double fps))
                {
                    int rounded = (int)Math.Round(fps);
                    if (rounded is >= 1 and <= 240)
                        found[res].Add(rounded);
                }
            }
        }

        return found;
    }

    public static CameraExposureRange GetExposureRange(int cameraIndex)
    {
        if (LinuxV4l2Capture.GetExposureRange(cameraIndex) is { } native)
            return native;

        string? output = ProcessRunner.Run("v4l2-ctl", new[] { "-d", $"/dev/video{cameraIndex}", "--list-ctrls" }, timeoutMs: 3000);
        return ParseExposureRange(output) ?? new CameraExposureRange(1, 500);
    }

    internal static CameraExposureRange? ParseExposureRange(string? output)
    {
        if (string.IsNullOrEmpty(output)) return null;
        foreach (string line in output.Split('\n'))
        {
            var match = ExposureCtrlRegex().Match(line);
            if (!match.Success) continue;
            if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int min) &&
                int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) &&
                max > min)
            {
                return new CameraExposureRange(min, max);
            }
        }
        return null;
    }
}

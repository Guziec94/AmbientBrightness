using System.Globalization;
using AmbientBrightness.Platform;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

/// <summary>Sterowanie jasnością zewnętrznych monitorów na Linuxie przez narzędzie ddcutil (VCP 0x10).</summary>
public sealed class LinuxDdcBackend : IBrightnessBackend
{
    public string Prefix => "ddcutil:";

    private readonly object _cacheLock = new();
    private string[]? _cachedDisplayIds;

    public IEnumerable<MonitorOption> ListMonitors()
    {
        string? output = ProcessRunner.Run("ddcutil", new[] { "detect", "--brief" });
        var result = string.IsNullOrEmpty(output) ? new List<MonitorOption>() : ParseDisplays(output, Prefix);
        lock (_cacheLock)
            _cachedDisplayIds = result.Select(m => m.Id[Prefix.Length..]).ToArray();
        return result;
    }

    internal static List<MonitorOption> ParseDisplays(string output, string prefix = "ddcutil:")
    {
        var result = new List<MonitorOption>();
        string? currentDisplay = null;
        string? currentModel = null;

        void Flush()
        {
            if (currentDisplay == null) return;
            string name = string.IsNullOrWhiteSpace(currentModel)
                ? $"{Strings.Monitor_External} (#{currentDisplay})"
                : $"{currentModel} (#{currentDisplay})";
            result.Add(new MonitorOption($"{prefix}{currentDisplay}", name));
            currentDisplay = null;
            currentModel = null;
        }

        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("Display ", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                currentDisplay = line["Display ".Length..].Trim();
            }
            else if (currentDisplay != null && line.StartsWith("Monitor:", StringComparison.OrdinalIgnoreCase))
            {
                // Format np. "Monitor: DEL:DELL U2723QE:..."
                var parts = line["Monitor:".Length..].Trim().Split(':', StringSplitOptions.RemoveEmptyEntries);
                currentModel = parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1].Trim() : parts.FirstOrDefault();
            }
        }
        Flush();

        return result;
    }

    public int Apply(int percent, string? targetKey)
    {
        string[] targets;
        if (targetKey != null)
        {
            targets = new[] { targetKey };
        }
        else
        {
            lock (_cacheLock)
                targets = _cachedDisplayIds ?? Array.Empty<string>();
            if (targets.Length == 0)
                targets = ListMonitors().Select(m => m.Id[Prefix.Length..]).ToArray();
        }

        int count = 0;
        string pctStr = Math.Clamp(percent, 0, 100).ToString(CultureInfo.InvariantCulture);
        foreach (string display in targets)
        {
            if (ProcessRunner.Run("ddcutil", new[] { "--display", display, "setvcp", "10", pctStr }) != null)
                count++;
            else if (targetKey == null)
                lock (_cacheLock) _cachedDisplayIds = null; // odśwież cache przy błędzie (np. przepięty monitor)
        }
        return count;
    }

    public int? GetBrightness(string targetKey)
    {
        string? output = ProcessRunner.Run("ddcutil", new[] { "--display", targetKey, "getvcp", "10", "--brief" });
        return string.IsNullOrWhiteSpace(output) ? null : ParseVcpBrightness(output);
    }

    internal static int? ParseVcpBrightness(string output)
    {
        // Format np. "VCP 10 C 50 100"
        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("VCP 10 ", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 5 &&
                int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cur) &&
                int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) &&
                max > 0)
            {
                return (int)Math.Clamp(Math.Round(cur * 100.0 / max), 0, 100);
            }
        }
        return null;
    }
}

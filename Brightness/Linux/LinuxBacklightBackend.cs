using System.Globalization;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

/// <summary>Sterowanie jasnością ekranu laptopa na Linuxie przez /sys/class/backlight/*.</summary>
public sealed class LinuxBacklightBackend : IBrightnessBackend
{
    private const string BacklightRoot = "/sys/class/backlight";

    public string Prefix => "sysfs:";

    public IEnumerable<MonitorOption> ListMonitors()
    {
        var result = new List<MonitorOption>();
        if (!Directory.Exists(BacklightRoot)) return result;

        try
        {
            var dirs = Directory.GetDirectories(BacklightRoot).OrderBy(d => d, StringComparer.Ordinal).ToArray();
            for (int i = 0; i < dirs.Length; i++)
            {
                string name = Path.GetFileName(dirs[i]);
                if (!File.Exists(Path.Combine(dirs[i], "brightness")) ||
                    !File.Exists(Path.Combine(dirs[i], "max_brightness")))
                    continue;

                string label = dirs.Length == 1
                    ? $"{Strings.Monitor_Builtin} ({name})"
                    : $"{Strings.Monitor_Builtin} #{i + 1} ({name})";
                result.Add(new MonitorOption($"{Prefix}{name}", label));
            }
        }
        catch { /* brak uprawnień do /sys/class/backlight */ }

        return result;
    }

    public int Apply(int percent, string? targetKey)
    {
        if (!Directory.Exists(BacklightRoot)) return 0;

        int count = 0;
        try
        {
            foreach (string dir in Directory.GetDirectories(BacklightRoot))
            {
                string name = Path.GetFileName(dir);
                if (targetKey != null && !string.Equals(name, targetKey, StringComparison.Ordinal))
                    continue;

                string maxPath = Path.Combine(dir, "max_brightness");
                string curPath = Path.Combine(dir, "brightness");
                if (!File.Exists(maxPath) || !File.Exists(curPath)) continue;

                if (!int.TryParse(File.ReadAllText(maxPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) || max <= 0)
                    continue;

                int value = (int)Math.Clamp(Math.Round(max * percent / 100.0), 1, max);
                File.WriteAllText(curPath, value.ToString(CultureInfo.InvariantCulture));
                count++;
            }
        }
        catch { /* brak uprawnień zapisu (np. brak reguły udev dla grupy video) */ }

        return count;
    }

    public int? GetBrightness(string targetKey)
    {
        string dir = Path.Combine(BacklightRoot, targetKey);
        string maxPath = Path.Combine(dir, "max_brightness");
        string curPath = Path.Combine(dir, "brightness");
        if (!File.Exists(maxPath) || !File.Exists(curPath)) return null;

        try
        {
            if (!int.TryParse(File.ReadAllText(maxPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) || max <= 0)
                return null;
            if (!int.TryParse(File.ReadAllText(curPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cur))
                return null;

            return (int)Math.Clamp(Math.Round(cur * 100.0 / max), 0, 100);
        }
        catch { return null; }
    }
}

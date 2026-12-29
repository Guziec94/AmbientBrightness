using System.Globalization;
using AmbientBrightness.Platform;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

/// <summary>Sterowanie jasnością ekranu laptopa na Linuxie przez /sys/class/backlight/* (z fallbackiem na systemd-logind D-Bus).</summary>
public sealed class LinuxBacklightBackend : IBrightnessBackend
{
    private const string BacklightRoot = "/sys/class/backlight";
    private volatile bool _sysfsDenied;
    private volatile bool _preferGdbus;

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
                result.Add(new MonitorOption($"{Prefix}{name}", label, IsBacklightActive(dirs[i])));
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
            IEnumerable<string> dirs = targetKey != null
                ? new[] { Path.Combine(BacklightRoot, targetKey) }
                : Directory.GetDirectories(BacklightRoot);

            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                string name = Path.GetFileName(dir);
                if (!IsBacklightActive(dir))
                    continue;

                string maxPath = Path.Combine(dir, "max_brightness");
                string curPath = Path.Combine(dir, "brightness");
                if (!File.Exists(maxPath) || !File.Exists(curPath)) continue;

                if (!int.TryParse(File.ReadAllText(maxPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) || max <= 0)
                    continue;

                int value = (int)Math.Clamp(Math.Round(max * percent / 100.0), 1, max);
                if (TryWriteSysfs(curPath, value) || TrySetViaLogind(name, value))
                    count++;
            }
        }
        catch { /* brak dostępu do /sys/class/backlight */ }

        return count;
    }

    private bool TryWriteSysfs(string curPath, int value)
    {
        if (_sysfsDenied) return false;
        try
        {
            File.WriteAllText(curPath, value.ToString(CultureInfo.InvariantCulture));
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            _sysfsDenied = true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    private bool TrySetViaLogind(string backlightName, int value)
    {
        string valueStr = value.ToString(CultureInfo.InvariantCulture);

        // systemd-logind udostępnia SetBrightness bez roota i bez reguł udev dla aktywnej sesji graficznej
        if (_preferGdbus)
        {
            if (RunGdbusSetBrightness(backlightName, valueStr)) return true;
            if (RunBusctlSetBrightness(backlightName, valueStr))
            {
                _preferGdbus = false;
                return true;
            }
            return false;
        }

        if (RunBusctlSetBrightness(backlightName, valueStr))
            return true;

        if (RunGdbusSetBrightness(backlightName, valueStr))
        {
            _preferGdbus = true;
            return true;
        }

        return false;
    }

    private static bool RunBusctlSetBrightness(string backlightName, string valueStr) =>
        ProcessRunner.Run("busctl", new[]
        {
            "call",
            "org.freedesktop.login1",
            "/org/freedesktop/login1/session/auto",
            "org.freedesktop.login1.Session",
            "SetBrightness",
            "ssu",
            "backlight",
            backlightName,
            valueStr
        }, timeoutMs: 2000) != null;

    private static bool RunGdbusSetBrightness(string backlightName, string valueStr) =>
        ProcessRunner.Run("gdbus", new[]
        {
            "call",
            "--system",
            "--dest", "org.freedesktop.login1",
            "--object-path", "/org/freedesktop/login1/session/auto",
            "--method", "org.freedesktop.login1.Session.SetBrightness",
            "backlight",
            backlightName,
            valueStr
        }, timeoutMs: 2000) != null;

    private static bool IsBacklightActive(string backlightDir)
    {
        try
        {
            string? enabledText = null;
            FileSystemInfo? target = File.ResolveLinkTarget(backlightDir, returnFinalTarget: true);
            string resolvedDir = target?.FullName ?? backlightDir;
            string? parentDir = Path.GetDirectoryName(resolvedDir);
            if (!string.IsNullOrEmpty(parentDir))
            {
                string enabledPath = Path.Combine(parentDir, "enabled");
                if (File.Exists(enabledPath))
                    enabledText = File.ReadAllText(enabledPath).Trim();
            }

            string? blPowerText = null;
            string blPowerPath = Path.Combine(backlightDir, "bl_power");
            if (File.Exists(blPowerPath))
                blPowerText = File.ReadAllText(blPowerPath).Trim();

            return IsOutputEnabled(enabledText, blPowerText);
        }
        catch
        {
            return true;
        }
    }

    internal static bool IsOutputEnabled(string? enabledText, string? blPowerText)
    {
        if (!string.IsNullOrWhiteSpace(enabledText))
            return !string.Equals(enabledText.Trim(), "disabled", StringComparison.OrdinalIgnoreCase);

        if (int.TryParse(blPowerText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int blPower))
            return blPower == 0;

        return true;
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

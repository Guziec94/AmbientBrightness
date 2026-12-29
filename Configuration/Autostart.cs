using Microsoft.Win32;

namespace AmbientBrightness.Configuration;

public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AmbientBrightness";

    private static string LinuxDesktopPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "autostart",
        "ambientbrightness.desktop");

    public static bool IsEnabled
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) != null;
            }
            if (OperatingSystem.IsLinux())
                return File.Exists(LinuxDesktopPath);

            return false;
        }
    }

    public static void Set(bool enabled)
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            string path = LinuxDesktopPath;
            if (!enabled)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }

            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string exe = (Environment.ProcessPath ?? "AmbientBrightness")
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("%", "%%");
            File.WriteAllText(path,
                "[Desktop Entry]\n" +
                "Type=Application\n" +
                "Name=AmbientBrightness\n" +
                $"Exec=\"{exe}\"\n" +
                "X-GNOME-Autostart-enabled=true\n");
        }
    }
}

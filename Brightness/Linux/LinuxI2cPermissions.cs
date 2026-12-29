using System.Text.RegularExpressions;
using AmbientBrightness.Platform;

namespace AmbientBrightness.Brightness;

/// <summary>
/// Sprawdza i (za zgodą użytkownika przez pkexec) konfiguruje uprawnienia RW do /dev/i2c-* na Linuxie,
/// wymagane do sprzętowego sterowania jasnością monitorów zewnętrznych przez DDC/CI (libddcutil / ddcutil).
/// </summary>
public static class LinuxI2cPermissions
{
    private const string DrmRoot = "/sys/class/drm";
    private const string DevRoot = "/dev";
    private static readonly Regex SafeUserNameRegex = new("^[a-zA-Z0-9._-]+$", RegexOptions.Compiled);
    private static readonly Regex I2cDeviceRegex = new("^i2c-[0-9]+$", RegexOptions.Compiled);

    /// <summary>Czy wykryto podłączony monitor zewnętrzny (non-eDP/LVDS/DSI) w /sys/class/drm.</summary>
    public static bool HasExternalMonitor()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(DrmRoot))
            return false;

        try
        {
            foreach (string dir in Directory.GetDirectories(DrmRoot))
            {
                string name = Path.GetFileName(dir);
                if (!IsExternalConnectorName(name)) continue;

                string statusPath = Path.Combine(dir, "status");
                if (!File.Exists(statusPath)) continue;

                string status = File.ReadAllText(statusPath).Trim();
                if (string.Equals(status, "connected", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { /* ignoruj błędy odczytu sysfs */ }

        return false;
    }

    /// <summary>
    /// Czy bieżący użytkownik ma uprawnienia RW do urządzeń /dev/i2c-*.
    /// Zwraca true również wtedy, gdy brak urządzeń /dev/i2c-* (nie ma czego konfigurować).
    /// </summary>
    public static bool HasI2cAccess()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(DevRoot))
            return true;

        try
        {
            // Gdy znamy magistrale DDC powiązane z podłączonymi monitorami zewnętrznymi w DRM,
            // sprawdzamy przede wszystkim je, aby np. nieużywany SMBus (0600 root:root) nie dawał fałszywego alarmu.
            string[] drmDdcBuses = LinuxI2cDdcReader.GetConnectedExternalDisplays()
                .Select(d => d.BusPath)
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.Ordinal)
                .Cast<string>()
                .ToArray();

            string[] devices = drmDdcBuses.Length > 0
                ? drmDdcBuses
                : Directory.GetFiles(DevRoot, "i2c-*")
                    .Where(p => I2cDeviceRegex.IsMatch(Path.GetFileName(p)))
                    .ToArray();

            if (devices.Length == 0)
                return true;

            foreach (string dev in devices)
            {
                try
                {
                    using var _ = File.Open(dev, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
                catch
                {
                    // Inne błędy (np. ENXIO / EIO na nieużywanym busie) nie oznaczają braku uprawnień
                }
            }

            return true;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Czy należy zaproponować użytkownikowi konfigurację uprawnień /dev/i2c-*.</summary>
    public static bool NeedsPermissionSetup() =>
        OperatingSystem.IsLinux() && HasExternalMonitor() && !HasI2cAccess();

    /// <summary>
    /// Uruchamia pkexec i wykonuje: utworzenie grupy i2c, dodanie użytkownika do grupy i2c,
    /// utworzenie reguły udev (jeśli brak) oraz przeładowanie/wyzwolenie reguł dla i2c-dev.
    /// </summary>
    public static bool TryGrantAccess()
    {
        if (!OperatingSystem.IsLinux())
            return false;

        string user = Environment.UserName;
        if (!IsValidUserName(user))
            return false;

        const string script =
            "groupadd -f i2c && " +
            "usermod -aG i2c \"$1\" && " +
            "if [ ! -e /usr/lib/udev/rules.d/60-i2c-tools.rules ] && " +
            "[ ! -e /lib/udev/rules.d/60-i2c-tools.rules ] && " +
            "[ ! -e /etc/udev/rules.d/60-ambientbrightness-i2c.rules ]; then " +
            "printf 'SUBSYSTEM==\"i2c-dev\", KERNEL==\"i2c-[0-9]*\", GROUP=\"i2c\", MODE=\"0660\"\\n' > /etc/udev/rules.d/60-ambientbrightness-i2c.rules; " +
            "fi && " +
            "udevadm control --reload-rules && " +
            "udevadm trigger --subsystem-match=i2c-dev";

        return ProcessRunner.Run("pkexec", new[] { "/bin/sh", "-c", script, "--", user }, timeoutMs: 60_000) != null;
    }

    internal static bool IsExternalConnectorName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        // Format w /sys/class/drm np. "card1-HDMI-A-1", "card1-DP-1", "card1-eDP-1"
        int dash = name.IndexOf('-');
        if (dash < 0 || dash + 1 >= name.Length) return false;

        string connector = name[(dash + 1)..];
        if (connector.StartsWith("eDP", StringComparison.OrdinalIgnoreCase) ||
            connector.StartsWith("LVDS", StringComparison.OrdinalIgnoreCase) ||
            connector.StartsWith("DSI", StringComparison.OrdinalIgnoreCase))
            return false;

        return connector.StartsWith("HDMI", StringComparison.OrdinalIgnoreCase) ||
               connector.StartsWith("DP", StringComparison.OrdinalIgnoreCase) ||
               connector.StartsWith("DVI", StringComparison.OrdinalIgnoreCase) ||
               connector.StartsWith("VGA", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsValidUserName(string? user) =>
        !string.IsNullOrEmpty(user) && SafeUserNameRegex.IsMatch(user);
}

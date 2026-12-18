using AmbientBrightness.Configuration;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

public static class BrightnessController
{
    private static readonly IBrightnessBackend[] Backends = CreateBackends();

    private static IBrightnessBackend[] CreateBackends()
    {
        if (OperatingSystem.IsWindows())
            return new IBrightnessBackend[] { new WmiBrightnessBackend(), new DdcBrightnessBackend() };
        if (OperatingSystem.IsLinux())
            return new IBrightnessBackend[] { new LinuxBacklightBackend(), new LinuxDdcBackend() };
        return Array.Empty<IBrightnessBackend>();
    }

    /// <summary>Lista obsługiwanych monitorów (opcja "Wszystkie" + wszystkie backendy).</summary>
    public static List<MonitorOption> ListMonitors()
    {
        var result = new List<MonitorOption>
        {
            new(AppSettings.AllMonitors, Strings.Monitor_All)
        };
        foreach (var backend in Backends)
            result.AddRange(backend.ListMonitors());
        return result;
    }

    /// <summary>Ustawia jasność (0-100%) na wybranym monitorze lub wszystkich. Zwraca liczbę ustawionych.</summary>
    public static int Apply(int percent, string? selectedMonitor = null)
    {
        percent = Math.Clamp(percent, 0, 100);
        string target = string.IsNullOrWhiteSpace(selectedMonitor) ? AppSettings.AllMonitors : selectedMonitor;

        if (target == AppSettings.AllMonitors)
            return Backends.Sum(b => b.Apply(percent, null));

        foreach (var backend in Backends)
        {
            if (target.StartsWith(backend.Prefix, StringComparison.Ordinal))
                return backend.Apply(percent, target[backend.Prefix.Length..]);
        }

        return 0;
    }
}

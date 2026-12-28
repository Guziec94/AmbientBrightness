using System.Diagnostics;
using AmbientBrightness.Configuration;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

public readonly record struct BrightnessBenchmarkResult(bool Success, double AvgMs, double MaxMs, int RecommendedIntervalSeconds, int VerifiedSteps, int TotalSteps);

public static class BrightnessController
{
    private static readonly IBrightnessBackend[] Backends = CreateBackends();
    internal static volatile bool BenchmarkActive;

    private static IBrightnessBackend[] CreateBackends()
    {
        if (OperatingSystem.IsWindows())
            return new IBrightnessBackend[] { new WmiBrightnessBackend(), new DdcBrightnessBackend() };
        if (OperatingSystem.IsLinux())
            return new IBrightnessBackend[] { new LinuxBacklightBackend(), new KdeScreenBrightnessBackend(), new LinuxDdcBackend() };
        return Array.Empty<IBrightnessBackend>();
    }

    /// <summary>Lista obsługiwanych monitorów (opcja "Wszystkie" + wszystkie backendy).</summary>
    public static List<MonitorOption> ListMonitors()
    {
        var result = new List<MonitorOption>
        {
            new(AppSettings.AllMonitors, Strings.Monitor_All)
        };
        result.AddRange(ListIndividualMonitors());
        return result;
    }

    /// <summary>Lista indywidualnych obsługiwanych monitorów (bez opcji "Wszystkie").</summary>
    public static List<MonitorOption> ListIndividualMonitors()
    {
        var result = new List<MonitorOption>();
        bool hasKdeExternal = false;
        foreach (var backend in Backends)
        {
            // Gdy KDE PowerDevil udostępnia już monitory zewnętrzne, pomijamy ddcutil (brak duplikatów i szybszy start).
            if (hasKdeExternal && backend is LinuxDdcBackend)
                continue;

            var monitors = backend.ListMonitors().ToList();
            if (backend is KdeScreenBrightnessBackend && monitors.Count > 0)
                hasKdeExternal = true;
            result.AddRange(monitors);
        }

        if (OperatingSystem.IsLinux())
        {
            var externalMonitors = result.Where(m => !m.Id.StartsWith("sysfs:", StringComparison.Ordinal)).ToList();
            foreach (var (connector, _, edidModel) in LinuxI2cDdcReader.GetConnectedExternalDisplays())
            {
                bool matched = string.IsNullOrWhiteSpace(edidModel)
                    ? externalMonitors.Count > 0
                    : externalMonitors.Any(m =>
                        LinuxI2cDdcReader.DoesEdidMatchMonitor(edidModel, m.Id) ||
                        LinuxI2cDdcReader.DoesEdidMatchMonitor(edidModel, m.DisplayName));
                if (matched) continue;

                int dash = connector.IndexOf('-');
                string fallbackName = dash >= 0 && dash + 1 < connector.Length ? connector[(dash + 1)..] : connector;
                string displayName = !string.IsNullOrWhiteSpace(edidModel) ? edidModel : fallbackName;
                result.Add(new MonitorOption($"unsupported:{connector}", displayName, IsActive: false, IsSupported: false));
            }
        }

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

    /// <summary>Odczytuje aktualną jasność (0-100%) wskazanego monitora lub null jeśli nieobsługiwane.</summary>
    public static int? GetBrightness(string monitorId)
    {
        if (string.IsNullOrWhiteSpace(monitorId)) return null;
        foreach (var backend in Backends)
        {
            if (monitorId.StartsWith(backend.Prefix, StringComparison.Ordinal))
                return backend.GetBrightness(monitorId[backend.Prefix.Length..]);
        }
        return null;
    }

    /// <summary>
    /// Mierzy czas ustawienia i potwierdzenia zmiany jasności monitora (3 kroki),
    /// następnie przywraca oryginalną wartość i proponuje minimalny interwał.
    /// </summary>
    public static BrightnessBenchmarkResult RunBenchmark(string monitorId, CancellationToken ct = default)
    {
        if (BenchmarkActive || ct.IsCancellationRequested)
            return new BrightnessBenchmarkResult(false, 0, 0, 0, 0, 3);

        const int steps = 3;
        const int stepTimeoutMs = 5000;

        // Dla monitorów KDE z uprawnieniami do /dev/i2c-* właściwość D-Bus w PowerDevil jest buforowana
        // i aktualizuje się natychmiast po SetBrightness (zanim zapisze się fizyczne DDC/CI).
        // Jeśli mamy dostęp do I2C, odczytujemy rzeczywisty VCP 0x10 prosto z monitora.
        string? i2cBus = OperatingSystem.IsLinux()
                         && monitorId.StartsWith("kde:", StringComparison.Ordinal)
                         && LinuxI2cPermissions.HasI2cAccess()
            ? LinuxI2cDdcReader.FindBrightnessBus(monitorId)
            : null;

        using var i2cSession = i2cBus != null ? LinuxI2cDdcReader.OpenSession(i2cBus) : null;
        using var ddcSession = OperatingSystem.IsWindows()
                               && monitorId.StartsWith("ddc:", StringComparison.Ordinal)
                               && Backends.OfType<DdcBrightnessBackend>().FirstOrDefault() is { } ddc
            ? ddc.OpenBenchmarkSession(monitorId[ddc.Prefix.Length..])
            : null;

        int pollDelayMs = i2cSession != null ? 100 : 25;
        int? ReadBrightness() =>
            i2cSession != null ? i2cSession.ReadVcpBrightness()
            : OperatingSystem.IsWindows() && ddcSession != null ? ddcSession.GetBrightness()
            : GetBrightness(monitorId);
        bool WriteBrightness(int value) =>
            OperatingSystem.IsWindows() && ddcSession != null ? ddcSession.Apply(value) : Apply(value, monitorId) > 0;

        int? original = ReadBrightness() ?? GetBrightness(monitorId);
        int baseVal = original ?? 50;
        int altVal = baseVal >= 50 ? Math.Max(0, baseVal - 20) : Math.Min(100, baseVal + 20);
        int[] targets = { altVal, baseVal, altVal };

        var timings = new List<double>(steps);
        int verified = 0;

        BenchmarkActive = true;
        try
        {
            var sw = new Stopwatch();
            foreach (int target in targets)
            {
                if (ct.IsCancellationRequested)
                    return new BrightnessBenchmarkResult(false, 0, 0, 0, verified, steps);

                sw.Restart();
                if (!WriteBrightness(target))
                    return new BrightnessBenchmarkResult(false, 0, 0, 0, verified, steps);

                bool matched = false;
                while (sw.ElapsedMilliseconds < stepTimeoutMs && !ct.IsCancellationRequested)
                {
                    int? cur = ReadBrightness();
                    if (cur is { } v && Math.Abs(v - target) <= 1)
                    {
                        matched = true;
                        break;
                    }
                    if (ct.WaitHandle.WaitOne(pollDelayMs))
                        break;
                }
                sw.Stop();
                if (ct.IsCancellationRequested)
                    return new BrightnessBenchmarkResult(false, 0, 0, 0, verified, steps);
                if (matched) verified++;
                timings.Add(sw.Elapsed.TotalMilliseconds);
            }
        }
        finally
        {
            if (original is { } restore)
                WriteBrightness(restore);
            BenchmarkActive = false;
        }

        double avgMs = timings.Average();
        double maxMs = timings.Max();
        int recommended = maxMs < 200 ? 0 : (int)Math.Ceiling(maxMs * 1.25 / 1000.0);
        return new BrightnessBenchmarkResult(true, avgMs, maxMs, Math.Clamp(recommended, 0, 600), verified, steps);
    }
}

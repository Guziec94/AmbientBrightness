using System.Diagnostics;
using AmbientBrightness.Configuration;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

public readonly record struct BrightnessBenchmarkResult(bool Success, double AvgMs, double MaxMs, int RecommendedIntervalSeconds, int VerifiedSteps, int TotalSteps);

public static class BrightnessController
{
    private static readonly IBrightnessBackend[] Backends = CreateBackends();
    private static int _benchmarkActive;
    internal static bool BenchmarkActive => Volatile.Read(ref _benchmarkActive) != 0;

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
        var connectedExternal = OperatingSystem.IsLinux()
            ? LinuxI2cDdcReader.GetConnectedExternalDisplays()
            : null;
        bool hasKdeExternal = false;
        HashSet<string>? disabledWmi = null;
        foreach (var backend in Backends)
        {
            List<MonitorOption> monitors;
            if (OperatingSystem.IsWindows() && backend is DdcBrightnessBackend ddcWin)
            {
                var wmiKeys = result
                    .Where(m => m.Id.StartsWith("wmi:", StringComparison.Ordinal))
                    .Select(m => m.Id[4..])
                    .ToArray();
                monitors = ddcWin.ListMonitors(wmiKeys, out disabledWmi);
            }
            else if (backend is KdeScreenBrightnessBackend kde && connectedExternal != null)
            {
                monitors = kde.ListMonitors(connectedExternal);
                if (monitors.Count > 0)
                    hasKdeExternal = true;
            }
            else if (backend is LinuxDdcBackend && hasKdeExternal && connectedExternal != null)
            {
                // Gdy KDE udostępnia już wszystkie podłączone monitory zewnętrzne, pomijamy ddcutil (brak duplikatów i szybszy start).
                bool hasUnmatchedExternal = connectedExternal.Any(d =>
                    !string.IsNullOrWhiteSpace(d.EdidModel) &&
                    !result.Any(m =>
                        !m.Id.StartsWith("sysfs:", StringComparison.Ordinal) &&
                        (LinuxI2cDdcReader.DoesEdidMatchMonitor(d.EdidModel, m.Id) ||
                         LinuxI2cDdcReader.DoesEdidMatchMonitor(d.EdidModel, m.DisplayName))));
                if (!hasUnmatchedExternal)
                    continue;

                // Dodajemy wyłącznie monitory, których nie zwrócił już KDE PowerDevil.
                var existingExternal = result.Where(m => !m.Id.StartsWith("sysfs:", StringComparison.Ordinal)).ToList();
                monitors = backend.ListMonitors()
                    .Where(ddcMon => !existingExternal.Any(kdeMon =>
                        string.Equals(kdeMon.DisplayName, ddcMon.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                        connectedExternal.Any(d =>
                            !string.IsNullOrWhiteSpace(d.EdidModel) &&
                            (LinuxI2cDdcReader.DoesEdidMatchMonitor(d.EdidModel, ddcMon.DisplayName) ||
                             LinuxI2cDdcReader.DoesEdidMatchMonitor(d.EdidModel, ddcMon.Id)) &&
                            (LinuxI2cDdcReader.DoesEdidMatchMonitor(d.EdidModel, kdeMon.Id) ||
                             LinuxI2cDdcReader.DoesEdidMatchMonitor(d.EdidModel, kdeMon.DisplayName)))))
                    .ToList();
            }
            else
            {
                monitors = backend.ListMonitors().ToList();
            }

            result.AddRange(monitors);
        }

        if (disabledWmi is { Count: > 0 })
        {
            for (int i = 0; i < result.Count; i++)
            {
                if (result[i].Id.StartsWith("wmi:", StringComparison.Ordinal) &&
                    disabledWmi.Contains(result[i].Id[4..]))
                {
                    result[i] = result[i] with { IsActive = false };
                }
            }
        }

        if (connectedExternal != null)
        {
            var externalMonitors = result.Where(m => !m.Id.StartsWith("sysfs:", StringComparison.Ordinal)).ToList();
            foreach (var (connector, _, edidModel) in connectedExternal)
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

    internal static bool DoesWindowsInterfaceMatchWmi(string? deviceInterfaceId, string? wmiInstanceName)
    {
        if (string.IsNullOrWhiteSpace(deviceInterfaceId) || string.IsNullOrWhiteSpace(wmiInstanceName))
            return false;

        // Format EDD_GET_DEVICE_INTERFACE_NAME: "\\?\DISPLAY#LEN40A9#4&12345&0&UID8388688#{e6f07b5f-...}"
        // Format WMI InstanceName:              "DISPLAY\LEN40A9\4&12345&0&UID8388688_0"
        string iface = deviceInterfaceId.Trim();
        string wmi = wmiInstanceName.Trim();

        int qIdx = iface.IndexOf('#');
        int guidIdx = iface.LastIndexOf("#{", StringComparison.Ordinal);
        if (qIdx >= 0 && guidIdx > qIdx)
        {
            string ifaceCore = iface[(qIdx + 1)..guidIdx].Replace('#', '\\');
            string wmiCore = wmi.StartsWith(@"DISPLAY\", StringComparison.OrdinalIgnoreCase) ? wmi[8..] : wmi;
            int suffixIdx = wmiCore.LastIndexOf('_');
            if (suffixIdx > 0 && wmiCore[(suffixIdx + 1)..].All(char.IsDigit))
                wmiCore = wmiCore[..suffixIdx];
            if (ifaceCore.Length > 0 && string.Equals(ifaceCore, wmiCore, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // Fallback dla legacy DeviceID typu "MONITOR\LEN40A9\{...}\0001": porównujemy sam identyfikator modelu PnP.
        var ifaceParts = iface.Replace('#', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var wmiParts = wmi.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (ifaceParts.Length >= 2 && wmiParts.Length >= 2)
        {
            string ifaceModel = ifaceParts[0].Equals("MONITOR", StringComparison.OrdinalIgnoreCase) ? ifaceParts[1]
                : ifaceParts[0].Contains("DISPLAY", StringComparison.OrdinalIgnoreCase) ? ifaceParts[1] : "";
            string wmiModel = wmiParts[0].Equals("DISPLAY", StringComparison.OrdinalIgnoreCase) ? wmiParts[1] : "";
            if (ifaceModel.Length >= 3 && string.Equals(ifaceModel, wmiModel, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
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
        if (ct.IsCancellationRequested || Interlocked.CompareExchange(ref _benchmarkActive, 1, 0) != 0)
            return new BrightnessBenchmarkResult(false, 0, 0, 0, 0, 3);

        const int steps = 3;
        const int stepTimeoutMs = 5000;

        int? original = null;
        int baseVal = 50;
        bool wroteAny = false;
        var timings = new List<double>(steps);
        int verified = 0;

        LinuxI2cDdcReader.I2cSession? i2cSession = null;
        DdcBrightnessBackend.BenchmarkSession? ddcSession = null;
        try
        {
            // Dla monitorów KDE z uprawnieniami do /dev/i2c-* właściwość D-Bus w PowerDevil jest buforowana
            // i aktualizuje się natychmiast po SetBrightness (zanim zapisze się fizyczne DDC/CI).
            // Jeśli mamy dostęp do I2C, odczytujemy rzeczywisty VCP 0x10 prosto z monitora.
            string? i2cBus = OperatingSystem.IsLinux()
                             && monitorId.StartsWith("kde:", StringComparison.Ordinal)
                             && LinuxI2cPermissions.HasI2cAccess()
                ? LinuxI2cDdcReader.FindBrightnessBus(monitorId)
                : null;

            i2cSession = i2cBus != null ? LinuxI2cDdcReader.OpenSession(i2cBus) : null;
            ddcSession = OperatingSystem.IsWindows()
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

            original = ReadBrightness() ?? GetBrightness(monitorId);
            baseVal = original ?? 50;
            int altVal = baseVal >= 50 ? Math.Max(0, baseVal - 20) : Math.Min(100, baseVal + 20);
            int[] targets = { altVal, baseVal, altVal };

            var sw = new Stopwatch();
            foreach (int target in targets)
            {
                if (ct.IsCancellationRequested)
                    return new BrightnessBenchmarkResult(false, 0, 0, 0, verified, steps);

                sw.Restart();
                if (!WriteBrightness(target))
                    return new BrightnessBenchmarkResult(false, 0, 0, 0, verified, steps);
                wroteAny = true;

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

            if (verified == 0 || timings.Count == 0)
            {
                double failAvg = timings.Count > 0 ? timings.Average() : 0;
                double failMax = timings.Count > 0 ? timings.Max() : 0;
                return new BrightnessBenchmarkResult(false, failAvg, failMax, 0, 0, steps);
            }

            double avgMs = timings.Average();
            double maxMs = timings.Max();
            int recommended = maxMs < 200 ? 0 : (int)Math.Ceiling(maxMs * 1.25 / 1000.0);
            return new BrightnessBenchmarkResult(true, avgMs, maxMs, Math.Clamp(recommended, 0, 600), verified, steps);
        }
        finally
        {
            if (wroteAny)
            {
                int restore = original ?? baseVal;
                if (OperatingSystem.IsWindows() && ddcSession != null)
                    ddcSession.Apply(restore);
                else
                    Apply(restore, monitorId);
            }
            i2cSession?.Dispose();
            if (OperatingSystem.IsWindows())
                ddcSession?.Dispose();
            Interlocked.Exchange(ref _benchmarkActive, 0);
        }
    }
}

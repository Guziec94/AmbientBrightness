using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

/// <summary>Sterowanie jasnością zewnętrznych monitorów przez DDC/CI (dxva2.dll).</summary>
[SupportedOSPlatform("windows")]
public sealed class DdcBrightnessBackend : IBrightnessBackend
{
    public string Prefix => "ddc:";

    private readonly object _rangeLock = new();
    private Dictionary<string, (uint Min, uint Max)> _cachedRanges = new(StringComparer.Ordinal);

    public IEnumerable<MonitorOption> ListMonitors() => ListMonitors(Array.Empty<string>(), out _);

    internal List<MonitorOption> ListMonitors(IReadOnlyCollection<string> wmiInstanceNames, out HashSet<string> disabledWmiInstances)
    {
        var result = new List<MonitorOption>();
        var ranges = new Dictionary<string, (uint Min, uint Max)>(StringComparer.Ordinal);
        var activeAdapters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        disabledWmiInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ForEachDdcMonitor((deviceName, i, m) =>
        {
            if (!string.IsNullOrEmpty(deviceName))
                activeAdapters.Add(deviceName);

            string key = $"{deviceName}#{i}";
            string desc = string.IsNullOrWhiteSpace(m.szPhysicalMonitorDescription)
                ? Strings.Monitor_External
                : m.szPhysicalMonitorDescription.Trim();
            string suffix = string.IsNullOrEmpty(deviceName) ? "" : $" ({deviceName})";

            if (MonitorNative.GetMonitorBrightness(m.hPhysicalMonitor, out uint min, out _, out uint max) && max > min)
            {
                ranges[key] = (min, max);
                result.Add(new MonitorOption($"{Prefix}{key}", $"{desc}{suffix}"));
                return true;
            }

            // Monitory bez DDC/CI zgłaszamy jako nieobsługiwane — pomijamy ekran wbudowany obsługiwany przez WMI.
            string? monInterfaceId = TryGetMonitorDeviceId(deviceName, (uint)i);
            if (!MatchesAnyWmiInstance(monInterfaceId, wmiInstanceNames))
                result.Add(new MonitorOption($"unsupported:{key}", $"{desc}{suffix}", IsActive: false, IsSupported: false));
            return true;
        });

        // Wykrywanie podłączonych, lecz wyłączonych w ustawieniach Windows ekranów (brak HMONITOR).
        foreach (var (adapterName, monDesc, monId) in EnumerateInactiveConnectedMonitors(activeAdapters))
        {
            string? matchedWmi = wmiInstanceNames.FirstOrDefault(w => BrightnessController.DoesWindowsInterfaceMatchWmi(monId, w));
            if (matchedWmi != null)
            {
                disabledWmiInstances.Add(matchedWmi);
                continue;
            }

            string desc = string.IsNullOrWhiteSpace(monDesc) ? Strings.Monitor_External : monDesc.Trim();
            result.Add(new MonitorOption($"disabled:{adapterName}#0", $"{desc} ({adapterName})", IsActive: false, IsSupported: true));
        }

        lock (_rangeLock)
            _cachedRanges = ranges;
        return result;
    }

    private static bool MatchesAnyWmiInstance(string? deviceInterfaceId, IReadOnlyCollection<string> wmiInstanceNames) =>
        wmiInstanceNames.Count > 0 && wmiInstanceNames.Any(w => BrightnessController.DoesWindowsInterfaceMatchWmi(deviceInterfaceId, w));

    private static string? TryGetMonitorDeviceId(string adapterName, uint monitorIndex)
    {
        if (string.IsNullOrEmpty(adapterName)) return null;
        try
        {
            var mon = new MonitorNative.DISPLAY_DEVICE { cb = Marshal.SizeOf<MonitorNative.DISPLAY_DEVICE>() };
            if (MonitorNative.EnumDisplayDevices(adapterName, monitorIndex, ref mon, MonitorNative.EDD_GET_DEVICE_INTERFACE_NAME) &&
                !string.IsNullOrWhiteSpace(mon.DeviceID))
                return mon.DeviceID;

            mon = new MonitorNative.DISPLAY_DEVICE { cb = Marshal.SizeOf<MonitorNative.DISPLAY_DEVICE>() };
            if (MonitorNative.EnumDisplayDevices(adapterName, monitorIndex, ref mon, 0) &&
                !string.IsNullOrWhiteSpace(mon.DeviceID))
                return mon.DeviceID;
        }
        catch { /* ignoruj błędy Win32 */ }
        return null;
    }

    private static List<(string AdapterName, string? Description, string? DeviceId)> EnumerateInactiveConnectedMonitors(
        HashSet<string> activeAdapters)
    {
        var result = new List<(string, string?, string?)>();
        try
        {
            for (uint i = 0; ; i++)
            {
                var adapter = new MonitorNative.DISPLAY_DEVICE { cb = Marshal.SizeOf<MonitorNative.DISPLAY_DEVICE>() };
                if (!MonitorNative.EnumDisplayDevices(null, i, ref adapter, 0))
                    break;

                if ((adapter.StateFlags & MonitorNative.DISPLAY_DEVICE_MIRRORING_DRIVER) != 0)
                    continue;
                if ((adapter.StateFlags & MonitorNative.DISPLAY_DEVICE_ACTIVE) != 0 ||
                    activeAdapters.Contains(adapter.DeviceName))
                    continue;

                var mon = new MonitorNative.DISPLAY_DEVICE { cb = Marshal.SizeOf<MonitorNative.DISPLAY_DEVICE>() };
                if (!MonitorNative.EnumDisplayDevices(adapter.DeviceName, 0, ref mon, MonitorNative.EDD_GET_DEVICE_INTERFACE_NAME))
                    continue;

                if ((mon.StateFlags & MonitorNative.DISPLAY_DEVICE_ACTIVE) != 0)
                    continue;
                if (string.IsNullOrWhiteSpace(mon.DeviceID))
                    continue;

                result.Add((adapter.DeviceName, mon.DeviceString, mon.DeviceID));
            }
        }
        catch { /* ignoruj błędy Win32 */ }
        return result;
    }

    public int Apply(int percent, string? targetKey)
    {
        int count = 0;
        ForEachDdcMonitor((deviceName, i, m) =>
        {
            string key = $"{deviceName}#{i}";
            if (targetKey != null && !string.Equals(key, targetKey, StringComparison.Ordinal))
                return true;

            uint min = 0, max = 0;
            bool hasCached;
            lock (_rangeLock)
            {
                if (_cachedRanges.TryGetValue(key, out var cached) && cached.Max > cached.Min)
                {
                    min = cached.Min;
                    max = cached.Max;
                    hasCached = true;
                }
                else
                {
                    hasCached = false;
                }
            }
            if (!hasCached)
            {
                if (!MonitorNative.GetMonitorBrightness(m.hPhysicalMonitor, out min, out _, out max) || max <= min)
                    return targetKey == null;
                lock (_rangeLock)
                    _cachedRanges[key] = (min, max);
            }

            uint value = (uint)Math.Round(min + (max - min) * percent / 100.0);
            if (MonitorNative.SetMonitorBrightness(m.hPhysicalMonitor, value))
                count++;
            else
                lock (_rangeLock)
                    _cachedRanges.Remove(key);
            return targetKey == null;
        });
        return count;
    }

    public int? GetBrightness(string targetKey)
    {
        int? result = null;
        ForEachDdcMonitor((deviceName, i, m) =>
        {
            string key = $"{deviceName}#{i}";
            if (!string.Equals(key, targetKey, StringComparison.Ordinal))
                return true;

            if (MonitorNative.GetMonitorBrightness(m.hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
            {
                lock (_rangeLock)
                    _cachedRanges[key] = (min, max);
                result = (int)Math.Round((cur - min) * 100.0 / (max - min));
            }
            return false;
        });
        return result;
    }

    internal sealed class BenchmarkSession : IDisposable
    {
        private readonly MonitorNative.PHYSICAL_MONITOR[] _physical;
        private readonly int _index;
        private readonly uint _min;
        private readonly uint _max;

        public BenchmarkSession(MonitorNative.PHYSICAL_MONITOR[] physical, int index, uint min, uint max)
        {
            _physical = physical;
            _index = index;
            _min = min;
            _max = max;
        }

        public bool Apply(int percent)
        {
            uint value = (uint)Math.Round(_min + (_max - _min) * Math.Clamp(percent, 0, 100) / 100.0);
            return MonitorNative.SetMonitorBrightness(_physical[_index].hPhysicalMonitor, value);
        }

        public int? GetBrightness()
        {
            if (!MonitorNative.GetMonitorBrightness(_physical[_index].hPhysicalMonitor, out uint min, out uint cur, out uint max) || max <= min)
                return null;
            return (int)Math.Round((cur - min) * 100.0 / (max - min));
        }

        public void Dispose() => MonitorNative.DestroyPhysicalMonitors((uint)_physical.Length, _physical);
    }

    internal BenchmarkSession? OpenBenchmarkSession(string targetKey)
    {
        var monitors = new List<IntPtr>();
        MonitorNative.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr h, IntPtr hdc, ref MonitorNative.RECT r, IntPtr data) => { monitors.Add(h); return true; },
            IntPtr.Zero);

        foreach (var hMonitor in monitors)
        {
            string deviceName = GetDeviceName(hMonitor);
            if (!MonitorNative.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint n) || n == 0) continue;

            var physical = new MonitorNative.PHYSICAL_MONITOR[n];
            if (!MonitorNative.GetPhysicalMonitorsFromHMONITOR(hMonitor, n, physical)) continue;

            for (int i = 0; i < physical.Length; i++)
            {
                if (!string.Equals($"{deviceName}#{i}", targetKey, StringComparison.Ordinal))
                    continue;

                if (MonitorNative.GetMonitorBrightness(physical[i].hPhysicalMonitor, out uint min, out _, out uint max) && max > min)
                {
                    lock (_rangeLock)
                        _cachedRanges[targetKey] = (min, max);
                    return new BenchmarkSession(physical, i, min, max);
                }

                MonitorNative.DestroyPhysicalMonitors(n, physical);
                return null;
            }

            MonitorNative.DestroyPhysicalMonitors(n, physical);
        }

        return null;
    }

    private static void ForEachDdcMonitor(Func<string, int, MonitorNative.PHYSICAL_MONITOR, bool> action)
    {
        var monitors = new List<IntPtr>();
        MonitorNative.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr h, IntPtr hdc, ref MonitorNative.RECT r, IntPtr data) => { monitors.Add(h); return true; },
            IntPtr.Zero);

        foreach (var hMonitor in monitors)
        {
            string deviceName = GetDeviceName(hMonitor);
            if (!MonitorNative.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint n) || n == 0) continue;

            var physical = new MonitorNative.PHYSICAL_MONITOR[n];
            if (!MonitorNative.GetPhysicalMonitorsFromHMONITOR(hMonitor, n, physical)) continue;

            bool keepGoing = true;
            try
            {
                for (int i = 0; i < physical.Length; i++)
                {
                    if (!action(deviceName, i, physical[i]))
                    {
                        keepGoing = false;
                        break;
                    }
                }
            }
            finally
            {
                MonitorNative.DestroyPhysicalMonitors(n, physical);
            }

            if (!keepGoing) break;
        }
    }

    private static string GetDeviceName(IntPtr hMonitor)
    {
        var info = new MonitorNative.MONITORINFOEX { cbSize = Marshal.SizeOf<MonitorNative.MONITORINFOEX>() };
        return MonitorNative.GetMonitorInfo(hMonitor, ref info) ? info.szDevice.Trim() : "";
    }
}

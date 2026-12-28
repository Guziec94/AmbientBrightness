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

    public IEnumerable<MonitorOption> ListMonitors()
    {
        var result = new List<MonitorOption>();
        var ranges = new Dictionary<string, (uint Min, uint Max)>(StringComparer.Ordinal);
        ForEachDdcMonitor((deviceName, i, m) =>
        {
            if (!MonitorNative.GetMonitorBrightness(m.hPhysicalMonitor, out uint min, out _, out uint max) || max <= min)
                return true;

            string key = $"{deviceName}#{i}";
            ranges[key] = (min, max);

            string desc = string.IsNullOrWhiteSpace(m.szPhysicalMonitorDescription)
                ? Strings.Monitor_External
                : m.szPhysicalMonitorDescription.Trim();
            string suffix = string.IsNullOrEmpty(deviceName) ? "" : $" ({deviceName})";
            result.Add(new MonitorOption($"{Prefix}{key}", $"{desc}{suffix}"));
            return true;
        });
        lock (_rangeLock)
            _cachedRanges = ranges;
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

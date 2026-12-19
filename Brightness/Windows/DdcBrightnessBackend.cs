using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

/// <summary>Sterowanie jasnością zewnętrznych monitorów przez DDC/CI (dxva2.dll).</summary>
[SupportedOSPlatform("windows")]
public sealed class DdcBrightnessBackend : IBrightnessBackend
{
    public string Prefix => "ddc:";

    public IEnumerable<MonitorOption> ListMonitors()
    {
        var result = new List<MonitorOption>();
        ForEachDdcMonitor((deviceName, i, m) =>
        {
            if (!MonitorNative.GetMonitorBrightness(m.hPhysicalMonitor, out uint min, out _, out uint max) || max <= min)
                return;

            string desc = string.IsNullOrWhiteSpace(m.szPhysicalMonitorDescription)
                ? Strings.Monitor_External
                : m.szPhysicalMonitorDescription.Trim();
            string suffix = string.IsNullOrEmpty(deviceName) ? "" : $" ({deviceName})";
            result.Add(new MonitorOption($"{Prefix}{deviceName}#{i}", $"{desc}{suffix}"));
        });
        return result;
    }

    public int Apply(int percent, string? targetKey)
    {
        int count = 0;
        ForEachDdcMonitor((deviceName, i, m) =>
        {
            if (targetKey != null && !string.Equals($"{deviceName}#{i}", targetKey, StringComparison.Ordinal))
                return;

            if (!MonitorNative.GetMonitorBrightness(m.hPhysicalMonitor, out uint min, out _, out uint max) || max <= min)
                return;

            uint value = (uint)Math.Round(min + (max - min) * percent / 100.0);
            if (MonitorNative.SetMonitorBrightness(m.hPhysicalMonitor, value)) count++;
        });
        return count;
    }

    public int? GetBrightness(string targetKey)
    {
        int? result = null;
        ForEachDdcMonitor((deviceName, i, m) =>
        {
            if (result != null || !string.Equals($"{deviceName}#{i}", targetKey, StringComparison.Ordinal))
                return;

            if (!MonitorNative.GetMonitorBrightness(m.hPhysicalMonitor, out uint min, out uint cur, out uint max) || max <= min)
                return;

            result = (int)Math.Round((cur - min) * 100.0 / (max - min));
        });
        return result;
    }

    private static void ForEachDdcMonitor(Action<string, int, MonitorNative.PHYSICAL_MONITOR> action)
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

            try
            {
                for (int i = 0; i < physical.Length; i++)
                    action(deviceName, i, physical[i]);
            }
            finally
            {
                MonitorNative.DestroyPhysicalMonitors(n, physical);
            }
        }
    }

    private static string GetDeviceName(IntPtr hMonitor)
    {
        var info = new MonitorNative.MONITORINFOEX { cbSize = Marshal.SizeOf<MonitorNative.MONITORINFOEX>() };
        return MonitorNative.GetMonitorInfo(hMonitor, ref info) ? info.szDevice.Trim() : "";
    }
}

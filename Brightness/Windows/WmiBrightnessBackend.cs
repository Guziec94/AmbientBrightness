using System.Management;
using System.Runtime.Versioning;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

/// <summary>Sterowanie jasnością wbudowanego ekranu laptopa przez WMI.</summary>
[SupportedOSPlatform("windows")]
public sealed class WmiBrightnessBackend : IBrightnessBackend
{
    public string Prefix => "wmi:";

    public IEnumerable<MonitorOption> ListMonitors()
    {
        var result = new List<MonitorOption>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"root\WMI"),
                new ObjectQuery("SELECT * FROM WmiMonitorBrightnessMethods"));

            int idx = 0;
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    string instance = obj["InstanceName"]?.ToString() ?? idx.ToString();
                    string label = idx == 0 ? Strings.Monitor_Builtin : $"{Strings.Monitor_Builtin} #{idx + 1}";
                    result.Add(new MonitorOption($"{Prefix}{instance}", label));
                    idx++;
                }
            }
        }
        catch { /* brak WMI lub brak ekranu laptopa */ }
        return result;
    }

    public int Apply(int percent, string? targetKey)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"root\WMI"),
                new ObjectQuery("SELECT * FROM WmiMonitorBrightnessMethods"));

            int count = 0;
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    if (targetKey != null)
                    {
                        string instance = obj["InstanceName"]?.ToString() ?? "";
                        if (!string.Equals(instance, targetKey, StringComparison.Ordinal))
                            continue;
                    }

                    obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
                    count++;
                    if (targetKey != null) break;
                }
            }
            return count;
        }
        catch { return 0; }
    }

    public int? GetBrightness(string targetKey)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"root\WMI"),
                new ObjectQuery("SELECT * FROM WmiMonitorBrightness"));

            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    string instance = obj["InstanceName"]?.ToString() ?? "";
                    if (!string.Equals(instance, targetKey, StringComparison.Ordinal))
                        continue;

                    return Convert.ToInt32(obj["CurrentBrightness"]);
                }
            }
        }
        catch { /* brak WMI lub brak ekranu laptopa */ }
        return null;
    }
}

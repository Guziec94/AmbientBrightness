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
            string query = targetKey != null
                ? $"SELECT * FROM WmiMonitorBrightnessMethods WHERE InstanceName = '{EscapeWql(targetKey)}'"
                : "SELECT * FROM WmiMonitorBrightnessMethods";
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"root\WMI"),
                new ObjectQuery(query));

            int count = 0;
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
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
                new ObjectQuery($"SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE InstanceName = '{EscapeWql(targetKey)}'"));

            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                    return Convert.ToInt32(obj["CurrentBrightness"]);
            }
        }
        catch { /* brak WMI lub brak ekranu laptopa */ }
        return null;
    }

    private static string EscapeWql(string value) =>
        value.Replace("\\", "\\\\").Replace("'", "\\'");
}

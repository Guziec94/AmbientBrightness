using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AmbientBrightness.Platform;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Brightness;

/// <summary>
/// Sterowanie jasnością zewnętrznych monitorów na KDE Plasma 6 przez D-Bus (org.kde.ScreenBrightness).
/// Działa bez zainstalowanego CLI ddcutil i bez dodatkowych uprawnień do /dev/i2c-*.
/// </summary>
public sealed class KdeScreenBrightnessBackend : IBrightnessBackend
{
    private const string Service = "org.kde.ScreenBrightness";
    private const string RootPath = "/org/kde/ScreenBrightness";
    private const string DisplayInterface = "org.kde.ScreenBrightness.Display";
    private const int DefaultMaxBrightness = 10000;
    private const string SuppressIndicatorFlag = "1";

    private static readonly Regex QuotedStringRegex = new("\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.Compiled);
    private static readonly Regex UnsafeKeyCharsRegex = new("[^a-zA-Z0-9._-]+", RegexOptions.Compiled);

    public string Prefix => "kde:";

    private readonly object _cacheLock = new();
    private Dictionary<string, int> _cachedMaxBrightness = new(StringComparer.Ordinal);
    private Dictionary<string, string> _keyToDbusName = new(StringComparer.Ordinal);

    internal readonly record struct DisplayProperties(string? Label, bool? IsInternal, int? Brightness, int? MaxBrightness);

    public IEnumerable<MonitorOption> ListMonitors() =>
        ListMonitors(LinuxI2cDdcReader.GetConnectedExternalDisplays());

    internal List<MonitorOption> ListMonitors(
        IReadOnlyList<(string Connector, string? BusPath, string? EdidModel)> connectedExternal)
    {
        var result = new List<MonitorOption>();
        var maxByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var dbusByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);

        string? namesOutput = ProcessRunner.Run("busctl", new[]
        {
            "--user", "get-property", Service, RootPath, Service, "DisplaysDBusNames"
        }, timeoutMs: 2000);

        if (!string.IsNullOrWhiteSpace(namesOutput))
        {
            foreach (string displayName in ParseDisplayNames(namesOutput))
            {
                DisplayProperties? props = ReadDisplayProperties(displayName);
                if (props is null) continue;

                // Ekran wbudowany obsługuje LinuxBacklightBackend (zachowuje istniejące profile sysfs:*)
                if (props.Value.IsInternal == true) continue;

                string stableKey = BuildStableKey(props.Value.Label, displayName, usedKeys);
                // PowerDevil potrafi przez kilkanaście sekund po odłączeniu trzymać nieaktualny wpis D-Bus.
                // Weryfikujemy go względem aktualnie podłączonych zewnętrznych złączy DRM/EDID.
                if (!IsStillConnected(props.Value.Label, stableKey, connectedExternal))
                    continue;

                int max = props.Value.MaxBrightness is { } m && m > 0 ? m : DefaultMaxBrightness;
                maxByKey[stableKey] = max;
                dbusByKey[stableKey] = displayName;

                string label = !string.IsNullOrWhiteSpace(props.Value.Label)
                    ? props.Value.Label!
                    : $"{Strings.Monitor_External} ({displayName})";

                result.Add(new MonitorOption($"{Prefix}{stableKey}", label));
            }
        }

        lock (_cacheLock)
        {
            _cachedMaxBrightness = maxByKey;
            _keyToDbusName = dbusByKey;
        }

        return result;
    }

    public int Apply(int percent, string? targetKey)
    {
        List<(string DbusName, int Max)> targets;
        if (targetKey != null)
        {
            string? dbusName = ResolveDbusName(targetKey);
            if (dbusName is null) return 0;
            int max = GetOrFetchMaxBrightness(targetKey, dbusName);
            targets = new List<(string, int)> { (dbusName, max) };
        }
        else
        {
            lock (_cacheLock)
                targets = SnapshotCachedTargets();

            if (targets.Count == 0)
            {
                _ = ListMonitors();
                lock (_cacheLock)
                    targets = SnapshotCachedTargets();
            }
        }

        int clamped = Math.Clamp(percent, 0, 100);
        int count = 0;

        foreach (var (dbusName, max) in targets)
        {
            int value = (int)Math.Clamp(Math.Round(max * clamped / 100.0), 0, max);
            string valueStr = value.ToString(CultureInfo.InvariantCulture);

            if (ProcessRunner.Run("busctl", new[]
                {
                    "--user", "call",
                    Service,
                    $"{RootPath}/{dbusName}",
                    DisplayInterface,
                    "SetBrightness",
                    "iu",
                    valueStr,
                    SuppressIndicatorFlag
                }, timeoutMs: 2000) != null)
            {
                count++;
            }
            else if (targetKey == null)
            {
                lock (_cacheLock)
                {
                    _cachedMaxBrightness.Clear();
                    _keyToDbusName.Clear();
                }
            }
        }

        return count;
    }

    public int? GetBrightness(string targetKey)
    {
        string? dbusName = ResolveDbusName(targetKey);
        if (dbusName is null) return null;

        DisplayProperties? props = ReadDisplayProperties(dbusName);
        if (props?.Brightness is not { } cur || props.Value.MaxBrightness is not { } max || max <= 0)
            return null;

        lock (_cacheLock)
            _cachedMaxBrightness[targetKey] = max;

        return (int)Math.Clamp(Math.Round(cur * 100.0 / max), 0, 100);
    }

    private List<(string DbusName, int Max)> SnapshotCachedTargets()
    {
        var list = new List<(string, int)>(_keyToDbusName.Count);
        foreach (var (key, dbusName) in _keyToDbusName)
        {
            int max = _cachedMaxBrightness.TryGetValue(key, out int m) && m > 0 ? m : DefaultMaxBrightness;
            list.Add((dbusName, max));
        }
        return list;
    }

    private string? ResolveDbusName(string targetKey)
    {
        lock (_cacheLock)
        {
            if (_keyToDbusName.TryGetValue(targetKey, out string? cached))
                return cached;
        }

        _ = ListMonitors();

        lock (_cacheLock)
        {
            if (_keyToDbusName.TryGetValue(targetKey, out string? refreshed))
                return refreshed;
        }

        // Zgodność wsteczna ze starymi kluczami typu "kde:display1"
        return targetKey.StartsWith("display", StringComparison.Ordinal) ? targetKey : null;
    }

    private int GetOrFetchMaxBrightness(string targetKey, string dbusName)
    {
        lock (_cacheLock)
        {
            if (_cachedMaxBrightness.TryGetValue(targetKey, out int cached) && cached > 0)
                return cached;
        }

        DisplayProperties? props = ReadDisplayProperties(dbusName);
        if (props?.MaxBrightness is { } max && max > 0)
        {
            lock (_cacheLock)
                _cachedMaxBrightness[targetKey] = max;
            return max;
        }

        return DefaultMaxBrightness;
    }

    internal static bool IsStillConnected(
        string? label,
        string stableKey,
        IReadOnlyList<(string Connector, string? BusPath, string? EdidModel)> connectedExternal)
    {
        if (connectedExternal.Count == 0)
            return false;

        // Jeśli choć jeden podłączony ekran nie udostępnia nazwy w EDID, nie odfiltrowujemy w ciemno.
        if (connectedExternal.Any(d => string.IsNullOrWhiteSpace(d.EdidModel)))
            return true;

        foreach (var (_, _, edidModel) in connectedExternal)
        {
            if (LinuxI2cDdcReader.DoesEdidMatchMonitor(edidModel, label) ||
                LinuxI2cDdcReader.DoesEdidMatchMonitor(edidModel, stableKey))
                return true;
        }

        return false;
    }

    internal static string BuildStableKey(string? label, string fallbackDbusName, HashSet<string> usedKeys)
    {
        string baseKey = string.IsNullOrWhiteSpace(label)
            ? fallbackDbusName
            : UnsafeKeyCharsRegex.Replace(label.Trim(), "_").Trim('_');

        if (string.IsNullOrEmpty(baseKey))
            baseKey = fallbackDbusName;

        string candidate = baseKey;
        int suffix = 2;
        while (!usedKeys.Add(candidate))
            candidate = $"{baseKey}#{suffix++}";

        return candidate;
    }

    private static DisplayProperties? ReadDisplayProperties(string displayName)
    {
        string? output = ProcessRunner.Run("busctl", new[]
        {
            "--user", "introspect",
            Service,
            $"{RootPath}/{displayName}",
            DisplayInterface
        }, timeoutMs: 2000);

        return string.IsNullOrWhiteSpace(output) ? null : ParseDisplayProperties(output);
    }

    internal static List<string> ParseDisplayNames(string output)
    {
        var result = new List<string>();
        foreach (Match match in QuotedStringRegex.Matches(output))
        {
            string name = UnescapeBusctlString(match.Groups[1].Value).Trim();
            if (name.Length > 0 && !result.Contains(name, StringComparer.Ordinal))
                result.Add(name);
        }
        return result;
    }

    internal static DisplayProperties ParseDisplayProperties(string introspectOutput)
    {
        string? label = null;
        bool? isInternal = null;
        int? brightness = null;
        int? maxBrightness = null;

        foreach (string rawLine in introspectOutput.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith('.')) continue;

            if (line.StartsWith(".Label ", StringComparison.Ordinal))
            {
                var match = QuotedStringRegex.Match(line);
                if (match.Success)
                    label = UnescapeBusctlString(match.Groups[1].Value);
            }
            else if (line.StartsWith(".IsInternal ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 && bool.TryParse(parts[3], out bool flag))
                    isInternal = flag;
            }
            else if (line.StartsWith(".Brightness ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cur))
                    brightness = cur;
            }
            else if (line.StartsWith(".MaxBrightness ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int max))
                    maxBrightness = max;
            }
        }

        return new DisplayProperties(label, isInternal, brightness, maxBrightness);
    }

    private static string UnescapeBusctlString(string value)
    {
        if (!value.Contains('\\')) return value;

        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
                sb.Append(value[++i]);
            else
                sb.Append(value[i]);
        }
        return sb.ToString();
    }
}

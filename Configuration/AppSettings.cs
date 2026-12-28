using System.Text.Json;

namespace AmbientBrightness.Configuration;

public sealed class AppSettings
{
    public const string AllMonitors = "all";

    public bool Enabled { get; set; } = true;
    public double IntervalSeconds { get; set; } = 15;
    public int CameraIndex { get; set; } = 0;
    public string CameraName { get; set; } = "";
    public int CameraWidth { get; set; } = 0;
    public int CameraHeight { get; set; } = 0;
    public int CameraFps { get; set; } = 0;
    public string SelectedMonitor { get; set; } = AllMonitors;
    public string Theme { get; set; } = "system"; // "system" | "light" | "dark"
    public string Language { get; set; } = "pl";  // "pl" | "en"

    /// <summary>Punkty krzywej (legacy fallback gdy MonitorProfiles nie zawiera danego monitora).</summary>
    public List<CurvePoint> Curve { get; set; } = new() { new(25, 25), new(230, 75) };

    /// <summary>Ustawienia (aktywacja + krzywa) per identyfikator monitora.</summary>
    public Dictionary<string, MonitorProfile> MonitorProfiles { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Zwraca zapisany profil monitora lub tworzy domyślny (z migracją legacy SelectedMonitor/Curve).</summary>
    public MonitorProfile GetMonitorProfile(string monitorId)
    {
        if (MonitorProfiles.TryGetValue(monitorId, out var existing))
            return existing;

        bool enabled = string.IsNullOrWhiteSpace(SelectedMonitor)
                       || SelectedMonitor == AllMonitors
                       || string.Equals(SelectedMonitor, monitorId, StringComparison.Ordinal);

        return new MonitorProfile
        {
            Enabled = enabled,
            Curve = Curve is { Count: >= 2 }
                ? new List<CurvePoint>(Curve)
                : new List<CurvePoint> { new(25, 25), new(230, 75) },
        };
    }

    /// <summary>Waga nowego pomiaru w wygładzaniu (0.05 = bardzo płynnie, 1 = bez wygładzania).</summary>
    public double Smoothing { get; set; } = 0.5;

    /// <summary>Minimalna zmiana jasności (w p.p.), która uruchamia aktualizację monitora (0–20).</summary>
    public int Hysteresis { get; set; } = 2;

    /// <summary>Stała (manualna) ekspozycja kamery, żeby auto-ekspozycja nie fałszowała pomiaru jasności.</summary>
    public double ExposureValue { get; set; } = -6;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AmbientBrightness");
    private static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { /* uszkodzony plik -> domyślne */ }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string json = JsonSerializer.Serialize(this, JsonOpts);
            string tmpPath = FilePath + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, FilePath, overwrite: true);
        }
        catch { /* brak uprawnień itp. - ignorujemy */ }
    }

    /// <summary>Przywraca wszystkie ustawienia do wartości domyślnych.</summary>
    public void ResetToDefaults()
    {
        var d = new AppSettings();
        Enabled = d.Enabled;
        IntervalSeconds = d.IntervalSeconds;
        CameraIndex = d.CameraIndex;
        CameraName = d.CameraName;
        CameraWidth = d.CameraWidth;
        CameraHeight = d.CameraHeight;
        CameraFps = d.CameraFps;
        SelectedMonitor = d.SelectedMonitor;
        Theme = d.Theme;
        Language = d.Language;
        Curve = d.Curve;
        MonitorProfiles = d.MonitorProfiles;
        Smoothing = d.Smoothing;
        Hysteresis = d.Hysteresis;
        ExposureValue = d.ExposureValue;
    }
}

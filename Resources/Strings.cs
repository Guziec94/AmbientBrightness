using System.Globalization;
using System.Resources;

namespace AmbientBrightness.Resources;

public static class Strings
{
    private static readonly ResourceManager Rm = new("AmbientBrightness.Resources.Strings", typeof(Strings).Assembly);
    private static CultureInfo _culture = CultureInfo.GetCultureInfo("pl");

    public static void SetLanguage(string? language)
    {
        string code = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "pl";
        _culture = CultureInfo.GetCultureInfo(code);
        CultureInfo.CurrentUICulture = _culture;
        CultureInfo.DefaultThreadCurrentUICulture = _culture;
    }

    private static string Get(string key) => Rm.GetString(key, _culture) ?? key;
    public static string Format(string key, params object[] args) => string.Format(_culture, Get(key), args);

    public static string AppName => Get(nameof(AppName));
    public static string GitHubUrl => Get(nameof(GitHubUrl));
    public static string PayPalUrl => Get(nameof(PayPalUrl));

    public static string Common_Save => Get(nameof(Common_Save));
    public static string Common_Ok => Get(nameof(Common_Ok));
    public static string Common_Yes => Get(nameof(Common_Yes));
    public static string Common_No => Get(nameof(Common_No));
    public static string Common_Default => Get(nameof(Common_Default));
    public static string Common_DefaultFem => Get(nameof(Common_DefaultFem));
    public static string Common_UnsavedChanges => Get(nameof(Common_UnsavedChanges));

    public static string Tray_Auto => Get(nameof(Tray_Auto));
    public static string Tray_CameraBusyDetails => Get(nameof(Tray_CameraBusyDetails));
    public static string Tray_ApplyNow => Get(nameof(Tray_ApplyNow));
    public static string Tray_Settings => Get(nameof(Tray_Settings));
    public static string Tray_About => Get(nameof(Tray_About));
    public static string Tray_Exit => Get(nameof(Tray_Exit));
    public static string Tray_Starting => Get(nameof(Tray_Starting));
    public static string Tray_CameraUnavailable => Get(nameof(Tray_CameraUnavailable));
    public static string Tray_CameraUnavailableTitle => Get(nameof(Tray_CameraUnavailableTitle));
    public static string Tray_CameraUnavailableMessage => Get(nameof(Tray_CameraUnavailableMessage));
    public static string Tray_CameraMultiAppHint => Get(nameof(Tray_CameraMultiAppHint));
    public static string Tray_CameraBusyTip(int percent) => Format(nameof(Tray_CameraBusyTip), percent);
    public static string Tray_StatusTip(double luma, int percent) => Format(nameof(Tray_StatusTip), luma, percent);

    public static string Settings_Title => Get(nameof(Settings_Title));
    public static string Settings_GroupAppearance => Get(nameof(Settings_GroupAppearance));
    public static string Settings_GroupBrightness => Get(nameof(Settings_GroupBrightness));
    public static string Settings_AutoAdjust => Get(nameof(Settings_AutoAdjust));
    public static string Settings_StartWithSystem => Get(nameof(Settings_StartWithSystem));
    public static string Settings_Interval => Get(nameof(Settings_Interval));
    public static string Settings_IntervalTooltip => Get(nameof(Settings_IntervalTooltip));
    public static string Settings_BenchmarkTooltip => Get(nameof(Settings_BenchmarkTooltip));
    public static string Settings_BenchmarkTitle => Get(nameof(Settings_BenchmarkTitle));
    public static string Settings_BenchmarkWarning => Get(nameof(Settings_BenchmarkWarning));
    public static string Settings_BenchmarkFailed => Get(nameof(Settings_BenchmarkFailed));
    public static string Settings_BenchmarkResult(string monitor, double avgMs, double maxMs, int verified, int total, int recommended) =>
        Format(nameof(Settings_BenchmarkResult), monitor, avgMs, maxMs, verified, total, recommended);
    public static string Settings_BenchmarkLineOk(string monitor, double avgMs, double maxMs, int verified, int total) =>
        Format(nameof(Settings_BenchmarkLineOk), monitor, avgMs, maxMs, verified, total);
    public static string Settings_BenchmarkLineFailed(string monitor) =>
        Format(nameof(Settings_BenchmarkLineFailed), monitor);
    public static string Settings_BenchmarkSummaryAll(string details, string slowestMonitor, int recommended) =>
        Format(nameof(Settings_BenchmarkSummaryAll), details, slowestMonitor, recommended);
    public static string Settings_Smoothing => Get(nameof(Settings_Smoothing));
    public static string Settings_SmoothingTooltip => Get(nameof(Settings_SmoothingTooltip));
    public static string Settings_Hysteresis => Get(nameof(Settings_Hysteresis));
    public static string Settings_HysteresisTooltip => Get(nameof(Settings_HysteresisTooltip));
    public static string Settings_Camera => Get(nameof(Settings_Camera));
    public static string Settings_CameraActive => Get(nameof(Settings_CameraActive));
    public static string Settings_CameraInactive => Get(nameof(Settings_CameraInactive));
    public static string Settings_Monitor => Get(nameof(Settings_Monitor));
    public static string Settings_MonitorsHeader => Get(nameof(Settings_MonitorsHeader));
    public static string Settings_RefreshMonitorsTooltip => Get(nameof(Settings_RefreshMonitorsTooltip));
    public static string Settings_ShowUnsupportedTooltip => Get(nameof(Settings_ShowUnsupportedTooltip));
    public static string Settings_MonitorEnabled => Get(nameof(Settings_MonitorEnabled));
    public static string Settings_MonitorDisabledHint => Get(nameof(Settings_MonitorDisabledHint));
    public static string Settings_MonitorUnsupported => Get(nameof(Settings_MonitorUnsupported));
    public static string Settings_MonitorUnsupportedHint => Get(nameof(Settings_MonitorUnsupportedHint));
    public static string Settings_NoMonitors => Get(nameof(Settings_NoMonitors));
    public static string Settings_Theme => Get(nameof(Settings_Theme));
    public static string Settings_ThemeSystem => Get(nameof(Settings_ThemeSystem));
    public static string Settings_ThemeLight => Get(nameof(Settings_ThemeLight));
    public static string Settings_ThemeDark => Get(nameof(Settings_ThemeDark));
    public static string Settings_Language => Get(nameof(Settings_Language));
    public static string Settings_CurveLabel => Get(nameof(Settings_CurveLabel));
    public static string Settings_MeasureHeader => Get(nameof(Settings_MeasureHeader));
    public static string Settings_Measure => Get(nameof(Settings_Measure));
    public static string Settings_Continuous => Get(nameof(Settings_Continuous));
    public static string Settings_ReadingEmpty => Get(nameof(Settings_ReadingEmpty));
    public static string Settings_ReadingMeasuring => Get(nameof(Settings_ReadingMeasuring));
    public static string Settings_ReadingUnavailable => Get(nameof(Settings_ReadingUnavailable));
    public static string Settings_ReadingValue(double luma, double percent) => Format(nameof(Settings_ReadingValue), luma, percent);
    public static string Settings_Debug => Get(nameof(Settings_Debug));
    public static string Settings_DebugNoData => Get(nameof(Settings_DebugNoData));
    public static string Settings_NoCameras => Get(nameof(Settings_NoCameras));
    public static string Settings_AboutTooltip => Get(nameof(Settings_AboutTooltip));
    public static string Settings_Reset => Get(nameof(Settings_Reset));
    public static string Settings_ResetTitle => Get(nameof(Settings_ResetTitle));
    public static string Settings_ResetConfirm => Get(nameof(Settings_ResetConfirm));

    public static string CameraSettings_Title => Get(nameof(CameraSettings_Title));
    public static string CameraSettings_Resolution => Get(nameof(CameraSettings_Resolution));
    public static string CameraSettings_Fps => Get(nameof(CameraSettings_Fps));
    public static string CameraSettings_Exposure => Get(nameof(CameraSettings_Exposure));
    public static string CameraSettings_LivePreview => Get(nameof(CameraSettings_LivePreview));
    public static string CameraSettings_SystemSettingsTooltip => Get(nameof(CameraSettings_SystemSettingsTooltip));
    public static string CameraSettings_SystemSettingsMissing => Get(nameof(CameraSettings_SystemSettingsMissing));
    public static string CameraSettings_Scanning => Get(nameof(CameraSettings_Scanning));
    public static string CameraSettings_NoModes => Get(nameof(CameraSettings_NoModes));
    public static string CameraSettings_PreviewEmpty => Get(nameof(CameraSettings_PreviewEmpty));
    public static string CameraSettings_PreviewOff => Get(nameof(CameraSettings_PreviewOff));
    public static string CameraSettings_PreviewStarting => Get(nameof(CameraSettings_PreviewStarting));
    public static string CameraSettings_PreviewUnavailable => Get(nameof(CameraSettings_PreviewUnavailable));
    public static string CameraSettings_PreviewError => Get(nameof(CameraSettings_PreviewError));
    public static string CameraSettings_DetectedCount(int count) => Format(nameof(CameraSettings_DetectedCount), count);
    public static string CameraSettings_PreviewInfo(int width, int height) => Format(nameof(CameraSettings_PreviewInfo), width, height);
    public static string CameraSettings_PreviewInfoFps(int width, int height, double fps) => Format(nameof(CameraSettings_PreviewInfoFps), width, height, fps);

    public static string About_Title => Get(nameof(About_Title));
    public static string About_Description => Get(nameof(About_Description));
    public static string About_MoreInfo => Get(nameof(About_MoreInfo));
    public static string About_SupportText => Get(nameof(About_SupportText));

    public static string Monitor_All => Get(nameof(Monitor_All));
    public static string Monitor_Builtin => Get(nameof(Monitor_Builtin));
    public static string Monitor_External => Get(nameof(Monitor_External));

    public static string LinuxI2c_Title => Get(nameof(LinuxI2c_Title));
    public static string LinuxI2c_Prompt => Get(nameof(LinuxI2c_Prompt));
    public static string LinuxI2c_Success => Get(nameof(LinuxI2c_Success));
    public static string LinuxI2c_Failed => Get(nameof(LinuxI2c_Failed));
    public static string LinuxI2c_FixButton => Get(nameof(LinuxI2c_FixButton));
    public static string LinuxI2c_FixButtonTooltipMissing => Get(nameof(LinuxI2c_FixButtonTooltipMissing));
    public static string LinuxI2c_FixButtonTooltipOk => Get(nameof(LinuxI2c_FixButtonTooltipOk));

    public static string Camera_FallbackName(int index) => Format(nameof(Camera_FallbackName), index);
    public static string Camera_DebugModeOpen => Get(nameof(Camera_DebugModeOpen));
    public static string Camera_DebugModeCold => Get(nameof(Camera_DebugModeCold));
    public static string Camera_DebugFormat(
        int index, string mode, double readMs,
        double width, double height, double fps, string fourCc,
        double autoExp, double exp, double gain,
        double brightness, double contrast) =>
        Format(nameof(Camera_DebugFormat), index, mode, readMs, width, height, fps, fourCc, autoExp, exp, gain, brightness, contrast);
}

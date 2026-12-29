using AmbientBrightness.Brightness;
using AmbientBrightness.Camera;
using AmbientBrightness.Configuration;
using AmbientBrightness.Platform;
using AmbientBrightness.Resources;
using AmbientBrightness.UI;

int passed = 0;

void Check(bool condition, string name)
{
    if (!condition) throw new Exception($"FAIL: {name}");
    Console.WriteLine($"PASS: {name}");
    passed++;
}

// ---------- BrightnessMapper ----------
{
    var s = new AppSettings { Curve = new List<CurvePoint>() };
    var def = BrightnessMapper.GetEffectiveCurve(s);
    Check(def.Count == 2 && def[0] == new CurvePoint(25, 25) && def[1] == new CurvePoint(230, 75),
        "GetEffectiveCurve falls back to default 2-point curve");

    var unsorted = new AppSettings
    {
        Curve = new List<CurvePoint> { new(300, 150), new(-10, -5), new(100, 50) }
    };
    var eff = BrightnessMapper.GetEffectiveCurve(unsorted);
    Check(eff[0] == new CurvePoint(0, 0) && eff[1] == new CurvePoint(100, 50) && eff[2] == new CurvePoint(255, 100),
        "GetEffectiveCurve sorts and clamps values");

    Check(Math.Abs(BrightnessMapper.EvaluateCurve(Array.Empty<CurvePoint>(), 100) - 50) < 0.001,
        "EvaluateCurve empty returns 50");
    Check(Math.Abs(BrightnessMapper.EvaluateCurve(new[] { new CurvePoint(80, 33) }, 10) - 33) < 0.001,
        "EvaluateCurve single point returns its brightness");
    Check(Math.Abs(BrightnessMapper.EvaluateCurve(eff, 0) - 0) < 0.001 &&
          Math.Abs(BrightnessMapper.EvaluateCurve(eff, 50) - 25) < 0.001 &&
          Math.Abs(BrightnessMapper.EvaluateCurve(eff, 255) - 100) < 0.001,
        "EvaluateCurve linear interpolation and endpoints");

    var flatTails = new[] { new CurvePoint(50, 20), new CurvePoint(150, 80) };
    Check(Math.Abs(BrightnessMapper.EvaluateCurve(flatTails, 0) - 20) < 0.001 &&
          Math.Abs(BrightnessMapper.EvaluateCurve(flatTails, 255) - 80) < 0.001,
        "EvaluateCurve clamps flat outside endpoints");

    var vertical = new[] { new CurvePoint(100, 20), new CurvePoint(100, 80), new CurvePoint(200, 100) };
    Check(Math.Abs(BrightnessMapper.EvaluateCurve(vertical, 100) - 20) < 0.001 &&
          Math.Abs(BrightnessMapper.EvaluateCurve(vertical, 150) - 90) < 0.001,
        "EvaluateCurve handles duplicate Luma step without NaN");
}

// ---------- AppSettings.GetMonitorProfile ----------
{
    var withProfiles = new AppSettings
    {
        MonitorProfiles = new Dictionary<string, MonitorProfile>(StringComparer.Ordinal)
        {
            ["ddc:A#0"] = new MonitorProfile
            {
                Enabled = false,
                Curve = new List<CurvePoint> { new(10, 5), new(200, 95) }
            }
        }
    };
    var saved = withProfiles.GetMonitorProfile("ddc:A#0");
    Check(!saved.Enabled && saved.Curve.Count == 2 && saved.Curve[0] == new CurvePoint(10, 5),
        "GetMonitorProfile returns saved profile from MonitorProfiles");

    var legacyAll = new AppSettings
    {
        SelectedMonitor = AppSettings.AllMonitors,
        Curve = new List<CurvePoint> { new(30, 15), new(180, 90) }
    };
    var pAll = legacyAll.GetMonitorProfile("ddc:X#0");
    Check(pAll.Enabled && pAll.Curve.Count == 2 && pAll.Curve[1] == new CurvePoint(180, 90),
        "GetMonitorProfile migrates legacy AllMonitors as enabled with copied curve");
    pAll.Curve[0] = new CurvePoint(0, 0);
    Check(legacyAll.Curve[0] == new CurvePoint(30, 15),
        "GetMonitorProfile returns a copy of legacy curve");

    var legacySingle = new AppSettings
    {
        SelectedMonitor = "ddc:A#0",
        Curve = new List<CurvePoint> { new(20, 10), new(150, 80) }
    };
    Check(legacySingle.GetMonitorProfile("ddc:A#0").Enabled,
        "GetMonitorProfile enables matching legacy SelectedMonitor");
    Check(!legacySingle.GetMonitorProfile("ddc:B#0").Enabled,
        "GetMonitorProfile disables non-matching legacy SelectedMonitor");

    var legacyShortCurve = new AppSettings
    {
        SelectedMonitor = AppSettings.AllMonitors,
        Curve = new List<CurvePoint> { new(50, 50) }
    };
    var fallback = legacyShortCurve.GetMonitorProfile("ddc:Z#0");
    Check(fallback.Curve.Count == 2 && fallback.Curve[0] == new CurvePoint(25, 25) && fallback.Curve[1] == new CurvePoint(230, 75),
        "GetMonitorProfile falls back to default 2-point curve when legacy curve has < 2 points");
}

// ---------- LinuxV4l2Interop.ParseResolutions ----------
{
    const string v4l2Output = """
        ioctl: VIDIOC_ENUM_FMT
            Type: Video Capture
            [0]: 'MJPG' (Motion-JPEG, compressed)
                Size: Discrete 640x480
                    Interval: Discrete 0.033s (30.000 fps)
                    Interval: Discrete 0.067s (15.000 fps)
                Size: Discrete 1280x720
                    Interval: Discrete 0.033s (30.000 fps)
            [1]: 'YUYV' (YUYV 4:2:2)
                Size: Discrete 640x480
                    Interval: Discrete 0.100s (10.000 fps)
        """;

    var parsed = LinuxV4l2Interop.ParseResolutions(v4l2Output);
    Check(parsed.Count == 2, "ParseResolutions finds 2 unique resolutions");
    Check(parsed[(640, 480)].SetEquals(new[] { 10, 15, 30 }), "ParseResolutions merges FPS across pixel formats");
    Check(parsed[(1280, 720)].SetEquals(new[] { 30 }), "ParseResolutions parses 1280x720@30");
}

// ---------- LinuxV4l2Interop.ParseExposureRange ----------
{
    const string ctrls1 = """
        exposure_auto 0x009a0901 (menu)   : min=0 max=3 default=3 value=3
        exposure_absolute 0x009a0902 (int) : min=3 max=2047 step=1 default=250 value=250
        """;
    var r1 = LinuxV4l2Interop.ParseExposureRange(ctrls1);
    Check(r1 == new CameraExposureRange(3, 2047), "ParseExposureRange parses exposure_absolute");

    const string ctrls2 = "exposure_time_absolute 0x009a0902 (int) : min=1 max=5000 step=1 default=157 value=157";
    var r2 = LinuxV4l2Interop.ParseExposureRange(ctrls2);
    Check(r2 == new CameraExposureRange(1, 5000), "ParseExposureRange parses exposure_time_absolute");

    Check(LinuxV4l2Interop.ParseExposureRange("brightness (int) : min=0 max=255") is null,
        "ParseExposureRange returns null when missing");
}

// ---------- LinuxDdcBackend.ParseDisplays ----------
{
    Strings.SetLanguage("en");
    const string ddcOutput = """
        Display 1
           I2C bus:          /dev/i2c-4
           Monitor:          DEL:DELL U2723QE:ABC123

        Display 2
           I2C bus:          /dev/i2c-5
           Monitor:          :
        """;

    var displays = LinuxDdcBackend.ParseDisplays(ddcOutput);
    Check(displays.Count == 2, "ParseDisplays finds 2 displays");
    Check(displays[0].Id == "ddcutil:1" && displays[0].DisplayName == "DELL U2723QE (#1)",
        "ParseDisplays extracts model name");
    Check(displays[1].Id == "ddcutil:2" && displays[1].DisplayName == "External monitor (#2)",
        "ParseDisplays falls back to localized external monitor label");
}

// ---------- LinuxDdcBackend.ParseVcpBrightness ----------
{
    Check(LinuxDdcBackend.ParseVcpBrightness("VCP 10 C 50 100") == 50,
        "ParseVcpBrightness parses 50/100");
    Check(LinuxDdcBackend.ParseVcpBrightness("VCP 10 C 128 255") == 50,
        "ParseVcpBrightness scales non-100 max");
    Check(LinuxDdcBackend.ParseVcpBrightness("VCP 12 C 70 100") is null,
        "ParseVcpBrightness ignores other VCP features");
}

// ---------- KdeScreenBrightnessBackend ----------
{
    var names = KdeScreenBrightnessBackend.ParseDisplayNames("as 2 \"display1\" \"display2\"");
    Check(names.Count == 2 && names[0] == "display1" && names[1] == "display2",
        "ParseDisplayNames parses busctl DisplaysDBusNames array");
    Check(KdeScreenBrightnessBackend.ParseDisplayNames("as 0").Count == 0,
        "ParseDisplayNames returns empty list for empty array");

    const string introspectExternal = """
        NAME                      TYPE     SIGNATURE RESULT/VALUE              FLAGS
        .SetBrightness            method   iu        -                         -
        .Brightness               property i         7500                      emits-change
        .IsInternal               property b         false                     emits-change
        .Label                    property s         "Dell Inc. DELL S3422DWG" emits-change
        .MaxBrightness            property i         10000                     emits-change
        """;
    var extProps = KdeScreenBrightnessBackend.ParseDisplayProperties(introspectExternal);
    Check(extProps.Label == "Dell Inc. DELL S3422DWG" && extProps.IsInternal == false &&
          extProps.Brightness == 7500 && extProps.MaxBrightness == 10000,
        "ParseDisplayProperties parses external display properties");

    const string introspectInternal = """
        .Brightness               property i         4000              emits-change
        .IsInternal               property b         true              emits-change
        .Label                    property s         "Wbudowany ekran" emits-change
        .MaxBrightness            property i         10000             emits-change
        """;
    var intProps = KdeScreenBrightnessBackend.ParseDisplayProperties(introspectInternal);
    Check(intProps.IsInternal == true && intProps.Label == "Wbudowany ekran",
        "ParseDisplayProperties parses internal display flag and label");

    var usedKeys = new HashSet<string>(StringComparer.Ordinal);
    Check(KdeScreenBrightnessBackend.BuildStableKey("Dell Inc. DELL S3422DWG", "display0", usedKeys) == "Dell_Inc._DELL_S3422DWG",
        "BuildStableKey sanitizes monitor label");
    Check(KdeScreenBrightnessBackend.BuildStableKey("Dell Inc. DELL S3422DWG", "display1", usedKeys) == "Dell_Inc._DELL_S3422DWG#2",
        "BuildStableKey deduplicates identical monitor labels");
    Check(KdeScreenBrightnessBackend.BuildStableKey("", "display2", usedKeys) == "display2",
        "BuildStableKey falls back to dbus name when label is empty");

    var onlyTv = new List<(string, string?, string?)> { ("card1-HDMI-A-1", "/dev/i2c-4", "PHILIPS FTV") };
    Check(!KdeScreenBrightnessBackend.IsStillConnected("Dell Inc. DELL S3422DWG", "Dell_Inc._DELL_S3422DWG", onlyTv),
        "IsStillConnected filters out stale DELL when only PHILIPS FTV is connected");
    Check(KdeScreenBrightnessBackend.IsStillConnected("Philips PHILIPS FTV", "Philips_PHILIPS_FTV", onlyTv),
        "IsStillConnected keeps display matching connected EDID");
    Check(!KdeScreenBrightnessBackend.IsStillConnected("Dell Inc. DELL S3422DWG", "Dell_Inc._DELL_S3422DWG", Array.Empty<(string, string?, string?)>()),
        "IsStillConnected filters out stale external display when none are connected");
    var noEdid = new List<(string, string?, string?)> { ("card1-HDMI-A-1", "/dev/i2c-4", null) };
    Check(KdeScreenBrightnessBackend.IsStillConnected("Dell Inc. DELL S3422DWG", "Dell_Inc._DELL_S3422DWG", noEdid),
        "IsStillConnected keeps display when EDID name is unavailable");
}

// ---------- LinuxI2cDdcReader.ParseVcpBrightnessResponse ----------
{
    byte[] dellReply = { 0x6E, 0x88, 0x02, 0x00, 0x10, 0x00, 0x00, 0x64, 0x00, 0x0D, 0xCD, 0x6E };
    Check(LinuxI2cDdcReader.ParseVcpBrightnessResponse(dellReply) == 13,
        "ParseVcpBrightnessResponse parses real Dell VCP 0x10 reply");

    byte[] badChecksum = (byte[])dellReply.Clone();
    badChecksum[10] ^= 0xFF;
    Check(LinuxI2cDdcReader.ParseVcpBrightnessResponse(badChecksum) is null,
        "ParseVcpBrightnessResponse rejects invalid checksum");

    byte[] wrongFeature = { 0x6E, 0x88, 0x02, 0x00, 0x12, 0x00, 0x00, 0x64, 0x00, 0x32, 0xF0, 0x6E };
    Check(LinuxI2cDdcReader.ParseVcpBrightnessResponse(wrongFeature) is null,
        "ParseVcpBrightnessResponse ignores non-0x10 feature");

    byte[] edid = new byte[128];
    edid[90] = 0x00; edid[91] = 0x00; edid[92] = 0x00; edid[93] = 0xFC; edid[94] = 0x00;
    byte[] modelBytes = System.Text.Encoding.ASCII.GetBytes("DELL S3422DWG");
    Array.Copy(modelBytes, 0, edid, 95, modelBytes.Length);
    Check(LinuxI2cDdcReader.ParseEdidModelName(edid) == "DELL S3422DWG",
        "ParseEdidModelName extracts 0xFC monitor name descriptor");
    Check(LinuxI2cDdcReader.ParseEdidModelName(new byte[64]) is null,
        "ParseEdidModelName returns null for truncated EDID");
    Check(LinuxI2cDdcReader.DoesEdidMatchMonitor("DELL S3422DWG", "kde:Dell_Inc._DELL_S3422DWG"),
        "DoesEdidMatchMonitor matches sanitized KDE monitor ID");
    Check(!LinuxI2cDdcReader.DoesEdidMatchMonitor("DELL S3422DWG", "kde:LG_Electronics_27GL850"),
        "DoesEdidMatchMonitor rejects non-matching monitor ID");
}

// ---------- LinuxI2cPermissions ----------
{
    Check(LinuxI2cPermissions.IsExternalConnectorName("card1-HDMI-A-1"),
        "IsExternalConnectorName detects HDMI connector");
    Check(LinuxI2cPermissions.IsExternalConnectorName("card1-DP-2"),
        "IsExternalConnectorName detects DisplayPort connector");
    Check(!LinuxI2cPermissions.IsExternalConnectorName("card1-eDP-1"),
        "IsExternalConnectorName excludes internal eDP connector");
    Check(!LinuxI2cPermissions.IsExternalConnectorName("card0-LVDS-1"),
        "IsExternalConnectorName excludes internal LVDS connector");
    Check(LinuxI2cPermissions.IsValidUserName("tbraczynski"),
        "IsValidUserName accepts standard username");
    Check(!LinuxI2cPermissions.IsValidUserName("foo; rm -rf /"),
        "IsValidUserName rejects unsafe characters");
}

// ---------- LinuxBacklightBackend.IsOutputEnabled ----------
{
    Check(LinuxBacklightBackend.IsOutputEnabled("enabled", "0"),
        "IsOutputEnabled returns true for enabled output");
    Check(!LinuxBacklightBackend.IsOutputEnabled("disabled", "0"),
        "IsOutputEnabled returns false when DRM connector is disabled");
    Check(!LinuxBacklightBackend.IsOutputEnabled(null, "4"),
        "IsOutputEnabled falls back to bl_power and detects powered-off backlight");
    Check(LinuxBacklightBackend.IsOutputEnabled(null, "0"),
        "IsOutputEnabled returns true when bl_power is 0");
    Check(LinuxBacklightBackend.IsOutputEnabled(null, null),
        "IsOutputEnabled defaults to true when files are missing");
}

// ---------- CameraPlatform.NormalizeLuma ----------
{
    static bool Near(double a, double b) => Math.Abs(a - b) < 0.001;

    Check(Near(CameraPlatform.NormalizeLuma(120, 156, 1, exposureRef: 156, gainRef: 1), 120),
        "NormalizeLuma keeps luma unchanged at Linux reference exposure and gain");
    Check(Near(CameraPlatform.NormalizeLuma(120, 624, 2, exposureRef: 156, gainRef: 1), 15),
        "NormalizeLuma lowers luma in dark room (long exposure + higher gain)");
    Check(Near(CameraPlatform.NormalizeLuma(120, 39, 1, exposureRef: 156, gainRef: 1), 255),
        "NormalizeLuma clamps bright normalized luma to 255");
    Check(Near(CameraPlatform.NormalizeLuma(120, -4, 0, exposureIsLog2: true), 30),
        "NormalizeLuma handles Windows log2 exposure darker than reference");
    Check(Near(CameraPlatform.NormalizeLuma(120, -8, 0, exposureIsLog2: true), 255),
        "NormalizeLuma handles Windows log2 exposure brighter than reference");
    Check(Near(CameraPlatform.NormalizeLuma(120, -1, 0, exposureRef: 0, exposureIsLog2: true), 240),
        "NormalizeLuma honors legitimate exposureRef=0 on Windows log2 scale");
    Check(Near(CameraPlatform.NormalizeLuma(85, -1, -1), 85),
        "NormalizeLuma falls back to raw luma when exposure/gain unavailable");
}

// ---------- TrayApp.ShortenMonitorName ----------
{
    Check(TrayApp.ShortenMonitorName("DELL") == "DELL",
        "ShortenMonitorName keeps short names unchanged");
    Check(TrayApp.ShortenMonitorName("Dell Inc. DELL S3422DWG") == "Dell Inc. DE…",
        "ShortenMonitorName truncates long names to 12 chars with ellipsis");
    Check(TrayApp.ShortenMonitorName("Ekran wbudowany (intel_backlight)") == "Ekran wbudow…",
        "ShortenMonitorName truncates built-in label with ellipsis");
    Check(TrayApp.ShortenMonitorName("123456789012") == "123456789012",
        "ShortenMonitorName keeps exact 12-char name without ellipsis");
    Check(TrayApp.ShortenMonitorName("   ") == "",
        "ShortenMonitorName returns empty string for whitespace");
}

// ---------- AppSettings.ResetToDefaults ----------
{
    var defaults = new AppSettings();
    var modified = new AppSettings
    {
        Enabled = false,
        IntervalSeconds = 120,
        CameraIndex = 3,
        CameraName = "Custom Cam",
        CameraWidth = 1280,
        CameraHeight = 720,
        CameraFps = 60,
        SelectedMonitor = "kde:custom",
        Theme = "dark",
        Language = "en",
        Smoothing = 0.25,
        Hysteresis = 9,
        Curve = new List<CurvePoint> { new(0, 10), new(255, 90) },
        MonitorProfiles = new Dictionary<string, MonitorProfile>(StringComparer.Ordinal)
        {
            ["kde:custom"] = new MonitorProfile { Enabled = false }
        }
    };
    modified.ResetToDefaults();
    Check(modified.Enabled == defaults.Enabled &&
          Math.Abs(modified.IntervalSeconds - defaults.IntervalSeconds) < 0.001 &&
          modified.CameraIndex == defaults.CameraIndex &&
          modified.CameraName == defaults.CameraName &&
          modified.CameraWidth == defaults.CameraWidth &&
          modified.CameraHeight == defaults.CameraHeight &&
          modified.CameraFps == defaults.CameraFps &&
          modified.SelectedMonitor == defaults.SelectedMonitor &&
          modified.Theme == defaults.Theme &&
          modified.Language == defaults.Language &&
          Math.Abs(modified.Smoothing - defaults.Smoothing) < 0.001 &&
          modified.Hysteresis == defaults.Hysteresis &&
          modified.Curve.SequenceEqual(defaults.Curve) &&
          modified.MonitorProfiles.Count == 0,
        "ResetToDefaults restores every setting to match new AppSettings()");
}

// ---------- CameraLightSensor.TryReadColdStartLuma ----------
{
    double[] settlingFrames = { 220, 210, 190, 160, 130, 118, 112, 111, 110.5 };
    int idx = 0;
    bool settledOk = CameraLightSensor.TryReadColdStartLuma(
        (out double v) => { v = settlingFrames[Math.Min(idx++, settlingFrames.Length - 1)]; return true; },
        () => 0,
        out double settledLuma,
        out int settledCount);
    Check(settledOk && Math.Abs(settledLuma - 110.5) < 0.001 && settledCount == 9,
        "TryReadColdStartLuma stops once two consecutive deltas settle");

    int timeoutIdx = 0;
    bool timeoutOk = CameraLightSensor.TryReadColdStartLuma(
        (out double v) => { v = 100 + (timeoutIdx++ * 20); return true; },
        () => CameraLightSensor.MaxColdWarmupMs,
        out double timeoutLuma,
        out int timeoutCount);
    Check(timeoutOk && timeoutCount == CameraLightSensor.ColdWarmupFrames + 1 && Math.Abs(timeoutLuma - 180) < 0.001,
        "TryReadColdStartLuma stops settling once settle elapsed budget reaches MaxColdWarmupMs");

    int capIdx = 0;
    bool capOk = CameraLightSensor.TryReadColdStartLuma(
        (out double v) => { v = (capIdx++ % 2 == 0) ? 50 : 200; return true; },
        () => 0,
        out _,
        out int capCount);
    Check(capOk && capCount == CameraLightSensor.MaxColdWarmupFrames,
        "TryReadColdStartLuma caps total frames at MaxColdWarmupFrames");

    int failIdx = 0;
    bool failOk = CameraLightSensor.TryReadColdStartLuma(
        (out double v) => { v = 100; return ++failIdx < 3; },
        () => 0,
        out _,
        out _);
    Check(!failOk, "TryReadColdStartLuma returns false when a frame read fails");
}

// ---------- CameraPlatform.ResolveCameraIndex ----------
{
    var dupCams = new List<CameraDevice>
    {
        new(0, "USB Camera"),
        new(2, "USB Camera"),
        new(4, "Other Cam"),
    };
    Check(CameraPlatform.ResolveCameraIndex(dupCams, "USB Camera", 2) == 2,
        "ResolveCameraIndex keeps fallback index when multiple cameras share the same name");
    Check(CameraPlatform.ResolveCameraIndex(dupCams, "USB Camera", 9) == 0,
        "ResolveCameraIndex selects first matching camera when fallback index does not match");
    Check(CameraPlatform.ResolveCameraIndex(dupCams, "Other Cam", 0) == 4,
        "ResolveCameraIndex matches unique camera by name regardless of old index");
}

// ---------- TrayApp.SelectIconState ----------
{
    Check(TrayApp.SelectIconState(enabled: true, manualApplying: false, busy: false) == TrayApp.TrayIconState.Gold,
        "SelectIconState returns Gold when enabled and healthy");
    Check(TrayApp.SelectIconState(enabled: true, manualApplying: false, busy: true) == TrayApp.TrayIconState.Red,
        "SelectIconState returns Red when enabled and camera is busy");
    Check(TrayApp.SelectIconState(enabled: false, manualApplying: false, busy: true) == TrayApp.TrayIconState.Gray,
        "SelectIconState returns Gray when disabled even if camera is busy");
    Check(TrayApp.SelectIconState(enabled: false, manualApplying: true, busy: true) == TrayApp.TrayIconState.Orange,
        "SelectIconState returns Orange during manual adjustment");
}

// ---------- UiHelpers interval helpers ----------
{
    Check(UiHelpers.FindNearestIntervalIndex(0) == 0,
        "FindNearestIntervalIndex maps 0s to index 0");
    Check(UiHelpers.FindNearestIntervalIndex(14) == UiHelpers.FindNearestIntervalIndex(15),
        "FindNearestIntervalIndex snaps 14s to 15s step");
    Check(UiHelpers.FindNearestIntervalIndex(999) == UiHelpers.FindNearestIntervalIndex(300),
        "FindNearestIntervalIndex clamps large values to last step");
    Check(UiHelpers.FormatInterval(1.5) == "1.5 s" || UiHelpers.FormatInterval(1.5) == "1,5 s",
        "FormatInterval formats sub-minute decimal seconds");
    Check(UiHelpers.FormatInterval(60) == "1 min",
        "FormatInterval formats exact minutes");
    Check(UiHelpers.FormatInterval(90) == "1 min 30 s",
        "FormatInterval formats minutes and remaining seconds");
}

// ---------- Windows DDC/WMI interface matching ----------
{
    Check(BrightnessController.DoesWindowsInterfaceMatchWmi(
            @"\\?\DISPLAY#LEN40A9#4&12345&0&UID8388688#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}",
            @"DISPLAY\LEN40A9\4&12345&0&UID8388688_0"),
        "DoesWindowsInterfaceMatchWmi matches EDD interface path with WMI InstanceName");
    Check(BrightnessController.DoesWindowsInterfaceMatchWmi(
            @"MONITOR\LEN40A9\{4d36e96e-e325-11ce-bfc1-08002be10318}\0001",
            @"DISPLAY\LEN40A9\4&12345&0&UID8388688_0"),
        "DoesWindowsInterfaceMatchWmi matches legacy MONITOR DeviceID by PnP model ID");
    Check(!BrightnessController.DoesWindowsInterfaceMatchWmi(
            @"\\?\DISPLAY#DEL419A#5&98765&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}",
            @"DISPLAY\LEN40A9\4&12345&0&UID8388688_0"),
        "DoesWindowsInterfaceMatchWmi does not match external monitor with internal WMI");
}

// ---------- TrayApp.ShouldMarkBusy ----------
{
    int failures = 0;
    Check(!TrayApp.ShouldMarkBusy(hasReading: false, ref failures),
        "ShouldMarkBusy ignores first transient camera failure");
    Check(TrayApp.ShouldMarkBusy(hasReading: false, ref failures),
        "ShouldMarkBusy marks busy on second consecutive failure");
    Check(!TrayApp.ShouldMarkBusy(hasReading: true, ref failures) && failures == 0,
        "ShouldMarkBusy resets failure count on successful reading");
    Check(!TrayApp.ShouldMarkBusy(hasReading: false, ref failures),
        "ShouldMarkBusy requires two failures again after recovery");
}

// ---------- BrightnessMapper presets ----------
{
    var soft = BrightnessMapper.SoftPreset();
    var balanced = BrightnessMapper.BalancedPreset();
    var bright = BrightnessMapper.BrightPreset();
    Check(soft.Count >= 2 && balanced.Count >= 2 && bright.Count >= 2,
        "BrightnessMapper presets contain at least 2 points");
    Check(BrightnessMapper.EvaluateCurve(soft, 128) < BrightnessMapper.EvaluateCurve(balanced, 128) &&
          BrightnessMapper.EvaluateCurve(balanced, 128) < BrightnessMapper.EvaluateCurve(bright, 128),
        "BrightnessMapper presets are strictly ordered Soft < Balanced < Bright at midpoint");
}

// ---------- DisplayChangeWatcher line matchers ----------
{
    Check(DisplayChangeWatcher.IsUdevDrmEvent("UDEV  [1234.567] change   /devices/pci0000:00/drm/card1 (drm)"),
        "IsUdevDrmEvent matches udev DRM event lines");
    Check(!DisplayChangeWatcher.IsUdevDrmEvent("monitor will print the received events for:"),
        "IsUdevDrmEvent ignores banner lines");
    Check(DisplayChangeWatcher.IsPrepareForSleepResume("/org/freedesktop/login1: org.freedesktop.login1.Manager.PrepareForSleep (false,)"),
        "IsPrepareForSleepResume detects wake from sleep");
    Check(!DisplayChangeWatcher.IsPrepareForSleepResume("/org/freedesktop/login1: org.freedesktop.login1.Manager.PrepareForSleep (true,)"),
        "IsPrepareForSleepResume ignores entering sleep");
    Check(DisplayChangeWatcher.IsKdeDisplaysChanged("/org/kde/ScreenBrightness: org.freedesktop.DBus.Properties.PropertiesChanged ('org.kde.ScreenBrightness', {'DisplaysDBusNames': <['display2']>}, @as [])"),
        "IsKdeDisplaysChanged detects DisplaysDBusNames changes");
    Check(!DisplayChangeWatcher.IsKdeDisplaysChanged("/org/kde/ScreenBrightness/display2: org.freedesktop.DBus.Properties.PropertiesChanged ('org.kde.ScreenBrightness.Display', {'Brightness': <2100>}, @as [])"),
        "IsKdeDisplaysChanged ignores brightness value updates");
}

Console.WriteLine($"\nALL {passed} CHECKS PASSED.");

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using AmbientBrightness.Resources;

namespace AmbientBrightness.Camera;

/// <summary>
/// Bezpośrednia enumeracja kamer i ich trybów (rozdzielczość + FPS) przez DirectShow COM.
/// Kolejność urządzeń jest zgodna z OpenCvSharp VideoCaptureAPIs.DSHOW.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DirectShowInterop
{
    private static readonly Guid ClsidSystemDeviceEnum = new("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
    private static readonly Guid ClsidVideoInputDeviceCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");
    private static readonly Guid FormatVideoInfo = new("05589F80-C356-11CE-BF01-00AA0055595A");
    private static readonly Guid FormatVideoInfo2 = new("F72A76A0-EB0A-11D0-ACE4-0000C0CC16BA");

    public static List<CameraDevice> ListCameras()
    {
        var result = new List<CameraDevice>();
        ForEachCameraMoniker((index, moniker) =>
        {
            Guid bagGuid = typeof(IPropertyBag).GUID;
            try
            {
                moniker.BindToStorage(null!, null, ref bagGuid, out object bagObj);
                try
                {
                    var bag = (IPropertyBag)bagObj;
                    string name = bag.Read("FriendlyName", out object val, IntPtr.Zero) == 0
                                  && val is string s && !string.IsNullOrWhiteSpace(s)
                        ? s
                        : Strings.Camera_FallbackName(index);
                    result.Add(new CameraDevice(index, name));
                }
                finally { Marshal.ReleaseComObject(bagObj); }
            }
            catch
            {
                result.Add(new CameraDevice(index, Strings.Camera_FallbackName(index)));
            }
            return true;
        });
        return result;
    }

    public static Dictionary<(int W, int H), HashSet<int>> ListResolutions(int cameraIndex)
    {
        var found = new Dictionary<(int W, int H), HashSet<int>>();
        ForEachCameraMoniker((index, moniker) =>
        {
            if (index != cameraIndex) return true;
            Guid filterGuid = typeof(IBaseFilter).GUID;
            moniker.BindToObject(null!, null, ref filterGuid, out object filterObj);
            try { ReadPinResolutions((IBaseFilter)filterObj, found); }
            finally { Marshal.ReleaseComObject(filterObj); }
            return false;
        });
        return found;
    }

    private static void ForEachCameraMoniker(Func<int, IMoniker, bool> action)
    {
        try
        {
            var devEnumType = Type.GetTypeFromCLSID(ClsidSystemDeviceEnum);
            if (devEnumType == null) return;

            var devEnum = (ICreateDevEnum)Activator.CreateInstance(devEnumType)!;
            try
            {
                var cat = ClsidVideoInputDeviceCategory;
                if (devEnum.CreateClassEnumerator(ref cat, out var enumMoniker, 0) != 0 || enumMoniker == null)
                    return;

                try
                {
                    var monikers = new IMoniker[1];
                    int idx = 0;
                    while (enumMoniker.Next(1, monikers, IntPtr.Zero) == 0)
                    {
                        var moniker = monikers[0];
                        try
                        {
                            if (!action(idx, moniker)) break;
                        }
                        finally { Marshal.ReleaseComObject(moniker); }
                        idx++;
                    }
                }
                finally { Marshal.ReleaseComObject(enumMoniker); }
            }
            finally { Marshal.ReleaseComObject(devEnum); }
        }
        catch { /* brak DirectShow lub błąd sterownika */ }
    }

    private static void ReadPinResolutions(IBaseFilter filter, Dictionary<(int W, int H), HashSet<int>> found)
    {
        if (filter.EnumPins(out var enumPins) != 0 || enumPins == null) return;
        try
        {
            var pins = new IPin[1];
            while (enumPins.Next(1, pins, out uint fetched) == 0 && fetched == 1)
            {
                var pin = pins[0];
                try
                {
                    if (pin is not IAMStreamConfig cfg) continue;
                    if (cfg.GetNumberOfCapabilities(out int count, out int size) != 0 || count <= 0 || size <= 0)
                        continue;

                    IntPtr scc = Marshal.AllocCoTaskMem(size);
                    try
                    {
                        for (int i = 0; i < count; i++)
                        {
                            if (cfg.GetStreamCaps(i, out IntPtr pmt, scc) != 0 || pmt == IntPtr.Zero) continue;
                            try { ReadMediaTypeCapability(pmt, scc, size, found); }
                            finally { Marshal.FreeCoTaskMem(pmt); }
                        }
                    }
                    finally { Marshal.FreeCoTaskMem(scc); }
                }
                finally { Marshal.ReleaseComObject(pin); }
            }
        }
        finally { Marshal.ReleaseComObject(enumPins); }
    }

    private static void ReadMediaTypeCapability(IntPtr pmt, IntPtr scc, int sccSize, Dictionary<(int W, int H), HashSet<int>> found)
    {
        var mt = Marshal.PtrToStructure<AmMediaType>(pmt);
        if (mt.pUnk != IntPtr.Zero) Marshal.Release(mt.pUnk);
        if (mt.pbFormat == IntPtr.Zero) return;

        try
        {
            int bihOffset = mt.formattype == FormatVideoInfo && mt.cbFormat >= 88 ? 48
                : mt.formattype == FormatVideoInfo2 && mt.cbFormat >= 112 ? 72
                : -1;
            if (bihOffset < 0) return;

            int w = Marshal.ReadInt32(mt.pbFormat, bihOffset + 4);
            int h = Math.Abs(Marshal.ReadInt32(mt.pbFormat, bihOffset + 8));
            if (w <= 0 || h <= 0) return;

            if (!found.TryGetValue((w, h), out var fpsSet))
                found[(w, h)] = fpsSet = new HashSet<int>();

            AddFps(fpsSet, Marshal.ReadInt64(mt.pbFormat, 40));

            if (sccSize >= 120)
            {
                AddFps(fpsSet, Marshal.ReadInt64(scc, 112)); // MaxFrameInterval = min. FPS
                AddFps(fpsSet, Marshal.ReadInt64(scc, 104)); // MinFrameInterval = maks. FPS
            }
        }
        finally { Marshal.FreeCoTaskMem(mt.pbFormat); }
    }

    private static void AddFps(HashSet<int> set, long interval100ns)
    {
        if (interval100ns <= 0) return;
        int fps = (int)Math.Round(10_000_000.0 / interval100ns);
        if (fps is >= 1 and <= 240) set.Add(fps);
    }

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig]
        int CreateClassEnumerator([In] ref Guid pType, out IEnumMoniker? ppEnumMoniker, int dwFlags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig]
        int Read([MarshalAs(UnmanagedType.LPWStr)] string pszPropName, out object pVar, IntPtr pErrorLog);
    }

    [ComImport, Guid("56A86895-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBaseFilter
    {
        [PreserveSig] int GetClassID(out Guid pClassID);
        [PreserveSig] int Stop();
        [PreserveSig] int Pause();
        [PreserveSig] int Run(long tStart);
        [PreserveSig] int GetState(int dwMilliSecsTimeout, out int filtState);
        [PreserveSig] int SetSyncSource(IntPtr pClock);
        [PreserveSig] int GetSyncSource(out IntPtr pClock);
        [PreserveSig] int EnumPins(out IEnumPins? ppEnum);
    }

    [ComImport, Guid("56A86892-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumPins
    {
        [PreserveSig]
        int Next(uint cPins, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IPin[] ppPins, out uint pcFetched);
    }

    [ComImport, Guid("56A86891-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPin { }

    [ComImport, Guid("C6E13340-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAMStreamConfig
    {
        [PreserveSig] int SetFormat(IntPtr pmt);
        [PreserveSig] int GetFormat(out IntPtr ppmt);
        [PreserveSig] int GetNumberOfCapabilities(out int piCount, out int piSize);
        [PreserveSig] int GetStreamCaps(int iIndex, out IntPtr ppmt, IntPtr pSCC);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AmMediaType
    {
        public Guid majortype;
        public Guid subtype;
        public int bFixedSizeSamples;
        public int bTemporalCompression;
        public uint lSampleSize;
        public Guid formattype;
        public IntPtr pUnk;
        public uint cbFormat;
        public IntPtr pbFormat;
    }
}

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AmbientBrightness.Resources;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace AmbientBrightness.Camera;

/// <summary>
/// Natywny backend przechwytywania wideo dla Windowsa (Media Foundation IMFSourceReader)
/// w czystym C# z bezpośrednimi wywołaniami vtable COM — zero zależności od OpenCvSharp/FFmpeg.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class MediaFoundationCapture : IDisposable
{
    private const uint MF_VERSION = 0x00020070;
    private const uint MFSTARTUP_NOSOCKET = 0x1;
    private const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    private const uint MF_SOURCE_READERF_ERROR = 0x00000001;
    private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;
    private const uint MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED = 0x00000020;
    private const uint MF_SOURCE_READERF_STREAMTICK = 0x00000100;

    private const int ReadTimeoutMs = 2000;

    // Stałe IAMCameraControl / IAMVideoProcAmp (strmif.h)
    private const int CameraControl_Exposure = 4;
    private const int CameraControl_Flags_Manual = 2;
    private const int VideoProcAmp_Brightness = 0;
    private const int VideoProcAmp_Contrast = 1;
    private const int VideoProcAmp_Gain = 9;

    // GUID-y Media Foundation (mfapi.h / mfidl.h / mfobjects.h / strmif.h)
    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-c000-000000000046");
    private static readonly Guid IID_IMFMediaSource = new("279a808d-aec7-40c8-9c6b-a6b492c78a66");
    private static readonly Guid IID_IMFSourceReaderCallback = new("deec8d99-fa1d-4d82-84c2-2c8969944867");
    private static readonly Guid IID_IAMCameraControl = new("c6e13370-30ac-11d0-a18c-00a0c9118956");
    private static readonly Guid IID_IAMVideoProcAmp = new("c6e13360-30ac-11d0-a18c-00a0c9118956");

    private static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    private static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    private static readonly Guid MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    private static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
    private static readonly Guid MF_SOURCE_READER_ASYNC_CALLBACK = new("1e3dbeac-bb43-4c35-b507-cd644464c965");

    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");

    private static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_NV12 = new("3231564e-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_YUY2 = new("32595559-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_MJPG = new("47504a4d-0000-0010-8000-00aa00389b71");

    // Indeksy metod vtable COM
    private const int VT_QueryInterface = 0;
    private const int VT_AddRef = 1;
    private const int VT_Release = 2;

    // IMFAttributes (dziedziczy po IUnknown; 30 metod: sloty 3..32)
    private const int VT_Attr_GetUINT32 = 7;
    private const int VT_Attr_GetUINT64 = 8;
    private const int VT_Attr_GetGUID = 10;
    private const int VT_Attr_GetAllocatedString = 13;
    private const int VT_Attr_SetGUID = 24;
    private const int VT_Attr_SetUnknown = 27;

    // IMFActivate (dziedziczy po IMFAttributes)
    private const int VT_Activate_ActivateObject = 33;

    // IMFMediaSource (IUnknown + IMFMediaEventGenerator(4) + IMFMediaSource)
    private const int VT_Source_Shutdown = 12;

    // IMFSourceReader (dziedziczy po IUnknown)
    private const int VT_Reader_GetNativeMediaType = 5;
    private const int VT_Reader_GetCurrentMediaType = 6;
    private const int VT_Reader_SetCurrentMediaType = 7;
    private const int VT_Reader_ReadSample = 9;

    // IMFSample (dziedziczy po IMFAttributes)
    private const int VT_Sample_ConvertToContiguousBuffer = 41;

    // IMFMediaBuffer (dziedziczy po IUnknown)
    private const int VT_Buffer_Lock = 3;
    private const int VT_Buffer_Unlock = 4;

    // IAMCameraControl / IAMVideoProcAmp (dziedziczą po IUnknown) — wyłącznie odczyt
    private const int VT_Ctrl_GetRange = 3;
    private const int VT_Ctrl_Get = 5;

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateAttributes(out nint ppMFAttributes, uint cInitialSize);

    [DllImport("mf.dll")]
    private static extern int MFEnumDeviceSources(nint pAttributes, out nint pppSourceActivate, out uint pcSourceActivate);

    [DllImport("mfreadwrite.dll")]
    private static extern int MFCreateSourceReaderFromMediaSource(nint pMediaSource, nint pAttributes, out nint ppSourceReader);

    private static readonly object InitLock = new();
    private static bool _mfInitialized;
    private static readonly nint* CallbackVtbl = CreateCallbackVtbl();

    private sealed class AsyncReadState
    {
        public readonly ManualResetEventSlim Ready = new(false);
        public int Waiting;
        public int Hr;
        public uint Flags;
        public nint Sample;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CallbackObject
    {
        public nint* Vtbl;
        public int RefCount;
        public nint StateHandle;
    }

    private nint _mediaSource;
    private nint _reader;
    private nint _callbackPtr;
    private AsyncReadState _readState = new();
    private bool _faulted;
    private nint _cameraControl;
    private nint _videoProcAmp;
    private byte[] _bgraBuf = Array.Empty<byte>();
    private double _expRef = -6.0;
    private bool _confirmedFormat;
    private int _actualWidth;
    private int _actualHeight;

    public int CameraIndex { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Stride { get; private set; }
    public double Fps { get; private set; }
    public Guid Subtype { get; private set; }
    public bool IsOpened => _reader != 0 && !_faulted;

    private static bool EnsureStarted()
    {
        lock (InitLock)
        {
            if (_mfInitialized) return true;
            if (MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET) >= 0)
            {
                _mfInitialized = true;
                return true;
            }
            return false;
        }
    }

    public static List<CameraDevice> ListCameras()
    {
        var result = new List<CameraDevice>();
        if (!EnsureStarted()) return result;

        nint devicesPtr = 0;
        uint count = 0;
        if (!EnumVideoDevices(out devicesPtr, out count))
            return result;

        try
        {
            for (uint i = 0; i < count; i++)
            {
                nint activate = ((nint*)devicesPtr)[i];
                string name = AttrGetString(activate, MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME);
                if (string.IsNullOrWhiteSpace(name))
                    name = Strings.Camera_FallbackName((int)i);
                result.Add(new CameraDevice((int)i, name));
            }
        }
        finally
        {
            ReleaseDeviceArray(devicesPtr, count);
        }

        return result;
    }

    public static string? GetSymbolicLink(int cameraIndex)
    {
        if (!EnsureStarted() || !EnumVideoDevices(out nint devicesPtr, out uint count))
            return null;

        try
        {
            if (cameraIndex < 0 || (uint)cameraIndex >= count)
                return null;
            string link = AttrGetString(((nint*)devicesPtr)[cameraIndex], MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK);
            return string.IsNullOrWhiteSpace(link) ? null : link;
        }
        finally
        {
            ReleaseDeviceArray(devicesPtr, count);
        }
    }

    public static Dictionary<(int W, int H), HashSet<int>> ListResolutions(int cameraIndex)
    {
        var found = new Dictionary<(int W, int H), HashSet<int>>();
        using var cap = Open(cameraIndex, 0, 0, 0);
        if (cap is null) return found;

        for (uint i = 0; ; i++)
        {
            nint mediaType = 0;
            int hr = ReaderGetNativeMediaType(cap._reader, i, out mediaType);
            if (hr < 0 || mediaType == 0) break;

            try
            {
                if (AttrGetUINT64(mediaType, MF_MT_FRAME_SIZE, out ulong size))
                {
                    int w = (int)(size >> 32);
                    int h = (int)(size & 0xFFFFFFFF);
                    if (w <= 0 || h <= 0) continue;

                    if (!found.TryGetValue((w, h), out var fpsSet))
                        found[(w, h)] = fpsSet = new HashSet<int>();

                    if (AttrGetUINT64(mediaType, MF_MT_FRAME_RATE, out ulong rate))
                    {
                        uint num = (uint)(rate >> 32);
                        uint den = (uint)(rate & 0xFFFFFFFF);
                        if (num > 0 && den > 0)
                        {
                            int fps = (int)Math.Round((double)num / den);
                            if (fps is >= 1 and <= 240)
                                fpsSet.Add(fps);
                        }
                    }
                }
            }
            finally
            {
                ReleaseCom(mediaType);
            }
        }

        return found;
    }

    public static MediaFoundationCapture? Open(int cameraIndex, int width, int height, int fps)
    {
        if (!EnsureStarted()) return null;

        nint devicesPtr = 0;
        uint count = 0;
        if (!EnumVideoDevices(out devicesPtr, out count))
            return null;

        nint mediaSource = 0;
        nint readerAttrs = 0;
        nint reader = 0;
        nint callbackPtr = 0;

        try
        {
            if (cameraIndex < 0 || (uint)cameraIndex >= count)
                return null;

            nint activate = ((nint*)devicesPtr)[cameraIndex];
            Guid iidSource = IID_IMFMediaSource;
            if (((delegate* unmanaged[Stdcall]<nint, ref Guid, out nint, int>)Slot(activate, VT_Activate_ActivateObject))(
                    activate, ref iidSource, out mediaSource) < 0 || mediaSource == 0)
                return null;

            var readState = new AsyncReadState();
            callbackPtr = CreateCallback(readState);

            // Tryb asynchroniczny (IMFSourceReaderCallback): ReadSample nie blokuje bez końca,
            // gdy Windows 11 Frame Server zawiesi się po zamknięciu kamery w innej aplikacji.
            // Natywny format bez MFT RGB32 (MFT pada przy niezgodności wymiarów z Frame Servera).
            if (MFCreateAttributes(out readerAttrs, 1u) < 0 || readerAttrs == 0)
                return null;
            if (AttrSetUnknown(readerAttrs, MF_SOURCE_READER_ASYNC_CALLBACK, callbackPtr) < 0)
                return null;

            if (MFCreateSourceReaderFromMediaSource(mediaSource, readerAttrs, out reader) < 0 || reader == 0)
                return null;

            var cap = new MediaFoundationCapture
            {
                CameraIndex = cameraIndex,
                _mediaSource = mediaSource,
                _reader = reader,
                _callbackPtr = callbackPtr,
                _readState = readState,
                _cameraControl = QueryInterface(mediaSource, IID_IAMCameraControl),
                _videoProcAmp = QueryInterface(mediaSource, IID_IAMVideoProcAmp),
            };
            mediaSource = 0;
            reader = 0;
            callbackPtr = 0;

            if (cap._cameraControl != 0
                && CtrlGetRange(cap._cameraControl, CameraControl_Exposure, out int min, out int max, out int def, out _)
                && max > min && def >= min && def <= max)
            {
                cap._expRef = def;
            }

            cap.ConfigureFormat(width, height, fps);
            return cap;
        }
        catch
        {
            return null;
        }
        finally
        {
            ReleaseCom(reader);
            ReleaseCom(callbackPtr);
            ShutdownAndReleaseSource(ref mediaSource);
            ReleaseCom(readerAttrs);
            ReleaseDeviceArray(devicesPtr, count);
        }
    }

    private void ConfigureFormat(int requestedWidth, int requestedHeight, int requestedFps)
    {
        // Wybierz najlepiej pasujący natywny format (rozdzielczość + FPS).
        if (requestedWidth > 0 && requestedHeight > 0)
        {
            nint bestType = 0;
            double bestFpsDiff = double.MaxValue;
            for (uint i = 0; ; i++)
            {
                if (ReaderGetNativeMediaType(_reader, i, out nint mt) < 0 || mt == 0)
                    break;

                bool keep = false;
                try
                {
                    if (AttrGetUINT64(mt, MF_MT_FRAME_SIZE, out ulong size))
                    {
                        int w = (int)(size >> 32);
                        int h = (int)(size & 0xFFFFFFFF);
                        if (w == requestedWidth && h == requestedHeight)
                        {
                            double actualFps = ReadFps(mt);
                            double diff = requestedFps > 0 && actualFps > 0
                                ? Math.Abs(actualFps - requestedFps)
                                : 0;
                            if (bestType == 0 || diff < bestFpsDiff)
                            {
                                ReleaseCom(bestType);
                                bestType = mt;
                                bestFpsDiff = diff;
                                keep = true;
                            }
                        }
                    }
                }
                finally
                {
                    if (!keep) ReleaseCom(mt);
                }
            }

            if (bestType != 0)
            {
                ReaderSetCurrentMediaType(_reader, bestType);
                ReleaseCom(bestType);
            }
        }

        ReadCurrentMediaType();
    }

    private void ReadCurrentMediaType()
    {
        if (ReaderGetCurrentMediaType(_reader, out nint curType) < 0 || curType == 0)
            return;

        try
        {
            if (AttrGetUINT64(curType, MF_MT_FRAME_SIZE, out ulong size))
            {
                Width = (int)(size >> 32);
                Height = (int)(size & 0xFFFFFFFF);
                _actualWidth = Width;
                _actualHeight = Height;
            }
            Fps = ReadFps(curType);
            if (AttrGetGUID(curType, MF_MT_SUBTYPE, out Guid subtype))
                Subtype = subtype;
            Stride = AttrGetUINT32(curType, MF_MT_DEFAULT_STRIDE, out uint rawStride)
                ? unchecked((int)rawStride)
                : 0;
        }
        finally
        {
            ReleaseCom(curType);
        }

        if (Stride == 0 && Width > 0)
        {
            Stride = Subtype == MFVideoFormat_RGB32 ? Width * 4
                : Subtype == MFVideoFormat_YUY2 ? Width * 2
                : Width;
        }
    }

    public (int Value, int Flags)? ReadExposureControl() =>
        _cameraControl != 0 && CtrlGet(_cameraControl, CameraControl_Exposure, out int exp, out int flags)
            ? (exp, flags)
            : null;

    /// <summary>
    /// Normalizuje surową luminancję klatki (0-255) na podstawie bieżącej ekspozycji kamery (wyłącznie odczyt,
    /// bez modyfikowania żadnych rejestrów sprzętowych i bez zakłócania innych aplikacji).
    /// </summary>
    public double NormalizeLuma(double rawLuma, (int Value, int Flags)? exposureControl) =>
        exposureControl is { } exp
            ? CameraPlatform.NormalizeLuma(rawLuma, exp.Value, double.NaN, exposureRef: _expRef, exposureIsLog2: true)
            : rawLuma;

    public bool TryReadLuma(out double luma)
    {
        luma = 0;
        if (!TryAcquireBuffer(out nint sample, out nint buffer, out nint dataPtr, out uint curLen))
            return false;

        try
        {
            if (Width <= 0 || Height <= 0 || curLen == 0)
                return false;

            byte* basePtr = (byte*)dataPtr;
            int step = Math.Max(1, Math.Min(Width, Height) / 160);
            int absStride = Math.Abs(Stride);

            if (Subtype == MFVideoFormat_RGB32)
            {
                int w = Width, h = Height;
                int rowStride = absStride >= w * 4 ? absStride : w * 4;
                if (rowStride * (long)h > curLen)
                {
                    if (!TryInferFrameSize(curLen, 4, 1, out w, out h)) return false;
                    rowStride = w * 4;
                }
                long sumB = 0, sumG = 0, sumR = 0, count = 0;
                for (int y = 0; y < h; y += step)
                {
                    int srcY = Stride < 0 ? h - 1 - y : y;
                    byte* row = basePtr + srcY * (long)rowStride;
                    for (int x = 0; x < w; x += step)
                    {
                        byte* p = row + x * 4;
                        sumB += p[0];
                        sumG += p[1];
                        sumR += p[2];
                        count++;
                    }
                }
                if (count == 0) return false;
                _actualWidth = w;
                _actualHeight = h;
                luma = (0.114 * sumB + 0.587 * sumG + 0.299 * sumR) / count;
                return true;
            }

            if (Subtype == MFVideoFormat_YUY2)
            {
                int w = Width, h = Height;
                int rowStride = absStride >= w * 2 ? absStride : w * 2;
                if (rowStride * (long)h > curLen)
                {
                    if (!TryInferFrameSize(curLen, 2, 1, out w, out h)) return false;
                    rowStride = w * 2;
                }
                long sum = 0, count = 0;
                for (int y = 0; y < h; y += step)
                {
                    byte* row = basePtr + y * (long)rowStride;
                    for (int x = 0; x < w; x += step)
                    {
                        sum += row[x * 2];
                        count++;
                    }
                }
                if (count == 0) return false;
                _actualWidth = w;
                _actualHeight = h;
                luma = (double)sum / count;
                return true;
            }

            if (Subtype == MFVideoFormat_NV12)
            {
                int w = Width, h = Height;
                int rowStride = absStride >= w ? absStride : w;
                if (rowStride * (long)h > curLen)
                {
                    if (TryInferFrameSize(curLen, 3, 2, out int iw, out int ih))
                    {
                        w = iw;
                        h = ih;
                        rowStride = w;
                    }
                    else
                    {
                        // Nieznany rozmiar ramki NV12 (np. Windows 11 Frame Server zgłasza inne wymiary niż bufor):
                        // pierwsze 2/3 bufora to ciągła płaszczyzna luminancji Y.
                        long yLen = curLen * 2L / 3;
                        if (yLen <= 0) return false;
                        long s = 0, c = 0;
                        int byteStep = Math.Max(1, step * step);
                        for (long i = 0; i < yLen; i += byteStep) { s += basePtr[i]; c++; }
                        if (c == 0) return false;
                        luma = (double)s / c;
                        return true;
                    }
                }
                long sum = 0, count = 0;
                for (int y = 0; y < h; y += step)
                {
                    byte* row = basePtr + y * (long)rowStride;
                    for (int x = 0; x < w; x += step)
                    {
                        sum += row[x];
                        count++;
                    }
                }
                if (count == 0) return false;
                _actualWidth = w;
                _actualHeight = h;
                luma = (double)sum / count;
                return true;
            }

            if (Subtype == MFVideoFormat_MJPG)
            {
                if (!TryDecodeMjpeg(dataPtr, (int)curLen, out int w, out int h)) return false;
                long sumB = 0, sumG = 0, sumR = 0, count = 0;
                for (int y = 0; y < h; y += step)
                {
                    int rowOffset = y * w * 4;
                    for (int x = 0; x < w; x += step)
                    {
                        int o = rowOffset + x * 4;
                        sumB += _bgraBuf[o];
                        sumG += _bgraBuf[o + 1];
                        sumR += _bgraBuf[o + 2];
                        count++;
                    }
                }
                if (count == 0) return false;
                luma = (0.114 * sumB + 0.587 * sumG + 0.299 * sumR) / count;
                return true;
            }

            return false;
        }
        finally
        {
            ReleaseBuffer(sample, buffer);
        }
    }

    public bool TryReadBgra(
        Func<int, int, WriteableBitmap> acquireBitmap,
        out WriteableBitmap? bitmap,
        out int width,
        out int height)
    {
        bitmap = null;
        width = Width;
        height = Height;
        if (!TryAcquireBuffer(out nint sample, out nint buffer, out nint dataPtr, out uint curLen))
            return false;

        try
        {
            if (Width <= 0 || Height <= 0 || curLen == 0)
                return false;

            byte* basePtr = (byte*)dataPtr;
            int absStride = Math.Abs(Stride);

            if (Subtype == MFVideoFormat_RGB32)
            {
                int w = Width, h = Height;
                int rowBytes = w * 4;
                int rowStride = absStride >= rowBytes ? absStride : rowBytes;
                if (rowStride * (long)h > curLen)
                {
                    if (!TryInferFrameSize(curLen, 4, 1, out w, out h)) return false;
                    rowBytes = w * 4;
                    rowStride = rowBytes;
                }
                var bmp = acquireBitmap(w, h);
                using (var fb = bmp.Lock())
                {
                    byte* dstBase = (byte*)fb.Address;
                    int dstStride = fb.RowBytes;
                    for (int y = 0; y < h; y++)
                    {
                        int srcY = Stride < 0 ? h - 1 - y : y;
                        uint* src = (uint*)(basePtr + srcY * (long)rowStride);
                        uint* dst = (uint*)(dstBase + y * (long)dstStride);
                        for (int x = 0; x < w; x++)
                            dst[x] = src[x] | 0xFF000000u; // RGB32 (BGRX) ma bajt X=0 — Avalonia wymaga A=255
                    }
                }
                _actualWidth = w;
                _actualHeight = h;
                width = w;
                height = h;
                bitmap = bmp;
                return true;
            }

            if (Subtype == MFVideoFormat_YUY2)
            {
                int w = Width, h = Height;
                int rowStride = absStride >= w * 2 ? absStride : w * 2;
                if (rowStride * (long)h > curLen)
                {
                    if (!TryInferFrameSize(curLen, 2, 1, out w, out h)) return false;
                    rowStride = w * 2;
                }
                var bmp = acquireBitmap(w, h);
                using (var fb = bmp.Lock())
                {
                    byte* dstBase = (byte*)fb.Address;
                    int dstStride = fb.RowBytes;
                    for (int y = 0; y < h; y++)
                    {
                        byte* row = basePtr + y * (long)rowStride;
                        uint* dst = (uint*)(dstBase + y * (long)dstStride);
                        for (int x = 0; x < w; x += 2)
                        {
                            int o = x * 2;
                            int y0 = row[o];
                            int u = row[o + 1] - 128;
                            int y1 = row[o + 2];
                            int v = row[o + 3] - 128;
                            dst[x] = PackYuvBgra(y0, u, v);
                            if (x + 1 < w)
                                dst[x + 1] = PackYuvBgra(y1, u, v);
                        }
                    }
                }
                _actualWidth = w;
                _actualHeight = h;
                width = w;
                height = h;
                bitmap = bmp;
                return true;
            }

            if (Subtype == MFVideoFormat_NV12)
            {
                int w = Width, h = Height;
                int rowStride = absStride >= w ? absStride : w;
                long uvStart = rowStride * (long)h;
                if (uvStart + rowStride * (long)(h / 2) > curLen)
                {
                    if (!TryInferFrameSize(curLen, 3, 2, out w, out h)) return false;
                    rowStride = w;
                    uvStart = rowStride * (long)h;
                }
                var bmp = acquireBitmap(w, h);
                using (var fb = bmp.Lock())
                {
                    byte* dstBase = (byte*)fb.Address;
                    int dstStride = fb.RowBytes;
                    for (int y = 0; y < h; y++)
                    {
                        byte* yRow = basePtr + y * (long)rowStride;
                        byte* uvRow = basePtr + uvStart + (y / 2) * (long)rowStride;
                        uint* dst = (uint*)(dstBase + y * (long)dstStride);
                        for (int x = 0; x < w; x++)
                        {
                            int uvIdx = x & ~1;
                            dst[x] = PackYuvBgra(yRow[x], uvRow[uvIdx] - 128, uvRow[uvIdx + 1] - 128);
                        }
                    }
                }
                _actualWidth = w;
                _actualHeight = h;
                width = w;
                height = h;
                bitmap = bmp;
                return true;
            }

            if (Subtype == MFVideoFormat_MJPG)
            {
                using var skData = SKData.Create(dataPtr, (int)curLen);
                if (skData == null) return false;
                using var codec = SKCodec.Create(skData);
                if (codec == null) return false;

                int w = codec.Info.Width;
                int h = codec.Info.Height;
                var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
                var bmp = acquireBitmap(w, h);
                bool ok;
                using (var fb = bmp.Lock())
                {
                    if (fb.RowBytes == w * 4)
                    {
                        ok = codec.GetPixels(info, fb.Address) == SKCodecResult.Success;
                    }
                    else
                    {
                        int needed = w * h * 4;
                        if (_bgraBuf.Length < needed) _bgraBuf = new byte[needed];
                        fixed (byte* tmp = _bgraBuf)
                            ok = codec.GetPixels(info, (nint)tmp) == SKCodecResult.Success;
                        if (ok)
                        {
                            int rowBytes = w * 4;
                            for (int y = 0; y < h; y++)
                                Marshal.Copy(_bgraBuf, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
                        }
                    }
                }
                if (!ok)
                {
                    bmp.Dispose();
                    return false;
                }
                _actualWidth = w;
                _actualHeight = h;
                width = w;
                height = h;
                bitmap = bmp;
                return true;
            }

            return false;
        }
        finally
        {
            ReleaseBuffer(sample, buffer);
        }
    }

    private bool TryDecodeMjpeg(nint ptr, int length, out int outW, out int outH)
    {
        outW = Width;
        outH = Height;
        using var skData = SKData.Create(ptr, length);
        if (skData == null) return false;
        using var codec = SKCodec.Create(skData);
        if (codec == null) return false;

        outW = codec.Info.Width;
        outH = codec.Info.Height;
        _actualWidth = outW;
        _actualHeight = outH;
        int needed = outW * outH * 4;
        if (_bgraBuf.Length < needed)
            _bgraBuf = new byte[needed];

        var info = new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Opaque);
        fixed (byte* dst = _bgraBuf)
            return codec.GetPixels(info, (nint)dst) == SKCodecResult.Success;
    }

    public CameraDebugInfo ReadDebugInfo(double readMs, bool reused, (int Value, int Flags)? exposureControl)
    {
        double brightness = _videoProcAmp != 0 && CtrlGet(_videoProcAmp, VideoProcAmp_Brightness, out int b, out _) ? b : -1;
        double contrast = _videoProcAmp != 0 && CtrlGet(_videoProcAmp, VideoProcAmp_Contrast, out int c, out _) ? c : -1;
        double gain = _videoProcAmp != 0 && CtrlGet(_videoProcAmp, VideoProcAmp_Gain, out int g, out _) ? g : -1;
        double exp = -1, autoExp = -1;
        if (exposureControl is { } ec)
        {
            exp = ec.Value;
            autoExp = (ec.Flags & CameraControl_Flags_Manual) != 0 ? 0.25 : 0.75;
        }

        string fourCc = Subtype == MFVideoFormat_RGB32 ? "RGB32"
            : Subtype == MFVideoFormat_NV12 ? "NV12"
            : Subtype == MFVideoFormat_YUY2 ? "YUY2"
            : Subtype == MFVideoFormat_MJPG ? "MJPG"
            : "–";

        return new CameraDebugInfo(
            CameraIndex,
            _actualWidth > 0 ? _actualWidth : Width,
            _actualHeight > 0 ? _actualHeight : Height,
            Fps, brightness, contrast, autoExp, exp, gain, fourCc, readMs, reused);
    }

    private bool TryAcquireBuffer(out nint sample, out nint buffer, out nint dataPtr, out uint curLen)
    {
        sample = 0;
        buffer = 0;
        dataPtr = 0;
        curLen = 0;
        if (_reader == 0 || _faulted) return false;

        for (int attempt = 0; attempt < 8; attempt++)
        {
            _readState.Sample = 0;
            _readState.Hr = 0;
            _readState.Flags = 0;
            _readState.Ready.Reset();
            Volatile.Write(ref _readState.Waiting, 1);

            // W trybie asynchronicznym 4 parametry wyjściowe muszą być NULL (0).
            int reqHr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, nint, nint, int>)
                Slot(_reader, VT_Reader_ReadSample))(
                _reader,
                MF_SOURCE_READER_FIRST_VIDEO_STREAM,
                0,
                0,
                0,
                0,
                0);

            if (reqHr < 0)
            {
                Interlocked.Exchange(ref _readState.Waiting, 0);
                _faulted = true;
                return false;
            }

            if (!_readState.Ready.Wait(ReadTimeoutMs))
            {
                if (Interlocked.Exchange(ref _readState.Waiting, 0) == 0)
                {
                    // Callback wygrał wyścig tuż po timeoutcie — poczekaj na Set() i zwolnij próbkę.
                    _readState.Ready.Wait();
                    ReleaseCom(Interlocked.Exchange(ref _readState.Sample, 0));
                }
                _faulted = true;
                return false;
            }

            int hr = _readState.Hr;
            uint flags = _readState.Flags;
            nint s = Interlocked.Exchange(ref _readState.Sample, 0);

            if (hr < 0 || (flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_ENDOFSTREAM)) != 0)
            {
                ReleaseCom(s);
                _faulted = true;
                return false;
            }

            if ((flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) != 0)
                ReadCurrentMediaType();

            if ((flags & MF_SOURCE_READERF_STREAMTICK) != 0 || s == 0)
            {
                ReleaseCom(s);
                continue;
            }

            if (!_confirmedFormat)
            {
                _confirmedFormat = true;
                ReadCurrentMediaType();
            }

            nint buf = 0;
            if (((delegate* unmanaged[Stdcall]<nint, out nint, int>)Slot(s, VT_Sample_ConvertToContiguousBuffer))(s, out buf) < 0 || buf == 0)
            {
                ReleaseCom(s);
                return false;
            }

            if (((delegate* unmanaged[Stdcall]<nint, out nint, out uint, out uint, int>)Slot(buf, VT_Buffer_Lock))(
                    buf, out nint ptr, out _, out uint len) < 0)
            {
                ReleaseCom(buf);
                ReleaseCom(s);
                return false;
            }

            sample = s;
            buffer = buf;
            dataPtr = ptr;
            curLen = len;
            return true;
        }

        return false;
    }

    private static void ReleaseBuffer(nint sample, nint buffer)
    {
        if (buffer != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, int>)Slot(buffer, VT_Buffer_Unlock))(buffer);
            ReleaseCom(buffer);
        }
        ReleaseCom(sample);
    }

    public void Dispose()
    {
        _faulted = true;
        ReleaseCom(_cameraControl);
        _cameraControl = 0;
        ReleaseCom(_videoProcAmp);
        _videoProcAmp = 0;
        ReleaseCom(_reader);
        _reader = 0;
        ShutdownAndReleaseSource(ref _mediaSource);
        ReleaseCom(_callbackPtr);
        _callbackPtr = 0;
    }

    private static bool EnumVideoDevices(out nint devicesPtr, out uint count)
    {
        devicesPtr = 0;
        count = 0;
        if (MFCreateAttributes(out nint attrs, 1) < 0 || attrs == 0)
            return false;

        try
        {
            if (AttrSetGUID(attrs, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID) < 0)
                return false;
            return MFEnumDeviceSources(attrs, out devicesPtr, out count) >= 0 && devicesPtr != 0;
        }
        finally
        {
            ReleaseCom(attrs);
        }
    }

    private static void ReleaseDeviceArray(nint devicesPtr, uint count)
    {
        if (devicesPtr == 0) return;
        for (uint i = 0; i < count; i++)
            ReleaseCom(((nint*)devicesPtr)[i]);
        Marshal.FreeCoTaskMem(devicesPtr);
    }

    private static void ShutdownAndReleaseSource(ref nint mediaSource)
    {
        if (mediaSource == 0) return;
        try { ((delegate* unmanaged[Stdcall]<nint, int>)Slot(mediaSource, VT_Source_Shutdown))(mediaSource); } catch { }
        ReleaseCom(mediaSource);
        mediaSource = 0;
    }

    private static double ReadFps(nint mediaType)
    {
        if (!AttrGetUINT64(mediaType, MF_MT_FRAME_RATE, out ulong rate))
            return 0;
        uint num = (uint)(rate >> 32);
        uint den = (uint)(rate & 0xFFFFFFFF);
        return num > 0 && den > 0 ? (double)num / den : 0;
    }

    private static readonly (int W, int H)[] CommonFrameSizes =
    {
        (3840, 2160), (2560, 1440), (1920, 1080), (1600, 900), (1280, 960),
        (1280, 720), (1024, 576), (960, 540), (848, 480), (800, 600),
        (640, 480), (640, 360), (424, 240), (352, 288), (320, 240), (320, 180),
        (176, 144), (160, 120),
    };

    // Windows 11 Frame Server potrafi zwrócić inny rozmiar bufora niż deklarowany w GetCurrentMediaType.
    private static bool TryInferFrameSize(uint curLen, int bytesNum, int bytesDen, out int width, out int height)
    {
        foreach (var (w, h) in CommonFrameSizes)
        {
            if ((long)w * h * bytesNum / bytesDen == curLen)
            {
                width = w;
                height = h;
                return true;
            }
        }
        width = 0;
        height = 0;
        return false;
    }

    private static uint PackYuvBgra(int y, int u, int v)
    {
        int r = Math.Clamp(y + ((359 * v) >> 8), 0, 255);
        int g = Math.Clamp(y - ((88 * u + 183 * v) >> 8), 0, 255);
        int b = Math.Clamp(y + ((454 * u) >> 8), 0, 255);
        return (uint)b | ((uint)g << 8) | ((uint)r << 16) | 0xFF000000u;
    }

    // ---- Niskopoziomowy callback COM (IMFSourceReaderCallback) ----

    private static nint* CreateCallbackVtbl()
    {
        nint* vtbl = (nint*)NativeMemory.Alloc(6, (nuint)sizeof(nint));
        vtbl[0] = (nint)(delegate* unmanaged[Stdcall]<CallbackObject*, Guid*, nint*, int>)&Callback_QueryInterface;
        vtbl[1] = (nint)(delegate* unmanaged[Stdcall]<CallbackObject*, uint>)&Callback_AddRef;
        vtbl[2] = (nint)(delegate* unmanaged[Stdcall]<CallbackObject*, uint>)&Callback_Release;
        vtbl[3] = (nint)(delegate* unmanaged[Stdcall]<CallbackObject*, int, uint, uint, long, nint, int>)&Callback_OnReadSample;
        vtbl[4] = (nint)(delegate* unmanaged[Stdcall]<CallbackObject*, uint, int>)&Callback_OnFlush;
        vtbl[5] = (nint)(delegate* unmanaged[Stdcall]<CallbackObject*, uint, nint, int>)&Callback_OnEvent;
        return vtbl;
    }

    private static nint CreateCallback(AsyncReadState state)
    {
        var obj = (CallbackObject*)NativeMemory.AllocZeroed((nuint)sizeof(CallbackObject));
        obj->Vtbl = CallbackVtbl;
        obj->RefCount = 1;
        obj->StateHandle = GCHandle.ToIntPtr(GCHandle.Alloc(state));
        return (nint)obj;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int Callback_QueryInterface(CallbackObject* self, Guid* riid, nint* ppv)
    {
        if (ppv == null) return unchecked((int)0x80070057);
        *ppv = 0;
        if (riid != null && (*riid == IID_IUnknown || *riid == IID_IMFSourceReaderCallback))
        {
            *ppv = (nint)self;
            Interlocked.Increment(ref self->RefCount);
            return 0;
        }
        return unchecked((int)0x80004002);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static uint Callback_AddRef(CallbackObject* self) =>
        (uint)Interlocked.Increment(ref self->RefCount);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static uint Callback_Release(CallbackObject* self)
    {
        int count = Interlocked.Decrement(ref self->RefCount);
        if (count == 0)
        {
            var handle = GCHandle.FromIntPtr(self->StateHandle);
            if (handle.Target is AsyncReadState state)
                ReleaseCom(Interlocked.Exchange(ref state.Sample, 0));
            handle.Free();
            NativeMemory.Free(self);
        }
        return (uint)count;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int Callback_OnReadSample(CallbackObject* self, int hrStatus, uint dwStreamIndex, uint dwStreamFlags, long llTimestamp, nint pSample)
    {
        try
        {
            var handle = GCHandle.FromIntPtr(self->StateHandle);
            if (handle.Target is not AsyncReadState state)
                return 0;

            if (Interlocked.Exchange(ref state.Waiting, 0) == 1)
            {
                state.Hr = hrStatus;
                state.Flags = dwStreamFlags;
                if (pSample != 0
                    && hrStatus >= 0
                    && (dwStreamFlags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_ENDOFSTREAM | MF_SOURCE_READERF_STREAMTICK)) == 0)
                {
                    ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(pSample, VT_AddRef))(pSample);
                    state.Sample = pSample;
                }
                else
                {
                    state.Sample = 0;
                }
                state.Ready.Set();
            }
            return 0;
        }
        catch
        {
            return unchecked((int)0x80004005);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int Callback_OnFlush(CallbackObject* self, uint dwStreamIndex) => 0;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int Callback_OnEvent(CallbackObject* self, uint dwStreamIndex, nint pEvent) => 0;

    // ---- Niskopoziomowe helpery vtable COM ----

    private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];

    private static void ReleaseCom(nint obj)
    {
        if (obj != 0)
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, VT_Release))(obj);
    }

    private static nint QueryInterface(nint obj, Guid iid)
    {
        if (obj == 0) return 0;
        return ((delegate* unmanaged[Stdcall]<nint, ref Guid, out nint, int>)Slot(obj, VT_QueryInterface))(
            obj, ref iid, out nint result) >= 0 ? result : 0;
    }

    private static int ReaderGetNativeMediaType(nint reader, uint index, out nint mediaType) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, out nint, int>)Slot(reader, VT_Reader_GetNativeMediaType))(
            reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, index, out mediaType);

    private static int ReaderGetCurrentMediaType(nint reader, out nint mediaType) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, out nint, int>)Slot(reader, VT_Reader_GetCurrentMediaType))(
            reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, out mediaType);

    private static int ReaderSetCurrentMediaType(nint reader, nint mediaType) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Slot(reader, VT_Reader_SetCurrentMediaType))(
            reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, mediaType);

    private static bool AttrGetUINT32(nint attr, Guid key, out uint val) =>
        ((delegate* unmanaged[Stdcall]<nint, ref Guid, out uint, int>)Slot(attr, VT_Attr_GetUINT32))(
            attr, ref key, out val) >= 0;

    private static bool AttrGetUINT64(nint attr, Guid key, out ulong val) =>
        ((delegate* unmanaged[Stdcall]<nint, ref Guid, out ulong, int>)Slot(attr, VT_Attr_GetUINT64))(
            attr, ref key, out val) >= 0;

    private static bool AttrGetGUID(nint attr, Guid key, out Guid val) =>
        ((delegate* unmanaged[Stdcall]<nint, ref Guid, out Guid, int>)Slot(attr, VT_Attr_GetGUID))(
            attr, ref key, out val) >= 0;

    private static int AttrSetGUID(nint attr, Guid key, Guid val) =>
        ((delegate* unmanaged[Stdcall]<nint, ref Guid, ref Guid, int>)Slot(attr, VT_Attr_SetGUID))(
            attr, ref key, ref val);

    private static int AttrSetUnknown(nint attr, Guid key, nint unknown) =>
        ((delegate* unmanaged[Stdcall]<nint, ref Guid, nint, int>)Slot(attr, VT_Attr_SetUnknown))(
            attr, ref key, unknown);

    private static string AttrGetString(nint attr, Guid key)
    {
        if (((delegate* unmanaged[Stdcall]<nint, ref Guid, out nint, out uint, int>)Slot(attr, VT_Attr_GetAllocatedString))(
                attr, ref key, out nint strPtr, out _) < 0 || strPtr == 0)
            return "";
        try { return Marshal.PtrToStringUni(strPtr) ?? ""; }
        finally { Marshal.FreeCoTaskMem(strPtr); }
    }

    private static bool CtrlGetRange(nint ctrl, int prop, out int min, out int max, out int def, out int caps) =>
        ((delegate* unmanaged[Stdcall]<nint, int, out int, out int, out int, out int, out int, int>)Slot(ctrl, VT_Ctrl_GetRange))(
            ctrl, prop, out min, out max, out _, out def, out caps) >= 0;

    private static bool CtrlGet(nint ctrl, int prop, out int val, out int flags) =>
        ((delegate* unmanaged[Stdcall]<nint, int, out int, out int, int>)Slot(ctrl, VT_Ctrl_Get))(
            ctrl, prop, out val, out flags) >= 0;
}

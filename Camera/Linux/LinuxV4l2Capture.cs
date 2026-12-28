using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace AmbientBrightness.Camera;

/// <summary>
/// Natywny backend przechwytywania wideo V4L2 dla Linuxa (x86_64) oparty wyłącznie o libc (open/ioctl/mmap/poll/close),
/// bez zależności od OpenCvSharpExtern czy zewnętrznych narzędzi CLI.
/// </summary>
internal sealed class LinuxV4l2Capture : IDisposable
{
    private const int O_RDWR = 2;
    private const int O_NONBLOCK = 0x800;
    private const int O_CLOEXEC = 0x80000;
    private const int PROT_READ = 1;
    private const int PROT_WRITE = 2;
    private const int MAP_SHARED = 1;
    private const int POLLIN = 0x0001;
    private const int EINTR = 4;
    private const int EAGAIN = 11;
    private static readonly nint MAP_FAILED = -1;

    // Stałe ioctl zweryfikowane względem /usr/include/linux/videodev2.h (x86_64)
    private const ulong VIDIOC_ENUM_FMT = 0xc0405602UL;
    private const ulong VIDIOC_G_FMT = 0xc0d05604UL;
    private const ulong VIDIOC_S_FMT = 0xc0d05605UL;
    private const ulong VIDIOC_REQBUFS = 0xc0145608UL;
    private const ulong VIDIOC_QUERYBUF = 0xc0585609UL;
    private const ulong VIDIOC_QBUF = 0xc058560fUL;
    private const ulong VIDIOC_DQBUF = 0xc0585611UL;
    private const ulong VIDIOC_STREAMON = 0x40045612UL;
    private const ulong VIDIOC_STREAMOFF = 0x40045613UL;
    private const ulong VIDIOC_G_PARM = 0xc0cc5615UL;
    private const ulong VIDIOC_S_PARM = 0xc0cc5616UL;
    private const ulong VIDIOC_G_CTRL = 0xc008561bUL;
    private const ulong VIDIOC_S_CTRL = 0xc008561cUL;
    private const ulong VIDIOC_QUERYCTRL = 0xc0445624UL;
    private const ulong VIDIOC_ENUM_FRAMESIZES = 0xc02c564aUL;
    private const ulong VIDIOC_ENUM_FRAMEINTERVALS = 0xc034564bUL;

    private const uint V4L2_BUF_TYPE_VIDEO_CAPTURE = 1;
    private const uint V4L2_MEMORY_MMAP = 1;
    private const uint V4L2_FIELD_ANY = 0;
    private const uint V4L2_FRMSIZE_TYPE_DISCRETE = 1;
    private const uint V4L2_FRMIVAL_TYPE_DISCRETE = 1;

    private const uint V4L2_PIX_FMT_YUYV = 0x56595559;
    private const uint V4L2_PIX_FMT_MJPEG = 0x47504a4d;
    private const uint V4L2_PIX_FMT_NV12 = 0x3231564e;
    private const uint V4L2_PIX_FMT_GREY = 0x59455247;

    private const uint V4L2_CID_BRIGHTNESS = 0x00980900;
    private const uint V4L2_CID_CONTRAST = 0x00980901;
    private const uint V4L2_CID_GAIN = 0x00980913;
    private const uint V4L2_CID_EXPOSURE_AUTO = 0x009a0901;
    private const uint V4L2_CID_EXPOSURE_ABSOLUTE = 0x009a0902;
    private const int V4L2_EXPOSURE_MANUAL = 1;

    private const int BufferCount = 4;

    private static readonly uint[] PreferredPixelFormats =
    {
        V4L2_PIX_FMT_YUYV,
        V4L2_PIX_FMT_MJPEG,
        V4L2_PIX_FMT_NV12,
        V4L2_PIX_FMT_GREY,
    };

    private int _fd = -1;
    private bool _streaming;
    private readonly List<(nint Ptr, nuint Length)> _buffers = new();
    private byte[] _rawBuf = Array.Empty<byte>();
    private byte[] _bgraBuf = Array.Empty<byte>();
    private bool _controlsSaved;
    private int? _savedAutoExposure;
    private int? _savedExposureAbsolute;
    private int? _savedGain;

    public int CameraIndex { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int BytesPerLine { get; private set; }
    public uint PixelFormat { get; private set; }
    public double Fps { get; private set; }
    public bool IsOpened => _fd >= 0 && _streaming;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open(string pathname, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, ulong request, ref byte arg);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, ulong request, ref int arg);

    [DllImport("libc", SetLastError = true)]
    private static extern nint mmap(nint addr, nuint length, int prot, int flags, int fd, long offset);

    [DllImport("libc", SetLastError = true)]
    private static extern int munmap(nint addr, nuint length);

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollFd fds, nuint nfds, int timeout);

    public static LinuxV4l2Capture? Open(int cameraIndex, int width, int height, int fps)
    {
        string path = $"/dev/video{cameraIndex}";
        int fd = open(path, O_RDWR | O_NONBLOCK | O_CLOEXEC);
        if (fd < 0) return null;

        var cap = new LinuxV4l2Capture
        {
            _fd = fd,
            CameraIndex = cameraIndex,
        };

        try
        {
            if (!cap.ConfigureFormat(width, height))
            {
                cap.Dispose();
                return null;
            }

            cap.ConfigureFps(fps);

            if (!cap.InitMmapAndStart())
            {
                cap.Dispose();
                return null;
            }

            return cap;
        }
        catch
        {
            cap.Dispose();
            return null;
        }
    }

    private bool ConfigureFormat(int requestedWidth, int requestedHeight)
    {
        var supported = EnumPixelFormats(_fd);

        // Jeśli podano rozdzielczość, preferujemy YUYV/MJPEG/NV12/GREY.
        foreach (uint pixFmt in PreferredPixelFormats)
        {
            if (supported.Count > 0 && !supported.Contains(pixFmt))
                continue;
            if (TrySetFormat(requestedWidth, requestedHeight, pixFmt))
                return true;
        }

        // Ostatecznie pobierz aktualny format urządzenia (jeśli sterownik używa np. innego YUV).
        var gfmt = new byte[208];
        BinaryPrimitives.WriteUInt32LittleEndian(gfmt.AsSpan(0, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);
        if (IoctlRetry(_fd, VIDIOC_G_FMT, gfmt) != 0)
            return false;

        Width = (int)BinaryPrimitives.ReadUInt32LittleEndian(gfmt.AsSpan(8, 4));
        Height = (int)BinaryPrimitives.ReadUInt32LittleEndian(gfmt.AsSpan(12, 4));
        PixelFormat = BinaryPrimitives.ReadUInt32LittleEndian(gfmt.AsSpan(16, 4));
        BytesPerLine = (int)BinaryPrimitives.ReadUInt32LittleEndian(gfmt.AsSpan(24, 4));
        return Width > 0 && Height > 0;
    }

    private bool TrySetFormat(int requestedWidth, int requestedHeight, uint pixFmt)
    {
        var fmt = new byte[208];
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(0, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(8, 4), (uint)(requestedWidth > 0 ? requestedWidth : 640));
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(12, 4), (uint)(requestedHeight > 0 ? requestedHeight : 480));
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(16, 4), pixFmt);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(20, 4), V4L2_FIELD_ANY);

        if (IoctlRetry(_fd, VIDIOC_S_FMT, fmt) != 0)
            return false;

        uint actualFmt = BinaryPrimitives.ReadUInt32LittleEndian(fmt.AsSpan(16, 4));
        if (actualFmt != pixFmt)
            return false;

        Width = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt.AsSpan(8, 4));
        Height = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt.AsSpan(12, 4));
        PixelFormat = actualFmt;
        BytesPerLine = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt.AsSpan(24, 4));
        return Width > 0 && Height > 0;
    }

    private void ConfigureFps(int requestedFps)
    {
        var parm = new byte[204];
        BinaryPrimitives.WriteUInt32LittleEndian(parm.AsSpan(0, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);

        if (requestedFps > 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(parm.AsSpan(12, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(parm.AsSpan(16, 4), (uint)requestedFps);
            IoctlRetry(_fd, VIDIOC_S_PARM, parm);
        }

        Array.Clear(parm);
        BinaryPrimitives.WriteUInt32LittleEndian(parm.AsSpan(0, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);
        if (IoctlRetry(_fd, VIDIOC_G_PARM, parm) == 0)
        {
            uint num = BinaryPrimitives.ReadUInt32LittleEndian(parm.AsSpan(12, 4));
            uint den = BinaryPrimitives.ReadUInt32LittleEndian(parm.AsSpan(16, 4));
            if (num > 0 && den > 0)
                Fps = (double)den / num;
        }
    }

    private bool InitMmapAndStart()
    {
        var req = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(0, 4), BufferCount);
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(4, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(8, 4), V4L2_MEMORY_MMAP);
        if (IoctlRetry(_fd, VIDIOC_REQBUFS, req) != 0)
            return false;

        uint allocated = BinaryPrimitives.ReadUInt32LittleEndian(req.AsSpan(0, 4));
        if (allocated == 0) return false;

        var buf = new byte[88];
        for (uint i = 0; i < allocated; i++)
        {
            Array.Clear(buf);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), i);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(60, 4), V4L2_MEMORY_MMAP);
            if (IoctlRetry(_fd, VIDIOC_QUERYBUF, buf) != 0)
                return false;

            uint length = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(72, 4));
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(64, 4));

            nint ptr = mmap(0, length, PROT_READ | PROT_WRITE, MAP_SHARED, _fd, offset);
            if (ptr == MAP_FAILED)
                return false;

            _buffers.Add((ptr, length));

            if (IoctlRetry(_fd, VIDIOC_QBUF, buf) != 0)
                return false;
        }

        int type = (int)V4L2_BUF_TYPE_VIDEO_CAPTURE;
        if (ioctl(_fd, VIDIOC_STREAMON, ref type) != 0)
            return false;

        _streaming = true;
        return true;
    }

    /// <summary>
    /// Przełącza kamerę w tryb manualny na czas pomiaru jasności, dobierając domyślne (lub środkowe)
    /// wartości ekspozycji i wzmocnienia z VIDIOC_QUERYCTRL. Poprzednie wartości są przywracane w Dispose().
    /// </summary>
    public void ApplyFixedMeasurementExposure()
    {
        if (_fd < 0) return;

        if (!_controlsSaved)
        {
            _savedAutoExposure = TryGetControl(_fd, V4L2_CID_EXPOSURE_AUTO);
            _savedExposureAbsolute = TryGetControl(_fd, V4L2_CID_EXPOSURE_ABSOLUTE);
            _savedGain = TryGetControl(_fd, V4L2_CID_GAIN);
            _controlsSaved = true;
        }

        SetControl(_fd, V4L2_CID_EXPOSURE_AUTO, V4L2_EXPOSURE_MANUAL);

        var expSpec = QueryControlSpec(_fd, V4L2_CID_EXPOSURE_ABSOLUTE);
        int targetExp = expSpec is { } es
            ? (es.Default > es.Min ? es.Default : (es.Min + es.Max) / 2)
            : 156;
        SetControl(_fd, V4L2_CID_EXPOSURE_ABSOLUTE, targetExp);

        if (QueryControlSpec(_fd, V4L2_CID_GAIN) is { } gs && gs.Max > gs.Min)
        {
            int targetGain = gs.Default > gs.Min ? gs.Default : (gs.Min + gs.Max) / 2;
            SetControl(_fd, V4L2_CID_GAIN, targetGain);
        }
    }

    private void RestoreControls()
    {
        if (_fd < 0 || !_controlsSaved) return;
        try
        {
            int restoreMode = _savedAutoExposure
                              ?? QueryControlSpec(_fd, V4L2_CID_EXPOSURE_AUTO)?.Default
                              ?? 3;
            if (_savedGain is { } savedGain)
                SetControl(_fd, V4L2_CID_GAIN, savedGain);
            if (restoreMode == V4L2_EXPOSURE_MANUAL && _savedExposureAbsolute is { } savedExp)
                SetControl(_fd, V4L2_CID_EXPOSURE_ABSOLUTE, savedExp);
            SetControl(_fd, V4L2_CID_EXPOSURE_AUTO, restoreMode);
        }
        catch { }
        _controlsSaved = false;
    }

    public unsafe bool TryReadLuma(out double luma, int timeoutMs = 1500)
    {
        luma = 0;
        if (!DequeueFrame(timeoutMs, out int bufIndex, out int bytesUsed))
            return false;

        try
        {
            var (ptr, _) = _buffers[bufIndex];
            if (PixelFormat == V4L2_PIX_FMT_MJPEG)
                return TryComputeMjpegLuma(ptr, bytesUsed, out luma);

            var data = new ReadOnlySpan<byte>((void*)ptr, bytesUsed);
            return TryComputeLuma(data, out luma);
        }
        finally
        {
            RequeueBuffer(bufIndex);
        }
    }

    public bool TryReadBgra(out byte[] bgra, out int width, out int height, int timeoutMs = 1000)
    {
        bgra = Array.Empty<byte>();
        width = Width;
        height = Height;
        if (!DequeueFrame(timeoutMs, out int bufIndex, out int bytesUsed))
            return false;

        try
        {
            if (PixelFormat == V4L2_PIX_FMT_MJPEG)
            {
                if (!TryDecodeMjpegPtr(_buffers[bufIndex].Ptr, bytesUsed, out width, out height))
                    return false;
                bgra = _bgraBuf;
                return true;
            }

            CopyBuffer(bufIndex, bytesUsed);
            if (!TryConvertToBgra(_rawBuf.AsSpan(0, bytesUsed), out width, out height))
                return false;
            bgra = _bgraBuf;
            return true;
        }
        finally
        {
            RequeueBuffer(bufIndex);
        }
    }

    public CameraDebugInfo ReadDebugInfo(double readMs, bool reused)
    {
        double brightness = GetControl(_fd, V4L2_CID_BRIGHTNESS);
        double contrast = GetControl(_fd, V4L2_CID_CONTRAST);
        double autoExp = GetControl(_fd, V4L2_CID_EXPOSURE_AUTO);
        double exposure = GetControl(_fd, V4L2_CID_EXPOSURE_ABSOLUTE);
        double gain = GetControl(_fd, V4L2_CID_GAIN);

        return new CameraDebugInfo(
            CameraIndex,
            Width,
            Height,
            Fps,
            brightness,
            contrast,
            autoExp,
            exposure,
            gain,
            DecodeFourCc(PixelFormat),
            readMs,
            reused);
    }

    private bool DequeueFrame(int timeoutMs, out int bufIndex, out int bytesUsed)
    {
        bufIndex = -1;
        bytesUsed = 0;
        if (!IsOpened) return false;

        var pfd = new PollFd { Fd = _fd, Events = POLLIN };
        int pollRes;
        do
        {
            pollRes = poll(ref pfd, 1, timeoutMs);
        } while (pollRes < 0 && Marshal.GetLastPInvokeError() == EINTR);

        if (pollRes <= 0 || (pfd.Revents & POLLIN) == 0)
            return false;

        Span<byte> buf = stackalloc byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(4, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(60, 4), V4L2_MEMORY_MMAP);

        if (IoctlRetry(_fd, VIDIOC_DQBUF, buf) != 0)
        {
            int err = Marshal.GetLastPInvokeError();
            if (err == EAGAIN) return false;
            return false;
        }

        bufIndex = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4));
        if (bufIndex < 0 || bufIndex >= _buffers.Count)
            return false;

        int maxLen = (int)_buffers[bufIndex].Length;
        int used = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4));
        bytesUsed = used > 0 && used <= maxLen ? used : maxLen;
        if (bytesUsed <= 0)
        {
            RequeueBuffer(bufIndex);
            bufIndex = -1;
            return false;
        }
        return true;
    }

    private void RequeueBuffer(int bufIndex)
    {
        if (_fd < 0 || bufIndex < 0 || bufIndex >= _buffers.Count) return;
        Span<byte> buf = stackalloc byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(0, 4), (uint)bufIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(4, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(60, 4), V4L2_MEMORY_MMAP);
        IoctlRetry(_fd, VIDIOC_QBUF, buf);
    }

    private void CopyBuffer(int bufIndex, int bytesUsed)
    {
        if (_rawBuf.Length < bytesUsed)
            _rawBuf = new byte[bytesUsed];
        Marshal.Copy(_buffers[bufIndex].Ptr, _rawBuf, 0, bytesUsed);
    }

    private bool TryComputeLuma(ReadOnlySpan<byte> data, out double luma)
    {
        luma = 0;
        int step = Math.Max(1, Math.Min(Width, Height) / 160);
        switch (PixelFormat)
        {
            case V4L2_PIX_FMT_YUYV:
            {
                int stride = BytesPerLine >= Width * 2 ? BytesPerLine : Width * 2;
                long sum = 0;
                long count = 0;
                for (int y = 0; y < Height; y += step)
                {
                    int row = y * stride;
                    if (row + Width * 2 > data.Length) break;
                    for (int x = 0; x < Width; x += step)
                    {
                        sum += data[row + x * 2];
                        count++;
                    }
                }
                if (count == 0) return false;
                luma = (double)sum / count;
                return true;
            }
            case V4L2_PIX_FMT_NV12:
            case V4L2_PIX_FMT_GREY:
            {
                int stride = BytesPerLine >= Width ? BytesPerLine : Width;
                long sum = 0;
                long count = 0;
                for (int y = 0; y < Height; y += step)
                {
                    int row = y * stride;
                    if (row + Width > data.Length) break;
                    for (int x = 0; x < Width; x += step)
                    {
                        sum += data[row + x];
                        count++;
                    }
                }
                if (count == 0) return false;
                luma = (double)sum / count;
                return true;
            }
            default:
                return false;
        }
    }

    private bool TryComputeMjpegLuma(nint ptr, int length, out double luma)
    {
        luma = 0;
        if (!TryDecodeMjpegPtr(ptr, length, out int w, out int h)) return false;
        int step = Math.Max(1, Math.Min(w, h) / 160);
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

    private bool TryConvertToBgra(ReadOnlySpan<byte> data, out int outW, out int outH)
    {
        outW = Width;
        outH = Height;

        if (PixelFormat == V4L2_PIX_FMT_MJPEG)
            return TryDecodeMjpeg(data, out outW, out outH);

        int needed = Width * Height * 4;
        if (_bgraBuf.Length < needed)
            _bgraBuf = new byte[needed];

        switch (PixelFormat)
        {
            case V4L2_PIX_FMT_YUYV:
            {
                int stride = BytesPerLine >= Width * 2 ? BytesPerLine : Width * 2;
                int dst = 0;
                for (int y = 0; y < Height; y++)
                {
                    int row = y * stride;
                    if (row + Width * 2 > data.Length) return false;
                    for (int x = 0; x < Width; x += 2)
                    {
                        int o = row + x * 2;
                        int y0 = data[o];
                        int u = data[o + 1] - 128;
                        int y1 = data[o + 2];
                        int v = data[o + 3] - 128;

                        WriteYuvPixel(_bgraBuf, ref dst, y0, u, v);
                        if (x + 1 < Width)
                            WriteYuvPixel(_bgraBuf, ref dst, y1, u, v);
                    }
                }
                return true;
            }
            case V4L2_PIX_FMT_NV12:
            {
                int stride = BytesPerLine >= Width ? BytesPerLine : Width;
                int uvStart = stride * Height;
                if (uvStart + stride * (Height / 2) > data.Length) return false;
                int dst = 0;
                for (int y = 0; y < Height; y++)
                {
                    int yRow = y * stride;
                    int uvRow = uvStart + (y / 2) * stride;
                    for (int x = 0; x < Width; x++)
                    {
                        int yv = data[yRow + x];
                        int uvIdx = uvRow + (x & ~1);
                        int u = data[uvIdx] - 128;
                        int v = data[uvIdx + 1] - 128;
                        WriteYuvPixel(_bgraBuf, ref dst, yv, u, v);
                    }
                }
                return true;
            }
            case V4L2_PIX_FMT_GREY:
            {
                int stride = BytesPerLine >= Width ? BytesPerLine : Width;
                int dst = 0;
                for (int y = 0; y < Height; y++)
                {
                    int row = y * stride;
                    if (row + Width > data.Length) return false;
                    for (int x = 0; x < Width; x++)
                    {
                        byte g = data[row + x];
                        _bgraBuf[dst++] = g;
                        _bgraBuf[dst++] = g;
                        _bgraBuf[dst++] = g;
                        _bgraBuf[dst++] = 255;
                    }
                }
                return true;
            }
            default:
                return false;
        }
    }

    private static void WriteYuvPixel(byte[] dst, ref int pos, int y, int u, int v)
    {
        int c = y;
        int r = c + ((359 * v) >> 8);
        int g = c - ((88 * u + 183 * v) >> 8);
        int b = c + ((454 * u) >> 8);
        dst[pos++] = (byte)Math.Clamp(b, 0, 255);
        dst[pos++] = (byte)Math.Clamp(g, 0, 255);
        dst[pos++] = (byte)Math.Clamp(r, 0, 255);
        dst[pos++] = 255;
    }

    private unsafe bool TryDecodeMjpegPtr(nint ptr, int length, out int outW, out int outH)
    {
        outW = Width;
        outH = Height;
        using var skData = SKData.Create(ptr, length);
        if (skData == null) return false;
        using var codec = SKCodec.Create(skData);
        if (codec == null) return false;

        outW = codec.Info.Width;
        outH = codec.Info.Height;
        int needed = outW * outH * 4;
        if (_bgraBuf.Length < needed)
            _bgraBuf = new byte[needed];

        var info = new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Opaque);
        fixed (byte* dst = _bgraBuf)
            return codec.GetPixels(info, (nint)dst) == SKCodecResult.Success;
    }

    private bool TryDecodeMjpeg(ReadOnlySpan<byte> data, out int outW, out int outH)
    {
        outW = Width;
        outH = Height;
        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData);
        if (codec == null) return false;

        outW = codec.Info.Width;
        outH = codec.Info.Height;
        int needed = outW * outH * 4;
        if (_bgraBuf.Length < needed)
            _bgraBuf = new byte[needed];

        var info = new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Opaque);
        unsafe
        {
            fixed (byte* dst = _bgraBuf)
                return codec.GetPixels(info, (nint)dst) == SKCodecResult.Success;
        }
    }

    public static Dictionary<(int W, int H), HashSet<int>> ListResolutions(int cameraIndex)
    {
        var result = new Dictionary<(int W, int H), HashSet<int>>();
        int fd = open($"/dev/video{cameraIndex}", O_RDWR | O_NONBLOCK | O_CLOEXEC);
        if (fd < 0) return result;

        try
        {
            var formats = EnumPixelFormats(fd);
            var fsize = new byte[44];
            var fival = new byte[52];

            foreach (uint fmt in formats)
            {
                for (uint i = 0; ; i++)
                {
                    Array.Clear(fsize);
                    BinaryPrimitives.WriteUInt32LittleEndian(fsize.AsSpan(0, 4), i);
                    BinaryPrimitives.WriteUInt32LittleEndian(fsize.AsSpan(4, 4), fmt);
                    if (IoctlRetry(fd, VIDIOC_ENUM_FRAMESIZES, fsize) != 0) break;

                    uint fsizeType = BinaryPrimitives.ReadUInt32LittleEndian(fsize.AsSpan(8, 4));
                    if (fsizeType != V4L2_FRMSIZE_TYPE_DISCRETE) continue;

                    int w = (int)BinaryPrimitives.ReadUInt32LittleEndian(fsize.AsSpan(12, 4));
                    int h = (int)BinaryPrimitives.ReadUInt32LittleEndian(fsize.AsSpan(16, 4));
                    if (w <= 0 || h <= 0) continue;

                    if (!result.TryGetValue((w, h), out var fpsSet))
                    {
                        fpsSet = new HashSet<int>();
                        result[(w, h)] = fpsSet;
                    }

                    for (uint j = 0; ; j++)
                    {
                        Array.Clear(fival);
                        BinaryPrimitives.WriteUInt32LittleEndian(fival.AsSpan(0, 4), j);
                        BinaryPrimitives.WriteUInt32LittleEndian(fival.AsSpan(4, 4), fmt);
                        BinaryPrimitives.WriteUInt32LittleEndian(fival.AsSpan(8, 4), (uint)w);
                        BinaryPrimitives.WriteUInt32LittleEndian(fival.AsSpan(12, 4), (uint)h);
                        if (IoctlRetry(fd, VIDIOC_ENUM_FRAMEINTERVALS, fival) != 0) break;

                        uint fivalType = BinaryPrimitives.ReadUInt32LittleEndian(fival.AsSpan(16, 4));
                        if (fivalType != V4L2_FRMIVAL_TYPE_DISCRETE) continue;

                        uint num = BinaryPrimitives.ReadUInt32LittleEndian(fival.AsSpan(20, 4));
                        uint den = BinaryPrimitives.ReadUInt32LittleEndian(fival.AsSpan(24, 4));
                        if (num > 0 && den > 0)
                        {
                            int rounded = (int)Math.Round((double)den / num);
                            if (rounded is >= 1 and <= 240)
                                fpsSet.Add(rounded);
                        }
                    }
                }
            }
        }
        finally
        {
            close(fd);
        }

        return result;
    }

    public static CameraExposureRange? GetExposureRange(int cameraIndex)
    {
        int fd = open($"/dev/video{cameraIndex}", O_RDWR | O_NONBLOCK | O_CLOEXEC);
        if (fd < 0) return null;

        try
        {
            var qctrl = new byte[68];
            BinaryPrimitives.WriteUInt32LittleEndian(qctrl.AsSpan(0, 4), V4L2_CID_EXPOSURE_ABSOLUTE);
            if (IoctlRetry(fd, VIDIOC_QUERYCTRL, qctrl) != 0)
                return null;

            int min = BinaryPrimitives.ReadInt32LittleEndian(qctrl.AsSpan(40, 4));
            int max = BinaryPrimitives.ReadInt32LittleEndian(qctrl.AsSpan(44, 4));
            return max > min ? new CameraExposureRange(min, max) : null;
        }
        finally
        {
            close(fd);
        }
    }

    private static List<uint> EnumPixelFormats(int fd)
    {
        var list = new List<uint>();
        var desc = new byte[64];
        for (uint i = 0; ; i++)
        {
            Array.Clear(desc);
            BinaryPrimitives.WriteUInt32LittleEndian(desc.AsSpan(0, 4), i);
            BinaryPrimitives.WriteUInt32LittleEndian(desc.AsSpan(4, 4), V4L2_BUF_TYPE_VIDEO_CAPTURE);
            if (IoctlRetry(fd, VIDIOC_ENUM_FMT, desc) != 0) break;
            list.Add(BinaryPrimitives.ReadUInt32LittleEndian(desc.AsSpan(44, 4)));
        }
        return list;
    }

    private static void SetControl(int fd, uint id, int value)
    {
        var ctrl = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(ctrl.AsSpan(0, 4), id);
        BinaryPrimitives.WriteInt32LittleEndian(ctrl.AsSpan(4, 4), value);
        IoctlRetry(fd, VIDIOC_S_CTRL, ctrl);
    }

    private static int? TryGetControl(int fd, uint id)
    {
        var ctrl = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(ctrl.AsSpan(0, 4), id);
        if (IoctlRetry(fd, VIDIOC_G_CTRL, ctrl) != 0) return null;
        return BinaryPrimitives.ReadInt32LittleEndian(ctrl.AsSpan(4, 4));
    }

    private static double GetControl(int fd, uint id) =>
        TryGetControl(fd, id) ?? -1;

    private static (int Min, int Max, int Default)? QueryControlSpec(int fd, uint id)
    {
        var qctrl = new byte[68];
        BinaryPrimitives.WriteUInt32LittleEndian(qctrl.AsSpan(0, 4), id);
        if (IoctlRetry(fd, VIDIOC_QUERYCTRL, qctrl) != 0) return null;
        int min = BinaryPrimitives.ReadInt32LittleEndian(qctrl.AsSpan(40, 4));
        int max = BinaryPrimitives.ReadInt32LittleEndian(qctrl.AsSpan(44, 4));
        int def = BinaryPrimitives.ReadInt32LittleEndian(qctrl.AsSpan(52, 4));
        return (min, max, def);
    }

    private static int IoctlRetry(int fd, ulong request, Span<byte> buffer)
    {
        int res;
        do
        {
            res = ioctl(fd, request, ref buffer[0]);
        } while (res == -1 && Marshal.GetLastPInvokeError() == EINTR);
        return res;
    }

    private static string DecodeFourCc(uint code)
    {
        if (code == 0) return "–";
        Span<char> chars = stackalloc char[4];
        for (int i = 0; i < 4; i++)
        {
            int b = (int)((code >> (i * 8)) & 0xFF);
            if (b < 32 || b > 126) return "–";
            chars[i] = (char)b;
        }
        return new string(chars);
    }

    public void Dispose()
    {
        if (_fd >= 0 && _streaming)
        {
            try
            {
                int type = (int)V4L2_BUF_TYPE_VIDEO_CAPTURE;
                ioctl(_fd, VIDIOC_STREAMOFF, ref type);
            }
            catch { }
            _streaming = false;
        }

        foreach (var (ptr, length) in _buffers)
        {
            try { munmap(ptr, length); } catch { }
        }
        _buffers.Clear();

        if (_fd >= 0)
        {
            RestoreControls();
            try { close(_fd); } catch { }
            _fd = -1;
        }
    }
}

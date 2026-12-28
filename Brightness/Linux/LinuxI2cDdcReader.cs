using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AmbientBrightness.Brightness;

/// <summary>
/// Lekki czytnik VCP 0x10 (jasność) bezpośrednio po /dev/i2c-* przez libc ioctl.
/// Używany przez benchmark dla monitorów KDE, aby zmierzyć rzeczywisty czas reakcji sprzętu
/// zamiast buforowanej właściwości Brightness w D-Bus PowerDevil.
/// </summary>
internal static class LinuxI2cDdcReader
{
    private const string DrmRoot = "/sys/class/drm";
    private const string DevRoot = "/dev";
    private const int O_RDWR = 2;
    private const uint I2C_SLAVE = 0x0703;
    private const byte DdcAddress = 0x37;
    private const byte DdcHostAddress = 0x6E;
    private const byte VcpBrightness = 0x10;
    private static readonly Regex I2cDeviceRegex = new("^i2c-([0-9]+)$", RegexOptions.Compiled);
    private static readonly Regex NonAlnumRegex = new("[^a-z0-9]+", RegexOptions.Compiled);

    public static string? FindBrightnessBus(string? monitorId = null)
    {
        if (!OperatingSystem.IsLinux())
            return null;

        var candidates = FindConnectedExternalDdcBuses();
        if (candidates.Count == 0)
            return null;

        // 1. Dopasuj dokładnie po nazwie modelu z EDID (bezpieczne przy wielu monitorach zewnętrznych).
        if (!string.IsNullOrWhiteSpace(monitorId))
        {
            foreach (var (busPath, edidModel) in candidates)
            {
                if (DoesEdidMatchMonitor(edidModel, monitorId) && ReadVcpBrightness(busPath) is not null)
                    return busPath;
            }

            // Gdy podłączony jest więcej niż jeden monitor zewnętrzny, nie zgadujemy innego busa.
            if (candidates.Count > 1)
                return null;
        }

        // 2. Fallback wyłącznie dla jednego zewnętrznego monitora (gdy etykieta KDE różni się od modelu EDID).
        foreach (var (busPath, _) in candidates)
        {
            if (ReadVcpBrightness(busPath) is not null)
                return busPath;
        }

        return null;
    }

    internal static List<(string Connector, string? BusPath, string? EdidModel)> GetConnectedExternalDisplays()
    {
        var result = new List<(string Connector, string? BusPath, string? EdidModel)>();
        if (!OperatingSystem.IsLinux() || !Directory.Exists(DrmRoot))
            return result;

        try
        {
            foreach (string dir in Directory.GetDirectories(DrmRoot).OrderBy(d => d, StringComparer.Ordinal))
            {
                string connector = Path.GetFileName(dir);
                if (!LinuxI2cPermissions.IsExternalConnectorName(connector))
                    continue;

                string statusPath = Path.Combine(dir, "status");
                if (!File.Exists(statusPath))
                    continue;
                if (!string.Equals(File.ReadAllText(statusPath).Trim(), "connected", StringComparison.OrdinalIgnoreCase))
                    continue;

                string? busPath = null;
                string ddcLink = Path.Combine(dir, "ddc");
                if (Directory.Exists(ddcLink) || File.Exists(ddcLink))
                {
                    FileSystemInfo? target = File.ResolveLinkTarget(ddcLink, returnFinalTarget: true);
                    string? i2cName = target?.Name;
                    if (!string.IsNullOrEmpty(i2cName) && I2cDeviceRegex.IsMatch(i2cName))
                    {
                        string candidateBus = Path.Combine(DevRoot, i2cName);
                        if (File.Exists(candidateBus))
                            busPath = candidateBus;
                    }
                }

                string? edidModel = null;
                string edidPath = Path.Combine(dir, "edid");
                if (File.Exists(edidPath))
                {
                    try { edidModel = ParseEdidModelName(File.ReadAllBytes(edidPath)); }
                    catch { /* brak lub nieczytelny EDID */ }
                }

                result.Add((connector, busPath, edidModel));
            }
        }
        catch { /* ignoruj błędy enumeracji sysfs */ }

        return result;
    }

    private static List<(string BusPath, string? EdidModel)> FindConnectedExternalDdcBuses()
    {
        var result = new List<(string BusPath, string? EdidModel)>();
        foreach (var (_, busPath, edidModel) in GetConnectedExternalDisplays())
        {
            if (busPath is null) continue;
            if (!result.Any(x => string.Equals(x.BusPath, busPath, StringComparison.Ordinal)))
                result.Add((busPath, edidModel));
        }
        return result;
    }

    internal static string? ParseEdidModelName(ReadOnlySpan<byte> edid)
    {
        if (edid.Length < 128) return null;

        // 4 bloki deskryptorów po 18 bajtów zaczynają się pod offsetami 54, 72, 90, 108.
        // Tag 0xFC oznacza Monitor Name (ASCII, zakończony '\n' lub dopełniony spacjami).
        for (int offset = 54; offset <= 108; offset += 18)
        {
            if (edid[offset] != 0x00 || edid[offset + 1] != 0x00 || edid[offset + 2] != 0x00 || edid[offset + 3] != 0xFC)
                continue;

            ReadOnlySpan<byte> raw = edid.Slice(offset + 5, 13);
            int end = raw.Length;
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] == 0x0A || raw[i] == 0x00)
                {
                    end = i;
                    break;
                }
            }

            string name = Encoding.ASCII.GetString(raw[..end]).Trim();
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }

        return null;
    }

    internal static bool DoesEdidMatchMonitor(string? edidModel, string? monitorId)
    {
        if (string.IsNullOrWhiteSpace(edidModel) || string.IsNullOrWhiteSpace(monitorId))
            return false;

        string id = monitorId;
        if (id.StartsWith("kde:", StringComparison.Ordinal))
            id = id[4..];

        string normModel = NormalizeToken(edidModel);
        string normId = NormalizeToken(id);
        return normModel.Length >= 3 && normId.Contains(normModel, StringComparison.Ordinal);
    }

    private static string NormalizeToken(string value) =>
        NonAlnumRegex.Replace(value.ToLowerInvariant(), " ").Trim();

    internal sealed class I2cSession : IDisposable
    {
        private int _fd;

        public I2cSession(int fd) => _fd = fd;

        public int? ReadVcpBrightness() => _fd >= 0 ? ReadVcpBrightnessFd(_fd) : null;

        public void Dispose()
        {
            int fd = Interlocked.Exchange(ref _fd, -1);
            if (fd >= 0) Close(fd);
        }
    }

    public static I2cSession? OpenSession(string devicePath)
    {
        if (!OperatingSystem.IsLinux()) return null;
        int fd = Open(devicePath, O_RDWR);
        if (fd < 0) return null;
        if (Ioctl(fd, I2C_SLAVE, DdcAddress) < 0)
        {
            Close(fd);
            return null;
        }
        return new I2cSession(fd);
    }

    public static int? ReadVcpBrightness(string devicePath)
    {
        using var session = OpenSession(devicePath);
        return session?.ReadVcpBrightness();
    }

    private static unsafe int? ReadVcpBrightnessFd(int fd)
    {
        try
        {
            byte* request = stackalloc byte[5];
            request[0] = 0x51;
            request[1] = 0x82;
            request[2] = 0x01;
            request[3] = VcpBrightness;
            request[4] = ComputeChecksum(DdcHostAddress, new ReadOnlySpan<byte>(request, 4));

            if (Write(fd, request, 5) != 5)
                return null;

            Thread.Sleep(50);

            byte* response = stackalloc byte[12];
            long bytesRead = Read(fd, response, 12);
            if (bytesRead < 11)
                return null;

            return ParseVcpBrightnessResponse(new ReadOnlySpan<byte>(response, (int)bytesRead));
        }
        catch
        {
            return null;
        }
    }

    internal static int? ParseVcpBrightnessResponse(ReadOnlySpan<byte> response)
    {
        // Format odpowiedzi DDC/CI Get VCP Feature Reply (11 bajtów + opcjonalny padding):
        // [0]=0x6E, [1]=0x88 (len=8), [2]=0x02 (GetVCP reply), [3]=0x00 (OK), [4]=0x10 (VCP code),
        // [5]=type, [6..7]=max (BE), [8..9]=cur (BE), [10]=checksum
        if (response.Length < 11) return null;
        if (response[0] != DdcHostAddress) return null;
        if (response[2] != 0x02 || response[3] != 0x00 || response[4] != VcpBrightness) return null;

        byte expectedChecksum = ComputeChecksum(0x50, response[..10]);
        if (response[10] != expectedChecksum) return null;

        int max = (response[6] << 8) | response[7];
        int cur = (response[8] << 8) | response[9];
        if (max <= 0) return null;

        return (int)Math.Clamp(Math.Round(cur * 100.0 / max), 0, 100);
    }

    private static byte ComputeChecksum(byte seed, ReadOnlySpan<byte> data)
    {
        byte chk = seed;
        foreach (byte b in data)
            chk ^= b;
        return chk;
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string pathname, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int Ioctl(int fd, uint request, uint arg);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern unsafe long Write(int fd, byte* buf, nuint count);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    private static extern unsafe long Read(int fd, byte* buf, nuint count);
}

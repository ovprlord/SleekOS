using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SleekHub.Core.Monitoring;

namespace SleekHub.Platform;

public enum DriveState { Unknown, Healthy, Warning, Unhealthy }
/// <param name="Refused">Windows keeps the counters for administrators, and SleekHub does not ask for more rights to read them.</param>
public sealed record PhysicalDrive(int? Number, string Model, string Kind, long Bytes, DriveState State, DriveSelf Self, bool Ssd, bool Refused, IReadOnlyList<string> Letters);

/// <summary>Reads what Windows and the drives report about themselves. It only asks; nothing on a drive is changed.</summary>
public static partial class DriveHealth
{
    private const string Scope = @"\\.\root\Microsoft\Windows\Storage";
    private static readonly System.Management.EnumerationOptions Quick = new() { Timeout = TimeSpan.FromSeconds(15), ReturnImmediately = true, Rewindable = false };

    /// <returns>Null when Windows' storage service gives no answer.</returns>
    public static IReadOnlyList<PhysicalDrive>? Read()
    {
        try
        {
            var letters = Letters();
            var l = new List<PhysicalDrive>();
            using var s = new ManagementObjectSearcher(new ManagementScope(Scope), new ObjectQuery("SELECT * FROM MSFT_PhysicalDisk"), Quick);
            using var all = s.Get();
            foreach (var o in all.Cast<ManagementObject>())
                using (o)
                {
                    var number = int.TryParse(o["DeviceId"]?.ToString(), out var n) ? n : (int?)null;
                    var (media, bus) = (Num(o, "MediaType"), Num(o, "BusType"));
                    var ssd = media == 4 || bus == 17;
                    var (counters, refused) = Counters(o, ssd);
                    var self = number is { } i ? Ask(i, bus == 17).Or(counters) : counters;
                    var name = o["FriendlyName"]?.ToString()?.Trim();
                    l.Add(new(number, string.IsNullOrEmpty(name) ? "Unnamed drive" : name, Kind(media, bus), Num(o, "Size") ?? 0,
                        Num(o, "HealthStatus") switch { 0 => DriveState.Healthy, 1 => DriveState.Warning, 2 => DriveState.Unhealthy, _ => DriveState.Unknown }, self, ssd, refused,
                        number is { } d && letters.TryGetValue(d, out var x) ? x : []));
                }
            return [.. l.OrderBy(d => d.Number ?? int.MaxValue)];
        }
        catch (Exception e) when (IsWmi(e)) { return null; }
    }
    private static bool IsWmi(Exception e) => e is ManagementException or COMException or UnauthorizedAccessException or InvalidOperationException or InvalidCastException or PlatformNotSupportedException or TypeInitializationException;

    internal static string Kind(long? media, long? bus) => (media, bus) switch
    {
        (_, 17) => "NVMe SSD", (4, 7) => "USB SSD", (4, _) => "SSD", (3, 7) => "USB hard disk", (3, _) => "Hard disk",
        (_, 7) => "USB drive", (_, 12 or 13) => "Memory card", (_, 14 or 15) => "Virtual drive", _ => "Drive",
    };
    private static long? Num(ManagementBaseObject o, string name)
    {
        try { return o[name] is { } v ? Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture) : null; }
        catch (Exception e) when (e is ManagementException or FormatException or OverflowException or InvalidCastException) { return null; }
    }

    private static Dictionary<int, IReadOnlyList<string>> Letters()
    {
        var d = new Dictionary<int, IReadOnlyList<string>>();
        using var s = new ManagementObjectSearcher(new ManagementScope(Scope), new ObjectQuery("SELECT DiskNumber, DriveLetter FROM MSFT_Partition"), Quick);
        using var all = s.Get();
        foreach (var o in all.Cast<ManagementObject>())
            using (o)
                if (Num(o, "DiskNumber") is { } n && Num(o, "DriveLetter") is { } c && char.IsAsciiLetter((char)c))
                    d[(int)n] = [.. d.GetValueOrDefault((int)n) ?? [], char.ToUpperInvariant((char)c) + @":\"];
        return d;
    }

    private static (DriveSelf, bool Refused) Counters(ManagementObject disk, bool ssd)
    {
        try
        {
            using var r = disk.GetRelated("MSFT_StorageReliabilityCounter");
            foreach (var o in r.Cast<ManagementObject>())
                using (o) return (DriveSelf.FromCounters(Num(o, "Temperature"), Num(o, "Wear"), Num(o, "PowerOnHours"), ssd), false);
            return (new(), !Environment.IsPrivilegedProcess);
        }
        catch (Exception e) when (IsWmi(e)) { return (new(), !Environment.IsPrivilegedProcess); }
    }

    // ---------- the drive itself, through the documented IOCTL_STORAGE_QUERY_PROPERTY ----------

    private const uint QueryProperty = 0x2D1400;
    private static DriveSelf Ask(int number, bool nvme)
    {
        // No read or write access is asked for: that is enough for questions, and it works without administrator rights.
        using var h = CreateFile($@"\\.\PhysicalDrive{number}", 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return new();
        var self = nvme ? Nvme(h) : new();
        return self.Celsius is null ? self with { Celsius = Celsius(h) } : self;
    }
    private static unsafe DriveSelf Nvme(SafeFileHandle h)
    {
        // STORAGE_PROPERTY_QUERY for StorageDeviceProtocolSpecificProperty, followed by STORAGE_PROTOCOL_SPECIFIC_DATA (40 bytes) and room for the page.
        const int head = 8, specific = 40, page = 512;
        var b = new byte[head + specific + page];
        void Put(int at, uint v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
        Put(0, 50); Put(head, 3 /* NVMe */); Put(head + 4, 2 /* log page */); Put(head + 8, 2 /* health */); Put(head + 16, specific); Put(head + 20, page);
        fixed (byte* p = b)
            if (!DeviceIoControl(h, QueryProperty, p, (uint)b.Length, p, (uint)b.Length, out var got, 0) || got < b.Length) return new();
        return DriveSelf.ParseNvme(b.AsSpan(head + specific, page)) ?? new();
    }
    private static unsafe int? Celsius(SafeFileHandle h)
    {
        var q = stackalloc byte[12];
        *(uint*)q = 52; // StorageDeviceTemperatureProperty
        var b = new byte[512];
        uint got;
        fixed (byte* p = b) if (!DeviceIoControl(h, QueryProperty, q, 12, p, (uint)b.Length, out got, 0)) return null;
        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR: a count at 12, then sensors from 24 on, each with its reading at 2.
        return got >= 40 && BitConverter.ToUInt16(b, 12) > 0 ? DriveSelf.Temperature(BitConverter.ToInt16(b, 26)) : null;
    }
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle h, uint code, byte* input, uint inputSize, byte* output, uint outputSize, out uint got, nint overlapped);
}

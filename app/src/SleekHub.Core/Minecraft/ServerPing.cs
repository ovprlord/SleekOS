using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace SleekHub.Core.Minecraft;

public sealed record ServerStatus(int Online, int Max, int PingMs, string? Version, string? Message, string? Icon = null);

/// <summary>
/// Asks a Minecraft server for its status with the same public request the game's own server list sends. No login, no account details.
/// Everything a server answers is untrusted, so sizes are capped and nothing in it is acted on.
/// </summary>
public static class ServerPing
{
    private const int MaxReply = 512 * 1024;

    /// <param name="srv">Looks up a _minecraft._tcp record, or gives null when there is none.</param>
    /// <exception cref="IOException">With a readable reason.</exception>
    public static async Task<ServerStatus> QueryAsync(string address, Func<string, (string Host, int Port)?>? srv = null, CancellationToken ct = default)
    {
        if (Split(address) is not var (host, port)) throw new IOException("That is not a server address.");
        var typed = host;
        if (port is null && srv is not null && !System.Net.IPAddress.TryParse(host, out _) && await Task.Run(() => srv(host), ct) is { } r) (host, port) = (r.Host, r.Port);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync(host, port ?? 25565, limit.Token);
            var s = tcp.GetStream();
            var hello = new List<byte>();
            VarInt(hello, 0);
            VarInt(hello, -1); // "any version": only the status is wanted
            var name = Encoding.UTF8.GetBytes(typed);
            VarInt(hello, name.Length);
            hello.AddRange(name);
            hello.AddRange([(byte)((port ?? 25565) >> 8), (byte)(port ?? 25565)]);
            VarInt(hello, 1);
            await SendAsync(s, hello, limit.Token);
            await SendAsync(s, [0], limit.Token);

            var body = await ReadAsync(s, limit.Token);
            var at = 0;
            if (VarInt(body, ref at) != 0) throw new InvalidDataException();
            var len = VarInt(body, ref at);
            if (len < 0 || at + len > body.Length) throw new InvalidDataException();
            var json = Encoding.UTF8.GetString(body, at, len);

            var clock = Stopwatch.StartNew();
            var ping = new byte[9];
            ping[0] = 1;
            BinaryPrimitives.WriteInt64BigEndian(ping.AsSpan(1), clock.ElapsedTicks);
            await SendAsync(s, ping, limit.Token);
            await ReadAsync(s, limit.Token);
            return Parse(json, (int)Math.Max(1, Math.Round(clock.Elapsed.TotalMilliseconds)));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("No answer"); }
        catch (SocketException e) { throw new IOException(e.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain ? "Address not found" : "Offline", e); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or JsonException or InvalidOperationException) { throw new IOException("Did not answer like a Minecraft server", e); }
        catch (IOException e) when (e.InnerException is SocketException) { throw new IOException("Closed the connection", e); }
    }

    public static ServerStatus Parse(string json, int ping)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        int online = 0, max = 0;
        if (root.TryGetProperty("players", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            if (p.TryGetProperty("online", out var o)) o.TryGetInt32(out online);
            if (p.TryGetProperty("max", out var m)) m.TryGetInt32(out max);
        }
        var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Object && v.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        return new ServerStatus(online, max, ping, version is null ? null : ChatText.Strip(version), root.TryGetProperty("description", out var d) ? ChatText.Plain(d) : null,
            root.TryGetProperty("favicon", out var f) && f.ValueKind == JsonValueKind.String && f.GetString() is { Length: < 200_000 } icon && icon.StartsWith("data:image/png;base64,", StringComparison.Ordinal) ? icon : null);
    }

    public static (string Host, int? Port)? Split(string a)
    {
        a = a.Trim();
        if (!PrismService.IsValidServer(a)) return null;
        string host = a, port = "";
        if (a.StartsWith('['))
        {
            var end = a.IndexOf(']');
            if (end < 2) return null;
            host = a[1..end];
            if (end + 1 < a.Length) { if (a[end + 1] != ':') return null; port = a[(end + 2)..]; }
        }
        else if (a.Count(c => c == ':') == 1) { var i = a.IndexOf(':'); (host, port) = (a[..i], a[(i + 1)..]); }
        if (host.Length == 0) return null;
        if (port.Length == 0) return (host, null);
        return int.TryParse(port, out var n) && n is > 0 and < 65536 ? (host, n) : null;
    }

    private static async Task SendAsync(Stream s, IReadOnlyCollection<byte> packet, CancellationToken ct)
    {
        var all = new List<byte>();
        VarInt(all, packet.Count);
        all.AddRange(packet);
        await s.WriteAsync(all.ToArray(), ct);
    }

    private static async Task<byte[]> ReadAsync(Stream s, CancellationToken ct)
    {
        var len = 0;
        var one = new byte[1];
        for (var shift = 0; ; shift += 7)
        {
            if (shift > 28) throw new InvalidDataException();
            await s.ReadExactlyAsync(one, ct);
            len |= (one[0] & 0x7F) << shift;
            if ((one[0] & 0x80) == 0) break;
        }
        if (len is <= 0 or > MaxReply) throw new InvalidDataException();
        var body = new byte[len];
        await s.ReadExactlyAsync(body, ct);
        return body;
    }

    private static void VarInt(List<byte> to, int value)
    {
        var v = (uint)value;
        while (v > 0x7F) { to.Add((byte)(v | 0x80)); v >>= 7; }
        to.Add((byte)v);
    }
    private static int VarInt(byte[] b, ref int at)
    {
        var r = 0;
        for (var shift = 0; shift < 35 && at < b.Length; shift += 7)
        {
            var x = b[at++];
            r |= (x & 0x7F) << shift;
            if ((x & 0x80) == 0) return r;
        }
        throw new InvalidDataException();
    }
}

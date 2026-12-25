using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;

namespace SleekHub.Core;

/// <param name="ZipUrl">Null when the release has no file SleekHub can install by itself; the page is offered instead.</param>
public sealed record Release(Version Version, string Name, string PageUrl, string? ZipUrl = null, long Size = 0, string? Sha256 = null)
{
    public bool CanInstall => ZipUrl is not null && Sha256 is not null;
}

/// <summary>
/// New versions of SleekHub itself, from its own release page and nowhere else. Looking downloads nothing. Installing happens only when the user asks:
/// the new program is unpacked next to the old one, and the old one is kept under another name until the new one has opened.
/// </summary>
public sealed partial class SelfUpdate(HttpClient http)
{
    public const string ZipName = "SleekHub.zip", ExeName = "SleekHub.exe";
    // GitHub's permanent number for the project. A name can change, and somebody else could then take the old one; the number stays.
    private const string Api = "https://api.github.com/repositories/1511167926/releases/latest";
    [GeneratedRegex(@"\Ahttps://github\.com/[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}/releases/\z")] private static partial Regex Place();
    private const long MaxZip = 400L << 20, MaxExe = 1L << 30;

    /// <returns>Null when there is nothing newer.</returns>
    public async Task<Release?> CheckAsync(Version current, CancellationToken ct)
    {
        using var r = await http.GetAsync(Api, ct);
        if (r.StatusCode == System.Net.HttpStatusCode.Forbidden || (int)r.StatusCode == 429) throw new InvalidOperationException("GitHub is answering too many questions from your connection. Try again in an hour.");
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"GitHub did not show the release page (error {(int)r.StatusCode}).");
        using var doc = await JsonDocument.ParseAsync(await r.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return Read(doc.RootElement) is { } found ? found.Version > Plain(current) ? found : null : throw new InvalidOperationException("The latest release has no readable version number.");
    }

    // 0.18 and 0.18.0 are the same version to people, but not to Version.
    private static Version Plain(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public static Release? Read(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !Version.TryParse(e.Str("tag_name")?.TrimStart('v', 'V').Split('-', '+')[0], out var v)) return null;
        // Only a release page on GitHub is ever opened, and only a file of the same project is taken.
        if (e.Str("html_url") is not { } page || page.IndexOf("tag/", StringComparison.Ordinal) is not (> 0 and var cut) || !Place().IsMatch(page[..cut])) return null;
        var files = page[..cut] + "download/";
        var name = e.Str("name") is { Length: > 0 } n ? n : $"SleekHub {v}";
        var none = new Release(Plain(v), name, page);
        if (!e.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return none;
        foreach (var a in assets.EnumerateArray())
        {
            if (a.Str("name") != ZipName || a.Str("browser_download_url") is not { } url || !url.StartsWith(files, StringComparison.OrdinalIgnoreCase)) continue;
            var sum = a.Str("digest") is { } d && d.StartsWith("sha256:", StringComparison.Ordinal) && d.Length == 71 && d[7..].All(char.IsAsciiHexDigit) ? d[7..] : null;
            return none with { ZipUrl = url, Size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var b) ? b : 0, Sha256 = sum };
        }
        return none;
    }

    /// <summary>Downloads the release and unpacks its program next to <paramref name="exe"/>. The running program is not touched.</summary>
    /// <returns>The new program's file.</returns>
    public async Task<string> FetchAsync(Release r, string exe, IProgress<double>? progress, CancellationToken ct)
    {
        if (!r.CanInstall) throw new InvalidOperationException("This release has to be downloaded by hand.");
        var id = Guid.NewGuid().ToString("N")[..8];
        string zip = $"{exe}.{id}.zip", fresh = $"{exe}.{id}.new";
        var done = false;
        try
        {
            // Opened first: a folder that cannot be written to should not cost a whole download.
            await using (var file = new FileStream(zip, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
            {
                using var a = await http.GetAsync(r.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!a.IsSuccessStatusCode) throw new IOException($"The download failed (error {(int)a.StatusCode}).");
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long got = 0;
                if (!await Http.CopyAsync(a.Content, file, MaxZip, (b, n) => { sha.AppendData(b, 0, n); got += n; if (r.Size > 0) progress?.Report(Math.Min(1, (double)got / r.Size)); }, ct)) throw new IOException("The download is far larger than expected.");
                if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(r.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("The download did not match its checksum, so it was thrown away. Try again.");
                file.Position = 0;
                using var z = new ZipArchive(file, ZipArchiveMode.Read, true);
                if (z.GetEntry(ExeName) is not { } entry) throw new IOException($"There is no {ExeName} in the download.");
                await using var from = entry.Open();
                await using var to = new FileStream(fresh, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                var buf = new byte[81920];
                long all = 0;
                for (int n; (n = await from.ReadAsync(buf, ct)) > 0;)
                {
                    if ((all += n) > MaxExe) throw new IOException("The program in the download is far larger than expected.");
                    await to.WriteAsync(buf.AsMemory(0, n), ct);
                }
            }
            done = true;
            return fresh;
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException or InvalidDataException || e is OperationCanceledException && !ct.IsCancellationRequested) { throw new IOException("The download was interrupted. Try again.", e); }
        finally { Drop(zip); if (!done) Drop(fresh); }
    }

    public static string Before(string exe) => exe + ".old";

    /// <summary>Puts the new program in the old one's place. Windows lets a running program be renamed, though not replaced. If the second step fails, the first is taken back.</summary>
    public static void Swap(string exe, string fresh)
    {
        File.Move(exe, Before(exe), true);
        try { File.Move(fresh, exe); }
        catch { File.Move(Before(exe), exe); throw; }
    }
    public static void SwapBack(string exe) => File.Move(Before(exe), exe, true);

    /// <summary>Removes what an update left behind: the old program, and files from an update that was cut off.</summary>
    public static void Tidy(string exe)
    {
        Drop(Before(exe));
        var name = Path.GetFileName(exe);
        foreach (var f in SafeIo.Files(Path.GetDirectoryName(exe)!, name + ".*"))
            if (Path.GetFileName(f).Length > name.Length && Path.GetFileName(f)[(name.Length + 1)..].Split('.') is [{ Length: 8 } id, "new" or "zip"] && id.All(char.IsAsciiHexDigitLower)) Drop(f);
    }

    private static void Drop(string f) { try { File.Delete(f); } catch (Exception e) when (SafeIo.IsExpected(e)) { } }
}

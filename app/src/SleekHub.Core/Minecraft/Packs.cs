using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace SleekHub.Core.Minecraft;

public sealed record MinecraftPack(string FilePath, string Name, string? Description, long? SizeBytes, string? Icon = null)
{
    public string FileName => Path.GetFileName(FilePath);
}

/// <summary>Installed resource packs and shaders: zip files or folders, with the description a pack gives itself.</summary>
public static class Packs
{
    public static IReadOnlyList<MinecraftPack> Read(string dir) =>
        [.. SafeIo.Files(dir, "*.zip").Concat(SafeIo.Dirs(dir)).Where(p => !Path.GetFileName(p).StartsWith('.')) // Prism keeps its own .index here
            .Select(One).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];

    private static MinecraftPack One(string path)
    {
        var zip = File.Exists(path);
        string? about = null;
        long? size = null;
        string? icon = null;
        try
        {
            string? meta = null;
            if (zip)
            {
                size = new FileInfo(path).Length;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var z = new ZipArchive(fs, ZipArchiveMode.Read);
                if (z.GetEntry("pack.png") is { Length: > 0 and < 8 << 20 }) icon = path + "!/pack.png";
                if (z.GetEntry("pack.mcmeta") is { Length: < 1 << 20 } e) { using var r = new StreamReader(e.Open()); meta = r.ReadToEnd(); }
            }
            else if (File.Exists(Path.Combine(path, "pack.png"))) icon = Path.Combine(path, "pack.png");
            if (!zip && new FileInfo(Path.Combine(path, "pack.mcmeta")) is { Exists: true, Length: < 1 << 20 } f) meta = File.ReadAllText(f.FullName);
            if (meta is not null)
            {
                using var doc = JsonDocument.Parse(meta, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("pack", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("description", out var d)) about = ChatText.Plain(d);
            }
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException or JsonException or InvalidOperationException) { }
        var name = ChatText.Strip(zip ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path)).Trim();
        return new MinecraftPack(path, name.Length > 0 ? name : Path.GetFileName(path), about, size, icon);
    }
}

/// <summary>Minecraft's formatted text, as one plain line. It is either a string or nested objects with "text" and "extra".</summary>
public static class ChatText
{
    public static string Strip(string s) => System.Text.RegularExpressions.Regex.Replace(s, "§.", "");

    public static string? Plain(JsonElement e, int max = 160)
    {
        var to = new StringBuilder();
        Collect(e, to, 0);
        var line = string.Join(' ', Strip(to.ToString()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length == 0 ? null : line.Length > max ? line[..max] : line;
    }

    private static void Collect(JsonElement e, StringBuilder to, int depth)
    {
        if (depth > 16 || to.Length > 2000) return;
        if (e.ValueKind == JsonValueKind.String) to.Append(e.GetString());
        else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Collect(x, to, depth + 1);
        else if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty("text", out var t)) Collect(t, to, depth + 1);
            if (e.TryGetProperty("extra", out var x)) Collect(x, to, depth + 1);
        }
    }
}

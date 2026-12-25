using System.Globalization;
using System.Text.RegularExpressions;
using SleekHub.Core.Text;

namespace SleekHub.Core.Minecraft;

/// <param name="CurrentMb">Null when Prism's own default applies and it is not written down anywhere.</param>
public sealed record MemoryAdvice(int? CurrentMb, bool Own, int SuggestedMb, string Text, bool ShouldChange);
/// <summary>The three lines as they were, so they can be put back exactly. A null line was not there.</summary>
public sealed record MemoryBefore(string? Override, string? Min, string? Max);

/// <summary>How much memory a pack is allowed, and how much would suit it.</summary>
public static partial class PackMemory
{
    public static MemoryAdvice Advise(int mods, int? currentMb, bool own, long pcBytes)
    {
        var want = mods switch { <= 10 => 3072, <= 60 => 4096, <= 150 => 6144, <= 250 => 8192, _ => 10240 };
        var pc = (int)(pcBytes >> 20);
        // Windows, a browser and the graphics driver need their share. Half is the usual line.
        var cap = Math.Max(2048, pc / 2 / 512 * 512);
        var best = Math.Min(want, cap);
        var why = mods == 0 ? "Plain Minecraft" : $"A pack with {Format.Count(mods, "mod")}";
        var rule = $"{why} usually runs well with {Gb(best)}.";
        if (want > cap) rule = $"{why} would like {Gb(want)}, but this PC has {Format.Bytes(pcBytes)} in all, so {Gb(best)} is the sensible limit.";
        if (currentMb is null)
        {
            // Prism's own default, unless its settings say otherwise: 4 GB, or two thirds of a small PC's memory.
            var a = Advise(mods, pc < 6144 ? pc * 2 / 3 : 4096, own, pcBytes);
            return a with { CurrentMb = null, Text = a.Text.Replace(" It has ", " It uses Prism's default, normally ") };
        }
        var now = currentMb.Value;
        if (now < best * 0.75) return new(now, own, best, $"{rule} It has {Gb(now)}, which can cause stutter or \"out of memory\" crashes.", true);
        if (now > cap && now > best) return new(now, own, best, $"{rule} It has {Gb(now)}, more than half of this PC's memory, so the rest of Windows gets squeezed.", true);
        if (now > best * 1.75) return new(now, own, best, $"{rule} It has {Gb(now)}. Far more than needed can make the game pause while Java cleans up.", true);
        return new(now, own, best, $"{rule} It has {Gb(now)}, which is fine.", false);
    }
    public static string Gb(int mb) => $"{(mb / 1024.0).ToString("0.#", CultureInfo.CurrentCulture)} GB";

    public static (int? Mb, bool Own) Read(PrismInstall prism, PrismInstance i)
    {
        static int? Max(Dictionary<string, string>? d) => d?.GetValueOrDefault("MaxMemAlloc") is { } m && int.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
        var mine = SafeIo.ReadText(Path.Combine(i.Dir, "instance.cfg")) is { } t ? Ini.Parse(t) : null;
        if (mine?.GetValueOrDefault("OverrideMemory")?.Equals("true", StringComparison.OrdinalIgnoreCase) == true && Max(mine) is { } own) return (own, true);
        var cfg = SafeIo.ReadText(Path.Combine(prism.DataDir, prism.Flavor == PrismFlavor.Prism ? "prismlauncher.cfg" : "multimc.cfg"));
        return (cfg is null ? null : Max(Ini.Parse(cfg)), false);
    }

    /// <summary>Changes three lines of instance.cfg and leaves every other byte of text alone. Prism must be closed, or it writes its own copy back.</summary>
    public static MemoryBefore Set(string instanceDir, int mb)
    {
        var file = Path.Combine(instanceDir, "instance.cfg");
        var text = File.ReadAllText(file);
        var before = new MemoryBefore(Line(text, "OverrideMemory"), Line(text, "MinMemAlloc"), Line(text, "MaxMemAlloc"));
        var min = int.TryParse(before.Min, NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m <= mb ? before.Min! : Math.Min(1024, mb).ToString(CultureInfo.InvariantCulture);
        Save(file, Put(Put(Put(text, "OverrideMemory", "true"), "MinMemAlloc", min), "MaxMemAlloc", mb.ToString(CultureInfo.InvariantCulture)));
        return before;
    }
    public static void Restore(string instanceDir, MemoryBefore b)
    {
        var file = Path.Combine(instanceDir, "instance.cfg");
        Save(file, Put(Put(Put(File.ReadAllText(file), "OverrideMemory", b.Override), "MinMemAlloc", b.Min), "MaxMemAlloc", b.Max));
    }

    private static string? Line(string text, string key) => Regex.Match(text, $"^{key}=([^\r\n]*)", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : null;
    private static string Put(string text, string key, string? value)
    {
        var rx = new Regex($"^{key}=[^\r\n]*(\r?\n)?", RegexOptions.Multiline);
        if (value is null) return rx.Replace(text, "", 1);
        if (rx.IsMatch(text)) return rx.Replace(text, m => $"{key}={value}{m.Groups[1].Value}", 1);
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        // New keys belong in [General]; other sections may follow it.
        var g = General().Match(text);
        return g.Success ? text.Insert(g.Index + g.Length, $"{key}={value}{nl}") : $"{key}={value}{nl}{text}";
    }
    [GeneratedRegex(@"^\[General\][^\n]*\n", RegexOptions.Multiline)] private static partial Regex General();
    private static void Save(string file, string text)
    {
        var tmp = file + ".sleekhub";
        File.WriteAllText(tmp, text);
        File.Move(tmp, file, true);
    }
}

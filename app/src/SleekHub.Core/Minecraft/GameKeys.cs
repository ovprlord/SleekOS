using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;

namespace SleekHub.Core.Minecraft;

/// <param name="Id">As Minecraft names it, such as key.jump.</param>
/// <param name="Code">The key in Minecraft's current spelling, such as key.keyboard.space. Null when nothing is set.</param>
/// <param name="With">Ctrl, Shift or Alt, which Forge can add to a key.</param>
public sealed record KeyAction(string Id, string? Code, string? With, string Line)
{
    public string Name { get; init; } = GameKeys.Guess(Id);
    /// <summary>The mod the action belongs to. Null for Minecraft itself or when no mod file names it.</summary>
    public string? Mod { get; init; }
    public bool Vanilla => GameKeys.IsVanilla(Id);
}
public sealed record KeyClash(string Code, string? With, IReadOnlyList<KeyAction> Actions, string? WhyFine)
{
    public string Key => GameKeys.Pretty(Code, With);
}

/// <summary>The controls an installation has saved in options.txt, and which of them share a key.</summary>
public static partial class GameKeys
{
    private const long MaxOptions = 1 << 20, MaxLanguage = 4 << 20, MaxInner = 32 << 20;

    // A name can hold colons itself, so the value is read from the end. Up to 1.12 keys were numbers.
    [GeneratedRegex(@"^key_(?<a>.+):(?<k>(?:key\.(?:keyboard|mouse)|scancode)\.[\w.]+|-?\d{1,6})(?::(?<m>NONE|CONTROL|SHIFT|ALT))?\s*$")] private static partial Regex Saved();
    [GeneratedRegex(@"^assets/[^/]+/lang/en_us\.(?<x>json|lang)$", RegexOptions.IgnoreCase)] private static partial Regex Language();
    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|[_\-]+")] private static partial Regex Words();

    public static KeyAction? Parse(string line)
    {
        if (Saved().Match(line) is not { Success: true } m) return null;
        var k = m.Groups["k"].Value;
        return new KeyAction(m.Groups["a"].Value, int.TryParse(k, out var n) ? FromNumber(n) : k == "key.keyboard.unknown" ? null : k,
            m.Groups["m"].Value switch { "CONTROL" => "Ctrl", "SHIFT" => "Shift", "ALT" => "Alt", _ => null }, line.TrimEnd('\r'));
    }

    public static string OptionsOf(string gameDir) => Path.Combine(gameDir, "options.txt");

    /// <returns>Null when Minecraft has not saved any controls here yet.</returns>
    public static IReadOnlyList<KeyAction>? Read(string gameDir)
    {
        var f = OptionsOf(gameDir);
        try { if (!File.Exists(f) || new FileInfo(f).Length > MaxOptions) return null; } catch (Exception e) when (SafeIo.IsExpected(e)) { return null; }
        var l = (SafeIo.ReadText(f) ?? "").Split('\n').Select(Parse).OfType<KeyAction>().DistinctBy(a => a.Id).Select(a => Vanilla.TryGetValue(a.Id, out var v) ? a with { Name = v.Name } : a).ToList();
        return l.Count > 0 ? l : null;
    }

    // ---------- names ----------

    /// <summary>Looks up the names the mods themselves give their controls, and so which mod a control belongs to.</summary>
    public static IReadOnlyList<KeyAction> Named(IReadOnlyList<KeyAction> actions, IReadOnlyList<MinecraftMod> mods, CancellationToken ct)
    {
        var want = actions.Where(a => !a.Vanilla).Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<string, (string Name, string Mod)>(StringComparer.Ordinal);
        foreach (var m in mods.OrderByDescending(m => m.Enabled))
        {
            ct.ThrowIfCancellationRequested();
            if (want.Count == 0) break;
            try
            {
                using var fs = new FileStream(m.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
                Names(zip, m.Name, want, found, 0);
            }
            catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { }
        }
        return [.. actions.Select(a => found.TryGetValue(a.Id, out var f) ? a with { Name = f.Name, Mod = f.Mod } : a)];
    }

    private static void Names(ZipArchive zip, string mod, HashSet<string> want, Dictionary<string, (string, string)> found, int depth)
    {
        void Take(string id, string? text) { if (text is { Length: > 0 and < 120 } && want.Remove(id)) found[id] = (new string([.. text.Where(c => !char.IsControl(c))]).Trim(), mod); }
        foreach (var e in zip.Entries)
        {
            if (Language().Match(e.FullName) is { Success: true } m)
            {
                if (e.Length > MaxLanguage) continue;
                using var r = new StreamReader(new Capped(e.Open(), MaxLanguage));
                if (m.Groups["x"].Value.Equals("lang", StringComparison.OrdinalIgnoreCase))
                {
                    while (r.ReadLine() is { } line) if (line.IndexOf('=') is > 0 and var at) Take(line[..at].Trim(), line[(at + 1)..].Trim());
                    continue;
                }
                try
                {
                    using var doc = JsonDocument.Parse(r.ReadToEnd(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                    foreach (var id in want.ToList()) if (doc.RootElement.Str(id) is { } t) Take(id, t);
                }
                catch (JsonException) { }
            }
            else if (depth == 0 && e.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && e.Length is > 0 and <= MaxInner)
            {
                try
                {
                    using var ms = new MemoryStream();
                    using (var s = new Capped(e.Open(), MaxInner)) s.CopyTo(ms);
                    ms.Position = 0;
                    using var inner = new ZipArchive(ms, ZipArchiveMode.Read);
                    Names(inner, mod, want, found, 1);
                }
                catch (InvalidDataException) { }
            }
            if (want.Count == 0) return;
        }
    }

    /// <summary>A packed file states its own size and can lie about it, so reading stops at the limit whatever it says.</summary>
    private sealed class Capped(Stream s, long left) : Stream
    {
        private long _left = left;
        public override int Read(byte[] b, int o, int n) { var r = s.Read(b, o, n); if ((_left -= r) < 0) throw new InvalidDataException("The file is larger than it says."); return r; }
        protected override void Dispose(bool d) { if (d) s.Dispose(); base.Dispose(d); }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin w) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }

    /// <summary>"key.examplemod.openMap" as "Open map", for actions no mod file names.</summary>
    public static string Guess(string id)
    {
        var last = id.Split('.', ':').LastOrDefault(p => p.Length > 0 && !p.Equals("desc", StringComparison.OrdinalIgnoreCase)) ?? id;
        var w = Words().Replace(last, " ").Trim().ToLowerInvariant();
        return w.Length == 0 ? id : char.ToUpperInvariant(w[0]) + w[1..];
    }

    // ---------- clashes ----------

    /// <summary>Keys with more than one action, real problems first.</summary>
    public static IReadOnlyList<KeyClash> Clashes(IReadOnlyList<KeyAction> actions) =>
        [.. actions.Where(a => a.Code is not null).GroupBy(a => (a.Code, a.With)).Where(g => g.Count() > 1)
            .Select(g => new KeyClash(g.Key.Code!, g.Key.With, [.. g.OrderByDescending(a => a.Vanilla).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)], Fine([.. g])))
            .OrderBy(c => c.WhyFine is not null).ThenByDescending(c => c.Actions.Any(a => a.Vanilla)).ThenBy(c => c.Key, StringComparer.CurrentCultureIgnoreCase)];

    private static string? Fine(IReadOnlyList<KeyAction> g)
    {
        // How many of them listen while you walk around? One is no clash, whatever else shares the key elsewhere.
        var free = g.Where(a => !Debug(a) && !Creative(a) && !ScreenOnly(a)).ToList();
        if (free.Count > 1) return free.Count == g.Count && g.All(a => a.Vanilla && Vanilla[a.Id].Key == a.Code) ? "Minecraft comes this way. The actions work at different times." : null;
        if (g.Any(ScreenOnly)) return "JEI listens only while an inventory is open.";
        if (g.Any(Debug)) return "Minecraft's debug actions only work together with F3.";
        return "Saving and loading hotbars only works in the creative inventory.";
    }
    private static bool Debug(KeyAction a) => a.Id.StartsWith("key.debug.", StringComparison.Ordinal) && a.Id is not ("key.debug.overlay" or "key.debug.modifier");
    private static bool Creative(KeyAction a) => a.Id is "key.saveToolbarActivator" or "key.loadToolbarActivator";
    private static bool ScreenOnly(KeyAction a) => a.Id.StartsWith("key.jei.", StringComparison.Ordinal);

    /// <summary>Keys nothing uses, letters first. Handy when looking for a new one.</summary>
    public static IReadOnlyList<string> FreeKeys(IReadOnlyList<KeyAction> actions)
    {
        var used = actions.Select(a => a.Code).OfType<string>().ToHashSet();
        return [.. "abcdefghijklmnopqrstuvwxyz".Select(c => "key.keyboard." + c).Concat(Enumerable.Range(6, 7).Select(n => $"key.keyboard.f{n}")).Where(k => !used.Contains(k))];
    }

    // ---------- key names ----------

    public static string Pretty(string? code, string? with = null)
    {
        if (code is null) return "No key";
        string n;
        if (code.StartsWith("key.mouse.", StringComparison.Ordinal)) n = code[10..] switch { "left" => "Left mouse", "right" => "Right mouse", "middle" => "Middle mouse", var b => "Mouse " + b };
        else if (code.StartsWith("key.keyboard.", StringComparison.Ordinal))
        {
            var k = code[13..];
            n = k switch
            {
                "grave.accent" => "`", "minus" => "-", "equal" => "=", "left.bracket" => "[", "right.bracket" => "]", "backslash" => "\\", "semicolon" => ";", "apostrophe" => "'", "comma" => ",", "period" => ".", "slash" => "/",
                "keypad.add" => "Numpad +", "keypad.subtract" => "Numpad -", "keypad.multiply" => "Numpad *", "keypad.divide" => "Numpad /", "keypad.decimal" => "Numpad .", "keypad.enter" => "Numpad Enter", "keypad.equal" => "Numpad =",
                "left.control" => "Left Ctrl", "right.control" => "Right Ctrl", "left.win" => "Left Windows", "right.win" => "Right Windows", "up" or "down" or "left" or "right" => "Arrow " + k,
                _ when k.StartsWith("keypad.", StringComparison.Ordinal) => "Numpad " + k[7..],
                _ => string.Join(' ', k.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(p => char.ToUpperInvariant(p[0]) + p[1..])),
            };
        }
        else n = "Key " + code[(code.LastIndexOf('.') + 1)..];
        return with is null ? n : $"{with} + {n}";
    }

    // The numbers used up to Minecraft 1.12, from LWJGL 2.
    private static readonly Dictionary<int, string> Numbers = Table();
    private static readonly Dictionary<string, int> Codes = Numbers.ToDictionary(x => x.Value, x => x.Key);
    private static Dictionary<int, string> Table()
    {
        var d = new Dictionary<int, string>();
        void Row(int at, string keys) { foreach (var k in keys.Split(' ')) d[at++] = "key.keyboard." + k; }
        Row(1, "escape 1 2 3 4 5 6 7 8 9 0 minus equal backspace tab q w e r t y u i o p left.bracket right.bracket enter left.control a s d f g h j k l semicolon apostrophe grave.accent left.shift backslash z x c v b n m comma period slash right.shift keypad.multiply left.alt space caps.lock f1 f2 f3 f4 f5 f6 f7 f8 f9 f10 num.lock scroll.lock keypad.7 keypad.8 keypad.9 keypad.subtract keypad.4 keypad.5 keypad.6 keypad.add keypad.1 keypad.2 keypad.3 keypad.0 keypad.decimal");
        Row(87, "f11 f12"); Row(100, "f13 f14 f15"); Row(156, "keypad.enter right.control"); Row(181, "keypad.divide"); Row(183, "print.screen right.alt"); Row(197, "pause"); Row(199, "home up page.up"); Row(203, "left"); Row(205, "right");
        Row(207, "end down page.down insert delete"); Row(219, "left.win right.win");
        for (var i = 0; i < 8; i++) d[i - 100] = "key.mouse." + (i switch { 0 => "left", 1 => "right", 2 => "middle", _ => (i + 1).ToString() });
        return d;
    }
    private static string? FromNumber(int n) => n == 0 ? null : Numbers.GetValueOrDefault(n) ?? $"scancode.{n}";

    // ---------- changing one ----------

    /// <summary>The same action on another key, in the spelling its line already uses. An added Ctrl, Shift or Alt goes.</summary>
    public static string NewLine(KeyAction a, string? code)
    {
        var m = Saved().Match(a.Line);
        if (!m.Success) throw new IOException("This line of options.txt could not be read.");
        string value;
        if (int.TryParse(m.Groups["k"].Value, out _)) value = code is null ? "0" : Codes.TryGetValue(code, out var n) ? n.ToString() : throw new IOException($"This version of Minecraft does not know the key {Pretty(code)}.");
        else value = code ?? "key.keyboard.unknown";
        var line = $"key_{a.Id}:{value}" + (m.Groups["m"].Success ? ":NONE" : "");
        return Parse(line) is { } p && p.Id == a.Id && p.Code == code ? line : throw new IOException("That key cannot be used.");
    }

    // Defaults only matter for telling Minecraft's own overlaps from the user's.
    private static readonly Dictionary<string, (string Name, string? Key)> Vanilla = new(StringComparer.Ordinal)
    {
        ["key.forward"] = ("Walk forwards", K("w")), ["key.back"] = ("Walk backwards", K("s")), ["key.left"] = ("Strafe left", K("a")), ["key.right"] = ("Strafe right", K("d")), ["key.jump"] = ("Jump", K("space")),
        ["key.sneak"] = ("Sneak", K("left.shift")), ["key.sprint"] = ("Sprint", K("left.control")), ["key.inventory"] = ("Open or close inventory", K("e")), ["key.swapOffhand"] = ("Swap item with offhand", K("f")), ["key.swapHands"] = ("Swap item with offhand", K("f")),
        ["key.drop"] = ("Drop item", K("q")), ["key.use"] = ("Use item or place block", "key.mouse.right"), ["key.attack"] = ("Attack or destroy", "key.mouse.left"), ["key.pickItem"] = ("Pick block", "key.mouse.middle"),
        ["key.chat"] = ("Open chat", K("t")), ["key.playerlist"] = ("List players", K("tab")), ["key.command"] = ("Open command", K("slash")), ["key.socialInteractions"] = ("Social interactions", K("p")), ["key.screenshot"] = ("Take screenshot", K("f2")),
        ["key.togglePerspective"] = ("Change camera view", K("f5")), ["key.smoothCamera"] = ("Cinematic camera", null), ["key.fullscreen"] = ("Full screen", K("f11")), ["key.spectatorOutlines"] = ("Highlight players (spectator)", null),
        ["key.advancements"] = ("Advancements", K("l")), ["key.saveToolbarActivator"] = ("Save hotbar", K("c")), ["key.loadToolbarActivator"] = ("Load hotbar", K("x")), ["key.quickActions"] = ("Quick actions", K("g")), ["key.toggleGui"] = ("Hide the interface", K("f1")),
        ["key.toggleSpectatorShaderEffects"] = ("Spectator effects", K("f4")), ["key.spectatorHotbar"] = ("Pick on hotbar (spectator)", "key.mouse.middle"), ["key.debug.overlay"] = ("Debug screen", K("f3")), ["key.debug.modifier"] = ("Debug key", K("f3")),
        ["key.streamStartStop"] = ("Start or stop stream", K("f6")), ["key.streamPauseUnpause"] = ("Pause stream", K("f7")), ["key.streamCommercial"] = ("Show stream commercials", null), ["key.streamToggleMic"] = ("Push to talk", null),
        ["key.hotbar.1"] = ("Hotbar slot 1", K("1")), ["key.hotbar.2"] = ("Hotbar slot 2", K("2")), ["key.hotbar.3"] = ("Hotbar slot 3", K("3")), ["key.hotbar.4"] = ("Hotbar slot 4", K("4")), ["key.hotbar.5"] = ("Hotbar slot 5", K("5")),
        ["key.hotbar.6"] = ("Hotbar slot 6", K("6")), ["key.hotbar.7"] = ("Hotbar slot 7", K("7")), ["key.hotbar.8"] = ("Hotbar slot 8", K("8")), ["key.hotbar.9"] = ("Hotbar slot 9", K("9")),
    };
    private static string K(string k) => "key.keyboard." + k;
    /// <summary>Newer versions also list every F3 combination as an action of its own.</summary>
    public static bool IsVanilla(string id) => Vanilla.ContainsKey(id) || id.StartsWith("key.debug.", StringComparison.Ordinal);
}

public sealed record KeyEdit(string Options, string Action, string OldLine, string NewLine, DateTime AtUtc, string Copy);

/// <summary>Changes one line of options.txt and nothing else, after copying the whole file. The game must be closed: it writes its own copy when it ends.</summary>
public sealed class KeyEdits(string folder)
{
    private const int Keep = 30;

    public KeyEdit Change(string gameDir, KeyAction a, string? code)
    {
        var f = GameKeys.OptionsOf(gameDir);
        var line = GameKeys.NewLine(a, code);
        Directory.CreateDirectory(folder);
        var id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");
        var copy = Path.Combine(folder, id + ".txt");
        File.Copy(f, copy);
        try { Swap(f, a.Line, line); } catch { File.Delete(copy); throw; }
        var e = new KeyEdit(Path.GetFullPath(f), a.Id, a.Line, line, DateTime.UtcNow, copy);
        File.WriteAllText(Path.Combine(folder, id + ".json"), JsonSerializer.Serialize(e));
        foreach (var old in SafeIo.Files(folder, "*.json").OrderByDescending(x => x, StringComparer.Ordinal).Skip(Keep))
            try { File.Delete(old); File.Delete(Path.ChangeExtension(old, ".txt")); } catch (Exception x) when (SafeIo.IsExpected(x)) { }
        return e;
    }

    /// <summary>The latest change here that still stands.</summary>
    public KeyEdit? Last(string gameDir)
    {
        var f = Path.GetFullPath(GameKeys.OptionsOf(gameDir));
        var lines = (SafeIo.ReadText(f) ?? "").Split('\n').Select(l => l.TrimEnd('\r')).ToHashSet(StringComparer.Ordinal);
        foreach (var j in SafeIo.Files(folder, "*.json").OrderByDescending(x => x, StringComparer.Ordinal))
            try { if (JsonSerializer.Deserialize<KeyEdit>(SafeIo.ReadText(j) ?? "null") is { } e && e.Options.Equals(f, StringComparison.OrdinalIgnoreCase) && lines.Contains(e.NewLine)) return e; }
            catch (JsonException) { }
        return null;
    }

    /// <summary>Puts back that one line, so everything set since then stays.</summary>
    public void Undo(KeyEdit e)
    {
        Swap(e.Options, e.NewLine, e.OldLine);
        foreach (var j in SafeIo.Files(folder, Path.GetFileNameWithoutExtension(e.Copy) + ".*")) File.Delete(j);
    }

    private static void Swap(string file, string from, string to)
    {
        var bytes = File.ReadAllBytes(file);
        var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var enc = new UTF8Encoding(bom, true);
        string text;
        try { text = enc.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
        catch (DecoderFallbackException x) { throw new IOException("options.txt has characters SleekHub cannot keep, so it was left alone.", x); }
        var lines = text.Split('\n');
        var at = Array.FindIndex(lines, l => l.TrimEnd('\r') == from);
        if (at < 0) throw new IOException("The controls were changed meanwhile. Look again and retry.");
        lines[at] = to + (lines[at].EndsWith('\r') ? "\r" : "");
        var tmp = file + ".sleekhub-new";
        File.WriteAllText(tmp, string.Join('\n', lines), enc);
        File.Move(tmp, file, true);
    }
}

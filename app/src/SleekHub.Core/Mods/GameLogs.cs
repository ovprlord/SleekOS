using System.Text.RegularExpressions;

namespace SleekHub.Core.Mods;

public enum LogLevel { Info, Warning, Error }
public sealed record LogLine(int Number, LogLevel Level, string Text);
public sealed record LogFinding(string Title, string Advice, string Evidence, int Line);
public sealed record LogFileInfo(string Path, string Name, DateTime ModifiedUtc, long Size, bool IsCrash);
public sealed record ParsedLog(IReadOnlyList<LogLine> Lines, IReadOnlyList<LogFinding> Findings, bool Truncated)
{
    public int Errors => Lines.Count(l => l.Level == LogLevel.Error);
    public int Warnings => Lines.Count(l => l.Level == LogLevel.Warning);
}

/// <summary>Reads Minecraft logs and crash reports and points at the lines that usually explain a crash.</summary>
public static partial class GameLogs
{
    private const int MaxBytes = 6 * 1024 * 1024;

    public static IReadOnlyList<LogFileInfo> List(string gameDir)
    {
        var l = new List<LogFileInfo>();
        void Add(IEnumerable<string> files, bool crash)
        {
            foreach (var f in files)
                try { var i = new FileInfo(f); l.Add(new LogFileInfo(f, i.Name, i.LastWriteTimeUtc, i.Length, crash)); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }
        Add(SafeIo.Files(Path.Combine(gameDir, "logs"), "*.log"), false);
        Add(SafeIo.Files(Path.Combine(gameDir, "crash-reports"), "*.txt"), true);
        Add(SafeIo.Files(gameDir, "hs_err_pid*.log"), true);
        return [.. l.OrderByDescending(x => x.ModifiedUtc).Take(60)];
    }

    public static ParsedLog Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var cut = fs.Length > MaxBytes;
        if (cut) fs.Seek(-MaxBytes, SeekOrigin.End); // the end is where the crash is
        using var r = new StreamReader(fs);
        if (cut) r.ReadLine();
        var res = Parse(r.ReadToEnd());
        return res with { Truncated = cut };
    }

    [GeneratedRegex(@"(--accessToken[ ,=]+)\S+|(Session ID is )\S+|(--(?:uuid|xuid|clientId)[ ,=]+)\S+|\b(eyJ[\w-]{10,})\.[\w-]+\.[\w-]+", RegexOptions.IgnoreCase)] private static partial Regex Secret();

    /// <summary>Login tokens sometimes end up in logs. They are hidden as soon as the file is read, so they cannot be copied or shared by accident.</summary>
    public static string Redact(string s) => Secret().Replace(s, m => (m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value) + "[hidden]");

    [GeneratedRegex(@"[/\[ ](ERROR|FATAL|SEVERE)\]|^\s*(Caused by:|Exception in )|^[\w.$]+(Exception|Error)(:|$)|^# (A fatal error|EXCEPTION|  EXCEPTION)")] private static partial Regex IsError();
    [GeneratedRegex(@"[/\[ ](WARN|WARNING)\]")] private static partial Regex IsWarn();
    [GeneratedRegex(@"^\[?\d{2}:\d{2}|^\[\d{2}\w{3}\d{4}")] private static partial Regex StartsEntry();

    public static ParsedLog Parse(string text)
    {
        var lines = new List<LogLine>();
        var level = LogLevel.Info;
        var n = 0;
        foreach (var raw in Redact(text).Split('\n'))
        {
            n++;
            var s = raw.TrimEnd('\r');
            if (IsError().IsMatch(s)) level = LogLevel.Error;
            else if (IsWarn().IsMatch(s)) level = LogLevel.Warning;
            else if (StartsEntry().IsMatch(s) || s.Length == 0) level = LogLevel.Info; // otherwise it continues the entry above
            lines.Add(new LogLine(n, level, s));
        }
        if (lines.Count > 0 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
        return new ParsedLog(lines, Diagnose(lines), false);
    }

    private sealed record Rule(Regex Pattern, string Title, string Advice);

    [GeneratedRegex(@"Mod '([^']+)' \(([\w-]+)\).*? requires .*?(?:of|mod) (?:'([^']+)' )?\(?([\w-]+)\)?.*?(?:missing|not (?:present|installed))", RegexOptions.IgnoreCase)] private static partial Regex FabricMissing();
    [GeneratedRegex(@"Mod ID: '([^']+)', Requested by: '([^']+)', Expected range: '([^']+)', Actual version: '([^']+)'")] private static partial Regex ForgeMissing();
    [GeneratedRegex(@"UnsupportedClassVersionError.*class file version (\d+)", RegexOptions.IgnoreCase)] private static partial Regex JavaVersion();
    [GeneratedRegex(@"Mixin apply (?:for mod ([\w-]+) )?failed ([\w.-]+)|from mod ([\w-]+) (?:->|failed)", RegexOptions.IgnoreCase)] private static partial Regex Mixin();
    [GeneratedRegex(@"^\s*Description: (.+)")] private static partial Regex CrashDescription();

    private static readonly Rule[] Rules =
    [
        new(OutOfMemory(), "Minecraft ran out of memory", "Give the instance more memory in Prism: Edit, Settings, Java, Maximum memory allocation. 4 to 8 GB suits most modpacks."),
        new(Duplicate(), "The same mod is installed twice", "Remove or turn off the older copy in the Mods tab."),
        new(Incompatible(), "Two mods do not work together", "Check for updates first. If it still happens, turn off one of the mods named in this line."),
        new(OpenGl(), "The graphics context could not be created", "This usually means Windows is using a basic display driver. SleekHub does not change drivers; your GPU maker's website has the current one."),
        new(Disk(), "The drive is full", "Free some space, for example in the Cleanup Center."),
        new(Corrupt(), "A file is damaged", "The file named in this line did not download or save correctly. Reinstall that mod."),
    ];
    [GeneratedRegex("java.lang.OutOfMemoryError|There is insufficient memory for the Java Runtime", RegexOptions.IgnoreCase)] private static partial Regex OutOfMemory();
    [GeneratedRegex("DuplicateModsFoundException|Found (?:a )?duplicate mods?|duplicate mod ids?", RegexOptions.IgnoreCase)] private static partial Regex Duplicate();
    [GeneratedRegex(@"Incompatible mods? (?:found|set)|is incompatible with|breaks with|ModResolutionException", RegexOptions.IgnoreCase)] private static partial Regex Incompatible();
    [GeneratedRegex("GLFW error 65542|Pixel format not accelerated|WGL: The driver does not appear to support OpenGL", RegexOptions.IgnoreCase)] private static partial Regex OpenGl();
    [GeneratedRegex("There is not enough space on the disk|No space left on device", RegexOptions.IgnoreCase)] private static partial Regex Disk();
    [GeneratedRegex("zip END header not found|ZipException|invalid LOC header", RegexOptions.IgnoreCase)] private static partial Regex Corrupt();

    private static List<LogFinding> Diagnose(List<LogLine> lines)
    {
        var found = new List<LogFinding>();
        void Add(string title, string advice, LogLine l) { if (found.Count < 12 && found.All(f => f.Title != title)) found.Add(new LogFinding(title, advice, l.Text.Trim(), l.Number)); }
        foreach (var l in lines)
        {
            if (l.Text.Length is < 8 or > 4000) continue;
            if (CrashDescription().Match(l.Text) is { Success: true } d) Add("Crash: " + d.Groups[1].Value.Trim(), "The lines right after this name the error and often the mod involved.", l);
            if (FabricMissing().Match(l.Text) is { Success: true } f)
            {
                var need = f.Groups[3].Success ? f.Groups[3].Value : f.Groups[4].Value;
                Add($"{f.Groups[1].Value} needs {need}", $"Search for \"{need}\" in Get mods and install it, or turn off {f.Groups[1].Value}.", l);
            }
            if (ForgeMissing().Match(l.Text) is { Success: true } g)
                Add($"{g.Groups[2].Value} needs {g.Groups[1].Value}", g.Groups[4].Value == "[MISSING]" ? $"Install \"{g.Groups[1].Value}\" from Get mods." : $"It needs version {g.Groups[3].Value}, but {g.Groups[4].Value} is installed.", l);
            if (JavaVersion().Match(l.Text) is { Success: true } j && int.TryParse(j.Groups[1].Value, out var cls)) Add($"This needs Java {cls - 44} or newer", "Choose a newer Java for the instance in Prism: Edit, Settings, Java.", l);
            if (l.Level == LogLevel.Error && Mixin().Match(l.Text) is { Success: true } m)
            {
                var mod = new[] { m.Groups[1], m.Groups[3], m.Groups[2] }.First(x => x.Success).Value;
                Add($"A mod failed to load: {mod}", "It is probably not made for this Minecraft version or clashes with another mod. Update it or turn it off.", l);
            }
            foreach (var r in Rules) if (r.Pattern.IsMatch(l.Text)) Add(r.Title, r.Advice, l);
        }
        return found;
    }
}

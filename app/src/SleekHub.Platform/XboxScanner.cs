using System.Text;
using System.Xml;
using System.Xml.Linq;
using SleekHub.Core;
using SleekHub.Core.Games;

namespace SleekHub.Platform;

/// <summary>Xbox / Game Pass games. Every one ships a MicrosoftGame.config, which is what separates games from ordinary Store apps.</summary>
public sealed class XboxScanner(StoreApps store, KnownPaths paths, IAppLog log) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Xbox;

    private IEnumerable<string> GameFolders()
    {
        foreach (var d in paths.FixedDriveRoots)
        {
            var rel = "XboxGames";
            try
            {
                // .GamingRoot: "RGBX", a count, then the folder name in UTF-16.
                var b = File.ReadAllBytes(Path.Combine(d, ".GamingRoot"));
                if (b.Length > 8 && Encoding.ASCII.GetString(b, 0, 4) == "RGBX") rel = Encoding.Unicode.GetString(b, 8, b.Length - 8).Split('\0')[0];
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
            var full = Path.Combine(d, rel);
            if (SafeIo.IsInside(full, d) && Directory.Exists(full)) yield return full;
        }
    }

    public IReadOnlyList<string> WatchFolders => [.. GameFolders()];

    public ScanResult Scan(CancellationToken ct)
    {
        IReadOnlyList<StoreApp> apps;
        try { apps = store.List(); }
        catch (Exception e) when (e is not OutOfMemoryException) { log.Error("Listing Store apps", e); return new ScanResult([], Warning: "Windows did not list Store apps, so Xbox games were skipped."); }
        var dirs = GameFolders().SelectMany(SafeIo.Dirs).Select(d => Path.Combine(d, "Content")).Concat(apps.Select(a => a.InstallDir).OfType<string>());
        var games = new Dictionary<string, DetectedGame>();
        foreach (var dir in dirs)
        {
            ct.ThrowIfCancellationRequested();
            if (Read(Path.Combine(dir, "MicrosoftGame.config")) is not { } cfg) continue;
            var app = apps.FirstOrDefault(a => a.Name.Equals(cfg.Identity, StringComparison.OrdinalIgnoreCase));
            // Minecraft and its launcher have their own section.
            if (app is null || games.ContainsKey(app.FamilyName) || app.Name is "Microsoft.4297127D64EC6" or "Microsoft.MinecraftUWP" || store.AppId(app.Name) is not { } id) continue;
            string? Img(string? f) => string.IsNullOrEmpty(f) ? null : SafeIo.FirstExisting(Path.Combine(dir, f));
            games[app.FamilyName] = new DetectedGame
            {
                Platform = Platform, PlatformId = app.FamilyName, Title = cfg.Title is { Length: > 0 } t && !t.StartsWith("ms-resource", StringComparison.Ordinal) ? t : app.DisplayName,
                InstallDir = dir, Launch = new LaunchSpec(LaunchKind.PackagedApp, id), IconPath = Img(cfg.Logo) ?? app.LogoPath,
            };
        }
        var xbox = store.AppId("Microsoft.GamingApp");
        return new ScanResult([.. games.Values], xbox is null ? null : new InstalledLauncher(Platform, "Xbox", new LaunchSpec(LaunchKind.PackagedApp, xbox)));
    }

    private static (string Identity, string? Title, string? Logo)? Read(string path)
    {
        if (SafeIo.ReadText(path) is not { } text) return null;
        try
        {
            using var r = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var x = XDocument.Load(r).Root;
            var id = x?.Element("Identity")?.Attribute("Name")?.Value;
            var v = x?.Element("ShellVisuals");
            return id is null ? null : (id, v?.Attribute("DefaultDisplayName")?.Value, v?.Attribute("Square480x480Logo")?.Value ?? v?.Attribute("Square150x150Logo")?.Value);
        }
        catch (XmlException) { return null; }
    }
}

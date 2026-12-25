using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core.Games;

namespace SleekHub.App.ViewModels;

/// <param name="Other">What Ctrl+Enter does, if anything.</param>
public sealed record SearchHit(string Title, string Kind, string? Picture, string? Icon, string Verb, Action Run, Action? Other = null, string Extra = "");

/// <summary>Ctrl+K: jump to any game, pinned app, page or action by typing a few letters.</summary>
public sealed partial class SearchDialog : DialogBase
{
    public override string Title => "Search SleekHub";
    public override double Width => 620;
    private readonly List<SearchHit> _all = [];
    private Action? _then;
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<SearchHit> Hits { get; private set; } = [];
    [ObservableProperty] public partial SearchHit? Selected { get; set; }
    [ObservableProperty] public partial bool Nothing { get; private set; }

    public SearchDialog(ShellViewModel shell)
    {
        var s = shell.S;
        foreach (var g in s.Library.Games.Where(g => g is { Hidden: false, Installed: true }).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ThenBy(g => g.Title))
            _all.Add(new(g.Title, PlatformInfo.Name(g.Platform), g.EffectiveCover ?? g.IconPath, null, "Play", () => _ = shell.Actions.PlayAsync(g), () => shell.Actions.Open(g), g.Subtitle ?? ""));
        foreach (var p in s.Pins.All())
            _all.Add(new(p.Title, p.IsWebsite ? "Pinned website" : "Pinned app", p.IconPath, p.IsWebsite ? "globe" : "app-window", "Open", () => shell.Actions.Start(p.Launch, p.Title)));
        foreach (var (key, label, icon) in ShellViewModel.Sections)
            _all.Add(new(label, "Page", null, icon, "Go", () => shell.Navigate(key)));
        void Do(string title, string icon, string words, Action a) => _all.Add(new(title, "Action", null, icon, "Run", a, Extra: words));
        Do("Playtime", "chart-column", "stats statistics hours history", () => shell.Open(new PlaytimeViewModel(shell)));
        foreach (var t in ToolsViewModel.All(shell).SelectMany(g => g.Cards)) _all.Add(new(t.Title, "Tool", null, t.Icon, "Open", () => t.Open.Execute(null), Extra: t.Words));
        Do("Full screen", "maximize-2", "controller gamepad big picture tv couch", shell.OpenBig);
        Do("Update Minecraft mods", "circle-arrow-up", "all instances prism check updates", () => shell.Open(new ModUpdatesViewModel(shell)));
        Do("Find duplicate files", "copy", "cleanup space disk", () => shell.Navigate<CleanupViewModel>("Cleanup", c => c.Tab = "Duplicates"));
        Do("Pick a game for me", "dices", "random surprise choose", () => _ = PickDialog.ShowAsync(shell, [.. s.Library.Games.Where(g => g is { Hidden: false, Installed: true })]));
        Do("Scan for games", "refresh-cw", "library find", () => shell.Navigate<LibraryViewModel>("Library", l => l.RescanCommand.Execute(null)));
        Do("Add a game by hand", "plus", "library", () => _ = shell.Actions.AddAsync());
        Do("Pin a website or app", "pin", "netflix add", () => _ = s.Dialogs.ShowAsync(new AddPinDialog(s)));
        foreach (var (tab, words) in new[] { ("Monitoring", "sensors temperature dashboard"), ("Library", "covers playtime"), ("Minecraft", "prism curseforge key modrinth backup"), ("Notifications", ""), ("About", "version update log data backup restore") })
            _all.Add(new($"Settings: {tab}", "Page", null, "settings", "Go", () => shell.Navigate<SettingsViewModel>("Settings", x => x.Tab = tab), Extra: words));
        Find();
    }

    partial void OnQueryChanged(string value) => Find();
    private void Find()
    {
        var words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Has(string t, string w) => t.Contains(w, StringComparison.CurrentCultureIgnoreCase);
        // Titles that start with what was typed come first, then words inside the title, then everything else that matches.
        int Rank(SearchHit h) => words.Length == 0 ? 0 : h.Title.StartsWith(Query.Trim(), StringComparison.CurrentCultureIgnoreCase) ? 0
            : h.Title.Split(' ').Any(t => t.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase)) ? 1 : words.All(w => Has(h.Title, w)) ? 2 : 3;
        Hits = [.. _all.Where(h => words.All(w => Has(h.Title, w) || Has(h.Kind, w) || Has(h.Extra, w))).OrderBy(Rank).Take(words.Length == 0 ? 8 : 30)];
        Selected = Hits.FirstOrDefault();
        Nothing = Hits.Count == 0;
    }

    [RelayCommand] private void Next() => Move(1);
    [RelayCommand] private void Previous() => Move(-1);
    private void Move(int by)
    {
        if (Hits.Count == 0) return;
        var i = Selected is null ? 0 : Hits.ToList().IndexOf(Selected) + by;
        Selected = Hits[(i + Hits.Count) % Hits.Count];
    }
    [RelayCommand] private void Go(SearchHit? h) => Choose((h ?? Selected)?.Run);
    [RelayCommand] private void GoOther() => Choose(Selected?.Other ?? Selected?.Run);
    private void Choose(Action? a) { if (a is null) return; _then = a; Finish(true); }

    public static async Task ShowAsync(ShellViewModel shell)
    {
        if (shell.Dialogs.Current is not null) return;
        var d = new SearchDialog(shell);
        if (await shell.Dialogs.ShowAsync(d)) d._then?.Invoke(); // after closing, since some actions open a dialog of their own
    }
}

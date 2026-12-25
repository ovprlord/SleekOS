using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class FreeGameItem(FreeGame g, bool owned, bool got, FreeGamesViewModel owner) : ObservableObject
{
    public string Title => g.Title;
    public string Store => g.Store;
    public string? Picture => g.Picture;
    public string? About => g.About;
    public bool Owned => owned;
    public string When => g.StartUtc is { } s && s > DateTime.UtcNow ? $"From {Day(s)}" : g.EndUtc is { } e ? e - DateTime.UtcNow is { TotalHours: < 48 } left ? $"Ends in {Format.Count(Math.Max(1, (int)left.TotalHours), "hour")}" : $"Until {Day(e)}" : "The end date is on its page";
    private static string Day(DateTime utc) => $"{utc.ToLocalTime():d MMMM, HH:mm}";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(GotText))] public partial bool Got { get; set; } = got;
    public string GotText => Got ? "Not done after all" : "I have it";
    [RelayCommand] private void Open() => owner.Shell.Actions.Try(() => GameLauncher.OpenUri(g.Url), "The page did not open");
    [RelayCommand] private void ToggleGot() { Got = !Got; owner.SetGot(g.Id, Got); }
}

/// <summary>What Epic and Steam give away right now, and what Epic has announced next.</summary>
public sealed partial class FreeGamesViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Free games";
    public override string Section { get; } = shell.Page?.Section ?? "Launcher";
    [ObservableProperty] public partial IReadOnlyList<FreeGameItem> Now { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<FreeGameItem> Next { get; private set; } = [];
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial bool Nothing { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    public bool Remind { get => S.Settings.Current.NotifyFreeGames; set { S.Settings.Update(x => x.NotifyFreeGames = value); OnPropertyChanged(); } }
    private CancellationTokenSource _cts = new();

    public override void Enter() { _here = true; _cts = new(); _ = LoadAsync(false); }
    public override void Leave() { _here = false; _cts.Cancel(); }
    private bool _here;
    [RelayCommand] private Task Refresh() => LoadAsync(true);

    private async Task LoadAsync(bool again)
    {
        if (Busy) return;
        Busy = true;
        var ct = _cts.Token;
        try
        {
            var (games, problems) = await S.FreeGames.GetAsync(again, ct);
            var mine = S.Library.Games.Select(g => Plain(g.Title)).ToHashSet();
            var done = S.Settings.Current.FreeGamesDone;
            FreeGameItem Item(FreeGame g) => new(g, mine.Contains(Plain(g.Title)), done.Contains(g.Id), this);
            var utc = DateTime.UtcNow;
            Now = [.. games.Where(g => g.Now(utc)).OrderBy(g => done.Contains(g.Id)).ThenBy(g => g.EndUtc ?? DateTime.MaxValue).Select(Item)];
            Next = [.. games.Where(g => g.StartUtc > utc).OrderBy(g => g.StartUtc).Select(Item)];
            Problem = problems.Count > 0 ? string.Join(" ", problems) : null;
            Nothing = Now.Count == 0 && problems.Count < 2;
        }
        catch (OperationCanceledException) { }
        finally { Busy = false; }
        if (_here && ct.IsCancellationRequested) _ = LoadAsync(false); // left and came back while it was still asking
    }
    private static string Plain(string t) => string.Concat(t.Where(char.IsLetterOrDigit)).ToUpperInvariant();
    public void SetGot(string id, bool on) => S.Settings.Update(x => { if (on) x.FreeGamesDone.Add(id); else x.FreeGamesDone.Remove(id); });
}

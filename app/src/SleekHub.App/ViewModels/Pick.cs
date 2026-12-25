using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;

namespace SleekHub.App.ViewModels;

/// <summary>Cannot decide? One random game from the list, as many tries as you like.</summary>
public sealed partial class PickDialog : DialogBase
{
    public override string Title => "How about this one?";
    public override double Width => 460;
    private readonly List<Game> _bag = [];
    private readonly IReadOnlyList<Game> _from;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Details), nameof(Cover))] public partial Game Game { get; private set; } = null!;
    public string? Cover => Game.EffectiveCover;
    public string Details => string.Join("  ·  ", PlatformInfo.Name(Game.Platform), Game.LastPlayedUtc is { } d ? "Played " + Format.Ago(d) : "Not played yet");
    public bool CanSwap => _from.Count > 1;

    private PickDialog(IReadOnlyList<Game> from) { _from = from; Another(); }

    // Draws from a shuffled bag, so nothing comes up twice until everything had its turn.
    [RelayCommand]
    private void Another()
    {
        if (_bag.Count == 0) { _bag.AddRange(_from.Where(g => _from.Count == 1 || !ReferenceEquals(g, Game)).OrderBy(_ => Random.Shared.Next())); }
        Game = _bag[^1];
        _bag.RemoveAt(_bag.Count - 1);
    }
    [RelayCommand] private void Play() => Finish(true);

    public static async Task ShowAsync(ShellViewModel shell, IReadOnlyList<Game> from)
    {
        if (from.Count == 0) { shell.Toasts.Show("Nothing to pick from", "No installed game matches the current filters."); return; }
        var d = new PickDialog(from);
        if (await shell.Dialogs.ShowAsync(d)) await shell.Actions.PlayAsync(d.Game);
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.Core.Monitoring;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed record ScreenItem(ScreenInfo Info)
{
    public bool Better => Info.Slow || Info.Small;
    public string Size => $"{Info.Width} × {Info.Height}";
    public string Hz => Info.Hz is { } h ? $"{h} Hz" : "Not available";
    public string Best => Info.BestHz is { } h ? $"{h} Hz" : "Not available";
    public string Scale => Info.Scale is { } s ? $"{s}%" : "Not available";
    public string Hdr => Info.Hdr switch { HdrState.On => "On", HdrState.Off => "Off, but possible", HdrState.NotSupported => "Not supported", _ => "Not available" };
    public string? Tip => Info.Slow ? $"Open the display settings, choose this screen, and set the refresh rate to {Info.BestHz} Hz. If the higher rate disappears or flickers, the cable or the port may not manage it."
        : Info.Small ? "A lower resolution can be a choice, for more speed. If it was not yours, the display settings can put it back." : null;
}

public sealed partial class ScreensViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Screen check";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<ScreenItem> Items { get; private set; } = [];
    [ObservableProperty] public partial string? Problem { get; private set; }

    public override void Enter() { SystemEvents.DisplaySettingsChanged += Changed; _ = Check(); }
    public override void Leave() => SystemEvents.DisplaySettingsChanged -= Changed;
    private void Changed(object? s, EventArgs e) => OnUi(() => _ = Check());

    [RelayCommand]
    private async Task Check()
    {
        var l = await Task.Run(Platform.Screens.Read);
        Items = [.. l.Select(i => new ScreenItem(i))];
        Problem = l.Count == 0 ? "Windows named no screens. This happens over some remote connections." : null;
    }
    [RelayCommand] private void Settings() => Shell.Actions.Try(() => GameLauncher.OpenUri("ms-settings:display"), "The settings did not open");
    [RelayCommand] private void Advanced() => Shell.Actions.Try(() => GameLauncher.OpenUri("ms-settings:display-advanced"), "The settings did not open");
}

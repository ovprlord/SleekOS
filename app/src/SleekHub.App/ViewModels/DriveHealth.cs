using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Controls;
using SleekHub.Core;
using SleekHub.Core.Monitoring;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

/// <param name="Why">Shown under a value that is missing.</param>
public sealed record DriveFact(string Name, string Value, string? Why) { public bool Missing => Why is not null; }
public sealed class DriveItem(PhysicalDrive d)
{
    public string Model => d.Model;
    public string About => string.Join("  ·  ", new[] { d.Kind, d.Bytes > 0 ? Format.Bytes(d.Bytes) : null, d.Letters.Count > 0 ? string.Join(" ", d.Letters.Select(l => l.TrimEnd('\\'))) : null }.OfType<string>());
    public string State => d.State.ToString();
    public string StateText => d.State switch { DriveState.Healthy => "Healthy", DriveState.Warning => "Warning", DriveState.Unhealthy => "Failing", _ => "Not reported" };
    public string Icon => d.State switch { DriveState.Healthy => "circle-check", DriveState.Unhealthy => "circle-x", DriveState.Warning => "triangle-alert", _ => "info" };
    public string? Advice => d.State switch
    {
        DriveState.Warning => "Windows sees a problem with this drive. Copy what matters to another drive soon, and look at the maker's own check.",
        DriveState.Unhealthy => "Windows says this drive is failing. Copy what matters to another drive now and plan to replace it.",
        _ => null,
    };
    public IReadOnlyList<DriveFact> Facts { get; } =
    [
        Fact("Temperature", d.Self.Celsius is { } c ? $"{c} °C" : null, d),
        d.Ssd || d.Self.WearPercent is not null ? Fact("Life used", d.Self.WearPercent is { } w ? $"{w}%" : null, d) : new("Life used", "Not available", "Only SSDs report this."),
        Fact("Switched on for", d.Self.Hours is { } h ? $"{h:N0} hours" : null, d),
    ];
    private static DriveFact Fact(string name, string? value, PhysicalDrive d) =>
        new(name, value ?? "Not available", value is not null ? null : d.Refused ? "Windows keeps this for administrators, or the drive does not report it." : "This drive does not report it.");
}
public sealed record SpaceItem(string Root, string Name, string Free, double Percent, bool Low);

public sealed partial class DriveHealthViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Drive health";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<DriveItem> Drives { get; private set; } = [];
    [ObservableProperty] public partial string? NoAnswer { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<SpaceItem> Spaces { get; private set; } = [];
    [ObservableProperty] public partial SpaceItem? Space { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ChartSeries>? Chart { get; private set; }
    [ObservableProperty] public partial int Days { get; private set; } = 30;
    [ObservableProperty] public partial double Total { get; private set; } = 1;
    [ObservableProperty] public partial string? Forecast { get; private set; }
    [ObservableProperty] public partial string? ForecastWhy { get; private set; }
    [ObservableProperty] public partial bool Soon { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TableText))] public partial IReadOnlyList<DriveFact> Table { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TableText))] public partial bool ShowTable { get; private set; }
    public string TableText => ShowTable ? "Hide the numbers" : "Show the numbers";
    public Func<double, string> Bytes { get; } = v => Format.Bytes((long)v);

    public override void Enter() => _ = Refresh();

    [RelayCommand]
    private async Task Refresh()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var (drives, spaces) = await Task.Run(() => { S.DriveLog.NoteToday(S.Paths.FixedDriveRoots); return (DriveHealth.Read(), Look()); });
            Drives = [.. (drives ?? []).Select(d => new DriveItem(d))];
            NoAnswer = drives is null ? "Windows' storage service did not answer, so SleekHub cannot say how your drives are doing. Try again later." : drives.Count == 0 ? "Windows lists no drives here." : null;
            var keep = Space?.Root;
            Spaces = spaces;
            Space = spaces.FirstOrDefault(s => s.Root == keep) ?? spaces.FirstOrDefault();
            await ShowSpace();
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is Microsoft.Data.Sqlite.SqliteException) { S.Toasts.Error("Your drives could not be read", e); }
        finally { Busy = false; }
    }
    private List<SpaceItem> Look()
    {
        var l = new List<SpaceItem>();
        foreach (var root in S.Paths.FixedDriveRoots)
            try
            {
                var d = new DriveInfo(root);
                if (!d.IsReady || d.TotalSize <= 0) continue;
                var used = 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize;
                l.Add(new(root, root.TrimEnd('\\') + (d.VolumeLabel is { Length: > 0 } v ? "  " + v : ""), $"{Format.Bytes(d.TotalFreeSpace)} free of {Format.Bytes(d.TotalSize)}", used, used >= 90));
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
        return l;
    }

    partial void OnSpaceChanged(SpaceItem? value) { if (!Busy) _ = ShowSpace(); }
    private async Task ShowSpace()
    {
        if (Space is not { } s) { (Chart, Table, Forecast, ForecastWhy, Soon) = (null, [], null, null, false); return; }
        var days = await Task.Run(() => S.DriveLog.Days(s.Root));
        if (Space != s) return;
        var f = SpaceForecast.From(days);
        Soon = f is { Trend: SpaceTrend.Filling, Weeks: <= 8 };
        (Forecast, ForecastWhy) = f.Trend switch
        {
            SpaceTrend.Filling when f.Weeks is { } w => ($"Full in about {Format.Count(w, "week")}", $"It grew by about {Format.Bytes((long)f.PerWeek)} a week. This is the trend so far, not a promise: one big game changes it."),
            SpaceTrend.Filling => ("Room for years", $"It grew by about {Format.Bytes((long)f.PerWeek)} a week. At that pace it takes more than two years to fill."),
            SpaceTrend.NotFilling => ("Not filling up", "The space in use stayed about the same or went down."),
            SpaceTrend.Unsteady => ("No clear trend", "It goes up and down too much to name a date."),
            _ => ("Too early to say", $"SleekHub notes the free space once a day while it runs. A forecast needs {SpaceForecast.MinReadings} notes over at least two weeks. So far: {days.Count}."),
        };
        if (days.Count < 2) { (Chart, Table) = (null, []); return; }
        var (first, last) = (days[0].Day.DayNumber, DateOnly.FromDateTime(DateTime.Now).DayNumber);
        var v = new double?[last - first + 1];
        foreach (var d in days) if (d.Day.DayNumber <= last) v[d.Day.DayNumber - first] = d.Used;
        Days = Math.Max(2, v.Length);
        Total = days[^1].Total;
        Chart = [new("Used", v)];
        Table = [.. days.Reverse().Select(d => new DriveFact(d.Day.ToString("d MMM yyyy"), Format.Bytes(d.Used) + " used", Format.Bytes(d.Free) + " free"))];
    }

    [RelayCommand] private void ToggleTable() => ShowTable = !ShowTable;
    [RelayCommand] private void FindSpace() => Shell.Navigate<CleanupViewModel>("Cleanup", p => p.Tab = "Clean");
    [RelayCommand] private void MoveGames() => Shell.Navigate<CleanupViewModel>("Cleanup", p => p.Tab = "Games");
}

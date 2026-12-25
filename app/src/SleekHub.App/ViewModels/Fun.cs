using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.App.Controls;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

// ---------- game night ----------

public sealed partial class FriendItem(FriendList f, GameNightViewModel owner) : ObservableObject
{
    public FriendList List => f;
    public string Name => f.Name;
    public string Details => $"{Format.Count(f.Games.Count, "game")}, list from {f.MadeUtc.ToLocalTime():d MMM}";
    [ObservableProperty] public partial bool Coming { get; set; } = true;
    partial void OnComingChanged(bool value) => owner.Compare();
    [RelayCommand] private Task Remove() => owner.RemoveAsync(this);
}
public sealed record NightGame(string Title, string? Cover, string? Icon, string Who, bool Everyone, IRelayCommand? Open);

public sealed partial class GameNightViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Game night";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<FriendItem> Friends { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<NightGame> Everyone { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<NightGame> Almost { get; private set; } = [];
    [ObservableProperty] public partial string? Nothing { get; private set; }
    [ObservableProperty] public partial bool NoFriends { get; private set; }
    [ObservableProperty] public partial bool CanPick { get; private set; }
    [ObservableProperty] public partial string? Picked { get; private set; }

    public override void Enter() => Load();
    private void Load()
    {
        var away = Friends.Where(f => !f.Coming).Select(f => f.Name).ToHashSet();
        Friends = [.. S.GameNight.Friends().Select(f => new FriendItem(f, this) { Coming = !away.Contains(f.Name) })];
        NoFriends = Friends.Count == 0;
        Compare();
    }

    public void Compare()
    {
        Picked = null;
        var mine = S.Library.Games.Where(g => !g.Hidden && g.Platform is not (GamePlatform.Prism or GamePlatform.Manual)).ToList();
        var coming = Friends.Where(f => f.Coming).ToList();
        var byTitle = mine.GroupBy(g => GameNight.Plain(g.Title)).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Installed).First());
        var people = new List<(string, IEnumerable<string>)> { ("You", mine.Select(g => g.Title)) };
        people.AddRange(coming.Select(f => (f.Name, f.List.Games.Select(g => g.Title))));
        var all = coming.Count == 0 ? [] : GameNight.Common(people);
        NightGame Item(CommonGame c)
        {
            var g = byTitle.GetValueOrDefault(GameNight.Plain(c.Title));
            var missing = people.Select(p => p.Item1).Except(c.Owners).FirstOrDefault();
            return new(g?.Title ?? c.Title, g?.EffectiveCover, g?.IconPath, missing is null ? g is { Installed: true } ? "Installed here" : "You own it, not installed" : missing == "You" ? "You do not have it" : $"{missing} does not have it", missing is null, g is null ? null : new RelayCommand(() => Shell.Actions.Open(g)));
        }
        Everyone = [.. all.Where(c => c.Owners.Count == people.Count).Select(Item)];
        Almost = [.. all.Where(c => c.Owners.Count < people.Count).Select(Item)];
        CanPick = Everyone.Count > 1;
        Nothing = coming.Count > 0 && Everyone.Count == 0 ? "There is no game that all of you own." : null;
    }
    [RelayCommand] private void Pick() { if (Everyone.Count > 0) Picked = "  ·  Tonight: " + Everyone[Random.Shared.Next(Everyone.Count)].Title; }

    [RelayCommand]
    private async Task Share()
    {
        var d = new ShareListDialog();
        if (!await S.Dialogs.ShowAsync(d)) return;
        var f = new SaveFileDialog { Title = "Save your game list", Filter = "Game list|*.json", FileName = string.Concat($"Games of {d.Name.Trim()}".Split(Path.GetInvalidFileNameChars())) + ".json" };
        if (f.ShowDialog() != true) return;
        Shell.Actions.Try(() =>
        {
            File.WriteAllText(f.FileName, GameNight.Write(d.Name, S.Library.Games, DateTime.UtcNow));
            S.Toasts.Show("Your list is saved", "Send the file to your friends. They add it under Tools › Game night.", ToastKind.Success, "Show file", () => Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(f.FileName), "The folder did not open"));
        }, "The list was not saved");
    }
    [RelayCommand]
    private void Add()
    {
        var d = new OpenFileDialog { Title = "Add friends' game lists", Filter = "Game lists|*.json", Multiselect = true };
        if (d.ShowDialog() != true) return;
        foreach (var f in d.FileNames)
            try { var l = GameNight.Read(f); S.GameNight.Add(l); S.Toasts.Show($"{l.Name} added", Format.Count(l.Games.Count, "game"), ToastKind.Success); }
            catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { S.Toasts.Error($"{Path.GetFileName(f)} was not added", e); }
        Load();
    }
    public async Task RemoveAsync(FriendItem f)
    {
        if (!await S.Dialogs.ConfirmAsync($"Remove {f.Name}?", "Only the list in SleekHub goes. You can add the file again.", "Remove")) return;
        S.GameNight.Remove(f.Name);
        Load();
    }
}
public sealed partial class ShareListDialog : DialogBase
{
    public override string Title => "Share your game list";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Ready))] public partial string Name { get; set; } = "";
    public bool Ready => Name.Trim().Length > 0;
    [RelayCommand] private void Save() { if (Ready) Finish(true); }
}

// ---------- clips ----------

public sealed partial class ClipItem(Clip c, ClipsViewModel owner) : ObservableObject
{
    public Clip Clip => c;
    public string Path => c.Path;
    public string Name => c.Name;
    public string Details => $"{Format.Bytes(c.Size)}  ·  {Format.Ago(c.ChangedUtc)}";
    public string Folder => c.Folder;
    [ObservableProperty] public partial bool Selected { get; set; }
    partial void OnSelectedChanged(bool value) => owner.Count();
    [RelayCommand] private void Open() => owner.Shell.Open(new ClipViewModel(owner.Shell, c));
}
public sealed partial class ClipsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Clips";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<ClipItem> Items { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string? Picked { get; private set; }
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial bool Empty { get; private set; }
    public override void Enter() => _ = Load();
    private static string Videos => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

    [RelayCommand]
    private async Task Load()
    {
        Busy = true;
        var l = await Task.Run(() => Clips.Find([Videos]));
        Items = [.. l.Select(c => new ClipItem(c, this))];
        Empty = l.Count == 0;
        Summary = l.Count == 0 ? "" : $"{Format.Count(l.Count, "video")}, {Format.Bytes(l.Sum(c => (double)c.Size))} in {Videos}";
        Count();
        Busy = false;
    }
    public void Count() { var s = Items.Where(i => i.Selected).ToList(); Picked = s.Count == 0 ? null : $"{Format.Count(s.Count, "video")} selected, {Format.Bytes(s.Sum(i => (double)i.Clip.Size))}"; }
    [RelayCommand] private void SelectOld() { foreach (var i in Items) i.Selected = DateTime.UtcNow - i.Clip.ChangedUtc > TimeSpan.FromDays(30); if (Picked is null) S.Toasts.Show("Nothing is older than 30 days"); }
    [RelayCommand] private void SelectNone() { foreach (var i in Items) i.Selected = false; }
    [RelayCommand] private void Browse() { var d = new OpenFileDialog { Title = "Choose a video", Filter = "Videos|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.m4v" }; if (d.ShowDialog() == true) Shell.Open(new ClipViewModel(Shell, new Clip(d.FileName, new FileInfo(d.FileName).Length, File.GetLastWriteTimeUtc(d.FileName)))); }
    [RelayCommand] private void OpenFolder() => Shell.Actions.Try(() => Platform.Shell.OpenFolder(Videos), "The folder did not open");

    [RelayCommand]
    private async Task Delete()
    {
        var l = Items.Where(i => i.Selected).ToList();
        if (l.Count == 0) return;
        if (!await S.Dialogs.ConfirmAsync($"Move {Format.Count(l.Count, "video")} to the Recycle Bin?", $"{Format.Bytes(l.Sum(i => (double)i.Clip.Size))} in all. You can get them back from the Recycle Bin until you empty it.", "Move to Recycle Bin", true, [.. l.Take(12).Select(i => i.Name), .. l.Count > 12 ? new[] { $"and {l.Count - 12} more" } : []])) return;
        var bad = 0;
        await Task.Run(() => { foreach (var i in l) try { Platform.Shell.MoveToRecycleBin(i.Path); } catch (Exception e) when (SafeIo.IsExpected(e) || e is OperationCanceledException) { bad++; S.Log.Error("Deleting a clip", e); } });
        S.Toasts.Show($"{Format.Count(l.Count - bad, "video")} in the Recycle Bin", bad > 0 ? $"{bad} could not be moved. They may be open in another program." : null, bad > 0 ? ToastKind.Error : ToastKind.Success);
        await Load();
    }
}

public sealed record ClipSize(string Name, string Hint, long? Bytes);
public sealed partial class ClipViewModel : PageViewModel
{
    public override string Title => Clip.Name;
    public override string Section { get; }
    public Clip Clip { get; }
    public string Path => Clip.Path;
    public IReadOnlyList<ClipSize> Sizes { get; } = [new("Same quality", "Only cuts", null), new("10 MB", "Discord without Nitro", 10_000_000), new("50 MB", "Discord with Nitro Basic", 50_000_000), new("500 MB", "Discord with Nitro", 500_000_000)];
    [ObservableProperty] public partial ClipSize Size { get; set; }
    [ObservableProperty] public partial double Length { get; private set; }
    [ObservableProperty] public partial double Start { get; set; }
    [ObservableProperty] public partial double End { get; set; }
    [ObservableProperty] public partial string Info { get; private set; } = "";
    [ObservableProperty] public partial string Plan { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave), nameof(Idle))] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave))] public partial bool Possible { get; private set; }
    [ObservableProperty] public partial string? Saved { get; private set; }
    private VideoInfo? _info;
    private string? _file;
    private CancellationTokenSource? _stop;
    public bool Idle => !Busy;
    public bool CanSave => !Busy && Possible;

    public ClipViewModel(ShellViewModel shell, Clip c) : base(shell) { Section = shell.Page?.Section ?? "Tools"; Clip = c; Size = Sizes[1]; }
    public override void Enter() { if (_info is null) _ = Load(); }

    private async Task Load()
    {
        try
        {
            _info = await VideoTool.InfoAsync(Path);
            Length = End = _info.Length.TotalSeconds;
            Info = $"{T(Length)}  ·  {_info.Width} × {_info.Height}  ·  {Format.Bytes(Clip.Size)}{(_info.HasSound ? "" : "  ·  no sound")}";
            Update();
        }
        catch (IOException e) { Problem = e.Message; }
    }
    public static string T(double s) => TimeSpan.FromSeconds(s) is var t && t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}.{t.Milliseconds / 100}";
    partial void OnSizeChanged(ClipSize value) => Update();
    partial void OnStartChanged(double value) => Update();
    partial void OnEndChanged(double value) => Update();
    private ClipPlan? _plan;
    private void Update()
    {
        if (_info is null) return;
        var len = End - Start;
        Saved = null;
        _plan = null;
        if (Size.Bytes is not { } max) { Possible = len >= 0.5 && (Start > 0.05 || End < Length - 0.05); Plan = Possible ? $"{T(len)} at the quality it was recorded in" : "Move the ends of the bar to choose what to keep"; return; }
        _plan = Clips.Fit(len, max, _info.Height);
        // A clip that is small already would only grow or lose quality for nothing.
        if (_plan is { } p && p.VideoBitrate > _info.Bitrate && _info.Bitrate > 0) _plan = p with { VideoBitrate = _info.Bitrate, Height = null };
        Possible = _plan is not null && len >= 0.5;
        Plan = _plan is { } q ? $"{T(len)} in {(q.Height is { } h ? $"{h}p" : "the same picture size")}, under {Format.Bytes(max)}" : len < 0.5 ? "Choose at least half a second" : $"{T(len)} is too long for {Size.Name}. Keep less of it, or pick a bigger size.";
    }

    [RelayCommand]
    private async Task Save()
    {
        if (!CanSave) return;
        (Busy, Percent, Saved) = (true, 0, null);
        _stop = new();
        var dest = Clips.FreeName(Path, Size.Bytes is null ? "(cut)" : $"({Size.Name})");
        try
        {
            var (start, end, plan) = (TimeSpan.FromSeconds(Start), TimeSpan.FromSeconds(End), _plan);
            var progress = new Progress<double>(p => Percent = p);
            for (var round = 0; ; round++)
            {
                await Task.Run(() => VideoTool.WriteAsync(Path, dest, start, end, plan, progress, _stop.Token));
                var size = new FileInfo(dest).Length;
                // Graphics card encoders do not always keep to the size they were asked for. One more go, with what was learned.
                if (Size.Bytes is not { } max || size <= max || plan is null || round == 1) { Saved = $"Saved as {System.IO.Path.GetFileName(dest)} ({Format.Bytes(size)})." + (Size.Bytes < size ? " It came out a little over the limit. Keep a bit less of it and try again." : ""); break; }
                File.Delete(dest);
                plan = plan with { VideoBitrate = (uint)(plan.VideoBitrate * 0.88 * max / size) };
            }
            _file = dest;
        }
        catch (OperationCanceledException) { S.Toasts.Show("Stopped", "Nothing was saved."); }
        catch (Exception e) when (SafeIo.IsExpected(e)) { S.Log.Error("Clip", e); S.Toasts.Error("The video was not saved", e); }
        finally { Busy = false; _stop.Dispose(); _stop = null; }
    }
    [RelayCommand] private void Stop() => _stop?.Cancel();
    [RelayCommand] private void ShowFile() { if (_file is { } f) Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(f), "The folder did not open"); }
    [RelayCommand] private void CopyFile() { if (_file is { } f) Shell.Actions.Try(() => { try { System.Windows.Clipboard.SetFileDropList([f]); } catch (System.Runtime.InteropServices.COMException) { throw new IOException("Another app is using the clipboard. Try again."); } S.Toasts.Show("Copied", "Press Ctrl+V in Discord to send it.", ToastKind.Success); }, "The video was not copied"); }
    [RelayCommand] private void OpenInPlayer() => Shell.Actions.Try(() => Platform.Shell.OpenVideo(Path), "The video did not open");
}

// ---------- year in review ----------

public sealed record YearGame(int Rank, string Title, string? Cover, string? Icon, string Time);
public sealed partial class YearViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Your year";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<int> Years { get; private set; } = [DateTime.Now.Year];
    [ObservableProperty] public partial int Year { get; set; } = DateTime.Now.Year;
    [ObservableProperty] public partial bool HasData { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial string Total { get; private set; } = "";
    [ObservableProperty] public partial string Longest { get; private set; } = "";
    [ObservableProperty] public partial string LongestNote { get; private set; } = "";
    [ObservableProperty] public partial string Best { get; private set; } = "";
    [ObservableProperty] public partial string BestNote { get; private set; } = "";
    [ObservableProperty] public partial string Days { get; private set; } = "";
    [ObservableProperty] public partial string DaysNote { get; private set; } = "";
    [ObservableProperty] public partial string Extra { get; private set; } = "";
    [ObservableProperty] public partial string Since { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<YearGame> Top { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Bar> Bars { get; private set; } = [];
    private List<PlaySession> _all = [];

    public override void Enter()
    {
        _all = S.Games.SessionsSince(new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var y = _all.Where(s => s.Length > TimeSpan.Zero).Select(s => s.StartUtc.ToLocalTime().Year).Append(DateTime.Now.Year).Distinct().OrderDescending().ToList();
        Years = y;
        // In January the finished year is the interesting one.
        if (!y.Contains(Year)) Year = y[0];
        else if (DateTime.Now.Month == 1 && Year == DateTime.Now.Year && y.Contains(Year - 1)) Year--;
        Show();
    }
    partial void OnYearChanged(int value) => Show();
    private void Show()
    {
        var r = YearReview.For(_all, Year, TimeZoneInfo.Local);
        HasData = r.Games.Count > 0;
        IsEmpty = !HasData;
        if (!HasData) return;
        var games = S.Library.Games.ToDictionary(g => g.Id);
        string Name(long id) => games.GetValueOrDefault(id)?.Title ?? "A removed game";
        static string Month(int m) => System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(m);
        Total = Format.Playtime(r.Total);
        Longest = Format.Playtime(r.Longest!.Length);
        LongestNote = $"{Name(r.Longest.GameId)}, {r.Longest.StartUtc.ToLocalTime():d MMMM}";
        Best = Month(r.Best!.Month);
        BestNote = $"{Format.Playtime(r.Best.Played)} played";
        Days = r.DaysPlayed.ToString();
        DaysNote = r.LongestStreak > 1 ? $"{r.LongestStreak} in a row at best" : "Days with a game";
        var done = S.Backlog.All().Values.Count(s => s.Status == PlayStatus.Finished && s.SinceUtc.ToLocalTime().Year == Year);
        Extra = $"You played {Format.Count(r.Games.Count, "game")} in {Format.Count(r.Sessions, "session")}, most of it on {System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(r.FavouriteDay!.Value)}s." + (done > 0 ? $" You finished {done}." : "");
        Since = $"Counted by SleekHub since {r.Since!.Value:d MMMM yyyy}. Hours from before that are not included.";
        Top = [.. r.Games.Take(5).Select((g, i) => new YearGame(i + 1, Name(g.GameId), games.GetValueOrDefault(g.GameId)?.EffectiveCover, games.GetValueOrDefault(g.GameId)?.IconPath, Format.Playtime(g.Played)))];
        Bars = [.. r.Months.Select(m => new Bar(Month(m.Month), m.Played.TotalMinutes, m.Played > TimeSpan.Zero ? Format.Playtime(m.Played) : "Nothing played"))];
    }

    [RelayCommand]
    private async Task SavePicture()
    {
        var d = new SaveFileDialog { Title = "Save as a picture", Filter = "Picture|*.png", FileName = $"My {Year} in games.png" };
        if (d.ShowDialog() != true) return;
        try
        {
            var covers = await Task.WhenAll(Top.Select(t => (t.Cover ?? t.Icon) is { } c ? ImageLoader.LoadAsync(c, 400) : Task.FromResult<System.Windows.Media.ImageSource?>(null)));
            YearPicture.Save(d.FileName, this, covers);
            S.Toasts.Show("Picture saved", null, ToastKind.Success, "Open", () => Shell.Actions.Try(() => Platform.Shell.OpenPicture(d.FileName), "The picture did not open"));
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error("The picture was not saved", e); }
    }
}

// ---------- update night ----------

public sealed partial class NightLauncher(string name, bool on, string note, UpdateNightViewModel owner) : ObservableObject
{
    public string Name => name;
    public string Note => note;
    [ObservableProperty] public partial bool On { get; set; } = on;
    partial void OnOnChanged(bool value) => owner.Save(name, value);
}
public sealed partial class NightDay(DayOfWeek d, bool on, UpdateNightViewModel owner) : ObservableObject
{
    public string Name { get; } = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(d);
    [ObservableProperty] public partial bool On { get; set; } = on;
    partial void OnOnChanged(bool value) => owner.Save(d, value);
}
public sealed record PendingItem(string Title, string Text, string? Cover, string? Icon, IRelayCommand Open);
public sealed partial class UpdateNightViewModel : PageViewModel
{
    public override string Title => "Update night";
    public override string Section { get; }
    public IReadOnlyList<string> Times { get; } = [.. Enumerable.Range(0, 48).Select(i => new DateTime(2000, 1, 1).AddMinutes(i * 30).ToString("t"))];
    [ObservableProperty] public partial IReadOnlyList<PendingItem> Pending { get; private set; } = [];
    [ObservableProperty] public partial string PendingText { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<NightLauncher> Launchers { get; private set; } = [];
    public IReadOnlyList<NightDay> Days { get; }
    public UpdateNightViewModel(ShellViewModel shell) : base(shell)
    {
        Section = shell.Page?.Section ?? "Tools";
        var first = (int)System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        Days = [.. Enumerable.Range(0, 7).Select(i => (DayOfWeek)((first + i) % 7)).Select(d => new NightDay(d, S.Settings.Current.UpdateNightDays.Contains(d), this))];
    }
    public bool On { get => S.Settings.Current.UpdateNight; set { S.Settings.Update(x => x.UpdateNight = value); OnPropertyChanged(); OnPropertyChanged(nameof(Next)); } }
    public int Time { get => S.Settings.Current.UpdateNightMinutes / 30; set { if (value < 0) return; S.Settings.Update(x => { x.UpdateNightMinutes = value * 30; x.UpdateNightLast = null; }); OnPropertyChanged(); OnPropertyChanged(nameof(Next)); } }
    public void Save(DayOfWeek d, bool on) { S.Settings.Update(x => { if (on) x.UpdateNightDays.Add(d); else x.UpdateNightDays.Remove(d); }); OnPropertyChanged(nameof(Next)); }
    public void Save(string l, bool on) { S.Settings.Update(x => { if (on) x.UpdateNightLaunchers.Add(l); else x.UpdateNightLaunchers.Remove(l); }); OnPropertyChanged(nameof(Next)); }
    public string Next
    {
        get
        {
            var s = S.Settings.Current;
            if (!s.UpdateNight) return "Off";
            if (s.UpdateNightDays.Count == 0) return "Choose at least one day";
            if (!Launchers.Any(l => l.On)) return "Choose at least one launcher";
            for (var i = 0; i < 8; i++)
                if (DateTime.Today.AddDays(i).AddMinutes(s.UpdateNightMinutes) is var t && t > DateTime.Now && s.UpdateNightDays.Contains(t.DayOfWeek)) return $"Next time: {t:dddd, HH:mm}. SleekHub has to be running, resting in the notification area is enough.";
            return "";
        }
    }

    public override void Enter()
    {
        S.Library.Changed += Queue;
        _ = LoadAsync();
    }
    public override void Leave() => S.Library.Changed -= Queue;
    private void Queue() => OnUi(() => _ = LoadAsync());
    [RelayCommand] private Task Refresh() => LoadAsync();

    public static readonly GamePlatform[] Updaters = [GamePlatform.Steam, GamePlatform.Epic, GamePlatform.Gog, GamePlatform.Xbox, GamePlatform.Ea, GamePlatform.Ubisoft, GamePlatform.BattleNet, GamePlatform.Riot, GamePlatform.Rockstar, GamePlatform.Amazon, GamePlatform.Itch];
    private async Task LoadAsync()
    {
        var on = S.Settings.Current.UpdateNightLaunchers;
        var there = S.Library.Launchers.Where(l => Updaters.Contains(l.Platform)).ToList();
        if (!there.Select(l => l.Name).SequenceEqual(Launchers.Select(l => l.Name))) Launchers = [.. there.Select(l => new NightLauncher(l.Name, on.Contains(l.Name), l.Platform == GamePlatform.Steam ? "Shows what is waiting" : "Updates by itself once it is open", this))];
        OnPropertyChanged(nameof(Next));
        var steam = await Task.Run(() => S.Steam.FindSteam());
        if (steam is null) { (Pending, PendingText) = ([], "Steam was not found. Other launchers do not tell anyone which updates are waiting, so SleekHub can only open them."); return; }
        var l = await Task.Run(() => SteamUpdates.Find(steam));
        var games = S.Library.Games.Where(g => g.Platform == GamePlatform.Steam).ToDictionary(g => g.PlatformId);
        Pending = [.. l.Select(u => new PendingItem(u.Title, u.Bytes is { } b ? $"{Format.Bytes(b)} left to download{(u.Started ? ", already started" : "")}" : "Update waiting", games.GetValueOrDefault(u.AppId)?.EffectiveCover, games.GetValueOrDefault(u.AppId)?.IconPath, new RelayCommand(() => Shell.Actions.Try(() => GameLauncher.OpenUri("steam://open/downloads"), "Steam did not open"))))];
        PendingText = l.Count == 0 ? "All Steam games are up to date, as far as Steam has noticed. It only finds new updates while it is open." : l.Sum(x => x.Bytes ?? 0) is > 0 and var sum ? $"{Format.Count(l.Count, "game")}, {Format.Bytes(sum)} to download" : Format.Count(l.Count, "game");
    }

    [RelayCommand] private void OpenNow() { var n = Run(S); if (n.Count == 0) S.Toasts.Show("Nothing to open", "Choose at least one launcher.", ToastKind.Error); else S.Toasts.Show($"Opening {string.Join(", ", n)}", "They look for updates by themselves."); }
    /// <returns>The launchers that were opened.</returns>
    public static IReadOnlyList<string> Run(AppServices s)
    {
        var done = new List<string>();
        foreach (var l in s.Library.Launchers.Where(l => Updaters.Contains(l.Platform) && s.Settings.Current.UpdateNightLaunchers.Contains(l.Name)))
            try { if (l.Platform == GamePlatform.Steam) GameLauncher.OpenUri("steam://open/downloads"); else GameLauncher.Launch(l.Launch); done.Add(l.Name); }
            catch (LaunchException e) { s.Log.Error($"Update night: {l.Name}", e); }
        return done;
    }
}

// ---------- moving a game to another drive ----------

public sealed record DriveChoice(string Name, string Text, bool Fits, bool Here);
public sealed partial class MoveGameDialog : DialogBase
{
    private readonly ShellViewModel _shell;
    private readonly Game _g;
    public override string Title => $"Move {_g.Title}";
    public override double Width => 560;
    public string Now { get; }
    public IReadOnlyList<DriveChoice> Drives { get; }
    public IReadOnlyList<string> Steps { get; }
    public string Note { get; }
    public string? Button { get; }
    private readonly Action? _open;

    public MoveGameDialog(ShellViewModel shell, Game g)
    {
        (_shell, _g) = (shell, g);
        var here = Path.GetPathRoot(Path.GetFullPath(g.InstallDir!)) ?? "";
        Now = $"It is on {here.TrimEnd('\\')}{(g.SizeBytes is > 0 ? $" and takes {Format.Bytes(g.SizeBytes.Value)}" : "")}.";
        var l = new List<DriveChoice>();
        foreach (var root in shell.S.Paths.FixedDriveRoots)
            try { var d = new DriveInfo(root); var mine = root.Equals(here, StringComparison.OrdinalIgnoreCase); l.Add(new($"{root.TrimEnd('\\')}{(string.IsNullOrEmpty(d.VolumeLabel) ? "" : $"  {d.VolumeLabel}")}", $"{Format.Bytes(d.AvailableFreeSpace)} free{(mine ? ", where it is now" : g.SizeBytes is { } s && d.AvailableFreeSpace < s * 1.05 ? ", not enough" : "")}", g.SizeBytes is null || d.AvailableFreeSpace > g.SizeBytes * 1.05, mine)); }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
        Drives = l;
        var launcher = shell.S.Library.Launchers.FirstOrDefault(x => x.Platform == g.Platform);
        if (launcher is not null) { Button = $"Open {launcher.Name}"; _open = () => shell.Actions.Start(launcher.Launch, launcher.Name); }
        (Steps, Note) = g.Platform switch
        {
            GamePlatform.Steam => ((IReadOnlyList<string>)["Choose Installed Files on the page Steam opens", "Press Move install folder", "Pick the drive and wait for Steam to finish"], "If the other drive is not in the list, add it first in Steam under Settings › Storage."),
            GamePlatform.Xbox => (["Find the game in the Xbox app and open its ••• menu", "Choose Manage, then Files", "Press Change drive"], "Not every game from the Xbox app can be moved. The button is missing for those."),
            GamePlatform.Ea => (["Open the game in the EA app", "Choose Manage, then Move game folder", "Pick the new place"], ""),
            GamePlatform.Epic => (["Open your Library in the Epic Games Launcher", "Open the game's ••• menu and choose Manage", "Press Move next to Installation"], "Older versions of Epic's launcher have no Move button. Update the launcher if it is missing."),
            _ => (["Look for a move option in the launcher's own page for this game", "If there is none, uninstall the game there and install it again on the other drive", "Back up your saves first, on the Saves tab here"], $"SleekHub knows of no reliable way to move games from {PlatformInfo.Name(g.Platform)} while keeping them working."),
        };
        if (g.Platform == GamePlatform.Steam) { Button = "Open it in Steam"; _open = () => shell.Actions.Try(() => GameLauncher.OpenUri($"steam://gameproperties/{g.PlatformId}"), "Steam did not open"); }
    }
    [RelayCommand] private void Open() { Finish(true); _open?.Invoke(); }
    public static bool Fits(Game g) => g.Installed && g.InstallDir is { Length: > 2 } && g.Platform is not (GamePlatform.Prism or GamePlatform.Minecraft or GamePlatform.Manual or GamePlatform.Roblox or GamePlatform.Other);
}

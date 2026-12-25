using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Controls;
using SleekHub.App.Services;
using SleekHub.Core.Input;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class GearLight(string name, int id) : ObservableObject
{
    public string Name => name;
    public int Id => id;
    [ObservableProperty] public partial bool On { get; set; }
    [ObservableProperty] public partial bool Tried { get; set; }
}

/// <summary>Shows what keyboard, mouse and controller send at this moment. Nothing is kept, and everything stops when the page closes.</summary>
public sealed partial class InputTestViewModel(ShellViewModel shell) : PageViewModel(shell), IGearNews, IUsesController
{
    public override string Title => "Test your gear";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OnKeyboard), nameof(OnMouse), nameof(OnPad))] public partial string Tab { get; set; } = "Keyboard";
    public bool OnKeyboard => Tab == "Keyboard";
    public bool OnMouse => Tab == "Mouse";
    public bool OnPad => Tab == "Controller";
    partial void OnTabChanged(string value) => Follow();
    public override void Enter() { _open = true; Follow(); }
    public override void Leave() { _open = false; Follow(); }
    public override void Rest() => Leave();
    public override void Wake() => Enter();
    private bool _open;

    // ---------- keyboard ----------

    [ObservableProperty] public partial bool Listening { get; private set; }
    [ObservableProperty] public partial int Held { get; private set; }
    [ObservableProperty] public partial int Most { get; private set; }
    [ObservableProperty] public partial int KeysTried { get; private set; }
    [ObservableProperty] public partial string? OtherKeys { get; private set; }
    public void Keys(int held, int most, int tried, string? others) => (Held, Most, KeysTried, OtherKeys) = (held, most, tried, others is null ? null : "Also worked: " + others);
    public void KeyboardInUse(bool on) => Listening = on;

    // ---------- mouse ----------

    public IReadOnlyList<GearLight> MouseButtons { get; } = [new("Left", 0), new("Right", 1), new("Wheel click", 2), new("Back", 3), new("Forward", 4)];
    [ObservableProperty] public partial bool MouseInside { get; private set; }
    [ObservableProperty] public partial string Rate { get; private set; } = "–";
    [ObservableProperty] public partial string BestRate { get; private set; } = "–";
    [ObservableProperty] public partial int WheelUp { get; private set; }
    [ObservableProperty] public partial int WheelDown { get; private set; }
    [ObservableProperty] public partial int Clicks { get; private set; }
    [ObservableProperty] public partial string Doubles { get; private set; } = NoClicks;
    [ObservableProperty] public partial bool Suspicious { get; private set; }
    private const string NoClicks = "Click slowly a few times with each button.";
    public void Mouse(MouseNews n)
    {
        MouseInside = n.Inside;
        foreach (var b in MouseButtons) (b.On, b.Tried) = (n.Held.Contains(b.Id), n.Tried.Contains(b.Id));
        (Rate, BestRate) = (n.Rate is { } r ? $"{r:0}" : "–", n.Best is { } m ? $"{m:0}" : "–");
        (WheelUp, WheelDown, Clicks, Suspicious) = (n.WheelUp, n.WheelDown, n.Clicks, n.Suspicious > 0);
        Doubles = n.Clicks == 0 ? NoClicks
            : n.Suspicious > 0 ? $"{(n.Suspicious == 1 ? "One click" : $"{n.Suspicious} clicks")} came less than {ClickWatch.TooFastMs} ms after letting go, the shortest after {n.ShortestMs:0} ms. Fingers are rarely that fast. If you clicked slowly, the switch is probably worn."
            : "No click followed another too fast to be yours.";
    }

    // ---------- controller ----------

    public IReadOnlyList<GearLight> PadButtons { get; } =
    [
        new("A", 0x1000), new("B", 0x2000), new("X", 0x4000), new("Y", 0x8000), new("LB", 0x100), new("RB", 0x200), new("View", 0x20), new("Menu", 0x10),
        new("Up", 1), new("Down", 2), new("Left", 4), new("Right", 8), new("Left stick", 0x40), new("Right stick", 0x80),
    ];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NoPad))] public partial bool HasPad { get; private set; }
    public bool NoPad => !HasPad;
    [ObservableProperty] public partial double LeftX { get; private set; }
    [ObservableProperty] public partial double LeftY { get; private set; }
    [ObservableProperty] public partial double RightX { get; private set; }
    [ObservableProperty] public partial double RightY { get; private set; }
    [ObservableProperty] public partial bool LeftIn { get; private set; }
    [ObservableProperty] public partial bool RightIn { get; private set; }
    [ObservableProperty] public partial double LeftTrigger { get; private set; }
    [ObservableProperty] public partial double RightTrigger { get; private set; }
    [ObservableProperty] public partial bool Measuring { get; private set; }
    [ObservableProperty] public partial string? LeftRest { get; private set; }
    [ObservableProperty] public partial string? RightRest { get; private set; }
    private DispatcherTimer? _timer;
    private int? _pad;
    private bool _looking;
    private long _shakeUntil;
    private List<PadState>? _samples;

    private void Follow()
    {
        if (_open && OnPad)
        {
            if (_timer is not null) return;
            _timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
            _timer.Tick += (_, _) => _ = Tick();
            _timer.Start();
            return;
        }
        _timer?.Stop();
        _timer = null;
        Still();
        (_pad, HasPad, _samples, Measuring) = (null, false, null, false);
    }
    private void Still() { if (_shakeUntil == 0) return; _shakeUntil = 0; if (_pad is { } p) Controller.Shake(p, 0, 0); }

    private async Task Tick()
    {
        // A controller also reaches windows in the back. A game in front keeps it for itself.
        if (System.Windows.Application.Current?.MainWindow is not { IsActive: true }) { Still(); return; }
        if (_pad is not { } pad)
        {
            if (_looking) return;
            _looking = true;
            var found = await Task.Run(Controller.Find);
            _looking = false;
            if (_timer is null) return;
            (_pad, HasPad) = (found, found is not null);
            // Looking for one that is not there takes a moment, so not at every step.
            _timer.Interval = TimeSpan.FromMilliseconds(found is null ? 1500 : 16);
            return;
        }
        if (Controller.Read(pad) is not { } s) { (_pad, HasPad, _samples, Measuring, _shakeUntil) = (null, false, null, false, 0); return; }
        if (_shakeUntil != 0 && Environment.TickCount64 >= _shakeUntil) Still();
        foreach (var b in PadButtons) { b.On = (s.Buttons & b.Id) != 0; b.Tried |= b.On; }
        (LeftX, LeftY, RightX, RightY) = (s.LeftX / 32768.0, s.LeftY / 32768.0, s.RightX / 32768.0, s.RightY / 32768.0);
        (LeftIn, RightIn, LeftTrigger, RightTrigger) = ((s.Buttons & 0x40) != 0, (s.Buttons & 0x80) != 0, s.LeftTrigger / 2.55, s.RightTrigger / 2.55);
        if (_samples is not { } l) return;
        l.Add(s);
        if (l.Count < 90) return;
        LeftRest = StickRest.Say(StickRest.Drift([.. l.Select(x => (x.LeftX, x.LeftY))]));
        RightRest = StickRest.Say(StickRest.Drift([.. l.Select(x => (x.RightX, x.RightY))]));
        (_samples, Measuring) = (null, false);
    }
    [RelayCommand] private void Drift() { if (_pad is null) return; (_samples, Measuring, LeftRest, RightRest) = ([], true, null, null); }
    [RelayCommand] private void ShakeStrong() => Shake(.8, 0);
    [RelayCommand] private void ShakeLight() => Shake(0, .8);
    private void Shake(double strong, double light)
    {
        if (_pad is not { } p) return;
        if (Controller.Shake(p, strong, light)) _shakeUntil = Environment.TickCount64 + 700; else S.Toasts.Show("The controller did not answer", null, ToastKind.Error);
    }
}

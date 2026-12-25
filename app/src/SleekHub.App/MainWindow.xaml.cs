using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SleekHub.App.Controls;
using SleekHub.App.ViewModels;
using SleekHub.Core.Input;

namespace SleekHub.App;

public partial class MainWindow : Window
{
    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint hwnd, int attr, in int value, int size);
    private IInputElement? _before;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            Set(33, 2); // Windows 11 rounded corners; ignored where unsupported
            ThemeChanged(((App)Application.Current).IsDark);
            FitScreen();
        };
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized && !_full ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 4) : default;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not ShellViewModel vm) return;
            vm.Narrow = Width < 1120;
            SizeChanged += (_, e) => vm.Narrow = e.NewSize.Width < 1120;
            Side.Width = vm.IsCollapsed ? 68 : 236;
            Labels(vm.IsCollapsed);
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.IsCollapsed) && _shown != vm.IsCollapsed) Slide(vm.IsCollapsed); if (e.PropertyName == nameof(vm.Big)) FullScreen(vm.Big is not null); };
            vm.Dialogs.PropertyChanged += (_, _) => DialogChanged(vm.Dialogs.Current is not null);
        };
    }

    /// <summary>Where a controller can go right now: an open dialog, or the page behind it.</summary>
    public FrameworkElement InputArea => DataContext is ShellViewModel { Dialogs.Current: not null } ? Layer : Body;

    private bool _full;
    private WindowState _stateBefore;
    private System.Windows.Shell.WindowChrome? _chrome;
    /// <summary>Covers the whole screen, taskbar included, and goes back to exactly the window there was.</summary>
    private void FullScreen(bool on)
    {
        if (on == _full) return;
        if (on) (_stateBefore, _chrome) = (WindowState, System.Windows.Shell.WindowChrome.GetWindowChrome(this));
        _full = on;
        WindowState = WindowState.Normal; // a maximised window keeps its size unless it passes through this
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, on ? null : _chrome);
        (WindowStyle, ResizeMode) = on ? (WindowStyle.None, ResizeMode.NoResize) : (WindowStyle.SingleBorderWindow, ResizeMode.CanResize);
        WindowState = on || _stateBefore == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        Root.Margin = default;
        if (!on && WindowState == WindowState.Maximized) Root.Margin = new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 4);
        Activate(); // changing the frame can cost a window its place in front
    }

    private void Set(int attr, int v) => DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, attr, v, 4);
    public void ThemeChanged(bool dark) => Set(20, dark ? 1 : 0);

    private void FitScreen()
    {
        var a = SystemParameters.WorkArea;
        if (Width > a.Width) Width = Math.Max(MinWidth, a.Width * 0.96);
        if (Height > a.Height) Height = Math.Max(MinHeight, a.Height * 0.96);
        // Centring was worked out from the original size, which would leave part of the window off a small screen.
        Left = Math.Max(a.Left, a.Left + (a.Width - Width) / 2);
        Top = Math.Max(a.Top, a.Top + (a.Height - Height) / 2);
    }

    private bool? _shown;
    private void Slide(bool collapsed)
    {
        _shown = collapsed;
        Labels(collapsed);
        var to = collapsed ? 68.0 : 236;
        if (Ui.ReduceMotion) { Side.BeginAnimation(WidthProperty, null); Side.Width = to; return; }
        Side.BeginAnimation(WidthProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(190)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }
    private void Labels(bool collapsed) => (CollapseBtn.Content, SearchBtn.Content) = collapsed ? (null, null) : ("Collapse", "Search");

    // Keyboard focus moves into a dialog when it opens and back to where it was when it closes.
    private void DialogChanged(bool open)
    {
        Body.IsEnabled = !open;
        if (open)
        {
            _before ??= Keyboard.FocusedElement;
            Dispatcher.InvokeAsync(() => { Layer.Focus(); Layer.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); }, DispatcherPriority.Input);
        }
        else { var b = _before; _before = null; Dispatcher.InvokeAsync(() => b?.Focus(), DispatcherPriority.Input); }
    }

    private static PadKey? Big(Key k) => k switch
    {
        Key.Left => PadKey.Left, Key.Right => PadKey.Right, Key.Up => PadKey.Up, Key.Down => PadKey.Down, Key.PageUp => PadKey.PageBack, Key.PageDown => PadKey.PageForward,
        Key.Enter or Key.Space => PadKey.Accept, Key.Escape or Key.Back => PadKey.Back, Key.D => PadKey.Details, Key.F => PadKey.Favorite, _ => null,
    };

    // Handled here rather than on the dialog, because focus can be lost when a dialog swaps its buttons.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is ShellViewModel { Dialogs.Current: { } d }) { d.CancelCommand.Execute(null); e.Handled = true; }
        else if (DataContext is ShellViewModel { Dialogs.Current: null, Big: { } big } && Keyboard.Modifiers == ModifierKeys.None && Big(e.Key) is { } k) { big.Pad = false; big.Press(k); e.Handled = true; }
        // The page behind the full-screen view still has the focus. It must not move, press or type anything there.
        else if (DataContext is ShellViewModel { Dialogs.Current: null, Big: not null } && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 && e.Key is Key.Tab or Key.Space or Key.Back or Key.Delete or (>= Key.D0 and <= Key.Z) or (>= Key.NumPad0 and <= Key.Divide)) e.Handled = true;
        base.OnPreviewKeyDown(e);
    }

    private void OnMinimize(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object s, RoutedEventArgs e) => Close();
    protected override void OnMouseDown(MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.XButton1 && DataContext is ShellViewModel vm) vm.GoBack(); base.OnMouseDown(e); }
}

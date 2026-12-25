using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SleekHub.App.Services;

namespace SleekHub.App.Controls;

/// <summary>Click it and press a shortcut. Backspace turns the shortcut off.</summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(nameof(Keys), typeof(string), typeof(HotkeyBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (o, _) => ((HotkeyBox)o).ShowKeys()));
    public string? Keys { get => (string?)GetValue(KeysProperty); set => SetValue(KeysProperty, value); }

    public HotkeyBox()
    {
        SetResourceReference(StyleProperty, typeof(TextBox));
        IsReadOnly = true;
        ShowKeys();
    }

    private void ShowKeys() => Text = IsKeyboardFocused ? "Press the keys" : string.IsNullOrEmpty(Keys) ? "Off" : Keys;
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); ShowKeys(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); ShowKeys(); }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var k = e.Key == Key.System ? e.SystemKey : e.Key;
        var m = Keyboard.Modifiers;
        if (k == Key.Tab || k == Key.F4 && m == ModifierKeys.Alt) return;
        e.Handled = true;
        if (k is Key.Back or Key.Delete) { Keys = null; Leave(); return; }
        if (k == Key.Escape) { Leave(); return; }
        if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (!Hotkeys.Allowed(k, m)) { Text = "Use two of Ctrl, Alt, Shift"; return; }
        Keys = Hotkeys.Text(k, m);
        Leave();
    }
    private void Leave() => MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
}

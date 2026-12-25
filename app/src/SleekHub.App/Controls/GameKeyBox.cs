using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SleekHub.Core.Minecraft;

namespace SleekHub.App.Controls;

/// <summary>Click it and press one key or mouse button. Holds the name Minecraft gives that key.</summary>
public sealed class GameKeyBox : TextBox
{
    public static readonly DependencyProperty CodeProperty = DependencyProperty.Register(nameof(Code), typeof(string), typeof(GameKeyBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (o, _) => ((GameKeyBox)o).Update()));
    public string? Code { get => (string?)GetValue(CodeProperty); set => SetValue(CodeProperty, value); }

    public GameKeyBox() { SetResourceReference(StyleProperty, typeof(TextBox)); IsReadOnly = true; ContextMenu = null; Update(); }
    private void Update() => Text = Code is null ? IsKeyboardFocused ? "Press a key" : "Click here and press a key" : GameKeys.Pretty(Code);
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); Update(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); Update(); }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var k = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        // These keep their meaning in the window: next field, close.
        if (k is Key.Tab or Key.Escape || k == Key.F4 && Keyboard.Modifiers == ModifierKeys.Alt) return;
        e.Handled = true;
        if (KeyName(k) is { } n) Code = "key.keyboard." + n; else Text = "Minecraft cannot use that key";
    }
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (!IsKeyboardFocused) { base.OnPreviewMouseDown(e); return; }
        // The left button only puts the cursor here; it is hardly ever meant as the key.
        var b = e.ChangedButton switch { MouseButton.Right => "right", MouseButton.Middle => "middle", MouseButton.XButton1 => "4", MouseButton.XButton2 => "5", _ => null };
        if (b is null) { base.OnPreviewMouseDown(e); return; }
        Code = "key.mouse." + b;
        e.Handled = true;
    }

    // Minecraft names keys after the American layout, by where they are. Windows gives these numbers to the same places on most layouts.
    internal static string? KeyName(Key k) => k switch
    {
        >= Key.A and <= Key.Z => k.ToString().ToLowerInvariant(),
        >= Key.D0 and <= Key.D9 => k.ToString()[1..],
        >= Key.F1 and <= Key.F12 => k.ToString().ToLowerInvariant(),
        >= Key.NumPad0 and <= Key.NumPad9 => "keypad." + k.ToString()[6..],
        Key.Space => "space", Key.Enter => "enter", Key.Back => "backspace", Key.Insert => "insert", Key.Delete => "delete", Key.Home => "home", Key.End => "end", Key.PageUp => "page.up", Key.PageDown => "page.down",
        Key.Up => "up", Key.Down => "down", Key.Left => "left", Key.Right => "right", Key.CapsLock => "caps.lock", Key.LeftShift => "left.shift", Key.RightShift => "right.shift", Key.LeftCtrl => "left.control", Key.RightCtrl => "right.control",
        Key.LeftAlt => "left.alt", Key.RightAlt => "right.alt", Key.Add => "keypad.add", Key.Subtract => "keypad.subtract", Key.Multiply => "keypad.multiply", Key.Divide => "keypad.divide", Key.Decimal => "keypad.decimal",
        Key.OemMinus => "minus", Key.OemPlus => "equal", Key.OemComma => "comma", Key.OemPeriod => "period", Key.Oem1 => "semicolon", Key.Oem2 => "slash", Key.Oem3 => "grave.accent", Key.Oem4 => "left.bracket", Key.Oem5 => "backslash", Key.Oem6 => "right.bracket", Key.Oem7 => "apostrophe",
        _ => null,
    };
}

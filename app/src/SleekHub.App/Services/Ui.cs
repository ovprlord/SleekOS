using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SleekHub.App.Services;

public abstract partial class DialogBase : ObservableObject
{
    private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<bool> Result => _done.Task;
    public abstract string Title { get; }
    public virtual double Width => 520;
    /// <summary>False while work is under way that must not be interrupted.</summary>
    public virtual bool CanDismiss => true;
    [RelayCommand] protected void Cancel() { if (CanDismiss) _done.TrySetResult(false); }
    protected void Finish(bool ok) => _done.TrySetResult(ok);
}

public sealed partial class ConfirmDialog(string title, string message, string confirm, bool danger = false, IReadOnlyList<string>? items = null, string? note = null, string cancel = "Cancel") : DialogBase
{
    public override string Title => title;
    public string Message => message;
    public string ConfirmText => confirm;
    public string CancelText => cancel;
    public bool Danger => danger;
    public IReadOnlyList<string> Items => items ?? [];
    public string? Note => note;
    [RelayCommand] private void Confirm() => Finish(true);
}

/// <summary>Dialogs appear inside the window, one at a time; a second one waits for the first.</summary>
public sealed partial class DialogService : ObservableObject
{
    private readonly SemaphoreSlim _one = new(1, 1);
    [ObservableProperty] public partial DialogBase? Current { get; private set; }

    public async Task<bool> ShowAsync(DialogBase d)
    {
        await _one.WaitAsync();
        try { Current = d; return await d.Result; }
        finally { Current = null; _one.Release(); }
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirm, bool danger = false, IReadOnlyList<string>? items = null, string? note = null) => ShowAsync(new ConfirmDialog(title, message, confirm, danger, items, note));
}

public enum ToastKind { Info, Success, Error }
public sealed partial class Toast(string title, string? text, ToastKind kind, Action<Toast> close, string? actionText, Action? action) : ObservableObject
{
    public string Title => title;
    public string? Text => text;
    public ToastKind Kind => kind;
    public string? ActionText => actionText;
    public string Icon => kind switch { ToastKind.Success => "circle-check", ToastKind.Error => "triangle-alert", _ => "info" };
    [RelayCommand] private void Close() => close(this);
    [RelayCommand] private void Act() { close(this); action?.Invoke(); }
}

public sealed class ToastService
{
    public ObservableCollection<Toast> Items { get; } = [];

    public void Show(string title, string? text = null, ToastKind kind = ToastKind.Info, string? actionText = null, Action? action = null)
    {
        Application.Current?.Dispatcher.InvokeAsync(async () =>
        {
            var t = new Toast(title, text, kind, x => Items.Remove(x), actionText, action);
            Items.Add(t);
            while (Items.Count > 3) Items.RemoveAt(0);
            // Errors stay long enough to be read.
            await Task.Delay(kind == ToastKind.Error ? 9000 : 5000);
            Items.Remove(t);
        });
    }

    public void Error(string title, Exception e) => Show(title, e.Message is [var first, ..] ? char.ToUpper(first) + e.Message[1..] : null, ToastKind.Error);
}

/// <summary>Notification-area icon through the native API; pulling in Windows Forms for this would cost several megabytes of memory.</summary>
public sealed partial class TrayIcon : IDisposable
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size; public nint Hwnd; public uint Id, Flags, Callback; public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid Guid; public nint BalloonIcon;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShellNotifyIcon(uint msg, ref NotifyIconData d);
    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint ExtractIcon(nint inst, string file, uint index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint h);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessage(string s);

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint h);
    public static void BringForward(nint h) => SetForegroundWindow(h);

    private const int Message = 0x8001;
    private readonly HwndSource _src;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private NotifyIconData _d;
    public event Action? Clicked;
    public event Action? MenuRequested;

    public TrayIcon(string tip)
    {
        _src = new HwndSource(new HwndSourceParameters("SleekHub tray") { Width = 0, Height = 0, WindowStyle = 0 });
        _src.AddHook(Hook);
        _d = new NotifyIconData { Size = Marshal.SizeOf<NotifyIconData>(), Hwnd = _src.Handle, Id = 1, Flags = 7, Callback = Message, Icon = ExtractIcon(0, Environment.ProcessPath!, 0), Tip = tip, Info = "", InfoTitle = "" };
        ShellNotifyIcon(0, ref _d);
    }

    public void Notify(string title, string text)
    {
        _d.Flags = 7 | 0x10;
        (_d.InfoTitle, _d.Info) = (title.Length > 60 ? title[..60] : title, text.Length > 250 ? text[..250] : text);
        ShellNotifyIcon(1, ref _d);
        _d.Flags = 7;
    }

    private nint Hook(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == Message)
        {
            if ((int)l == 0x0202) Clicked?.Invoke(); // left button up
            else if ((int)l == 0x0205) MenuRequested?.Invoke(); // right button up
            handled = true;
        }
        else if (msg == _taskbarCreated) ShellNotifyIcon(0, ref _d); // Explorer restarted
        return 0;
    }

    public void Dispose()
    {
        ShellNotifyIcon(2, ref _d);
        if (_d.Icon != 0) DestroyIcon(_d.Icon);
        _src.Dispose();
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SleekHub.Core.Games;

namespace SleekHub.Platform;

public sealed class LaunchException(string message, Exception? inner = null) : Exception(message, inner);

public static class GameLauncher
{
    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] private class ApplicationActivationManager;
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId, [MarshalAs(UnmanagedType.LPWStr)] string? args, int options, out uint pid);
    }

    private static readonly HashSet<string> Schemes = new(StringComparer.OrdinalIgnoreCase)
        { "steam", "com.epicgames.launcher", "uplay", "amazon-games", "itch", "roblox", "curseforge", "modrinth", "minecraft", "goggalaxy", "ms-windows-store", "ms-settings" };

    /// <summary>Checks everything that can be checked up front, so failures read as plain sentences rather than error codes.</summary>
    public static void Launch(LaunchSpec s)
    {
        switch (s.Kind)
        {
            case LaunchKind.Executable: StartExe(s); break;
            case LaunchKind.Uri: OpenUri(s.Target); break;
            case LaunchKind.PackagedApp:
            {
                var mgr = (IApplicationActivationManager)new ApplicationActivationManager();
                var hr = mgr.ActivateApplication(s.Target, null, 0, out _);
                if (hr < 0) throw new LaunchException("Windows could not start this app. It may have been uninstalled or need an update from the Microsoft Store.", Marshal.GetExceptionForHR(hr));
                break;
            }
        }
    }

    private static void StartExe(LaunchSpec s)
    {
        if (!File.Exists(s.Target)) throw new LaunchException($"The game's file is missing: {s.Target}. It may have been moved or uninstalled.");
        if (!s.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new LaunchException("Only .exe files can be launched.");
        var psi = new ProcessStartInfo(s.Target) { UseShellExecute = true, WorkingDirectory = Directory.Exists(s.WorkingDirectory) ? s.WorkingDirectory : Path.GetDirectoryName(s.Target)! };
        foreach (var a in s.Args) psi.ArgumentList.Add(a);
        Start(psi);
    }

    public static void OpenUri(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) throw new LaunchException("The launch link is not valid.");
        if (u.Scheme is not ("https" or "http") && !Schemes.Contains(u.Scheme)) throw new LaunchException($"SleekHub does not open {u.Scheme}: links.");
        if (u.Scheme is not ("https" or "http" or "ms-settings" or "ms-windows-store"))
        {
            using var k = Registry.ClassesRoot.OpenSubKey(u.Scheme);
            if (k is null) throw new LaunchException("The launcher this game belongs to is not installed, or needs to be opened once to finish setting up.");
        }
        Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }

    private static void Start(ProcessStartInfo psi)
    {
        try { using var _ = Process.Start(psi); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { throw new LaunchException("Launch cancelled at the administrator prompt.", e); }
        catch (Win32Exception e) { throw new LaunchException("Windows could not start it: " + e.Message, e); }
    }
}

public static partial class Shell
{
    public static void OpenFolder(string dir)
    {
        if (!Directory.Exists(dir)) throw new LaunchException("That folder no longer exists.");
        using var _ = Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(long size, int flags, out nint bitmap); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, nint bind, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);
    [LibraryImport("gdi32.dll", EntryPoint = "DeleteObject")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint h);
    public static void FreeThumbnail(nint h) => DeleteObject(h);

    /// <returns>A bitmap handle for <see cref="FreeThumbnail"/>, or 0 when Windows has no picture of this file.</returns>
    public static nint Thumbnail(string file, int size)
    {
        if (SHCreateItemFromParsingName(file, 0, typeof(IShellItemImageFactory).GUID, out var f) != 0 || f is null) return 0;
        try { return f.GetImage((long)(size * 9 / 16) << 32 | (uint)size, 1 | 8 /* bigger is fine, no icon in its place */, out var h) == 0 ? h : 0; }
        finally { Marshal.ReleaseComObject(f); }
    }

    /// <summary>Opens a video in the user's own player.</summary>
    public static void OpenVideo(string file)
    {
        if (!File.Exists(file)) throw new LaunchException("That file no longer exists.");
        if (Path.GetExtension(file).ToLowerInvariant() is not (".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" or ".wmv" or ".m4v")) throw new LaunchException("That is not a video.");
        using var _ = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    public static void OpenRecycleBin() { using var _ = Process.Start(new ProcessStartInfo("shell:RecycleBinFolder") { UseShellExecute = true }); }

    /// <summary>Opens a picture in the user's own viewer.</summary>
    public static void OpenPicture(string file)
    {
        if (!File.Exists(file)) throw new LaunchException("That file no longer exists.");
        if (Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg")) throw new LaunchException("That is not a picture.");
        using var _ = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    public static void ShowInExplorer(string file)
    {
        if (!File.Exists(file)) throw new LaunchException("That file no longer exists.");
        // explorer.exe parses its own command line and needs the path quoted after the comma.
        using var _ = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{file}\"") { UseShellExecute = false });
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)] private struct RecycleInfo { public uint Size; public long Bytes; public long Count; }
    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHQueryRecycleBin(string? root, ref RecycleInfo i);
    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHEmptyRecycleBin(nint hwnd, string? root, uint flags);

    public static (long Bytes, long Count)? RecycleBin()
    {
        var i = new RecycleInfo { Size = (uint)Marshal.SizeOf<RecycleInfo>() };
        return SHQueryRecycleBin(null, ref i) == 0 ? (i.Bytes, i.Count) : null;
    }

    public static void EmptyRecycleBin()
    {
        var hr = SHEmptyRecycleBin(0, null, 7 /* no confirm, no progress, no sound: SleekHub asks first */);
        if (hr != 0 && hr != unchecked((int)0x8000FFFF) /* already empty */) throw new Win32Exception(hr);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOp { public nint Hwnd; public uint Func; public string From; public string? To; public ushort Flags; [MarshalAs(UnmanagedType.Bool)] public bool Aborted; public nint Map; public string? Title; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref FileOp op);

    /// <summary>Always the Recycle Bin, never a permanent delete. Windows asks if the file is too big for the bin.</summary>
    public static void MoveToRecycleBin(string file)
    {
        var op = new FileOp { Func = 3 /* DELETE */, From = file + "\0\0", Flags = 0x40 | 0x10 | 0x4000 /* ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING */ };
        var r = SHFileOperation(ref op);
        if (op.Aborted) throw new OperationCanceledException("Cancelled.");
        if (r != 0 || File.Exists(file) || Directory.Exists(file)) throw new IOException("Windows could not move this to the Recycle Bin. It may be open in another program.");
    }
}

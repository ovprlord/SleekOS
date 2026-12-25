using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace SleekHub.Platform;

public static class ShellLink
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class CShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, nint fd, uint flags);
        void GetIDList(out nint pidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
    }

    /// <summary>Reads where a .lnk points without resolving or modifying it.</summary>
    public static (string Target, string Arguments, string WorkingDirectory)? Read(string lnk)
    {
        object? o = null;
        try
        {
            o = new CShellLink();
            ((IPersistFile)o).Load(lnk, 0);
            var l = (IShellLinkW)o;
            StringBuilder t = new(1024), a = new(2048), w = new(1024);
            l.GetPath(t, t.Capacity, 0, 4 /* RAWPATH */);
            l.GetArguments(a, a.Capacity);
            l.GetWorkingDirectory(w, w.Capacity);
            return t.Length == 0 ? null : (Environment.ExpandEnvironmentVariables(t.ToString()), a.ToString(), Environment.ExpandEnvironmentVariables(w.ToString()));
        }
        catch (Exception e) when (e is COMException or IOException or InvalidCastException or UnauthorizedAccessException) { return null; }
        finally { if (o is not null) Marshal.FinalReleaseComObject(o); }
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using SleekHub.Core.Changes;

namespace SleekHub.Platform;

/// <summary>
/// The place for saved all-users shortcuts. Everyone may create things in ProgramData, so the folder gets its own rule: administrators and
/// Windows write, everybody else only reads. Otherwise another program could swap a saved shortcut before it is put back.
/// </summary>
internal static partial class AdminFolder
{
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null), Windows = new(WellKnownSidType.LocalSystemSid, null),
        Everyone = new(WellKnownSidType.BuiltinUsersSid, null), Installer = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    public static DirectorySecurity Rules()
    {
        var s = new DirectorySecurity();
        s.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var who in new[] { Admins, Windows }) s.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        s.AddAccessRule(new FileSystemAccessRule(Everyone, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
        s.SetOwner(Admins);
        return s;
    }

    /// <summary>Makes the folder and the one above it, or takes them over when they are already there.</summary>
    public static void Prepare(string folder)
    {
        foreach (var d in new[] { Path.GetDirectoryName(folder)!, folder })
        {
            if (!Directory.Exists(d)) new DirectoryInfo(d).Create(Rules());
            // By handle and without following a link, so a folder swapped for a link cannot send the new rule somewhere else.
            using var h = CreateFile(d, 0x000E0080 /* read and write the rules and owner, read attributes */, 3, 0, 3, 0x02200000 /* a folder, do not follow */, 0);
            if (h.IsInvalid) throw new Win32Exception();
            if (!SetKernelObjectSecurity(h, 0x80000005 /* owner, rules, nothing inherited */, Rules().GetSecurityDescriptorBinaryForm())) throw new Win32Exception();
            if ((File.GetAttributes(h) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory) throw new SafetyException($"{d} is not an ordinary folder, so SleekHub does not use it.");
        }
    }

    /// <summary>True when only an administrator can have put the file there.</summary>
    public static bool Trusted(string file)
    {
        var f = new FileInfo(file);
        return (f.Attributes & FileAttributes.ReparsePoint) == 0 && f.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier o && (o == Admins || o == Windows || o == Installer);
    }

    public static void TakeOver(string file)
    {
        if (Trusted(file)) return;
        var s = new FileSecurity();
        s.SetOwner(Admins);
        new FileInfo(file).SetAccessControl(s);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint how, uint flags, nint template);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKernelObjectSecurity(SafeFileHandle h, uint what, byte[] descriptor);
}

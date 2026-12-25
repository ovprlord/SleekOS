using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using SleekHub.Core.Changes;
using SleekHub.Platform;
using Xunit;

namespace SleekHub.Windows.Tests;

public class ShortcutTests
{
    /// <summary>Needs administrator rights, like the helper it tests. Works in a folder of its own.</summary>
    [Fact]
    public void All_users_shortcuts_are_kept_where_only_administrators_write()
    {
        if (Environment.GetEnvironmentVariable("SLEEKHUB_CHANGE_MACHINE") != "1" || !SystemOps.IsElevated) return;
        var root = Path.Combine(Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
        try
        {
            string D(params string[] p) => Directory.CreateDirectory(Path.Combine([root, .. p])).FullName;
            var c = new SafetyContext(D("u"), Path.Combine(root, "SleekHub", "StartupBackup"), D("us"), D("cs"));
            D("SleekHub"); // made by someone else first
            var from = Path.Combine(c.CommonStartup, "a.lnk");
            WorkResult Run(WorkKind k, string to) => Executor.Run(new WorkItem(1, k, new StartupShortcutOp(from, to, true), "{}"), c, null);

            File.WriteAllText(from, "one");
            var first = StartupShortcutOp.FreeBackup(c.MachineBackup, "a.lnk");
            Assert.Null(Run(WorkKind.Apply, first).Error);
            foreach (var d in new[] { Path.GetDirectoryName(c.MachineBackup)!, c.MachineBackup })
            {
                var a = new DirectoryInfo(d).GetAccessControl();
                Assert.True(a.AreAccessRulesProtected);
                Assert.True(a.GetOwner(typeof(SecurityIdentifier))!.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));
                var users = a.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Where(r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null))).ToList();
                Assert.All(users, r => Assert.Equal((FileSystemRights)0, r.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles)));
                Assert.Equal(3, a.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count);
            }

            File.WriteAllText(from, "two");
            Assert.False(Run(WorkKind.Apply, first).Ok); // never over the first copy
            var second = StartupShortcutOp.FreeBackup(c.MachineBackup, "a.lnk");
            Assert.Null(Run(WorkKind.Apply, second).Error);
            Assert.Null(Run(WorkKind.Undo, first).Error);
            Assert.Equal("one", File.ReadAllText(from));
            Assert.False(Run(WorkKind.Undo, second).Ok); // nor over a shortcut that is there now
            Assert.Equal("two", File.ReadAllText(second));

            File.Delete(from);
            var s = new FileSecurity();
            s.SetOwner(WindowsIdentity.GetCurrent().User!);
            new FileInfo(second).SetAccessControl(s);
            Assert.Contains("Another program", Run(WorkKind.Undo, second).Error);
            Assert.False(File.Exists(from));
        }
        finally { Directory.Delete(root, true); }
    }
}

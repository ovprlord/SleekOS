using System.Diagnostics;
using System.IO;
using SleekHub.Core;
using Xunit;

namespace SleekHub.Windows.Tests;

public class UpdateTests
{
    [Fact]
    public void A_running_program_can_be_swapped_and_the_old_one_goes_once_it_has_closed()
    {
        var dir = Directory.CreateTempSubdirectory("sleekhub-").FullName;
        try
        {
            string ping = Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe = Path.Combine(dir, "app.exe"), fresh = Path.Combine(dir, "app.exe.0123abcd.new");
            File.Copy(ping, exe);
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), fresh);
            var size = new FileInfo(fresh).Length;
            using var p = Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
            Thread.Sleep(500);
            SelfUpdate.Swap(exe, fresh);
            Assert.False(p.HasExited);
            Assert.Equal(size, new FileInfo(exe).Length);
            SelfUpdate.Tidy(exe); // still running: stays, without an error
            Assert.True(File.Exists(SelfUpdate.Before(exe)));
            p.Kill();
            p.WaitForExit();
            for (var i = 0; i < 20 && File.Exists(SelfUpdate.Before(exe)); i++) { SelfUpdate.Tidy(exe); Thread.Sleep(100); }
            Assert.Equal([exe], Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}

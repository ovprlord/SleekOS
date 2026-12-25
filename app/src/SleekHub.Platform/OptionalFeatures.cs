using System.Diagnostics;
using System.Management;
using SleekHub.Core.Changes;

namespace SleekHub.Platform;

public static class OptionalFeatures
{
    public enum State { Unknown = 0, Enabled = 1, Disabled = 2, Absent = 3 }

    /// <summary>WMI lists features without administrator rights, unlike DISM.</summary>
    public static IReadOnlyDictionary<string, State> Read()
    {
        var d = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);
        using var s = new ManagementObjectSearcher("SELECT Name, InstallState FROM Win32_OptionalFeature");
        foreach (var o in s.Get())
            using (o)
                if (o["Name"] is string n && SafetyPolicy.OptionalFeatures.ContainsKey(n)) d[n] = (State)Convert.ToInt32(o["InstallState"]);
        return d;
    }

    /// <returns>True when Windows needs a restart to finish.</returns>
    public static bool Set(string feature, bool enable)
    {
        if (!SafetyPolicy.OptionalFeatures.ContainsKey(feature)) throw new SafetyException($"{feature} is not on the list of optional features.");
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "dism.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        psi.ArgumentList.Add("/Online");
        psi.ArgumentList.Add(enable ? "/Enable-Feature" : "/Disable-Feature");
        psi.ArgumentList.Add("/FeatureName:" + feature);
        if (enable) psi.ArgumentList.Add("/All");
        psi.ArgumentList.Add("/NoRestart");
        psi.ArgumentList.Add("/English");
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode is 0 or 3010) return p.ExitCode == 3010;
        var why = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("Error:") && output.IndexOf("Error:", StringComparison.Ordinal) is >= 0 and var i && output.IndexOf(l, StringComparison.Ordinal) > i);
        throw new InvalidOperationException($"Windows reported error {p.ExitCode:X} for this feature. {why}".Trim());
    }
}

using System.Security;
using Microsoft.Win32;
using SleekHub.Core;
using SleekHub.Core.Changes;

namespace SleekHub.Platform;

public sealed class RegistryReader : IRegistryReader
{
    public string? GetString(RegRoot root, string path, string name) => Read(root, path, k => k.GetValue(name)?.ToString());
    public IReadOnlyList<string> SubKeys(RegRoot root, string path) => Read(root, path, k => k.GetSubKeyNames()) ?? [];
    public IReadOnlyList<string> ValueNames(RegRoot root, string path) => Read(root, path, k => k.GetValueNames()) ?? [];

    private static T? Read<T>(RegRoot root, string path, Func<RegistryKey, T?> f) where T : class
    {
        try
        {
            using var k = (root == RegRoot.CurrentUser ? Registry.CurrentUser : Registry.LocalMachine).OpenSubKey(path);
            return k is null ? null : f(k);
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }
}

/// <summary>Reads and writes the few registry values allowed by <see cref="SafetyPolicy"/>. Callers validate first.</summary>
internal static class RegistryValues
{
    /// <param name="userSid">
    /// Set when running elevated: approving the prompt with a different admin account would otherwise make HKCU point at that account.
    /// </param>
    private static RegistryKey Root(RegRoot root, string? userSid) =>
        root == RegRoot.LocalMachine ? Registry.LocalMachine
        : userSid is null ? Registry.CurrentUser
        : Registry.Users.OpenSubKey(userSid, writable: true) ?? throw new InvalidOperationException("The signed-in user's settings are not loaded.");

    public static RegData Read(RegRoot root, string key, string name, string? userSid = null)
    {
        using var k = Root(root, userSid).OpenSubKey(key);
        var v = k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (k is null || v is null) return RegData.Missing;
        return k.GetValueKind(name) switch
        {
            RegistryValueKind.String => new RegData(true, RegKind.String, (string)v),
            RegistryValueKind.ExpandString => new RegData(true, RegKind.ExpandString, (string)v),
            RegistryValueKind.DWord => new RegData(true, RegKind.DWord, Number: (int)v),
            RegistryValueKind.MultiString => new RegData(true, RegKind.MultiString, Items: (string[])v),
            var other => throw new NotSupportedException($"This value is stored as {other}, which SleekHub cannot back up, so it was left unchanged."),
        };
    }

    public static void Write(RegRoot root, string key, string name, RegData d, string? userSid = null)
    {
        if (!d.Exists)
        {
            using var k = Root(root, userSid).OpenSubKey(key, writable: true);
            k?.DeleteValue(name, throwOnMissingValue: false);
            return;
        }
        using var w = Root(root, userSid).CreateSubKey(key, writable: true) ?? throw new IOException("The registry key could not be opened.");
        switch (d.Kind)
        {
            case RegKind.String: w.SetValue(name, d.Text ?? "", RegistryValueKind.String); break;
            case RegKind.ExpandString: w.SetValue(name, d.Text ?? "", RegistryValueKind.ExpandString); break;
            case RegKind.DWord: w.SetValue(name, unchecked((int)d.Number), RegistryValueKind.DWord); break;
            case RegKind.MultiString: w.SetValue(name, d.Items ?? [], RegistryValueKind.MultiString); break;
        }
    }
}

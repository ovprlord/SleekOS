using SleekHub.Core;
using SleekHub.Core.Changes;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace SleekHub.Platform;

public sealed record StoreApp(string Name, string FullName, string FamilyName, string DisplayName, string? Publisher, string? InstallDir, string? LogoPath, bool IsSystem);

/// <summary>Installed Store packages through the documented PackageManager API, for the current user only.</summary>
public sealed class StoreApps(IAppLog log)
{
    public IReadOnlyList<StoreApp> List()
    {
        var list = new List<StoreApp>();
        foreach (var p in new PackageManager().FindPackagesForUserWithPackageTypes("", PackageTypes.Main))
        {
            try
            {
                if (p.IsFramework || p.IsResourcePackage || p.IsStub) continue;
                list.Add(new StoreApp(p.Id.Name, p.Id.FullName, p.Id.FamilyName, Safe(() => p.DisplayName) is { Length: > 0 } d ? d : p.Id.Name, Safe(() => p.PublisherDisplayName),
                    Safe(() => p.InstalledPath), Safe(() => p.Logo?.IsFile == true ? p.Logo.LocalPath : null), p.SignatureKind == PackageSignatureKind.System));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { log.Error("Skipping unreadable package", e); }
        }
        return list;
    }

    private static string? Safe(Func<string?> f) { try { return f(); } catch (Exception e) when (e is not OutOfMemoryException) { return null; } }

    /// <summary>The id used to start a packaged app ("Family!App"), or null when it is not installed.</summary>
    public string? AppId(string packageName)
    {
        try
        {
            foreach (var p in new PackageManager().FindPackagesForUserWithPackageTypes("", PackageTypes.Main))
                if (p.Id.Name.Equals(packageName, StringComparison.OrdinalIgnoreCase))
                    return p.GetAppListEntries().FirstOrDefault()?.AppUserModelId;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { log.Error($"Looking up {packageName}", e); }
        return null;
    }

    public static bool IsInstalled(string fullName) => new PackageManager().FindPackageForUser("", fullName) is not null;

    public static async Task RemoveAsync(RemoveAppOp op)
    {
        // Resolve by the exact full name so nothing but the package the user saw can be removed.
        var p = new PackageManager().FindPackageForUser("", op.PackageFullName) ?? throw new InvalidOperationException("The app is no longer installed.");
        if (p.Id.Name != op.PackageName || p.Id.FamilyName != op.PackageFamilyName) throw new SafetyException("The installed package does not match the request.");
        if (p.SignatureKind == PackageSignatureKind.System || p.IsFramework) throw new SafetyException("This package is part of Windows.");
        var r = await new PackageManager().RemovePackageAsync(op.PackageFullName);
        if (r.ExtendedErrorCode is { } e) throw new InvalidOperationException(string.IsNullOrWhiteSpace(r.ErrorText) ? e.Message : r.ErrorText, e);
    }

    /// <summary>Puts an app back if Windows still has its files. Returns false when it must come from the Store instead.</summary>
    public static async Task<bool> TryReinstallAsync(string family)
    {
        try
        {
            var r = await new PackageManager().RegisterPackageByFamilyNameAsync(family, null, DeploymentOptions.None, null, null);
            return r.ExtendedErrorCode is null;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }
}

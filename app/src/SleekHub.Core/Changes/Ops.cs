using System.Text.Json.Serialization;

namespace SleekHub.Core.Changes;

public enum RiskLevel { Low, Moderate, High }
public enum RegKind { String, ExpandString, DWord, MultiString }

/// <summary>A registry value as it was, or as it should be. <c>Exists=false</c> means "no such value".</summary>
public sealed record RegData(bool Exists, RegKind Kind = RegKind.String, string? Text = null, long Number = 0, string[]? Items = null)
{
    public static readonly RegData Missing = new(false);
    public static RegData Dword(long v) => new(true, RegKind.DWord, Number: v);
    public bool Same(RegData o) => Exists == o.Exists && (!Exists || (Kind == o.Kind && Text == o.Text && Number == o.Number &&
        (Items ?? []).SequenceEqual(o.Items ?? [], StringComparer.Ordinal)));
}

/// <summary>
/// The complete list of system changes SleekHub can make. Each one is data, not a command line, so it can be shown to the user,
/// validated (twice: here and again in the elevated helper), stored, verified and reversed.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$op")]
[JsonDerivedType(typeof(RegistryValueOp), "reg")]
[JsonDerivedType(typeof(RegistryListOp), "reglist")]
[JsonDerivedType(typeof(ServiceStartOp), "service")]
[JsonDerivedType(typeof(PowerSchemeOp), "power")]
[JsonDerivedType(typeof(OptionalFeatureOp), "feature")]
[JsonDerivedType(typeof(StartupShortcutOp), "shortcut")]
[JsonDerivedType(typeof(RemoveAppOp), "app")]
public abstract record ChangeOp
{
    [JsonIgnore] public abstract bool RequiresAdmin { get; }
    /// <summary>True only when the captured "before" state is enough to put things back.</summary>
    [JsonIgnore] public virtual bool Reversible => true;
    /// <summary>Plain statement of exactly what will be written, shown in the confirmation screen.</summary>
    [JsonIgnore] public abstract string Technical { get; }
}

public sealed record RegistryValueOp(RegRoot Root, string Key, string Name, RegData New) : ChangeOp
{
    // HKCU\Software\Policies is only writable by administrators even though it belongs to the user.
    public override bool RequiresAdmin => Root == RegRoot.LocalMachine || Key.StartsWith(@"Software\Policies\", StringComparison.OrdinalIgnoreCase);
    public override string Technical =>
        $@"{(Root == RegRoot.LocalMachine ? "HKLM" : "HKCU")}\{Key}\{Name} " + (New.Exists ? $"= {(New.Kind == RegKind.DWord ? New.Number : New.Text)}" : "(value removed)");
}

/// <summary>Adds one entry to a multi-string policy value, leaving other entries alone. Undo removes just that entry.</summary>
public sealed record RegistryListOp(RegRoot Root, string Key, string Name, string Item) : ChangeOp
{
    public override bool RequiresAdmin => true;
    public override string Technical => $@"{(Root == RegRoot.LocalMachine ? "HKLM" : "HKCU")}\{Key}\{Name}: add ""{Item}""";
}

public enum ServiceStart { Automatic = 2, Manual = 3, Disabled = 4 }

public sealed record ServiceStartOp(string Service, ServiceStart Start) : ChangeOp
{
    public override bool RequiresAdmin => true;
    public override string Technical => $"Service {Service}: startup type = {Start}";
}

public sealed record PowerSchemeOp(Guid Scheme, string SchemeName) : ChangeOp
{
    public override bool RequiresAdmin => false;
    public override string Technical => $"Active power plan = {SchemeName}";
}

public sealed record OptionalFeatureOp(string Feature) : ChangeOp
{
    public override bool RequiresAdmin => true;
    public override string Technical => $"dism.exe /Online /Disable-Feature /FeatureName:{Feature} /NoRestart";
}

/// <summary>Moves a Startup-folder shortcut into SleekHub's own folder. Undo moves it back.</summary>
public sealed record StartupShortcutOp(string Source, string Backup, bool AllUsers) : ChangeOp
{
    public override bool RequiresAdmin => AllUsers;
    /// <summary>A name that is still free, so a second shortcut with the same name does not replace the first saved copy.</summary>
    public static string FreeBackup(string folder, string fileName)
    {
        var p = Path.Combine(folder, fileName);
        for (var n = 2; File.Exists(p); n++) p = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fileName)} ({n}){Path.GetExtension(fileName)}");
        return p;
    }
    public override string Technical => $"Move {Source} to {Backup}";
}

public sealed record RemoveAppOp(string PackageFullName, string PackageFamilyName, string PackageName) : ChangeOp
{
    public override bool RequiresAdmin => false;
    // The app can be installed again, but its local data is gone. That is not an undo, so it is not presented as one.
    public override bool Reversible => false;
    public override string Technical => $"Uninstall {PackageFullName} for the current user";
}

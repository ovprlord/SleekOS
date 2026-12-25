namespace SleekHub.Core.Mods;

public enum ModSort { Best, Downloads, Updated, Newest }

/// <summary>The same subject under each site's own name. Null where a site has nothing like it.</summary>
public sealed record ModCategory(string Name, string Modrinth, string? CurseForge);

public static class ModCategories
{
    private static readonly ModCategory[] Mods =
    [
        new("Adventure", "adventure", "Adventure and RPG"), new("Decoration", "decoration", "Cosmetic"), new("Equipment", "equipment", "Armor, Tools, and Weapons"), new("Food", "food", "Food"),
        new("Game mechanics", "game-mechanics", null), new("Libraries", "library", "API and Library"), new("Magic", "magic", "Magic"), new("Mobs", "mobs", "Mobs"),
        new("Performance", "optimization", "Performance"), new("Server tools", "management", "Server Utility"), new("Social", "social", null), new("Storage", "storage", "Storage"),
        new("Technology", "technology", "Technology"), new("Transport", "transportation", null), new("Utility", "utility", "Utility & QoL"), new("World generation", "worldgen", "World Gen"),
    ];
    private static readonly ModCategory[] Modpacks =
    [
        new("Adventure", "adventure", "Adventure and RPG"), new("Challenging", "challenging", "Hardcore"), new("Combat", "combat", "Combat / PvP"), new("Kitchen sink", "kitchen-sink", "Extra Large"),
        new("Lightweight", "lightweight", "Small / Light"), new("Magic", "magic", "Magic"), new("Multiplayer", "multiplayer", "Multiplayer"), new("Performance", "optimization", null),
        new("Quests", "quests", "Quests"), new("Technology", "technology", "Tech"),
    ];
    private static readonly ModCategory[] ResourcePacks =
    [
        new("Combat", "combat", null), new("Decoration", "decoration", null), new("For modded games", "modded", "Mod Support"), new("Realistic", "realistic", "Photo Realistic"), new("Simple", "simplistic", null),
        new("Themed", "themed", null), new("Utility", "utility", null), new("Vanilla-like", "vanilla-like", "Traditional"), new("16x", "16x", "16x"), new("32x", "32x", "32x"), new("64x", "64x", "64x"), new("128x", "128x", "128x"),
    ];
    private static readonly ModCategory[] Shaders =
    [
        new("Cartoon", "cartoon", null), new("Fantasy", "fantasy", "Fantasy"), new("Realistic", "realistic", "Realistic"), new("Semi-realistic", "semi-realistic", null), new("Vanilla-like", "vanilla-like", "Vanilla"),
        new("For slow PCs", "potato", null), new("Light on the PC", "low", null), new("Heavy on the PC", "high", null),
    ];
    public static IReadOnlyList<ModCategory> For(ContentKind k) => k switch { ContentKind.Modpack => Modpacks, ContentKind.ResourcePack => ResourcePacks, ContentKind.Shader => Shaders, _ => Mods };
}

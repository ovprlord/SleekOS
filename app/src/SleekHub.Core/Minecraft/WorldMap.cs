using System.Buffers.Binary;
using System.IO.Compression;
using SleekHub.Core.Text;

namespace SleekHub.Core.Minecraft;

public sealed record MapMarker(string Name, double X, double Z);
/// <summary>One region of 512 by 512 blocks as seen from above.</summary>
/// <param name="Pixels">BGRA, transparent where nothing was explored.</param>
public sealed record MapTile(int X, int Z, int Size, byte[] Pixels);

/// <summary>Reads Minecraft's region files and never writes to them. Works while the world is open in the game.</summary>
public sealed class WorldMap
{
    private static readonly HashSet<string> Skip = ["structures", "Structures", "block_entities", "TileEntities", "Entities", "entities", "PostProcessing", "biomes", "Biomes", "BlockLight", "SkyLight", "block_ticks", "fluid_ticks",
        "TileTicks", "LiquidTicks", "Lights", "CarvingMasks", "blending_data", "below_zero_retrogen", "Data", "Properties", "neoforge:attachments", "ForgeCaps", "sable:data"];
    private readonly string _dir;
    public IReadOnlyList<(int X, int Z)> Regions { get; }
    public IReadOnlyList<MapMarker> Markers { get; }

    private WorldMap(string dir, IReadOnlyList<(int, int)> regions, IReadOnlyList<MapMarker> markers) => (_dir, Regions, Markers) = (dir, regions, markers);

    /// <summary>The dimensions that have been visited. The Nether is left out: from above it is only its roof.</summary>
    public static IReadOnlyList<string> Dimensions(string world) => [.. new[] { "Overworld", "The End" }.Where(d => SafeIo.Files(RegionDir(world, d), "r.*.mca").Length > 0)];
    private static string RegionDir(string world, string dimension)
    {
        // The newest versions moved all dimensions into one folder.
        var id = dimension == "The End" ? "the_end" : "overworld";
        var modern = Path.Combine(world, "dimensions", "minecraft", id, "region");
        return Directory.Exists(modern) ? modern : dimension == "The End" ? Path.Combine(world, "DIM1", "region") : Path.Combine(world, "region");
    }

    public static WorldMap Open(string world, string dimension)
    {
        var dir = RegionDir(world, dimension);
        var l = new List<(int, int)>();
        foreach (var f in SafeIo.Files(dir, "r.*.mca"))
            if (Path.GetFileName(f).Split('.') is [_, var x, var z, _] && int.TryParse(x, out var rx) && int.TryParse(z, out var rz) && new FileInfo(f).Length > 8192) l.Add((rx, rz));
        return new WorldMap(dir, l, ReadMarkers(world, dimension));
    }

    private static List<MapMarker> ReadMarkers(string world, string dimension)
    {
        var m = new List<MapMarker>();
        if (Nbt.ReadFile(Path.Combine(world, "level.dat"))?.GetValueOrDefault("Data") is not Dictionary<string, object?> d) return m;
        if (d.GetValueOrDefault("Player") is Dictionary<string, object?> p && p.GetValueOrDefault("Pos") is List<object?> { Count: 3 } pos && pos[0] is double x && pos[2] is double z)
        {
            var end = p.GetValueOrDefault("Dimension") switch { "minecraft:the_end" or 1 => "The End", null or "minecraft:overworld" or 0 => "Overworld", _ => "" };
            if (end == dimension) m.Add(new MapMarker("You", x, z));
        }
        if (dimension == "Overworld" && d.GetValueOrDefault("SpawnX") is int sx && d.GetValueOrDefault("SpawnZ") is int sz) m.Add(new MapMarker("Spawn", sx, sz));
        return m;
    }

    /// <param name="step">Blocks per pixel: 1, 2 or 4.</param>
    public MapTile? Render(int rx, int rz, int step, CancellationToken ct)
    {
        byte[] file;
        try
        {
            using var fs = new FileStream(Path.Combine(_dir, $"r.{rx}.{rz}.mca"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length is < 8192 or > 512 << 20) return null;
            file = new byte[fs.Length];
            fs.ReadExactly(file);
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { return null; }

        var color = new uint[512 * 512];
        var height = new short[512 * 512];
        for (var i = 0; i < 1024; i++)
        {
            if ((i & 31) == 0) ct.ThrowIfCancellationRequested();
            var at = ((file[i * 4] << 16) | (file[i * 4 + 1] << 8) | file[i * 4 + 2]) * 4096;
            if (at < 8192 || at + 5 > file.Length) continue;
            // One broken or half-written chunk leaves a hole and nothing more.
            try { if (Unpack(file, at) is { } data) Draw(Nbt.Parse(data, Skip), i % 32 * 16, i / 32 * 16, color, height); }
            catch (Exception e) when (e is InvalidDataException or IOException or OverflowException or ArgumentException or IndexOutOfRangeException or InvalidCastException) { }
        }

        var n = 512 / step;
        var px = new byte[n * n * 4];
        for (var z = 0; z < n; z++)
        for (var x = 0; x < n; x++)
        {
            var i = z * step * 512 + x * step;
            if (color[i] == 0) continue;
            // Higher than the block to the north is lighter and lower is darker, as on the game's own maps.
            var north = z > 0 ? i - 512 * step : i;
            var shade = color[north] == 0 || height[i] == height[north] ? 1.0 : height[i] > height[north] ? 1.13 : 0.84;
            var o = (z * n + x) * 4;
            for (var c = 0; c < 3; c++) px[o + c] = (byte)Math.Min(255, ((color[i] >> (8 * c)) & 255) * shade);
            px[o + 3] = 255;
        }
        return new MapTile(rx, rz, n, px);
    }

    private static byte[]? Unpack(byte[] file, int at)
    {
        var len = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at, 4)) - 1;
        if (len is <= 0 or > 1 << 20 || at + 5 + len > file.Length) return null; // the game itself never keeps more than 1 MB of a chunk here
        using var src = new MemoryStream(file, at + 5, len);
        using Stream? z = file[at + 4] switch { 1 => new GZipStream(src, CompressionMode.Decompress), 2 => new ZLibStream(src, CompressionMode.Decompress), 3 => src, _ => null }; // LZ4 and separate files are very rare
        if (z is null) return null;
        return SafeIo.ReadAtMost(z, Nbt.MaxBytes, len * 6);
    }

    private static void Draw(Dictionary<string, object?> root, int ox, int oz, uint[] color, short[] height)
    {
        var level = root.GetValueOrDefault("Level") as Dictionary<string, object?> ?? root;
        if ((level.GetValueOrDefault("sections") ?? level.GetValueOrDefault("Sections")) is not List<object?> list) return;
        var version = root.GetValueOrDefault("DataVersion") as int? ?? 0;
        var sections = new Dictionary<int, Section>();
        foreach (var s in list.OfType<Dictionary<string, object?>>())
            if (s.GetValueOrDefault("Y") is { } y && Section.Read(s, version) is { } sec) sections[y is sbyte b ? b : Convert.ToInt32(y)] = sec;
        if (sections.Count == 0) return;
        int top = sections.Keys.Max(), low = sections.Keys.Min();
        for (var z = 0; z < 16; z++)
        for (var x = 0; x < 16; x++)
        {
            uint found = 0;
            int y = top * 16 + 15, water = -1, depth = 0;
            for (var sy = top; sy >= low && found == 0; sy--)
            {
                if (!sections.TryGetValue(sy, out var sec)) { if (water >= 0) { found = Water(depth); } continue; }
                if (sec.Empty) continue;
                for (var iy = 15; iy >= 0; iy--)
                {
                    var c = sec.At(x, iy, z);
                    if (c == Blocks.Nothing) continue;
                    if (c == Blocks.Water) { if (water < 0) { water = y = sy * 16 + iy; } if (++depth < 24) continue; }
                    else if (water < 0) { y = sy * 16 + iy; found = c; break; }
                    found = Water(depth);
                    break;
                }
            }
            if (found == 0) { if (water < 0) continue; found = Water(depth); }
            var i = (oz + z) * 512 + ox + x;
            color[i] = found;
            height[i] = (short)y;
        }
    }
    /// <summary>Deeper water is darker.</summary>
    private static uint Water(int depth)
    {
        var k = 1 - Math.Min(depth, 24) / 24.0 * 0.45;
        return 0xFF000000u | (uint)(72 * k) << 16 | (uint)(118 * k) << 8 | (uint)(214 * k);
    }

    private sealed class Section
    {
        private uint[] _palette = [];
        private long[]? _data;
        private byte[]? _old;
        private int _bits;
        private bool _spans;
        public bool Empty => _old is null && _palette.All(c => c == Blocks.Nothing);

        public static Section? Read(Dictionary<string, object?> s, int version)
        {
            var states = s.GetValueOrDefault("block_states") as Dictionary<string, object?>;
            var palette = (states?.GetValueOrDefault("palette") ?? s.GetValueOrDefault("Palette")) as List<object?>;
            if (palette is { Count: > 0 })
            {
                var r = new Section { _palette = [.. palette.Select(p => Blocks.Color((p as Dictionary<string, object?>)?.GetValueOrDefault("Name") as string))] };
                r._data = states is null ? s.GetValueOrDefault("BlockStates") as long[] : states.GetValueOrDefault("data") as long[];
                r._bits = Math.Max(4, palette.Count <= 1 ? 4 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(palette.Count - 1)));
                r._spans = version < 2529; // 1.16 stopped splitting one block over two numbers
                return r;
            }
            return s.GetValueOrDefault("Blocks") is byte[] { Length: 4096 } old ? new Section { _old = old } : null; // 1.12 and before
        }

        public uint At(int x, int y, int z)
        {
            var i = y * 256 + z * 16 + x;
            if (_old is { } o) return Blocks.Old(o[i]);
            if (_data is not { } d) return _palette[0];
            int v;
            if (_spans)
            {
                var bit = i * _bits;
                int a = bit >> 6, off = bit & 63;
                var raw = (ulong)d[a] >> off;
                if (off + _bits > 64) raw |= (ulong)d[a + 1] << (64 - off);
                v = (int)(raw & ((1UL << _bits) - 1));
            }
            else { var per = 64 / _bits; v = (int)(((ulong)d[i / per] >> (i % per * _bits)) & ((1UL << _bits) - 1)); }
            return v < _palette.Length ? _palette[v] : Blocks.Nothing;
        }
    }
}

/// <summary>A colour for every block, worked out from its name so that blocks from mods get a sensible one too.</summary>
public static class Blocks
{
    public const uint Nothing = 0, Water = 0xFF4876D6;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, uint> Known = new();
    private static readonly string[] Dyes = ["light_blue", "light_gray", "white", "orange", "magenta", "yellow", "lime", "pink", "gray", "cyan", "purple", "blue", "brown", "green", "red", "black"];
    private static readonly uint[] DyeColors = [0x3AAFD9, 0x8E8E86, 0xE4E8E9, 0xE8751A, 0xBD44B3, 0xF2C230, 0x70B919, 0xED8DAC, 0x4A4E52, 0x158991, 0x792AAC, 0x35399D, 0x724728, 0x546D1B, 0xA12722, 0x1C1C20];
    // The first word that fits decides, so the particular ones come before the general ones.
    private static readonly (string Word, uint Color)[] Words =
    [
        ("leaf_litter", 0x8A6440), ("cherry_leaves", 0xE8AFC9), ("azalea_leaves", 0x5A7A33), ("birch_leaves", 0x6E9250), ("spruce_leaves", 0x4A6E49), ("pale_oak_leaves", 0x7C837B), ("pale_moss", 0x6B7069), ("leaves", 0x4C7A2B), ("leaf", 0x4C7A2B),
        ("grass_block", 0x7CB152), ("moss", 0x5C7230), ("mycelium", 0x6F6265), ("podzol", 0x6B4A22), ("farmland", 0x6F4A2C), ("dirt_path", 0x9A7F45), ("grass_path", 0x9A7F45), ("mud", 0x3E3B3E), ("dirt", 0x8A6143), ("clay", 0xA0A6B2),
        ("red_sand", 0xBB6321), ("soul_sand", 0x52402F), ("sand", 0xDDD2A2), ("gravel", 0x857F7C), ("packed_ice", 0x8DB2F5), ("blue_ice", 0x74A8F9), ("ice", 0x9CBEF8), ("snow", 0xF5FAFB),
        ("netherrack", 0x6B2A2A), ("nether_wart", 0x7A1414), ("crimson", 0x82203A), ("warped", 0x1C7F78), ("basalt", 0x515157), ("blackstone", 0x2C2630), ("end_stone", 0xDDE0A5), ("purpur", 0xAA7DAA), ("chorus", 0x8A6A8A), ("obsidian", 0x16101F), ("bedrock", 0x515151),
        ("lava", 0xD9641A), ("magma", 0x8C3B1C), ("deepslate", 0x515155), ("tuff", 0x6C6E66), ("calcite", 0xDFE1DD), ("dripstone", 0x866B5C), ("andesite", 0x88888A), ("diorite", 0xBDBCBD), ("granite", 0x956756), ("prismarine", 0x62A093), ("quartz", 0xEBE5DE),
        ("sculk", 0x0D3A42), ("amethyst", 0x8661BE), ("copper", 0xC06C50), ("gold", 0xF6D03D), ("iron", 0xD8D8D8), ("diamond", 0x62ECE4), ("emerald", 0x2ACB57), ("lapis", 0x1E438C), ("redstone", 0xAA1A05), ("coal", 0x16161A), ("glowstone", 0xAC8354), ("lantern", 0xE0A95C),
        ("nether_brick", 0x2C161A), ("mud_brick", 0x89674F), ("stone_brick", 0x7A797A), ("brick", 0x966152), ("cobble", 0x7F7F7F), ("terracotta", 0x985E44), ("hay", 0xA68B0C), ("pumpkin", 0xC67618), ("melon", 0x6F9020), ("wheat", 0xB9A04A), ("cactus", 0x55802B), ("bamboo", 0x8E9A3C), ("sugar_cane", 0x94C065), ("kelp", 0x4876D6), ("seagrass", 0x4876D6),
        ("mushroom", 0xB8402F), ("dark_oak", 0x43301B), ("pale_oak", 0xE0D6D3), ("spruce", 0x735531), ("birch", 0xC0AF79), ("jungle", 0xA07351), ("acacia", 0xA85A32), ("mangrove", 0x763631), ("cherry", 0xE2B3AC), ("oak", 0xA2834F), ("log", 0x6B5434), ("plank", 0xA2834F), ("wood", 0x6B5434),
        ("sponge", 0xC4C04B), ("bee", 0xD69B3C), ("honey", 0xE69B2F), ("slime", 0x70C05B), ("stone", 0x7E7E7E), ("rock", 0x7E7E7E), ("ore", 0x7E7E7E), ("glass", 0xBFD5DA), ("concrete", 0x8A8D90), ("lily_pad", 0x20802F),
    ];
    // Thin things are looked through, so a meadow shows its ground and not a dotted pattern.
    private static readonly string[] Thin = ["torch", "rail", "button", "pressure_plate", "tripwire", "ladder", "_sign", "banner", "sapling", "propagule", "pane", "iron_bars", "chain", "light", "barrier", "structure_void", "redstone_wire", "repeater", "comparator", "lever", "vine", "lichen", "fern", "bush", "roots", "sprouts", "flower", "tulip", "orchid", "daisy", "poppy", "dandelion", "allium", "bluet", "cornflower", "lilac", "peony", "petals", "eyeblossom", "cobweb", "scaffolding", "coral_fan", "candle", "pointed_dripstone", "hanging", "firefly"];
    private static readonly string[] ThinExact = ["air", "cave_air", "void_air", "short_grass", "grass", "tall_grass", "short_dry_grass", "tall_dry_grass", "rose_bush", "wither_rose", "spore_blossom", "fire", "soul_fire", "string", "snow_layer", "sea_pickle"];
    private static readonly uint[] OldColors = new uint[256];

    static Blocks()
    {
        Array.Fill(OldColors, 0xFF7E7E7E);
        foreach (var id in new[] { 0, 6, 27, 28, 30, 31, 32, 37, 38, 39, 40, 50, 51, 55, 59, 63, 65, 66, 68, 69, 70, 72, 75, 76, 77, 83, 93, 94, 104, 105, 106, 115, 127, 131, 132, 140, 141, 142, 143, 149, 150, 157, 166, 175, 176, 177 }) OldColors[id] = Nothing;
        foreach (var (id, c) in new (int, uint)[] { (2, 0x7CB152), (3, 0x8A6143), (5, 0xA2834F), (8, Water), (9, Water), (10, 0xD9641A), (11, 0xD9641A), (12, 0xDDD2A2), (13, 0x857F7C), (17, 0x6B5434), (18, 0x4C7A2B), (19, 0xC4C04B), (20, 0xBFD5DA), (22, 0x1E438C), (24, 0xDDD2A2), (35, 0xE4E8E9), (41, 0xF6D03D), (42, 0xD8D8D8), (45, 0x966152), (47, 0xA2834F), (49, 0x16101F),
            (53, 0xA2834F), (57, 0x62ECE4), (60, 0x6F4A2C), (78, 0xF5FAFB), (79, 0x9CBEF8), (80, 0xF5FAFB), (81, 0x55802B), (82, 0xA0A6B2), (86, 0xC67618), (87, 0x6B2A2A), (88, 0x52402F), (89, 0xAC8354), (99, 0x8F6A50), (100, 0xB8402F), (103, 0x6F9020), (110, 0x6F6265), (111, 0x20802F), (112, 0x2C161A), (121, 0xDDE0A5), (125, 0xA2834F), (126, 0xA2834F), (128, 0xDDD2A2), (133, 0x2ACB57), (134, 0x735531), (135, 0xC0AF79), (136, 0xA07351), (155, 0xEBE5DE),
            (159, 0x985E44), (161, 0x4C7A2B), (162, 0x43301B), (170, 0xA68B0C), (171, 0xE4E8E9), (172, 0x985E44), (174, 0x8DB2F5), (179, 0xBB6321), (201, 0xAA7DAA), (206, 0xDDE0A5), (208, 0x9A7F45) })
            OldColors[id] = 0xFF000000 | c;
    }
    public static uint Old(byte id) => OldColors[id];

    public static uint Color(string? name) => name is null ? Nothing : Known.GetOrAdd(name, Find);
    private static uint Find(string name)
    {
        var n = name[(name.IndexOf(':') + 1)..];
        if (n is "water" or "bubble_column" or "flowing_water" or "kelp" or "kelp_plant" or "seagrass" or "tall_seagrass") return Water;
        if (ThinExact.Contains(n)) return Nothing;
        if (n == "snow") return 0xFFF5FAFB;
        var solid = n.EndsWith("_block", StringComparison.Ordinal) || n.EndsWith("light", StringComparison.Ordinal) && n.Length > 5;
        if (!solid && Thin.Any(t => t == "light" ? n == "light" : n.Contains(t, StringComparison.Ordinal))) return Nothing;
        foreach (var kind in new[] { "wool", "concrete", "terracotta", "stained_glass", "carpet", "bed", "shulker_box" })
            if (n.EndsWith(kind, StringComparison.Ordinal) || n.EndsWith(kind + "_powder", StringComparison.Ordinal))
                for (var i = 0; i < Dyes.Length; i++) if (n.StartsWith(Dyes[i] + "_", StringComparison.Ordinal)) return 0xFF000000 | (kind == "terracotta" ? Mix(DyeColors[i], 0x985E44) : DyeColors[i]);
        foreach (var (word, c) in Words) if (n.Contains(word, StringComparison.Ordinal)) return 0xFF000000 | c;
        return 0xFF7E7E7E;
    }
    private static uint Mix(uint a, uint b) => (((a >> 16 & 255) + (b >> 16 & 255)) / 2) << 16 | (((a >> 8 & 255) + (b >> 8 & 255)) / 2) << 8 | ((a & 255) + (b & 255)) / 2;
}

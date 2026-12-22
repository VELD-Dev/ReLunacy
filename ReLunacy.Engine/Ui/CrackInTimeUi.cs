using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Packing;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// What A Crack in Time's code gives its menus: the inventory items with their icons and models, each level's pictures,
/// and stand-ins for the variables the game sets.
/// </summary>
public static class CrackInTimeUi
{
    /// <summary>An inventory item (its number is its place in <see cref="Items"/>).</summary>
    /// <param name="Name">Its name's text tag.</param>
    /// <param name="Art">The art class of its model (DisplayInvItem, 0x4ADF04).</param>
    /// <param name="Icon">Its icon in the icon set (0x216C74).</param>
    public sealed record Item(string Name, string Type, int Art, int UpgradedArt, int Icon);

    public static readonly IReadOnlyList<Item> Items =
    [
        new("GEN_KEY_WEAP_WRENCHMC", "gadget", 0x08, 0x08, 0x2A), new("GEN_KEY_WEAP_TIMEBOMBMC", "weapon", 0x22, 0x22, 0x20),
        new("GEN_KEY_WEAP_MRZURKONMC", "weapon", 0x53, 0x53, 0x2B), new("GEN_KEY_WEAP_BUZZBLADESMC", "weapon", 0x11, 0x2F, 0x19),
        new("GEN_KEY_WEAP_NEGOTIATORMC", "weapon", 0x10, 0x2E, 0x24), new("GEN_KEY_WEAP_SUBWOOFERMC", "weapon", 0x12, 0x30, 0x1F),
        new("GEN_KEY_WEAP_MAGNETLAUNCHERMC", "weapon", 0x15, 0x33, 0x23), new("GEN_KEY_WEAP_GLACIERMINEMC", "weapon", 0x17, 0x38, 0x1C),
        new("GEN_KEY_WEAP_XBOW450MC", "weapon", 0x14, 0x34, 0x21), new("GEN_KEY_WEAP_ELECTROBALLMC", "weapon", 0x1E, 0x31, 0x18),
        new("GEN_KEY_WEAP_GATECRASHERMC", "weapon", 0x1F, 0x36, 0x1B), new("GEN_KEY_WEAP_AUTOCANNONMC", "weapon", 0x1B, 0x1C, 0x17),
        new("GEN_KEY_WEAP_GROOVIBOMBMC", "weapon", 0x23, 0x3B, 0x22), new("GEN_KEY_WEAP_CHRONOFLUXDEVOLVERMC", "weapon", 0x20, 0x39, 0x1E),
        new("GEN_KEY_WEAP_RYNOVMC", "weapon", 0x13, 0x13, 0x26), new("GEN_KEY_WEAP_SPIRALOFDEATHMC", "weapon", 0x1D, 0x35, 0x1A),
        new("GEN_KEY_WEAP_CUSTOMPISTOLMC", "weapon", 0x24, 0x24, 0x33), new("GEN_KEY_WEAP_CUSTOMBOMBMC", "weapon", 0x25, 0x25, 0x35),
        new("GEN_KEY_WEAP_CUSTOMSHOTGUNMC", "weapon", 0x26, 0x26, 0x34), new("GEN_KEY_GADG_SWINGSHOTMC", "gadget", 0x43, 0x43, 0x27),
        new("GEN_KEY_WEAP_OMNISOAKERMC", "gadget", 0x44, 0x44, 0x2D), new("GEN_KEY_GADG_HOVERBOOTSMC", "gadget", 0x48, 0x48, 0x2C),
    ];

    /// <summary>The art classes of Ratchet, and of the item numbers past the inventory (0x4ADF04).</summary>
    public const int RatchetArt = 1;
    private static readonly Dictionary<int, int> OtherItems = new()
    {
        [0x17] = 0x89, [0x18] = 4, [0x1A] = 7, [0x1B] = 6, [0x1C] = 5, [100] = 0x8D,
    };

    /// <summary>The art class DisplayInvItem shows for an item, or -1. A weapon changes model at its fifth level.</summary>
    public static int ArtOf(int item, bool upgraded) => item >= 0 && item < Items.Count
        ? upgraded ? Items[item].UpgradedArt : Items[item].Art : OtherItems.GetValueOrDefault(item, -1);

    /// <summary>The levels by number, from 1 (0xAB8E38), each with its record of pause menu pictures (0xA4C054): the
    /// background, the same blurred, and the strip above the missions.</summary>
    public static readonly IReadOnlyList<(string Level, int Pictures)> Levels =
    [
        ("great_clock_a", 10), ("zolar_forest", 15), ("space_sector_1", 24), ("galacton_ship", 16), ("great_clock_b", 11),
        ("space_sector_2", 25), ("molonoth", 17), ("axiom_city", 18), ("great_clock_c", 12), ("space_sector_3", 26),
        ("krell_canyon", 9), ("agorian_arena", 19), ("tombli", 20), ("great_clock_d", 13), ("space_sector_4", 27),
        ("valkyrie_fleet", 21), ("nefarious_station", 22), ("space_sector_5", 28), ("gimlick_valley", 23), ("great_clock_e", 14),
        ("insomniac_museum", 29),
    ];

    /// <summary>The record of a level's loading picture (0x32DEE8).</summary>
    public static int LoadingPicture(int level) => Math.Min(level, 21) + 0xD0;

    /// <summary>
    /// The texture sets the menus name by number: global_cached.toc is the game's structure as loaded, whose +0x154 is a table
    /// of 0x20-byte records (texels, then +0x10 header). Its path words are zero in the file; the (location, string) pairs after
    /// the data fill them.
    /// </summary>
    public static IReadOnlyList<string> PictureSets(byte[] toc)
    {
        uint U(int at) => BinaryPrimitives.ReadUInt32BigEndian(toc.AsSpan(at));
        var sets = new List<string>();
        if (toc.Length < 0x158) return sets;
        uint table = U(0x154);
        string Text(uint at)
        {
            if (at + 8 >= toc.Length || toc[at] != '/') return "";
            int end = Array.IndexOf(toc, (byte)0, (int)at);
            return end < 0 ? "" : Encoding.ASCII.GetString(toc, (int)at, end - (int)at);
        }
        int pair = -1;
        for (int at = (int)table; at + 8 <= toc.Length && pair < 0; at += 4)
            if (U(at) == table && Text(U(at + 4)).EndsWith("/texel.dat", StringComparison.Ordinal)) pair = at;
        if (pair < 0) return sets;
        for (; pair + 8 <= toc.Length; pair += 8)
        {
            uint offset = U(pair) - table;
            if (offset == 0x20 * (uint)sets.Count && Text(U(pair + 4)) is { Length: > 0 } path && path.Split('/') is { Length: > 2 } parts) sets.Add(parts[^2]);
            else if (offset != 0x20 * ((uint)sets.Count - 1) + 0x10) break;
        }
        return sets;
    }

    /// <summary>The Moby class behind an art class number in a level, or 0: gp_persist 0x25038 gives its place in the region's
    /// class list (0x1C600).</summary>
    public static ulong MobyOf(LevelArchive level, int art)
    {
        if (art < 0) return 0;
        foreach (string region in level.Regions())
        {
            if (level.Read($"{region}/gp_persist.dat") is not { } persist || GpPriusDocument.RegionClasses(level.Read($"{region}/region.dat")) is not { } classes) continue;
            var table = IghwRelayout.Find(IghwRelayout.Sections(persist), 0x25038);
            if (table == null || art * 4 + 4 > table.Size) continue;
            uint index = BinaryPrimitives.ReadUInt32BigEndian(persist.AsSpan(table.Offset + art * 4));
            if (index < classes.Count) return classes[(int)index];
        }
        return 0;
    }

    /// <summary>The bangles a menu shows of an item's model, bit n = bangle n: the class's default (+0x98, the first always on), then
    /// the item's own change to the script bangles (+0x90 of them, taken to be the bangles after the first; 0x4AAD60). Null when the class isn't read.</summary>
    public static ulong? ShownBangles(LevelArchive level, ulong tuid, int item)
    {
        if (level.Read("assetlookup.dat") is not { } lookup || IghwRelayout.Find(IghwRelayout.Sections(lookup), 0x1D600) is not { } table) return null;
        for (int at = table.Offset; at + 16 <= table.Offset + table.Size; at += 16)
        {
            if (BinaryPrimitives.ReadUInt64BigEndian(lookup.AsSpan(at)) != tuid) continue;
            var c = level.Read("mobys.dat", BinaryPrimitives.ReadUInt32BigEndian(lookup.AsSpan(at + 8)), BinaryPrimitives.ReadInt32BigEndian(lookup.AsSpan(at + 12)));
            if (c == null || IghwRelayout.Find(IghwRelayout.Sections(c), 0xD100) is not { Size: >= 0xA0 } header) return null;
            uint U(int offset) => BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(header.Offset + offset));
            ulong mask = (ulong)U(0x98) << 32 | U(0x9C) | 1;
            int count = (int)U(0x90);
            ulong Bit(int script) => script < count ? 1UL << (script + 1 & 63) : 0;
            // The wrench shows its first two, the crossbow hides one.
            if (item == 0) mask = mask & ~(((1UL << (count & 63)) - 1) * 2) | Bit(0) | Bit(1);
            else if (item == 8) mask &= ~Bit(count < 4 ? 1 : 3);
            return mask;
        }
        return null;
    }

    /// <summary>
    /// The script the preview starts a menu with. The movies keep their makers' own test values in Debug; the inventory's
    /// variables are those the pause menu gets (0x4A5E60).
    /// </summary>
    public static string StartScript(string movie, bool hasDebug, Func<string, string?> localize)
    {
        var script = new StringBuilder("widescreen = true;\n");
        // The space map's Debug is not a stand-in for the game's data.
        if (hasDebug) script.Append("Debug();\n");
        string file = Path.GetFileNameWithoutExtension(movie).ToLowerInvariant();
        string Name(int i) => (localize(Items[i].Name) ?? Items[i].Name).Replace("\\", "\\\\").Replace("\"", "\\\"");
        if (file is "pausemenu" or "museumui" or "vendor")
        {
            var all = Enumerable.Range(0, Items.Count).ToList();
            string List(IEnumerable<string> values) => "[" + string.Join(", ", values) + "]";
            script.Append($"itemRefNames = {List(all.Select(i => $"\"{Name(i)}\""))};\n");
            script.Append($"itemRefTypes = {List(all.Select(i => $"\"{Items[i].Type}\""))};\n");
            script.Append($"itemRefIcons = {List(all.Select(i => $"\"icon_{i}\""))};\n");
            script.Append($"itemLevels = {List(all.Take(19).Select(_ => "0"))};\n");
            script.Append($"inventoryItems = {List(all.Select(i => i.ToString(CultureInfo.InvariantCulture)))};\n");
        }
        if (file == "weaponlevelup")
            script.Append($"weaponName = \"{Name(8)}\";\nweaponUpgradeName = \"{Name(8)}\";\nupgradeTitles = [\"Damage\", \"Ammo\", \"Range\"];\nupgradeTypes = [\"damage\", \"ammo\", \"range\"];\n"
                + "upgradeValueMax = [10, 10, 10];\nupgradeValues_0 = [2, 4, 6, 8, 10];\nupgradeValues_1 = [1, 3, 5, 7, 9];\nupgradeValues_2 = [3, 4, 5, 6, 7];\n");
        script.Append("Init();");
        // It closes by itself once its bars are full.
        if (file == "weaponlevelup") script.Append("\nmainMenu.CloseMenu = function () {};");
        return script.ToString();
    }
}

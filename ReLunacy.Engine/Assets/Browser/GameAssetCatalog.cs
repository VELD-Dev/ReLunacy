using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Packing;

namespace ReLunacy.Engine.Assets.Browser;

public enum GameAssetKind { Moby, Tie }

/// <summary>A Moby or Tie class of one of the game's levels.</summary>
/// <param name="Path">The asset's own path (Moby 0xD200, Tie 0x3410), or empty.</param>
/// <param name="Class">A Moby's gameplay class (its instances' settings word), 0 when no level places it.</param>
/// <param name="DefaultBlock">A Moby's class-default settings block (gp_prius 0x25030) as a level holds it, else its first instance's
/// own block, or null.</param>
public sealed record GameAsset(GameAssetKind Kind, ulong Tuid, string Name, string Path, int Length, uint Class = 0, byte[]? DefaultBlock = null);

/// <summary>The Moby and Tie classes of one level.</summary>
public sealed record GameLevelAssets(string Level, long Stamp, List<GameAsset> Assets);

/// <summary>
/// Every Moby and Tie class of the game's levels (new engine): the levels beside the open one, each read from its archives
/// (<see cref="LevelArchive"/>): assetlookup 0x1D600 / 0x1D300, each container's name, and from each region's gp_prius the
/// Moby classes' gameplay class and class-default settings (0x25030), so a Moby copied from another level starts as that level's
/// do. Kept per level in <paramref name="cacheFolder"/> until the level's archives change.
/// </summary>
public sealed class GameAssetCatalog
{
    private const int CacheVersion = 3;

    public IReadOnlyList<GameLevelAssets> Levels { get; }

    private GameAssetCatalog(List<GameLevelAssets> levels) => Levels = levels;

    /// <summary>The level folders that hold the asset, in level order.</summary>
    public IEnumerable<string> LevelsOf(GameAssetKind kind, ulong tuid) =>
        Levels.Where(l => l.Assets.Any(a => a.Kind == kind && a.Tuid == tuid)).Select(l => l.Level);

    /// <summary>Reads the levels (one at a time; a level whose cache is current is not read).</summary>
    /// <param name="progress">The level about to be read, its index and the level count.</param>
    public static GameAssetCatalog Build(IReadOnlyList<LevelArchive> levels, string? cacheFolder,
        Action<string, int, int>? progress = null, CancellationToken cancel = default)
    {
        var list = new List<GameLevelAssets>();
        for (int i = 0; i < levels.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var level = levels[i];
            progress?.Invoke(level.Name, i, levels.Count);
            long stamp = level.Stamp();
            string? cacheFile = cacheFolder == null ? null : System.IO.Path.Combine(cacheFolder, $"{ThumbnailCache.LevelFolderName(level.Folder)}.json");
            if (Load(cacheFile, stamp) is { } cached) { list.Add(cached); continue; }
            GameLevelAssets read;
            try { read = Scan(level, stamp); }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
            {
                Console.WriteLine($"Game assets: {level.Name} not read ({e.Message})");
                continue;
            }
            list.Add(read);
            Save(cacheFile, read);
        }
        return new GameAssetCatalog(list);
    }

    /// <summary>One level's classes.</summary>
    public static GameLevelAssets Scan(LevelArchive level, long stamp)
    {
        var assets = new List<GameAsset>();
        byte[] lookup = level.Read("assetlookup.dat") ?? throw new InvalidDataException("assetlookup.dat not found");
        var settings = MobySettings(level);

        var mobyPointers = Pointers(lookup, 0x1D600);
        if (mobyPointers.Count > 0 && level.Read("mobys.dat") is { } mobys)
            foreach (var (tuid, offset, length) in mobyPointers)
            {
                string path = offset >= 0 && offset + length <= mobys.Length ? NameOf(mobys.AsSpan(offset, length), 0xD200) : "";
                var (cls, block, _) = settings.GetValueOrDefault(tuid);
                assets.Add(new GameAsset(GameAssetKind.Moby, tuid, ShortName(path, $"Moby_{tuid:X}"), path, length, cls, block));
            }

        var tiePointers = Pointers(lookup, 0x1D300);
        if (tiePointers.Count > 0 && level.Read("ties.dat") is { } ties)
            foreach (var (tuid, offset, length) in tiePointers)
            {
                string path = offset >= 0 && offset + length <= ties.Length ? NameOf(ties.AsSpan(offset, length), 0x3410) : "";
                assets.Add(new GameAsset(GameAssetKind.Tie, tuid, ShortName(path, $"Tie_{tuid:X}"), path, length));
            }
        return new GameLevelAssets(level.Name, stamp, assets);
    }

    /// <summary>Per Moby class TUID, its gameplay class and a class-default block, from every region's gp_prius. The block's fields
    /// naming instances are cleared: they name this level's.</summary>
    private static Dictionary<ulong, (uint Class, byte[]? Block, bool Shared)> MobySettings(LevelArchive level)
    {
        var found = new Dictionary<ulong, (uint Class, byte[]? Block, bool Shared)>();
        foreach (string region in level.Regions())
        {
            var classes = GpPriusDocument.RegionClasses(level.Read($"{region}/region.dat"));
            if (classes == null || level.Read($"{region}/gp_prius.dat") is not { } bytes) continue;
            GpPriusDocument doc;
            try { doc = GpPriusDocument.Parse(bytes); }
            catch (InvalidDataException) { continue; }
            var records = doc.RecordsOf(GpKind.Moby);
            if (records == null) continue;
            List<byte[]?> cleared;
            try { cleared = Loading.Readers.GameplayGroupReader.ReadMobyBlocksWithoutReferences(new IGFile(new MemoryStream(bytes))); }
            catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException) { continue; }
            for (int i = 0; i < doc.Count(GpKind.Moby); i++)
            {
                int index = GpPriusDocument.Half(records, i * 0x50);
                if (index >= classes.Count) continue;
                ulong tuid = classes[index];
                var (block, size) = doc.SettingsOf(new GpInstance(GpKind.Moby, i));
                if (block == null || size < 4 || block.TargetAt + size > block.Target.Data.Length) continue;
                uint cls = GpPriusDocument.SettingsClass(block, size);
                bool shared = block.Target is { Id: GpPriusDocument.SharedSettings, IsTail: false };
                // The class default when one is shared, else the first instance's own block.
                if (found.TryGetValue(tuid, out var known) && (known.Shared || !shared)) continue;
                if (i >= cleared.Count || cleared[i] is not { } own) continue;
                found[tuid] = (cls != 0 ? cls : known.Class, own, shared);
            }
        }
        return found;
    }

    private static List<(ulong Tuid, int Offset, int Length)> Pointers(byte[] lookup, uint id)
    {
        var list = new List<(ulong, int, int)>();
        var s = IghwRelayout.Find(IghwRelayout.Sections(lookup), id);
        if (s == null) return list;
        for (int i = 0; i < s.Size / 16; i++)
        {
            var e = lookup.AsSpan(s.Offset + 16 * i);
            list.Add((BinaryPrimitives.ReadUInt64BigEndian(e), BinaryPrimitives.ReadInt32BigEndian(e[8..]), BinaryPrimitives.ReadInt32BigEndian(e[12..])));
        }
        return list;
    }

    /// <summary>The string a container's section <paramref name="id"/> starts with, or empty.</summary>
    private static string NameOf(ReadOnlySpan<byte> container, uint id)
    {
        try
        {
            var s = IghwRelayout.Find(IghwRelayout.Sections(container), id);
            if (s == null || s.Offset >= container.Length) return "";
            var text = container[s.Offset..];
            int end = text.IndexOf((byte)0);
            return Encoding.ASCII.GetString(end < 0 ? text : text[..end]);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException) { return ""; }
    }

    /// <summary>The file name of an asset path without its extensions (.entity.irb, ...).</summary>
    public static string ShortName(string path, string fallback)
    {
        string name = path.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        int dot = name.IndexOf('.');
        if (dot > 0) name = name[..dot];
        return name.Length > 0 ? name : fallback;
    }

    private sealed record CacheFile(int Version, GameLevelAssets Level);

    private static GameLevelAssets? Load(string? file, long stamp)
    {
        if (file == null || !File.Exists(file)) return null;
        try
        {
            var cached = JsonSerializer.Deserialize<CacheFile>(File.ReadAllBytes(file));
            return cached is { Version: CacheVersion } && cached.Level.Stamp == stamp ? cached.Level : null;
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException) { return null; }
    }

    private static void Save(string? file, GameLevelAssets level)
    {
        if (file == null) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(new CacheFile(CacheVersion, level)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"Game assets: cache not written ({e.Message})"); }
    }
}

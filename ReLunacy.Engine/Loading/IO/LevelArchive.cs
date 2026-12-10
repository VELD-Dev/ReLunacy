namespace ReLunacy.Engine.Loading.IO;

/// <summary>
/// Another level's files, read from its archives (the level_*.psarc of its folder) without loading the level: a whole file, or a
/// range of a large one (<see cref="PsarcRanges"/>). Nothing stays open between calls.
/// </summary>
public sealed class LevelArchive
{
    private readonly string[] _archives;
    private readonly Dictionary<string, string?> _where = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The level's folder name.</summary>
    public string Name { get; }
    public string Folder { get; }
    public IReadOnlyList<string> Archives => _archives;

    private LevelArchive(string folder, string[] archives)
    {
        Folder = folder;
        Name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        _archives = archives;
    }

    /// <summary>The level in <paramref name="folder"/>, or null when it holds no level_cached.psarc.</summary>
    public static LevelArchive? Open(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "level_cached.psarc"))) return null;
        // level_cached first: it holds the asset files; patches and level_uncached after.
        var archives = Directory.EnumerateFiles(folder, "level_*.psarc")
            .OrderBy(p => Path.GetFileName(p).Equals("level_cached.psarc", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        return new LevelArchive(Path.GetFullPath(folder), archives);
    }

    /// <summary>The level folders beside <paramref name="levelSource"/> (a level's .psarc or folder), each with its archives.</summary>
    public static IReadOnlyList<LevelArchive> Siblings(string levelSource)
    {
        string full = Path.GetFullPath(levelSource);
        string? folder = File.Exists(full) ? Path.GetDirectoryName(full) : full;
        string? root = folder == null ? null : Path.GetDirectoryName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (root == null || !Directory.Exists(root)) return [];
        return [.. Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase).Select(Open).OfType<LevelArchive>()];
    }

    /// <summary>The archive holding <paramref name="name"/> (a file name, or a path's end such as default/region.dat), or null.</summary>
    private string? Locate(string name)
    {
        // Copies and Assets Browser previews read a level from several threads.
        lock (_where)
        {
            if (_where.TryGetValue(name, out var known)) return known;
            string? found = _archives.FirstOrDefault(a => PsarcRanges.Size(a, name) >= 0);
            _where[name] = found;
            return found;
        }
    }

    public long Size(string name) => Locate(name) is { } archive ? PsarcRanges.Size(archive, name) : -1;

    public byte[]? Read(string name)
    {
        if (Locate(name) is not { } archive) return null;
        long size = PsarcRanges.Size(archive, name);
        return size < 0 || size > int.MaxValue ? null : PsarcRanges.Read(archive, name, 0, (int)size);
    }

    public byte[]? Read(string name, long start, int length) =>
        Locate(name) is { } archive ? PsarcRanges.Read(archive, name, start, length) : null;

    /// <summary>The level's regions: the folders that hold a gp_prius.dat.</summary>
    public IReadOnlyList<string> Regions()
    {
        var regions = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string archive in _archives)
            foreach (string path in PsarcRanges.List(archive))
                if (path.EndsWith("/gp_prius.dat", StringComparison.OrdinalIgnoreCase))
                {
                    string dir = path[..path.LastIndexOf('/')];
                    regions.Add(dir[(dir.LastIndexOf('/') + 1)..]);
                }
        return [.. regions];
    }

    /// <summary>Changes when an archive of the level is written: their sizes and write times.</summary>
    public long Stamp()
    {
        long stamp = 17;
        foreach (string archive in _archives)
        {
            var info = new FileInfo(archive);
            stamp = stamp * 31 + info.Length;
            stamp = stamp * 31 + info.LastWriteTimeUtc.Ticks;
        }
        return stamp;
    }
}

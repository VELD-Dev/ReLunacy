using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using ReLunacy.Engine.Assets.Collision;
using ReLunacy.Engine.Importing;
using ReLunacy.Engine.Loading.IO;

namespace ReLunacy.Engine.Packing;

/// <summary>A Moby or Tie class read from another level, with the shaders and textures of it the level lacks.</summary>
public sealed class AssetCopy
{
    public PendingMobyClass? Moby { get; init; }
    public PendingTieClass? Tie { get; init; }
    /// <summary>Shaders the level does not have (each with the textures of it the level does not have).</summary>
    public List<PendingShader> Shaders { get; } = [];
    public List<string> Notes { get; } = [];
    /// <summary>Why nothing was copied; the rest is then empty.</summary>
    public string? Problem { get; init; }
}

/// <summary>What the level holds and has queued, so a copy brings only what is missing.</summary>
public sealed class CopyTarget
{
    /// <summary>The level's own files (<c>FileManager.ReadOriginal</c>).</summary>
    public required Func<string, byte[]?> Read { get; init; }
    public IReadOnlyList<PendingShader> PendingShaders { get; init; } = [];
    public IReadOnlyList<ulong> PendingClasses { get; init; } = [];
    /// <summary>The ids of textures queued apart from a shader (a model import's).</summary>
    public IReadOnlyList<uint> PendingTextureIds { get; init; } = [];
}

/// <summary>
/// Reads a Moby or Tie class out of another level of the same game for <see cref="MobyClassRegistrar"/> /
/// <see cref="TieClassRegistrar"/>. New-engine assets are self-contained IGHW containers, so each travels as it is: the class, its
/// shaders (0x5600), their textures (0x5A00 ids, mip 0 from highmips.dat and the rest from textures.dat) and a Moby's animset
/// (0xD100 +0x50), each only when the level lacks it. A texture id that neither level lists is the game's shared pool and is left
/// as it is. A Tie gets a new TUID (the level's Tie table must stay sorted) and keeps the source region's collision meshes.
/// </summary>
public static class AssetCopier
{
    private const uint ShaderPointers = 0x1D100, TextureMeta = 0x1D140, TexturePointers = 0x1D180, HighmipPointers = 0x1D1C0;
    private const uint TiePointers = 0x1D300, MobyPointers = 0x1D600, AnimsetPointers = 0x1D700;

    public static AssetCopy CopyMoby(LevelArchive source, ulong tuid, CopyTarget target, uint gameplayClass = 0, byte[]? defaultBlock = null)
    {
        try
        {
            var src = new Source(source);
            byte[] container = src.Asset(MobyPointers, "mobys.dat", tuid) ?? throw new InvalidDataException("the class is not in its level");
            byte[] lookup = target.Read("assetlookup.dat") ?? throw new InvalidDataException("assetlookup.dat not found");
            if (Pointers(lookup, MobyPointers).Any(p => p.Tuid == tuid) || target.PendingClasses.Contains(tuid))
                throw new InvalidDataException("the level already has this class");
            var record = IghwRelayout.Find(IghwRelayout.Sections(container), 0xD100) ?? throw new InvalidDataException("the class has no 0xD100");
            ulong animsetTuid = record.Size >= 0x58 ? BinaryPrimitives.ReadUInt64BigEndian(container.AsSpan(record.Offset + 0x50)) : 0;
            byte[]? animset = null;
            if (animsetTuid != 0 && !Pointers(lookup, AnimsetPointers).Any(p => p.Tuid == animsetTuid))
                animset = src.Asset(AnimsetPointers, "animsets.dat", animsetTuid) ?? throw new InvalidDataException($"its animset {animsetTuid:X16} is not in its level");

            var shaders = ShaderList(container);
            var copy = new AssetCopy
            {
                Moby = new PendingMobyClass
                {
                    Tuid = tuid,
                    Name = GameAssetName(container, 0xD200, $"Moby_{tuid:X}"),
                    Container = container,
                    AnimsetTuid = animsetTuid,
                    Animset = animset,
                    ShaderTuids = shaders,
                    Class = gameplayClass,
                    DefaultBlock = defaultBlock,
                    SourceLevel = source.Name,
                    Regions = [],
                },
            };
            CopyShaders(src, shaders, target, lookup, copy);
            return copy;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException)
        {
            return new AssetCopy { Problem = e.Message };
        }
    }

    public static AssetCopy CopyTie(LevelArchive source, ulong tuid, CopyTarget target, IEnumerable<ulong> takenTuids)
    {
        try
        {
            var src = new Source(source);
            byte[] container = src.Asset(TiePointers, "ties.dat", tuid) ?? throw new InvalidDataException("the class is not in its level");
            byte[] lookup = target.Read("assetlookup.dat") ?? throw new InvalidDataException("assetlookup.dat not found");
            var secs = IghwRelayout.Sections(container);
            var def = IghwRelayout.Find(secs, 0x3400) ?? throw new InvalidDataException("the class has no 0x3400");
            if (def.Size < 0x70) throw new InvalidDataException("the class's 0x3400 is too short");

            // A new TUID: the Tie table is sorted and new classes go at its end.
            ulong fresh = TieClassRegistrar.FreshTuid(target.Read, takenTuids.Concat(target.PendingClasses), target.PendingShaders.Select(s => s.Tuid));
            container = (byte[])container.Clone();
            BinaryPrimitives.WriteUInt64BigEndian(container.AsSpan(def.Offset + 0x68), fresh);

            int primitives = container[def.Offset + 0x0F], lightmapped = 0;
            var prims = IghwRelayout.Find(secs, 0x3300);
            if (prims != null && primitives > 0)
            {
                int stride = prims.Size / primitives;
                for (int i = 0; i < primitives && stride >= 0x10; i++)
                    if ((container[prims.Offset + i * stride + 0x0E] & 1) != 0) lightmapped++;
            }
            float F(int at) => BinaryPrimitives.ReadSingleBigEndian(container.AsSpan(def.Offset + at));
            var shaders = ShaderList(container);
            var render = new TieClassResult
            {
                Bytes = container,
                Tuid = fresh,
                Name = GameAssetName(container, 0x3410, $"Tie_{tuid:X}"),
                ShaderTuids = [.. shaders],
                PrimitiveCount = primitives,
                VertexCount = (int)(BinaryPrimitives.ReadUInt32BigEndian(container.AsSpan(def.Offset + 0x18)) / 20),
                LightmappedPrimitives = lightmapped,
                Sphere = new Vector4(F(0x30), F(0x34), F(0x38), F(0x3C)),
            };
            var collision = TieCollision(src, tuid, out string? note);
            var copy = new AssetCopy { Tie = new PendingTieClass { Render = render, Collision = collision, Regions = [] } };
            if (note != null) copy.Notes.Add(note);
            CopyShaders(src, shaders, target, lookup, copy);
            return copy;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException)
        {
            return new AssetCopy { Problem = e.Message };
        }
    }

    /// <summary>Queues a copy in <paramref name="region"/> for the next save and lists it in the level's libraries, its shaders staged
    /// so it draws as it will in game. Returns the Moby or Tie class, or null when it could not be queued.</summary>
    public static object? Queue(AssetCopy copy, Scene.EntityRegion region, Loading.Readers.LevelReader reader, Rendering.AssetManager? assets)
    {
        if (copy.Problem != null) return null;
        var added = new List<PendingShader>();
        void Undo() { foreach (var s in added) region.RemovePendingShader(s.Tuid); }
        foreach (var shader in copy.Shaders)
        {
            if (!region.AddPendingShader(shader)) continue;
            added.Add(shader);
            try { reader.StageShader(shader); }
            catch (InvalidDataException e) { copy.Notes.Add($"shader {shader.Name} not shown ({e.Message})"); }
        }
        if (copy.Moby is { } moby)
        {
            if (!region.AddPendingMobyClass(moby)) { Undo(); return null; }
            var asset = reader.AddPendingMoby(moby);
            if (asset == null) { region.RemovePendingMobyClass(moby.Tuid); Undo(); return null; }
            assets?.GetOrBuildMoby(asset);
            return asset;
        }
        if (copy.Tie is { } tie)
        {
            if (!region.AddPendingTieClass(tie)) { Undo(); return null; }
            var asset = reader.AddPendingTie(tie);
            if (asset == null) { region.RemovePendingTieClass(tie.Tuid); Undo(); return null; }
            assets?.GetOrBuildTie(asset);
            return asset;
        }
        Undo();
        return null;
    }

    /// <summary>The source level's files, read once each.</summary>
    private sealed class Source(LevelArchive level)
    {
        private readonly Dictionary<string, byte[]?> _files = new(StringComparer.OrdinalIgnoreCase);
        public LevelArchive Level => level;
        public byte[] Lookup => File("assetlookup.dat") ?? throw new InvalidDataException("its level has no assetlookup.dat");

        public byte[]? File(string name)
        {
            if (!_files.TryGetValue(name, out var bytes)) _files[name] = bytes = level.Read(name);
            return bytes;
        }

        /// <summary>One container of a large file, read alone.</summary>
        public byte[]? Asset(uint table, string file, ulong tuid) =>
            Pointers(Lookup, table).FirstOrDefault(p => p.Tuid == tuid) is { Length: > 0 } p ? Range(file, p.Offset, p.Length) : null;

        public byte[] Range(string file, int offset, int length)
        {
            if (length == 0) return [];
            var bytes = level.Read(file, offset, length);
            if (bytes == null || bytes.Length != length) throw new InvalidDataException($"{file} of {level.Name} is shorter than its lookup says");
            return bytes;
        }
    }

    /// <summary>
    /// Queues the shaders of <paramref name="shaders"/> the level neither has nor queued, each with the textures it binds that are not in
    /// the level; a texture another queued shader already brings is shared, not copied twice. A shader binds a texture by the low half of
    /// its TUID, which levels reuse for other textures (165 ids over A Crack in Time's levels) and for the game's shared ones: a copied
    /// texture whose id this level already binds takes a fresh one (its TUID's high half, the name key, kept), written into the copied
    /// shader's 0x5A00 keys and 0x5D00 slots.
    /// </summary>
    private static void CopyShaders(Source src, IReadOnlyList<ulong> shaders, CopyTarget target, byte[] lookup, AssetCopy copy)
    {
        var have = Pointers(lookup, ShaderPointers).Select(p => p.Tuid).ToHashSet();
        have.UnionWith(target.PendingShaders.Select(s => s.Tuid));
        var levelTextures = Pointers(lookup, HighmipPointers).GroupBy(p => (uint)p.Tuid).ToDictionary(g => g.Key, g => g.First().Tuid);
        var queued = target.PendingShaders.SelectMany(s => s.Textures).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());

        // Every id this level binds or will: its textures, the shared ones its shaders name, the queued ones.
        var taken = new HashSet<uint>(levelTextures.Keys);
        if (target.Read("shaders.dat") is { } levelShaders)
            foreach (var (_, offset, length) in Pointers(lookup, ShaderPointers))
                if (offset >= 0 && offset + length <= levelShaders.Length) taken.UnionWith(BoundIds(levelShaders.AsSpan(offset, length)));
        taken.UnionWith(queued.Keys);
        taken.UnionWith(target.PendingShaders.SelectMany(s => s.OutsideTextureIds));
        taken.UnionWith(target.PendingTextureIds);

        var srcLookup = src.Lookup;
        var srcMeta = IghwRelayout.Find(IghwRelayout.Sections(srcLookup), TextureMeta);
        var srcLow = Pointers(srcLookup, TexturePointers);
        var srcHigh = Pointers(srcLookup, HighmipPointers);
        var renamed = new Dictionary<uint, PendingTexture>();
        int outside = 0, clashes = 0, shadowed = 0;
        foreach (ulong shaderTuid in shaders.Distinct())
        {
            if (have.Contains(shaderTuid)) continue;
            byte[] shader = src.Asset(ShaderPointers, "shaders.dat", shaderTuid) ?? throw new InvalidDataException($"shader {shaderTuid:X16} is not in its level");
            var textures = new List<PendingTexture>();
            var shared = new HashSet<uint>();
            var ids = new Dictionary<uint, uint>();
            Dictionary<uint, uint>? paths = null;
            foreach (uint bound in BoundIds(shader).Distinct())
            {
                uint id = bound;
                int index = srcHigh.FindIndex(p => (uint)p.Tuid == id);
                // As the game looks a texture up: by its id, else by its path's CRC, the high half of a TUID. Bound by its id from here on.
                if (index < 0 && (paths ??= SlotPaths(shader)).TryGetValue(bound, out uint path) && (index = srcHigh.FindIndex(p => (uint)(p.Tuid >> 32) == path)) >= 0)
                    ids[bound] = id = (uint)srcHigh[index].Tuid;
                if (index < 0 || srcMeta == null || index >= srcMeta.Size / 4 || index >= srcLow.Count)
                {
                    // The game's shared pool, which no level lists: bound as it is.
                    if (levelTextures.ContainsKey(id)) shadowed++;
                    shared.Add(id);
                    outside++;
                    continue;
                }
                ulong full = srcHigh[index].Tuid;
                if (levelTextures.TryGetValue(id, out ulong held) && held == full) continue;
                if (renamed.TryGetValue(id, out var again)) { textures.Add(again); ids[bound] = again.Id; continue; }
                if (queued.TryGetValue(id, out var same) && same.Tuid == full) { textures.Add(same); continue; }

                var texture = ReadTexture(src, srcLookup.AsSpan(srcMeta.Offset + 4 * index, 4), srcLow[index], srcHigh[index]);
                if (!taken.Add(id))
                {
                    uint fresh = id;
                    while (fresh is 0 or 0xFFFFFFFF || !taken.Add(fresh)) fresh = fresh * 1664525u + 1013904223u;
                    texture = new PendingTexture { Tuid = full & 0xFFFFFFFF00000000UL | fresh, Copied = true, Texture = texture.Texture };
                    renamed[id] = texture;
                    ids[bound] = fresh;
                    clashes++;
                }
                textures.Add(texture);
                queued[texture.Id] = texture;
            }
            var pending = new PendingShader
            {
                Tuid = shaderTuid,
                Name = ShaderName(shader) is { Length: > 0 } name ? name : $"Shader_{shaderTuid:X}",
                Bytes = ids.Count > 0 ? WithTextureIds(shader, ids) : shader,
                Regions = [],
                TemplateTuid = shaderTuid,
                Candidate = new TieShaderCandidate { Tuid = shaderTuid },
                Copied = true,
            };
            pending.Candidate.DisplayName = pending.Name;
            pending.Candidate.FullName = pending.Name;
            pending.Textures.AddRange(textures);
            pending.OutsideTextureIds.UnionWith(shared);
            copy.Shaders.Add(pending);
            have.Add(shaderTuid);
        }
        if (outside > 0) copy.Notes.Add($"{outside} texture(s) from the game's shared textures");
        if (clashes > 0) copy.Notes.Add($"{clashes} texture(s) given a new id, theirs being taken here");
        if (shadowed > 0) copy.Notes.Add($"{shadowed} shared texture id(s) name a texture of this level instead");
    }

    /// <summary>The texture ids a shader binds (0x5A00 keys).</summary>
    private static List<uint> BoundIds(ReadOnlySpan<byte> shader)
    {
        var list = new List<uint>();
        var keys = IghwRelayout.Find(IghwRelayout.Sections(shader), 0x5A00);
        for (int k = 0; keys != null && k < keys.Size / 8; k++) list.Add(BinaryPrimitives.ReadUInt32BigEndian(shader[(keys.Offset + 8 * k)..]));
        return list;
    }

    /// <summary>The path CRC of each texture id a shader's 0x5D00 slots bind.</summary>
    private static Dictionary<uint, uint> SlotPaths(byte[] shader)
    {
        var paths = new Dictionary<uint, uint>();
        if (IghwRelayout.Find(IghwRelayout.Sections(shader), 0x5D00) is not { Size: > 0x10 } refs) return paths;
        int count = (refs.Size - 0x10) / 8;
        for (int s = 0; s < count; s++)
        {
            uint id = BinaryPrimitives.ReadUInt32BigEndian(shader.AsSpan(refs.Offset + 0x10 + 4 * s));
            uint name = BinaryPrimitives.ReadUInt32BigEndian(shader.AsSpan(refs.Offset + 0x10 + 4 * (count + s)));
            if (name == 0 || name >= shader.Length) continue;
            var path = shader.AsSpan((int)name);
            int end = path.IndexOf((byte)0);
            if (end > 0) paths.TryAdd(id, InsomniacCrc32.Compute(path[..end]));
        }
        return paths;
    }

    /// <summary>The shader with texture ids changed in its 0x5A00 keys and its 0x5D00 slots (+0x10, one u32 per slot; the slots and their
    /// name pointers fill the rest of the record, 8 bytes a slot).</summary>
    private static byte[] WithTextureIds(byte[] shader, IReadOnlyDictionary<uint, uint> ids)
    {
        byte[] bytes = (byte[])shader.Clone();
        var sections = IghwRelayout.Sections(bytes);
        void Swap(int at)
        {
            if (ids.TryGetValue(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at)), out uint fresh)) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), fresh);
        }
        if (IghwRelayout.Find(sections, 0x5A00) is { } keys)
            for (int k = 0; k < keys.Size / 8; k++) Swap(keys.Offset + 8 * k);
        if (IghwRelayout.Find(sections, 0x5D00) is { Size: > 0x10 } refs)
            for (int s = 0; s < (refs.Size - 0x10) / 8; s++) Swap(refs.Offset + 0x10 + 4 * s);
        return bytes;
    }

    private static PendingTexture ReadTexture(Source src, ReadOnlySpan<byte> meta, (ulong Tuid, int Offset, int Length) low, (ulong Tuid, int Offset, int Length) high)
    {
        byte[] resident = src.Range("textures.dat", low.Offset, low.Length);
        byte[] mip0 = src.Range("highmips.dat", high.Offset, high.Length);
        return new PendingTexture
        {
            Tuid = high.Tuid,
            Copied = true,
            Texture = new EncodedTexture
            {
                Name = $"Texture_{high.Tuid:X}",
                Format = meta[0],
                MipCount = meta[1],
                Width = 1 << meta[2],
                Height = 1 << meta[3],
                Chain = [.. mip0, .. resident],
                Mip0Size = mip0.Length,
            },
        };
    }

    /// <summary>The class's collision meshes in the first region of its level whose collision.dat lists it, as cooked chunks (class
    /// space, as the registrar writes them for an import). Primitive sets are left out.</summary>
    private static CollisionCookResult? TieCollision(Source src, ulong tuid, out string? note)
    {
        note = null;
        foreach (string region in src.Level.Regions())
        {
            byte[]? file = src.Level.Read($"{region}/collision.dat");
            if (file == null) continue;
            var section = IghwRelayout.Find(IghwRelayout.Sections(file), 0x2900);
            if (section == null) continue;
            byte[] payload = file.AsSpan(section.Offset, section.Size).ToArray();
            var collision = LevelCollision.ReadNewEngine(payload);
            if (collision == null) continue;
            int owner = -1;
            for (int i = 0; i < collision.TieClassTuids.Count; i++)
                if (collision.TieClassTuids[i] == tuid) { owner = i; break; }
            if (owner < 0) continue;

            var chunks = new List<CookedCollisionChunk>();
            var seen = new HashSet<CollisionShape>();
            Matrix4x4? first = null;
            int primitiveSets = 0;
            foreach (var instance in collision.Instances)
            {
                if (!instance.IsTie || instance.Id != owner) continue;
                first ??= instance.Transform;
                if (!TieClassCollision.MatricesMatch(instance.Transform, first.Value) || !seen.Add(instance.Shape)) continue;
                if (instance.Shape is not CollisionMesh mesh) { primitiveSets++; continue; }
                if (instance.RecordOffset < 0 || mesh.Offset < 0) continue;
                int shapeSize = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(instance.RecordOffset + 0x24));
                int paletteAt = mesh.Offset + shapeSize;
                if (paletteAt + 4 > payload.Length) continue;
                int n = (int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(paletteAt));
                int paletteBytes = IghwRelayout.Align(4 + 4 * n, 16);
                if (n > 16 || paletteAt + paletteBytes > payload.Length) continue;
                var palette = new uint[n];
                for (int i = 0; i < n; i++) palette[i] = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(paletteAt + 4 + 4 * i));
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                foreach (var p in mesh.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                var centre = (min + max) * 0.5f;
                chunks.Add(new CookedCollisionChunk
                {
                    Data = payload.AsSpan(mesh.Offset, shapeSize + paletteBytes).ToArray(),
                    ShapeSize = shapeSize,
                    VertexCount = mesh.Positions.Length,
                    TriangleCount = mesh.TriangleCount,
                    Palette = palette,
                    Positions = mesh.Positions,
                    Min = min,
                    Max = max,
                    Sphere = new Vector4(centre, Vector3.Distance(centre, max)),
                });
            }
            if (primitiveSets > 0) note = $"{primitiveSets} collision primitive set(s) not copied";
            return chunks.Count == 0 ? null : new CollisionCookResult { Chunks = chunks };
        }
        return null;
    }

    /// <summary>A container's material slots (0x5600, u64 each).</summary>
    private static List<ulong> ShaderList(byte[] container)
    {
        var list = new List<ulong>();
        var s = IghwRelayout.Find(IghwRelayout.Sections(container), 0x5600);
        for (int i = 0; s != null && i < s.Size / 8; i++) list.Add(BinaryPrimitives.ReadUInt64BigEndian(container.AsSpan(s.Offset + 8 * i)));
        return list;
    }

    private static string GameAssetName(byte[] container, uint id, string fallback)
    {
        var s = IghwRelayout.Find(IghwRelayout.Sections(container), id);
        return Assets.Browser.GameAssetCatalog.ShortName(s == null ? "" : CString(container, s.Offset), fallback);
    }

    /// <summary>A shader resource's name (0x5D00 +0x08 points at it).</summary>
    private static string ShaderName(byte[] shader)
    {
        var refs = IghwRelayout.Find(IghwRelayout.Sections(shader), 0x5D00);
        if (refs == null || refs.Size < 0x0C) return "";
        int pointer = BinaryPrimitives.ReadInt32BigEndian(shader.AsSpan(refs.Offset + 8));
        return pointer > 0 && pointer < shader.Length ? CString(shader, pointer) : "";
    }

    private static string CString(byte[] bytes, int at)
    {
        if (at < 0 || at >= bytes.Length) return "";
        int end = Array.IndexOf(bytes, (byte)0, at);
        return Encoding.ASCII.GetString(bytes, at, (end < 0 ? bytes.Length : end) - at);
    }

    private static List<(ulong Tuid, int Offset, int Length)> Pointers(byte[] lookup, uint id)
    {
        var list = new List<(ulong, int, int)>();
        var s = IghwRelayout.Find(IghwRelayout.Sections(lookup), id);
        for (int i = 0; s != null && i < s.Size / 16; i++)
        {
            var e = lookup.AsSpan(s.Offset + 16 * i);
            list.Add((BinaryPrimitives.ReadUInt64BigEndian(e), BinaryPrimitives.ReadInt32BigEndian(e[8..]), BinaryPrimitives.ReadInt32BigEndian(e[12..])));
        }
        return list;
    }
}

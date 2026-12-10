using System.Buffers.Binary;

namespace ReLunacy.Engine.Packing;

// Moby classes of other levels (MobyClassRegistrar), and the region lists a copied class needs its shaders in.
public static partial class TieAppender
{
    private const uint MobyPointers = 0x1D600, MobyMasks = 0x1D601, AnimsetPointers = 0x1D700, AnimsetMasks = 0x1D701;
    private const uint RegionMobys = 0x1C600, RegionAnimsets = 0x1C700;
    private const int StatsAnimsets = 0x20, StatsMobys = 0x24;

    internal static MobyClassRegistration RegisterMobyClasses(Func<string, byte[]?> read, IReadOnlyList<PendingMobyClass> classes)
    {
        var level = new Level { Read = read };
        var result = new MobyClassRegistration();
        foreach (var pending in classes.OrderBy(c => c.Tuid))
        {
            // A refusal must leave the files as they were.
            var snapshot = new Dictionary<string, byte[]>(level.Files, StringComparer.OrdinalIgnoreCase);
            var changed = new HashSet<string>(level.Changed, StringComparer.OrdinalIgnoreCase);
            try
            {
                string how = RegisterMoby(level, pending);
                result.Registered.Add(pending.Tuid);
                result.Changes.Add($"Moby class {pending.Name} copied from {pending.SourceLevel} ({how})");
            }
            catch (Exception e) when (e is Refusal or InvalidDataException)
            {
                level.Files.Clear();
                foreach (var (k, v) in snapshot) level.Files[k] = v;
                level.Changed.Clear();
                level.Changed.UnionWith(changed);
                result.Refused.Add((pending, e.Message));
            }
        }
        if (result.Registered.Count == 0) return result;

        // The resident pool grows with the class and animset files, as it does with ties.dat.
        long growth = 0;
        foreach (string name in new[] { "mobys.dat", "animsets.dat" })
            if (level.Changed.Contains(name))
                growth += IghwRelayout.Align(level.Files[name].Length, 0x80) - IghwRelayout.Align(level.OriginalLength[name], 0x80);
        if (growth > 0)
        {
            byte[] stats = (byte[])level.Files["assetstats.dat"].Clone();
            int at = StatsOffset(stats) + StatsResident;
            BinaryPrimitives.WriteUInt32BigEndian(stats.AsSpan(at), (uint)(BinaryPrimitives.ReadUInt32BigEndian(stats.AsSpan(at)) + growth));
            level.Set("assetstats.dat", stats);
        }
        UpdateToc(level, result.Problems);
        foreach (string name in level.Changed) result.Files[name] = level.Files[name];
        return result;
    }

    private static string RegisterMoby(Level level, PendingMobyClass pending)
    {
        byte[] bytes = pending.Container;
        var record = IghwRelayout.Find(IghwRelayout.Sections(bytes), 0xD100) ?? throw new Refusal("the class has no 0xD100 record");
        if (record.Size < 0xB8 || BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(record.Offset + 0xB0)) != pending.Tuid)
            throw new Refusal("the class's own TUID (0xD100 +0xB0) is not the pending class's");
        if (pending.Regions.Count == 0) throw new Refusal("the class has no region to load in");

        byte[] lookup = level.Get("assetlookup.dat") ?? throw new Refusal("assetlookup.dat not found");
        var used = new HashSet<ulong>();
        foreach (var sec in IghwRelayout.Sections(lookup).Where(x => x.Id is >= 0x1D100 and < 0x1DC00 && (x.Id & 0xFF) == 0 && x.Size % 16 == 0))
            foreach (var p in Pointers(lookup, sec.Id)) used.Add(p.Tuid);
        if (used.Contains(pending.Tuid)) throw new Refusal($"TUID {pending.Tuid:X16} is already in use in this level");
        var shaderTuids = Pointers(lookup, ShaderPointers).Select(p => p.Tuid).ToHashSet();
        foreach (ulong shader in pending.ShaderTuids.Distinct())
            if (!shaderTuids.Contains(shader)) throw new Refusal($"shader {shader:X16} is not in assetlookup 0x1D100");

        var regions = pending.Regions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        uint mask = 0;
        foreach (string region in regions)
        {
            byte[] regionFile = level.Get($"{region}/region.dat") ?? throw new Refusal($"{region}/region.dat not found");
            if (IghwRelayout.Find(IghwRelayout.Sections(regionFile), RegionMobys) == null) throw new Refusal($"{region}/region.dat has no 0x1C600");
            mask |= RegionBit(level, region);
        }
        foreach (string region in regions) EnsureRegionShaders(level, pending.ShaderTuids, region);

        // The animset: the level's own when it has it, else the copied one.
        string animset = "no animset";
        if (pending.AnimsetTuid != 0)
        {
            lookup = level.Get("assetlookup.dat")!;
            if (Pointers(lookup, AnimsetPointers).Any(p => p.Tuid == pending.AnimsetTuid)) animset = "the level's animset";
            else if (pending.Animset != null)
            {
                AppendSorted(level, "animsets.dat", AnimsetPointers, AnimsetMasks, pending.AnimsetTuid, pending.Animset, mask);
                animset = "its animset";
            }
            else throw new Refusal($"its animset {pending.AnimsetTuid:X16} is not in this level and was not copied");
            foreach (string region in regions) AddToRegionList(level, region, RegionAnimsets, pending.AnimsetTuid, sorted: true, StatsAnimsets);
            ExtendMask(level, AnimsetPointers, AnimsetMasks, pending.AnimsetTuid, mask);
        }

        AppendSorted(level, "mobys.dat", MobyPointers, MobyMasks, pending.Tuid, bytes, mask);
        foreach (string region in regions) AddToRegionList(level, region, RegionMobys, pending.Tuid, sorted: false, StatsMobys);
        return $"{pending.ShaderTuids.Distinct().Count()} shader(s), {animset}";
    }

    /// <summary>Appends a container to <paramref name="file"/> (0x80 aligned) and inserts its lookup row and region bits where the TUID
    /// sorts.</summary>
    private static void AppendSorted(Level level, string file, uint pointersId, uint masksId, ulong tuid, byte[] container, uint mask)
    {
        byte[] payload = level.Get(file) ?? throw new Refusal($"{file} not found");
        int at = IghwRelayout.Align(payload.Length, 0x80);
        var grown = new byte[IghwRelayout.Align(at + container.Length, 0x80)];
        payload.CopyTo(grown, 0);
        container.CopyTo(grown, at);
        level.Set(file, grown);

        byte[] lookup = level.Get("assetlookup.dat")!;
        var pointers = Pointers(lookup, pointersId);
        var masks = Masks(lookup, masksId).ToList();
        if (IghwRelayout.Find(IghwRelayout.Sections(lookup), pointersId) == null || IghwRelayout.Find(IghwRelayout.Sections(lookup), masksId) == null)
            throw new Refusal($"assetlookup has no 0x{pointersId:X} / 0x{masksId:X}");
        if (masks.Count != pointers.Count) throw new Refusal($"assetlookup 0x{pointersId:X} and 0x{masksId:X} differ in length");
        int index = pointers.FindIndex(p => p.Tuid > tuid);
        if (index < 0) index = pointers.Count;
        pointers.Insert(index, (tuid, at, container.Length));
        masks.Insert(index, mask);
        level.Set("assetlookup.dat", IghwRelayout.Relayout(lookup, new Dictionary<uint, byte[]>
        {
            [pointersId] = PointerBytes(pointers),
            [masksId] = MaskBytes(masks),
        }));
    }

    /// <summary>Sets the region bits of an asset the level already has.</summary>
    private static void ExtendMask(Level level, uint pointersId, uint masksId, ulong tuid, uint mask)
    {
        byte[] lookup = level.Get("assetlookup.dat")!;
        var pointers = Pointers(lookup, pointersId);
        var masks = Masks(lookup, masksId);
        int index = pointers.FindIndex(p => p.Tuid == tuid);
        if (index < 0 || index >= masks.Length || (masks[index] & mask) == mask) return;
        masks[index] |= mask;
        level.Set("assetlookup.dat", IghwRelayout.Relayout(lookup, new Dictionary<uint, byte[]> { [masksId] = MaskBytes([.. masks]) }));
    }

    /// <summary>Adds <paramref name="tuid"/> to a region.dat TUID list (inserted where it sorts, or at the end of a list whose order
    /// others index) and raises its assetstats peak and the region.dat buffer (+0x08).</summary>
    private static void AddToRegionList(Level level, string region, uint id, ulong tuid, bool sorted, int statsField)
    {
        string name = $"{region}/region.dat";
        byte[] regionFile = level.Get(name) ?? throw new Refusal($"{name} not found");
        if (IghwRelayout.Find(IghwRelayout.Sections(regionFile), id) == null) throw new Refusal($"{name} has no 0x{id:X}");
        var list = TuidList(regionFile, id);
        if (list.Contains(tuid)) return;
        list = sorted ? [.. list.Append(tuid).Order()] : [.. list, tuid];
        var payload = new byte[8 * list.Length];
        for (int i = 0; i < list.Length; i++) BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(8 * i), list[i]);
        byte[] regionFile2 = IghwRelayout.Relayout(regionFile, new Dictionary<uint, byte[]> { [id] = payload });
        level.Set(name, regionFile2);

        byte[] stats = (byte[])(level.Get("assetstats.dat") ?? throw new Refusal("assetstats.dat not found")).Clone();
        int statsAt = StatsOffset(stats);
        BinaryPrimitives.WriteUInt32BigEndian(stats.AsSpan(statsAt + statsField),
            Math.Max(BinaryPrimitives.ReadUInt32BigEndian(stats.AsSpan(statsAt + statsField)), (uint)list.Length));
        BinaryPrimitives.WriteUInt32BigEndian(stats.AsSpan(statsAt + StatsRegionSize),
            Math.Max(BinaryPrimitives.ReadUInt32BigEndian(stats.AsSpan(statsAt + StatsRegionSize)), (uint)IghwRelayout.Align(regionFile2.Length, 0x80)));
        level.Set("assetstats.dat", stats);
    }

    /// <summary>Lists the level's shaders <paramref name="shaders"/> in <paramref name="region"/>'s 0x1C100 where they are missing, with
    /// the region's bit on them and on the textures they bind (assetlookup 0x1D101, 0x1D181): a class that loads in a region needs its
    /// shaders there. A shader the level does not have is left to the caller.</summary>
    private static void EnsureRegionShaders(Level level, IEnumerable<ulong> shaders, string region)
    {
        byte[] lookup = level.Get("assetlookup.dat") ?? throw new Refusal("assetlookup.dat not found");
        var pointers = Pointers(lookup, ShaderPointers);
        byte[] regionFile = level.Get($"{region}/region.dat") ?? throw new Refusal($"{region}/region.dat not found");
        var have = TuidList(regionFile, RegionShaders).ToHashSet();
        var missing = shaders.Distinct().Where(s => !have.Contains(s) && pointers.Any(p => p.Tuid == s)).ToList();
        if (missing.Count == 0) return;
        uint bit = RegionBit(level, region);
        byte[] shadersFile = level.Get("shaders.dat") ?? throw new Refusal("shaders.dat not found");
        var bound = new HashSet<uint>();
        foreach (ulong shader in missing)
        {
            AddToRegionList(level, region, RegionShaders, shader, sorted: true, StatsShaders);
            ExtendMask(level, ShaderPointers, ShaderMasks, shader, bit);
            var (_, offset, length) = pointers.First(p => p.Tuid == shader);
            var resource = shadersFile.AsSpan(offset, length);
            var keys = IghwRelayout.Find(IghwRelayout.Sections(resource), 0x5A00);
            if (keys != null)
                for (int i = 0; i < keys.Size / 8; i++) bound.Add(BinaryPrimitives.ReadUInt32BigEndian(resource[(keys.Offset + 8 * i)..]));
        }
        ExtendTextureMasks(level, Pointers(level.Get("assetlookup.dat")!, HighmipPointers), bound, bit);
    }
}

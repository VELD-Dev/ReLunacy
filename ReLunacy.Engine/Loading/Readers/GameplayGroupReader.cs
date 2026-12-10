using System.Buffers.Binary;
using ReLunacy.Engine.Assets.LevelElements;
using ReLunacy.Engine.Loading.IO;

namespace ReLunacy.Engine.Loading.Readers;

/// <summary>
/// What gp_prius.dat says about its volumes besides their shapes: the editor layer each was placed in,
/// the Clue a volume is the shape of (with the Clue's settings), and the Areas and Scents that list it.
/// The instance families are named by the handle types of the region's own instances.lua (moby_handle,
/// path_handle, volume_handle, clue_handle, controller_handle, scent_handle, area_handle, pod_handle),
/// whose counts match the sections one for one (krell_canyon: 1614 / 416 / 960 + 313 / 313 / 868 / 61 /
/// 216 / 189). Each has its records and a 0x10-byte metadata section (TUID, name, layer):
///
///   0x25048 / 0x2504C  Mobys          0x2506C / 0x25070  controllers
///   0x25050 / 0x25054  paths          0x2508C / 0x25090  Scents: +0x00 Clue list, +0x04 its count
///   0x2505C / 0x25060  volumes        0x25080 / 0x25084  Areas: +0x00 paths, +0x04 volumes, +0x08 / +0x0A counts
///   0x25064 / 0x25068  Clues          0x25074 / 0x25078  Pods (Mobys)
///   0x25008            layers: a name at +0x00, indexed by the metadata's +0x0C ("gameplay", "cameras"...)
///
/// A Clue: +0x00 reference to its volume, +0x04 / +0x08 its settings in 0x25020 (absolute offset, size),
/// +0x0C its class. Its settings are the class's struct, starting with the class number; on All 4 One and
/// Into the Nexus wrapped in an IGHW of their own, the struct in 0x2501C and the references it makes in a
/// 0x25022 pool of its own, a reference field holding that entry's offset in the block.
///
/// A reference is four bytes, in one of two forms:
///  - A Crack in Time: two u16, (type &lt;&lt; 8 | layer, 0xF000 | index), the index counting that type's
///    instances within that layer in section order - the same (layer, index) instances.lua writes as
///    handle:new(layer, index).
///  - All 4 One, Into the Nexus: a file offset into the reference pool 0x25022, whose 0x10-byte entries are
///    (TUID, u32 type, 0).
/// The types are 0 Moby, 1 path, 2 volume, 3 Clue, 4 controller, 5 Scent, 6 Area (x4 in A Crack in Time's
/// form). PROVEN: every Clue lands on the volume named after it or "generatedVolumeForClue_" + it
/// (krell_canyon 313, zolar_forest 56, creature_collector 319, haunted_city 161); every list entry of those
/// levels' Areas, Scents and Pods, and every reference in their Clues' settings, resolves to an instance of
/// a sensible kind (a ClueGrindRail's rail path, a ClueCameraField's camera controller, a ClueRespawn's Area).
/// </summary>
public static class GameplayGroupReader
{
    private const uint LayerSection = 0x25008, PropertySection = 0x25020, ReferencePoolSection = 0x25022;
    private const uint ClueSection = 0x25064, AreaSection = 0x25080, ScentSection = 0x2508C;
    private const uint InnerStructSection = 0x2501C, InnerPoolSection = 0x25022;

    /// <summary>The instance kinds in reference-type order, with their metadata sections.</summary>
    private static readonly (string Kind, uint Metadata)[] Kinds =
    [
        ("Moby", 0x2504C), ("Path", 0x25054), ("Volume", 0x25060), ("Clue", 0x25068),
        ("Controller", 0x25070), ("Scent", 0x25090), ("Area", 0x25084), ("Pod", 0x25078),
    ];
    private const int MobyKind = 0, VolumeKind = 2, ClueKind = 3, ScentKind = 5, AreaKind = 6;

    private sealed class Index
    {
        public readonly List<(ulong Tuid, string Name, ushort Layer)>[] Instances = new List<(ulong, string, ushort)>[Kinds.Length];
        public readonly Dictionary<ushort, List<int>>[] ByLayer = new Dictionary<ushort, List<int>>[Kinds.Length];
        public readonly Dictionary<ulong, int>[] ByTuid = new Dictionary<ulong, int>[Kinds.Length];
        public bool Pooled;

        /// <summary>A Crack in Time's form: the runtime handle (kind &lt;&lt; 26 | layer &lt;&lt; 16 | 0xF000 | index),
        /// as the QForce loader builds it at EBOOT 0x007724F0 (Fianshoo's ReLunacy Resurgence).</summary>
        public (int Kind, int Index) Inline(ushort a, ushort b)
        {
            int kind = a >> 10;
            if ((b & 0xF000) != 0xF000 || kind >= Kinds.Length) return (-1, -1);
            return ByLayer[kind].TryGetValue((ushort)(a & 0x3FF), out var list) && (b & 0x0FFF) < list.Count
                ? (kind, list[b & 0x0FFF]) : (-1, -1);
        }

        public (int Kind, int Index) Pooled16(ReadOnlySpan<byte> entry)
        {
            ulong tuid = BinaryPrimitives.ReadUInt64BigEndian(entry);
            uint kind = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            return kind < Kinds.Length && ByTuid[kind].TryGetValue(tuid, out int index) ? ((int)kind, index) : (-1, -1);
        }

        public string NameOf((int Kind, int Index) r) => Instances[r.Kind][r.Index].Name;

        /// <summary>An instance's handle in A Crack in Time's form, or null when it does not fit one.</summary>
        public uint? Handle((int Kind, int Index) r)
        {
            ushort layer = Instances[r.Kind][r.Index].Layer;
            int place = ByLayer[r.Kind][layer].IndexOf(r.Index);
            return layer > 0x3FF || place is < 0 or > 0xFFF ? null : (uint)(((r.Kind << 10) | layer) << 16) | 0xF000u | (uint)place;
        }

        /// <summary>The (TUID, kind) a pool entry needs to name the instance a handle names; null when it names none, or one
        /// whose TUID another instance of its kind shares (a TUID could not tell them apart).</summary>
        public (ulong Tuid, uint Kind)? Target(uint handle)
        {
            var (kind, index) = Inline((ushort)(handle >> 16), (ushort)handle);
            if (kind < 0) return null;
            ulong tuid = Instances[kind][index].Tuid;
            return Instances[kind].Count(m => m.Tuid == tuid) == 1 ? (tuid, (uint)kind) : null;
        }
    }

    /// <summary>
    /// A region's settings blocks as the editor holds them, for a writer to compare with and write back: the class struct,
    /// with every pooled reference (All 4 One, Into the Nexus) as the handle word A Crack in Time's form would hold, and
    /// what a handle word names.
    /// </summary>
    public sealed class SettingsForm
    {
        private readonly IGFile _prius;
        private readonly Index _index;

        internal SettingsForm(IGFile prius)
        {
            _prius = prius;
            _index = BuildIndex(prius);
        }

        /// <summary>Whether the region's references are pool entries (All 4 One, Into the Nexus).</summary>
        public bool Pooled => _index.Pooled;

        /// <summary>The class struct of the block at <paramref name="offset"/> as the editor holds it.</summary>
        public byte[] Struct(uint offset, uint size) => ReadSettingsBlock(_prius, _index, offset, size).Struct;

        /// <summary>The (TUID, kind) of the instance a handle word names, or null.</summary>
        public (ulong Tuid, uint Kind)? Target(uint handle) => _index.Target(handle);
    }

    public static SettingsForm FormOf(IGFile prius) => new(prius);

    public static void Annotate(IGFile prius, IReadOnlyList<Volume> volumes, IReadOnlyList<ushort> volumeGroups, Games.GameId? game = null)
    {
        try
        {
            var layers = ReadLayers(prius);
            var index = BuildIndex(prius);
            for (int i = 0; i < volumes.Count && i < volumeGroups.Count; i++)
                volumes[i].Layer = volumeGroups[i] < layers.Count ? layers[volumeGroups[i]] : null;

            // The instance the reference at a file offset names.
            (int Kind, int Index) Resolve(uint offset) => ResolveAt(prius, index, offset);
            // Volumes are read in section order, which is the index's order.
            Volume? VolumeAt(uint offset) => Resolve(offset) is (VolumeKind, var i) && i < volumes.Count ? volumes[i] : null;

            // Clues: each is a volume with a class and its settings.
            var clueMeta = index.Instances[ClueKind];
            var clueVolumes = new Volume?[clueMeta.Count];
            var clueClasses = new uint[clueMeta.Count];
            var clueSettings = new (byte[] Struct, List<ClueReference> References, bool Shared)[clueMeta.Count];
            var clues = prius.QuerySection(ClueSection);
            if (clues.id == ClueSection && clues.length >= 0x10)
                for (int i = 0; i < clueMeta.Count && i < clues.count; i++)
                {
                    uint record = clues.offset + (uint)i * clues.length;
                    prius.sh.Seek(record + 0x04);
                    uint settings = prius.sh.ReadUInt32(), size = prius.sh.ReadUInt32();
                    clueClasses[i] = prius.sh.ReadUInt32();
                    clueVolumes[i] = VolumeAt(record);
                    clueSettings[i] = ReadSettings(prius, index, settings, size);
                }
            var classNames = clueClasses.Distinct().ToDictionary(c => c,
                c => ClueClasses.Name(c, clueMeta.Where((_, i) => clueClasses[i] == c).Select(m => m.Name), game));
            for (int i = 0; i < clueMeta.Count; i++)
                if (clueVolumes[i] is { } volume)
                    volume.Clue = new VolumeClue(clueClasses[i], clueMeta[i].Name, classNames[clueClasses[i]])
                    {
                        Tuid = clueMeta[i].Tuid,
                        Index = i,
                        Settings = clueSettings[i].Struct ?? [],
                        References = clueSettings[i].References ?? [],
                        SharedSettings = clueSettings[i].Shared,
                    };

            // Areas: their volumes list.
            var areaMeta = index.Instances[AreaKind];
            var areas = prius.QuerySection(AreaSection);
            if (areas.id == AreaSection && areas.length >= 0x0C)
                for (int i = 0; i < areaMeta.Count && i < areas.count; i++)
                {
                    prius.sh.Seek(areas.offset + (uint)i * areas.length + 0x04);
                    uint list = prius.sh.ReadUInt32();
                    prius.sh.Seek(areas.offset + (uint)i * areas.length + 0x0A);
                    ushort count = prius.sh.ReadUInt16();
                    foreach (uint reference in References(prius, list, count))
                        if (VolumeAt(reference) is { } volume)
                        {
                            if (!volume.Areas.Contains(areaMeta[i].Name)) volume.Areas.Add(areaMeta[i].Name);
                            if (!volume.AreaIndexes.Contains(i)) volume.AreaIndexes.Add(i);
                        }
                }

            // Scents: their Clues, and through them the Clues' volumes.
            var scentMeta = index.Instances[ScentKind];
            var scents = prius.QuerySection(ScentSection);
            if (scents.id == ScentSection && scents.length >= 0x08)
                for (int i = 0; i < scentMeta.Count && i < scents.count; i++)
                {
                    prius.sh.Seek(scents.offset + (uint)i * scents.length);
                    uint list = prius.sh.ReadUInt32(), count = prius.sh.ReadUInt32();
                    foreach (uint reference in References(prius, list, count))
                        if (Resolve(reference) is (ClueKind, var clue) && clueVolumes[clue] is { } volume)
                        {
                            if (!volume.Scents.Contains(scentMeta[i].Name)) volume.Scents.Add(scentMeta[i].Name);
                            if (!volume.ScentIndexes.Contains(i)) volume.ScentIndexes.Add(i);
                        }
                }

            int clued = volumes.Count(v => v.Clue != null);
            Console.WriteLine($"Volumes: {volumes.Count} ({clued} Clues in {classNames.Count} classes), {layers.Count} layers, " +
                              $"{areaMeta.Count} areas, {scentMeta.Count} scents.");
        }
        catch (Exception ex)
        {
            // Annotations only: the volumes themselves are already read.
            Console.WriteLine($"Volumes: could not read their Clues, Areas and Scents: {ex.Message}");
        }
    }

    /// <summary>The region's instances as its references name them (see <see cref="GameplayReferences"/>).</summary>
    public static GameplayReferences ReadReferences(IGFile prius)
    {
        try
        {
            var index = BuildIndex(prius);
            return new GameplayReferences(true, index.Pooled,
                Kinds.Select((k, i) => (k.Kind, (IReadOnlyList<(string Name, ushort Layer)>)index.Instances[i].Select(m => (m.Name, m.Layer)).ToList())).ToList());
        }
        catch (Exception ex)
        {
            Console.WriteLine($"References: could not be indexed: {ex.Message}");
            return GameplayReferences.None;
        }
    }

    private static Index BuildIndex(IGFile prius)
    {
        var index = new Index { Pooled = prius.QuerySection(ReferencePoolSection).id == ReferencePoolSection };
        for (int k = 0; k < Kinds.Length; k++)
        {
            var list = ReadMetadata(prius, Kinds[k].Metadata);
            index.Instances[k] = list;
            index.ByLayer[k] = [];
            index.ByTuid[k] = [];
            for (int i = 0; i < list.Count; i++)
            {
                if (!index.ByLayer[k].TryGetValue(list[i].Layer, out var layer)) index.ByLayer[k][list[i].Layer] = layer = [];
                layer.Add(i);
                index.ByTuid[k].TryAdd(list[i].Tuid, i);
            }
        }
        return index;
    }

    /// <summary>A Clue's settings: the class struct (unwrapped from its own IGHW where it has one), and the
    /// fields of it that reference other instances.</summary>
    /// <summary>Where the class struct of a settings block starts in the file (what <see cref="VolumeClue.Settings"/>
    /// and <see cref="GameplayController.Settings"/> hold): the block itself on A Crack in Time, the 0x2501C section
    /// of the block's own IGHW on All 4 One and Into the Nexus. -1 when the block holds none.</summary>
    public static long SettingsStructOffset(ReadOnlySpan<byte> file, uint offset, uint size)
    {
        if (offset == 0 || size < 4 || offset + (long)size > file.Length) return -1;
        var span = file.Slice((int)offset, (int)size);
        if (span.Length < 0x10 || BinaryPrimitives.ReadUInt32BigEndian(span) != 0x49474857) return offset;
        uint sections = BinaryPrimitives.ReadUInt32BigEndian(span[0x08..]);
        for (uint s = 0; s < sections && 0x20 + s * 0x10 <= span.Length; s++)
        {
            var header = span[(int)(0x10 + s * 0x10)..];
            if (BinaryPrimitives.ReadUInt32BigEndian(header) == InnerStructSection)
                return offset + BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        }
        return -1;
    }

    /// <summary>The section of class-default settings blocks: one per (kind, class), shared by every instance that
    /// was not edited away from it. The other settings blocks (0x25020) are private to one instance.</summary>
    private const uint SharedSettingsSection = 0x25030;

    /// <summary>Whether a settings block at <paramref name="offset"/> lies in the class-default section.</summary>
    private static bool InSharedSection(IGFile prius, uint offset)
    {
        var section = prius.QuerySection(SharedSettingsSection);
        if (section.id != SharedSettingsSection || offset == 0) return false;
        long end = section.offset + (long)section.length * Math.Max(section.count, 1u);
        return offset >= section.offset && offset < end;
    }

    private static (byte[] Struct, List<ClueReference> References, bool Shared) ReadSettings(IGFile prius, Index index, uint offset, uint size)
    {
        var (body, references) = ReadSettingsBlock(prius, index, offset, size);
        return (body, references, InSharedSection(prius, offset));
    }

    private static (byte[] Struct, List<ClueReference> References) ReadSettingsBlock(IGFile prius, Index index, uint offset, uint size)
    {
        var references = new List<ClueReference>();
        if (offset == 0 || size < 4 || offset + (long)size > prius.sh.BaseStream.Length) return ([], references);
        byte[] block = prius.sh.ReadFromOffset((int)size, offset);
        var span = block.AsSpan();

        if (block.Length >= 0x10 && BinaryPrimitives.ReadUInt32BigEndian(span) == 0x49474857) // "IGHW"
        {
            uint sections = BinaryPrimitives.ReadUInt32BigEndian(span[0x08..]);
            (uint Offset, uint Length) structSection = default, pool = default;
            var extra = new List<(uint Offset, uint Length)>();
            for (uint s = 0; s < sections && 0x20 + s * 0x10 <= block.Length; s++)
            {
                var header = span[(int)(0x10 + s * 0x10)..];
                uint id = BinaryPrimitives.ReadUInt32BigEndian(header);
                var range = (BinaryPrimitives.ReadUInt32BigEndian(header[4..]), BinaryPrimitives.ReadUInt32BigEndian(header[8..]));
                if (id == InnerStructSection) structSection = range;
                else if (id == InnerPoolSection) pool = range;
                else extra.Add(range);
            }
            if (structSection.Length == 0 || structSection.Offset + structSection.Length > block.Length) return ([], references);
            byte[] body = span.Slice((int)structSection.Offset, (int)structSection.Length).ToArray();
            // No pool: references are inline, as in a flat block. A Crack in Time wraps Moby settings this way
            // (a beam's +0x80, a landing pad's +0x84: the volume the ship lands in).
            if (pool.Length == 0)
            {
                for (int w = 4; w + 4 <= body.Length; w += 4)
                {
                    var target = index.Inline(BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(w)), BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(w + 2)));
                    if (target.Kind >= 0) references.Add(new ClueReference(w, Kinds[target.Kind].Kind, index.NameOf(target), target.Index));
                }
                ReadLists(span, sections, structSection, extra, index, references);
            }
            else
            {
                // A field naming a pool entry is shown as the handle word of what the entry names: the editor reads and
                // writes references in that one form, and a save writes the entry (GpPriusDocument.WritePooledStruct).
                var fixups = Packing.GpPriusDocument.InnerFixups(span);
                for (int w = 4; w + 4 <= body.Length; w += 4)
                {
                    uint value = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(w));
                    if (value < pool.Offset || value >= pool.Offset + pool.Length || (value - pool.Offset) % 0x10 != 0
                        || value + 0x0C > block.Length || !fixups.Contains((int)structSection.Offset + w)) continue;
                    var target = index.Pooled16(span[(int)value..]);
                    if (target.Kind < 0) continue;
                    references.Add(new ClueReference(w, Kinds[target.Kind].Kind, index.NameOf(target), target.Index));
                    if (index.Handle(target) is { } handle) BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(w), handle);
                }
            }
            return (body, references);
        }

        for (int w = 4; w + 4 <= block.Length; w += 4)
        {
            var target = index.Inline(BinaryPrimitives.ReadUInt16BigEndian(span[w..]), BinaryPrimitives.ReadUInt16BigEndian(span[(w + 2)..]));
            if (target.Kind >= 0) references.Add(new ClueReference(w, Kinds[target.Kind].Kind, index.NameOf(target), target.Index));
        }
        return (block, references);
    }

    /// <summary>
    /// The references in the lists a settings block keeps outside its class struct, in its extra data (A Crack in
    /// Time: a SoundEnvironment's volumes +0x28, a SoundEmitter's environments +0x18, a dropship's actions +0x1218).
    /// Such a list's pointer is a struct field listed in the block's own fix-up table (after the sections and their
    /// PADn filler: a count, then offsets in the block); it holds the list's offset in the block, the element count
    /// is the word before, and the elements fill the rest of that extra-data section. Every word of an element that
    /// names an instance is taken, as <see cref="ClueReference.Item"/> of the pointer field.
    /// </summary>
    private static void ReadLists(ReadOnlySpan<byte> block, uint sections, (uint Offset, uint Length) structSection,
        List<(uint Offset, uint Length)> extra, Index index, List<ClueReference> references)
    {
        long at = 0x10 + sections * 0x10L;
        foreach (var (offset, length) in extra.Append(structSection)) at = Math.Max(at, offset + (long)length);
        while (at + 4 <= block.Length && block[(int)at] == 'P' && block[(int)at + 1] == 'A' && block[(int)at + 2] == 'D') at += 4;
        if (at + 4 > block.Length) return;
        uint fixups = BinaryPrimitives.ReadUInt32BigEndian(block[(int)at..]);
        if (at + 4 + fixups * 4L > block.Length) return;
        for (uint f = 0; f < fixups; f++)
        {
            uint location = BinaryPrimitives.ReadUInt32BigEndian(block[(int)(at + 4 + f * 4)..]);
            if (location < structSection.Offset || location + 4 > structSection.Offset + structSection.Length) continue;
            uint list = BinaryPrimitives.ReadUInt32BigEndian(block[(int)location..]);
            var section = extra.FirstOrDefault(e => list >= e.Offset + 4 && list <= e.Offset + e.Length);
            if (section.Length == 0) continue;
            uint count = BinaryPrimitives.ReadUInt32BigEndian(block[(int)(list - 4)..]);
            uint end = section.Offset + section.Length;
            if (count == 0 || end - list < count * 4) continue;
            uint size = (end - list) / count & ~3u;
            for (uint item = 0; item < count; item++)
                for (uint w = 0; w < size; w += 4)
                {
                    uint word = list + item * size + w;
                    var target = index.Inline(BinaryPrimitives.ReadUInt16BigEndian(block[(int)word..]), BinaryPrimitives.ReadUInt16BigEndian(block[(int)(word + 2)..]));
                    if (target.Kind >= 0)
                        references.Add(new ClueReference((int)(location - structSection.Offset), Kinds[target.Kind].Kind, index.NameOf(target), target.Index, (int)item));
                }
        }
    }

    private const uint ControllerSection = 0x2506C;
    /// <summary>The camera controller classes found by the naming rule over krell_canyon, zolar_forest,
    /// creature_collector and haunted_city - the same numbers in all three games - so that a level with few
    /// of one (krell_canyon's four 0x402, two of them named cam...) still gets them.</summary>
    private static readonly HashSet<uint> KnownCameraClasses = [0xD2, 0x333, 0x360, 0x402, 0x631, 0xAB5];
    private const int ControllerKind = 4;

    /// <summary>
    /// The region's controllers (gp_prius 0x2506C; see <see cref="GameplayController"/>), each flagged a
    /// camera or not. Nothing names the controller classes next to their numbers, and the numbers differ
    /// between games, so a class counts as a camera's when most of the level's controllers of that class
    /// are named after one: "cam..." or "CamArg...", or it is one of <see cref="KnownCameraClasses"/> (creature_collector: 0x631 is 95 CamArgBlendable of 96,
    /// 0x360 the CamArgFixed / goldboltcam / wall_kick_cam ones, 0xD2 and 0x402 the cinematic cam_...;
    /// FX, sound and spawner controllers are never named so).
    /// </summary>
    public static List<GameplayController> ReadControllers(IGFile prius, Games.GameId? game = null)
    {
        var controllers = new List<GameplayController>();
        try
        {
            var layers = ReadLayers(prius);
            var index = BuildIndex(prius);
            var meta = index.Instances[ControllerKind];
            var section = prius.QuerySection(ControllerSection);
            if (section.id != ControllerSection || section.length < 0x2C) return controllers;
            var classes = new uint[meta.Count];
            var settingsOf = new (byte[] Struct, List<ClueReference> References, bool Shared)[meta.Count];
            var records = new (System.Numerics.Vector3 Position, System.Numerics.Vector3 Rotation, System.Numerics.Vector3 Scale)[meta.Count];
            for (int i = 0; i < meta.Count && i < section.count; i++)
            {
                uint record = section.offset + (uint)i * section.length;
                prius.sh.Seek(record);
                uint settings = prius.sh.ReadUInt32(), size = prius.sh.ReadUInt32();
                var position = new System.Numerics.Vector3(prius.sh.ReadSingle(), prius.sh.ReadSingle(), prius.sh.ReadSingle());
                var rotation = new System.Numerics.Vector3(prius.sh.ReadSingle(), prius.sh.ReadSingle(), prius.sh.ReadSingle());
                var scale = new System.Numerics.Vector3(prius.sh.ReadSingle(), prius.sh.ReadSingle(), prius.sh.ReadSingle());
                records[i] = (position, rotation, scale);
                classes[i] = ReadClass(prius, settings, size);
                settingsOf[i] = ReadSettings(prius, index, settings, size);
            }

            static bool CameraNamed(string name) =>
                name.StartsWith("cam", StringComparison.OrdinalIgnoreCase) || name.Contains("CamArg", StringComparison.OrdinalIgnoreCase);
            var cameraClasses = Enumerable.Range(0, meta.Count).GroupBy(i => classes[i])
                .Where(g => GameClassNames.Name(game, g.Key) is { } name
                    ? name.StartsWith("CamArg", StringComparison.Ordinal)
                    : KnownCameraClasses.Contains(g.Key) || g.Count(i => CameraNamed(meta[i].Name)) * 2 > g.Count())
                .Select(g => g.Key).ToHashSet();

            for (int i = 0; i < meta.Count && i < section.count; i++)
                controllers.Add(new GameplayController
                {
                    Tuid = meta[i].Tuid,
                    Name = meta[i].Name,
                    Index = i,
                    Layer = meta[i].Layer < layers.Count ? layers[meta[i].Layer] : null,
                    Class = classes[i],
                    ClassName = GameClassNames.Name(game, classes[i]),
                    Settings = settingsOf[i].Struct ?? [],
                    References = settingsOf[i].References ?? [],
                    SharedSettings = settingsOf[i].Shared,
                    Position = records[i].Position,
                    Rotation = records[i].Rotation,
                    Scale = records[i].Scale,
                    IsCamera = cameraClasses.Contains(classes[i]),
                });
            Console.WriteLine($"Controllers: {controllers.Count}, {controllers.Count(c => c.IsCamera)} cameras " +
                              $"(classes {string.Join(", ", cameraClasses.Select(c => $"0x{c:X}"))}).");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Controllers: could not be read: {ex.Message}");
        }
        return controllers;
    }

    private const uint PathSection = 0x25050, PathPointSection = 0x25058;
    private const uint PodSection = 0x25074, SquadronSection = 0x250A0, SquadronMetadataSection = 0x250A4;
    private const int PathKind = 1, PodKind = 7;

    /// <summary>The region's paths with their points (see <see cref="GameplayPath"/>).</summary>
    public static List<GameplayPath> ReadPaths(IGFile prius)
    {
        var paths = new List<GameplayPath>();
        try
        {
            var layers = ReadLayers(prius);
            var meta = ReadMetadata(prius, Kinds[PathKind].Metadata);
            var section = prius.QuerySection(PathSection);
            if (section.id != PathSection || section.length < 0x10) return paths;
            long end = prius.sh.BaseStream.Length;
            for (int i = 0; i < meta.Count && i < section.count; i++)
            {
                prius.sh.Seek(section.offset + (uint)i * section.length);
                uint first = prius.sh.ReadUInt32();
                prius.sh.ReadUInt32();
                float length = prius.sh.ReadSingle();
                byte closed = prius.sh.ReadByte(), kind = prius.sh.ReadByte();
                ushort count = prius.sh.ReadUInt16();
                var points = new List<GameplayPathPoint>(count);
                if (first != 0 && first + count * 0x10L <= end)
                {
                    prius.sh.Seek(first);
                    for (int k = 0; k < count; k++)
                        points.Add(new GameplayPathPoint(
                            new System.Numerics.Vector3(prius.sh.ReadSingle(), prius.sh.ReadSingle(), prius.sh.ReadSingle()),
                            prius.sh.ReadSingle()));
                }
                paths.Add(new GameplayPath
                {
                    Tuid = meta[i].Tuid,
                    Name = meta[i].Name,
                    Index = i,
                    Layer = meta[i].Layer < layers.Count ? layers[meta[i].Layer] : null,
                    Length = length,
                    Closed = closed != 0,
                    Kind = kind,
                    Points = points,
                });
            }

            // Areas: their paths list (0x25088, the half of an Area's lists before its volumes).
            var index = BuildIndex(prius);
            var areas = prius.QuerySection(AreaSection);
            if (areas.id == AreaSection && areas.length >= 0x0C)
                for (int i = 0; i < index.Instances[AreaKind].Count && i < areas.count; i++)
                {
                    prius.sh.Seek(areas.offset + (uint)i * areas.length);
                    uint list = prius.sh.ReadUInt32();
                    prius.sh.Seek(areas.offset + (uint)i * areas.length + 0x08);
                    ushort count = prius.sh.ReadUInt16();
                    foreach (uint reference in References(prius, list, count))
                        if (ResolveAt(prius, index, reference) is (PathKind, var p) && p < paths.Count && !paths[p].AreaIndexes.Contains(i))
                            paths[p].AreaIndexes.Add(i);
                }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Paths: could not be read: {ex.Message}");
        }
        return paths;
    }

    /// <summary>The region's Pods, their Mobys resolved to names (see <see cref="GameplayGroup"/>).</summary>
    public static List<GameplayGroup> ReadPods(IGFile prius)
    {
        var pods = new List<GameplayGroup>();
        try
        {
            var layers = ReadLayers(prius);
            var index = BuildIndex(prius);
            var meta = index.Instances[PodKind];
            var section = prius.QuerySection(PodSection);
            if (section.id != PodSection || section.length < 0x08) return pods;
            for (int i = 0; i < meta.Count && i < section.count; i++)
            {
                prius.sh.Seek(section.offset + (uint)i * section.length);
                uint list = prius.sh.ReadUInt32(), count = prius.sh.ReadUInt32();
                var names = new List<string>();
                var tuids = new List<ulong>();
                foreach (uint reference in References(prius, list, count))
                {
                    var target = ResolveAt(prius, index, reference);
                    if (target.Kind < 0) continue;
                    names.Add(index.NameOf(target));
                    tuids.Add(index.Instances[target.Kind][target.Index].Tuid);
                }
                pods.Add(new GameplayGroup
                {
                    Tuid = meta[i].Tuid,
                    Name = meta[i].Name,
                    Layer = meta[i].Layer < layers.Count ? layers[meta[i].Layer] : null,
                    MemberNames = names,
                    MemberTuids = tuids,
                });
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Pods: could not be read: {ex.Message}");
        }
        return pods;
    }

    /// <summary>The region's Squadrons and the Tie placements they list (see <see cref="GameplayGroup"/>).</summary>
    public static List<GameplayGroup> ReadSquadrons(IGFile prius)
    {
        var squadrons = new List<GameplayGroup>();
        try
        {
            var layers = ReadLayers(prius);
            var meta = ReadMetadata(prius, SquadronMetadataSection);
            var section = prius.QuerySection(SquadronSection);
            if (section.id != SquadronSection || section.length < 0x08) return squadrons;
            long end = prius.sh.BaseStream.Length;
            for (int i = 0; i < meta.Count && i < section.count; i++)
            {
                prius.sh.Seek(section.offset + (uint)i * section.length);
                uint list = prius.sh.ReadUInt32(), count = prius.sh.ReadUInt32();
                var tuids = new List<ulong>();
                if (list != 0 && list + count * 0x10L <= end)
                    for (uint k = 0; k < count; k++)
                    {
                        prius.sh.Seek(list + k * 0x10);
                        tuids.Add(prius.sh.ReadUInt64());
                    }
                squadrons.Add(new GameplayGroup
                {
                    Tuid = meta[i].Tuid,
                    Name = meta[i].Name,
                    Layer = meta[i].Layer < layers.Count ? layers[meta[i].Layer] : null,
                    MemberTuids = tuids,
                });
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Squadrons: could not be read: {ex.Message}");
        }
        return squadrons;
    }

    /// <summary>The instance the reference at a file offset names, in either form.</summary>
    private static (int Kind, int Index) ResolveAt(IGFile prius, Index index, uint offset)
    {
        prius.sh.Seek(offset);
        if (!index.Pooled) return index.Inline(prius.sh.ReadUInt16(), prius.sh.ReadUInt16());
        uint entry = prius.sh.ReadUInt32();
        if (entry + 0x0CL > prius.sh.BaseStream.Length) return (-1, -1);
        return index.Pooled16(prius.sh.ReadFromOffset(0x0C, entry));
    }

    /// <summary>
    /// Each Moby instance's settings (the record's +0x0C offset and +0x10 size, as a Clue's): the class struct and the
    /// fields that name another instance, in record order. Identical blocks are stored once and shared (moon1a's and
    /// moon1c's landing pad beams). Empty for an instance without one.
    /// </summary>
    public static List<(byte[] Struct, List<ClueReference> References, bool Shared)> ReadMobySettings(IGFile prius)
    {
        var list = new List<(byte[], List<ClueReference>, bool)>();
        try
        {
            var index = BuildIndex(prius);
            var section = prius.QuerySection(0x25048);
            for (uint i = 0; i < section.count; i++)
            {
                prius.sh.Seek(section.offset + i * section.length + 0x0C);
                uint offset = prius.sh.ReadUInt32(), size = prius.sh.ReadUInt32();
                list.Add(ReadSettings(prius, index, offset, size));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Moby settings: could not be read: {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Each Moby instance's settings block, in record order, with every field naming an instance cleared: a pooled field (All 4 One,
    /// Into the Nexus) loses its entry, an inline one is zeroed, a list is emptied. For a block taken to another level, whose
    /// instances its references would name wrongly. Null for an instance without one.
    /// </summary>
    public static List<byte[]?> ReadMobyBlocksWithoutReferences(IGFile prius)
    {
        var list = new List<byte[]?>();
        var index = BuildIndex(prius);
        var section = prius.QuerySection(0x25048);
        for (uint i = 0; i < section.count; i++)
        {
            prius.sh.Seek(section.offset + i * section.length + 0x0C);
            uint offset = prius.sh.ReadUInt32(), size = prius.sh.ReadUInt32();
            if (offset == 0 || size < 4 || offset + (long)size > prius.sh.BaseStream.Length) { list.Add(null); continue; }
            byte[] block = prius.sh.ReadFromOffset((int)size, offset);
            var (_, references) = ReadSettingsBlock(prius, index, offset, size);
            list.Add(references.Count == 0 ? block : WithoutReferences(block, references));
        }
        return list;
    }

    private static byte[] WithoutReferences(byte[] block, List<ClueReference> references)
    {
        if (Packing.GpPriusDocument.InnerStruct(block) is not { } s)
        {
            foreach (var r in references.Where(r => !r.InList && r.Offset + 4 <= block.Length)) Array.Clear(block, r.Offset, 4);
            return block;
        }
        // A list: its count (the word before it) set to 0.
        foreach (var r in references.Where(r => r.InList).DistinctBy(r => r.Offset))
        {
            uint at = BinaryPrimitives.ReadUInt32BigEndian(block.AsSpan(s.Offset + r.Offset));
            if (at >= 4 && at <= block.Length) BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan((int)at - 4), 0);
        }
        byte[] wanted = block.AsSpan(s.Offset, s.Length).ToArray();
        foreach (var r in references.Where(r => !r.InList && r.Offset + 4 <= wanted.Length)) Array.Clear(wanted, r.Offset, 4);
        bool pooled = Packing.GpPriusDocument.InnerSections(block).Any(x => x.Id == Packing.GpPriusDocument.ReferencePool);
        if (pooled) return Packing.GpPriusDocument.WritePooledStruct(block, wanted, _ => null, []);
        wanted.CopyTo(block, s.Offset);
        return block;
    }

    /// <summary>The class number a settings block starts with (inside its own IGHW's 0x2501C where it has one).</summary>
    private static uint ReadClass(IGFile prius, uint offset, uint size)
    {
        if (offset == 0 || size < 4 || offset + (long)size > prius.sh.BaseStream.Length) return 0;
        byte[] block = prius.sh.ReadFromOffset((int)size, offset);
        var span = block.AsSpan();
        if (block.Length < 0x10 || BinaryPrimitives.ReadUInt32BigEndian(span) != 0x49474857)
            return BinaryPrimitives.ReadUInt32BigEndian(span);
        uint sections = BinaryPrimitives.ReadUInt32BigEndian(span[0x08..]);
        for (uint s = 0; s < sections && 0x20 + s * 0x10 <= block.Length; s++)
        {
            var header = span[(int)(0x10 + s * 0x10)..];
            if (BinaryPrimitives.ReadUInt32BigEndian(header) != InnerStructSection) continue;
            uint at = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            return at + 4 <= block.Length ? BinaryPrimitives.ReadUInt32BigEndian(span[(int)at..]) : 0;
        }
        return 0;
    }

    /// <summary>The level editor's layer names (0x25008), which the instances' metadata index; a zone is the layer
    /// of the same name (its art).</summary>
    public static List<string> ReadLayers(IGFile prius)
    {
        var section = prius.QuerySection(LayerSection);
        var layers = new List<string>();
        if (section.id != LayerSection || section.length == 0) return layers;
        for (uint i = 0; i < section.count; i++)
            layers.Add(prius.sh.ReadString(section.offset + i * section.length));
        return layers;
    }

    private static List<(ulong Tuid, string Name, ushort Layer)> ReadMetadata(IGFile prius, uint id)
    {
        var section = prius.QuerySection(id);
        var list = new List<(ulong, string, ushort)>();
        if (section.id != id || section.length < 0x10) return list;
        for (uint i = 0; i < section.count; i++)
        {
            prius.sh.Seek(section.offset + i * section.length);
            ulong tuid = prius.sh.ReadUInt64();
            uint name = prius.sh.ReadUInt32();
            ushort layer = prius.sh.ReadUInt16();
            list.Add((tuid, name != 0 ? prius.sh.ReadString(name) : string.Empty, layer));
        }
        return list;
    }

    /// <summary>The offsets of a list's references (four bytes each); empty when it lies outside the file.</summary>
    private static IEnumerable<uint> References(IGFile prius, uint offset, uint count)
    {
        if (offset == 0 || count == 0 || offset + count * 4L > prius.sh.BaseStream.Length) yield break;
        for (uint i = 0; i < count; i++)
            yield return offset + i * 4;
    }
}

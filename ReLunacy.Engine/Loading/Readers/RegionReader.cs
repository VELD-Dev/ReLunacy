using System.Numerics;
using ReLunacy.Engine.Assets.Geometry;
using ReLunacy.Engine.Assets.Interfaces;
using ReLunacy.Engine.Assets.Primitives;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Loading.Objects;
using ReLunacy.Engine.Loading.Objects.Instances;
using Volume = ReLunacy.Engine.Assets.LevelElements.Volume;
using VolumeShape = ReLunacy.Engine.Assets.LevelElements.VolumeShape;
using PathRoles = ReLunacy.Engine.Assets.LevelElements.PathRoles;

namespace ReLunacy.Engine.Loading.Readers;

public sealed class RegionReader
{
    private readonly FileManager _fileManager;
    private readonly AssetLibrary<Assets.Mobys.Moby> _mobys;
    private readonly Dictionary<ulong, Assets.Levels.Zone> _zones;
    private readonly DebugReader _debugReader;
    private readonly FallOfManGameplayReader? _fallOfManGameplay;

    /// <param name="mobys">The level's Moby classes; the ones a region places are read from it.</param>
    /// <param name="zones">The zones read so far; a region keeps those of its own list that are among them.</param>
    public RegionReader(FileManager fileManager, AssetLibrary<Assets.Mobys.Moby> mobys, Dictionary<ulong, Assets.Levels.Zone> zones, DebugReader debugReader)
    {
        _fileManager = fileManager ?? throw new ArgumentNullException(nameof(fileManager));
        _mobys = mobys ?? throw new ArgumentNullException(nameof(mobys));
        _zones = zones ?? throw new ArgumentNullException(nameof(zones));
        _debugReader = debugReader ?? throw new ArgumentNullException(nameof(debugReader));
        if (fileManager.IsFallOfMan && fileManager.igfiles.GetValueOrDefault("gameplay.dat") is { } gameplay)
        {
            var debug = fileManager.igfiles.GetValueOrDefault("debug.dat");
            if (debug?.QuerySection(FallOfManGameplayReader.DebugSection).id != FallOfManGameplayReader.DebugSection)
                debug = fileManager.OriginalDebugFile;
            _fallOfManGameplay = new FallOfManGameplayReader(gameplay, debug);
        }
    }

    public Assets.Levels.Region ReadRegion() => ReadAllRegions()[0];

    private Assets.Levels.Region ReadRegionOld(LevelLoadProgress? progress = null)
    {
        progress?.SetTotal(1);
        if (_fileManager.IsFallOfMan)
        {
            var region = ReadFallOfManRegion(null);
            progress?.Advance();
            return region;
        }

        IGFile gameplayFile = _fileManager.igfiles["gameplay.dat"]!;
        var gameplay = new OldGameplayReader(gameplayFile, _debugReader, Game);
        var mobyInstances = ReadMobyInstancesOld(gameplayFile, gameplay);
        var volumes = ReadVolumesOld(gameplayFile, _debugReader);
        // Clues, Areas and Scents go onto the volumes; paths, controllers and Pods are the region's.
        var old = gameplay.Read(volumes);

        progress?.Advance();
        return new Assets.Levels.Region(
            id: 0,
            mobyInstances: mobyInstances,
            volumes: volumes,
            zones: null, // Old engine has no zones in regions
            isOldEngine: true,
            name: "OldRegion")
        {
            Game = Game,
            Controllers = old.Controllers,
            Paths = old.Paths,
            Pods = old.Pods,
            References = old.References,
        };
    }

    internal List<string> ReadFallOfManGroupNames() => _fallOfManGameplay?.Groups.Select(group => group.Name).ToList() ?? [];

    internal Assets.Levels.Region ReadFallOfManRegion(string? name)
    {
        if (_fallOfManGameplay is not { Groups.Count: > 0 } source)
            return new Assets.Levels.Region(0, [], [], null, true, "OldRegion") { Game = Game };

        var group = source.Groups.FirstOrDefault(group => group.Name == (name ?? "default"));
        if (group.Offset == 0) group = source.Groups[0];
        var data = source.Read(group);
        var instances = FallOfManGeometry.ReadMobyInstances(_fileManager.igfiles["gameplay.dat"]!, group.Offset, _mobys,
            data.MobyNames, group == source.Groups[0] ? _debugReader : null);
        return new Assets.Levels.Region(0, instances, data.Volumes, null, true, group.Name)
        {
            Game = Game,
            Paths = data.Paths,
            Controllers = data.Controllers,
        };
    }

    /// <summary>Every region of the level, in the order gameplay.dat's name table lists them. New-engine
    /// levels routinely have several - All 4 One's are progression segments of one map (a_start, b_taxi,
    /// ... g_rooftops_2) that overlap in space and were never meant to be seen at once, which is what
    /// per-region render toggles exist for. The old engine has exactly one.</summary>
    /// <param name="progress">The level load's bar; the Region phase counts one item per region.</param>
    public List<Assets.Levels.Region> ReadAllRegions(LevelLoadProgress? progress = null) =>
        _fileManager.isOld ? [ReadRegionOld(progress)] : ReadAllRegionsNew(progress);

    private List<Assets.Levels.Region> ReadAllRegionsNew(LevelLoadProgress? progress = null)
    {
        if (!_fileManager.igfiles.TryGetValue("gameplay.dat", out IGFile? gameplay) || gameplay is null)
        {
            Console.WriteLine("Cannot find gameplay.dat.");
            return [new Assets.Levels.Region(0, [], [], [], false)];
        }

        // New engine: gameplay.dat only carries a string table of region names. The actual
        // moby/volume instance and zone-membership data lives in per-region files
        // (<regionName>/gp_prius.dat and <regionName>/region.dat), loaded lazily here.
        var regionNames = ReadRegionNames(gameplay);
        if (regionNames.Count == 0)
        {
            Console.WriteLine("No regions found in gameplay.dat's region string table.");
            return [new Assets.Levels.Region(0, [], [], [], false)];
        }

        var regions = new List<Assets.Levels.Region>(regionNames.Count);
        progress?.SetTotal(regionNames.Count);
        for (int i = 0; i < regionNames.Count; i++)
        {
            if (ReadOneRegionNew(regionNames[i], (ulong)(i + 1)) is { } region)
                regions.Add(region);
            progress?.Advance();
        }

        // A level whose every region failed to open still needs a region to hang its zones off, or
        // nothing downstream has anywhere to put them.
        if (regions.Count == 0)
            regions.Add(new Assets.Levels.Region(0, [], [], [], false, regionNames[0]));

        Console.WriteLine($"[Regions] {regions.Count}/{regionNames.Count} loaded: " +
            string.Join(", ", regions.Select(r => $"{r.Name} ({r.Zones.Count} zone(s), {r.MobyInstances.Count} moby instance(s))")));
        return regions;
    }

    /// <summary>One new-engine region: its Moby instances, volumes and the zones of its list that have
    /// been read. <paramref name="id"/> is its position in gameplay.dat's list, plus one.</summary>
    public Assets.Levels.Region? ReadOneRegionNew(string regionName, ulong id)
    {
        var prius = _fileManager.GetOrLoadIGFile($"{regionName}/gp_prius.dat");
        var region = _fileManager.GetOrLoadIGFile($"{regionName}/region.dat");

        if (prius is null || region is null)
        {
            Console.WriteLine($"Cannot find gp_prius.dat/region.dat for region '{regionName}'.");
            return null;
        }

        var newRegion = new Assets.Levels.Region(
            id: id,
            mobyInstances: ReadMobyInstancesNew(prius, region),
            volumes: ReadVolumesNew(prius, Game),
            zones: ReadZoneList(region),
            isOldEngine: false,
            name: regionName)
        {
            Game = Game,
            DefaultWaterCubeTuid = Game is Games.GameId.ACrackInTime or Games.GameId.Resistance2 ? CubemapReader.ReadAcitDefaultCubes(region).Water : 0,
            Controllers = GameplayGroupReader.ReadControllers(prius, Game),
            Paths = GameplayGroupReader.ReadPaths(prius),
            Pods = GameplayGroupReader.ReadPods(prius),
            Squadrons = GameplayGroupReader.ReadSquadrons(prius),
            Layers = GameplayGroupReader.ReadLayers(prius),
            References = GameplayGroupReader.ReadReferences(prius),
        };
        PathRoles.Assign(newRegion.Paths, newRegion.Volumes, newRegion.Controllers,
            newRegion.MobyInstances.OfType<PlacedInstance<IMoby>>().Where(m => m.References.Count > 0)
                .Select(m => (m.Name, m.Asset.Name?.Split('/')[^1].Split('.')[0] ?? "Moby", m.References)));
        Assets.LevelElements.ClueClasses.AssignVolumeRoles(newRegion.Volumes, Game, newRegion.Controllers);
        return newRegion;
    }

    /// <summary>
    /// Reads gameplay.dat's region-name string table (section 0x25000): its last 8 bytes are
    /// [regionCount, regionTableOffset], and regionTableOffset points to `regionCount` uint32
    /// name-string pointers - matches Legacy's Gameplay(AssetLoader) constructor exactly.
    /// </summary>
    internal static List<string> ReadRegionNames(IGFile gameplay)
    {
        var names = new List<string>();
        var stringTableSection = gameplay.QuerySection(0x25000);
        if (stringTableSection.count < 0x10)
            return names;

        gameplay.sh.Seek(stringTableSection.offset + stringTableSection.count - 0x10);
        uint regionCount = gameplay.sh.ReadUInt32();
        uint regionTableOffset = gameplay.sh.ReadUInt32();

        for (int i = 0; i < regionCount; i++)
        {
            gameplay.sh.Seek(regionTableOffset + 0x04 * i);
            names.Add(gameplay.sh.ReadString(gameplay.sh.ReadUInt32()));
        }

        return names;
    }

    /// <summary>The TUIDs of the zones a new-engine region lists (region.dat 0x1C010), read or not; null
    /// when its region.dat does not open.</summary>
    public List<ulong>? ReadZoneTuids(string regionName)
    {
        if (_fileManager.GetOrLoadIGFile($"{regionName}/region.dat") is not { } region) return null;
        var section = region.QuerySection(0x1C010);
        var tuids = new List<ulong>((int)section.count);
        region.sh.Seek(section.offset);
        for (int i = 0; i < section.count; i++)
            tuids.Add(region.sh.ReadUInt64());
        return tuids;
    }

    private List<IZone> ReadZoneList(IGFile region)
    {
        var zoneList = new List<IZone>();
        var zoneRefsSection = region.QuerySection(0x1C010);

        region.sh.Seek(zoneRefsSection.offset);
        for (int i = 0; i < zoneRefsSection.count; i++)
        {
            ulong zoneTuid = region.sh.ReadUInt64();
            if (_zones.TryGetValue(zoneTuid, out var zone))
                zoneList.Add(zone);
        }

        return zoneList;
    }

    private List<IPlacedInstance<IMoby>> ReadMobyInstancesOld(IGFile gameplayFile, OldGameplayReader gameplay)
    {
        var mobyInstances = new List<IPlacedInstance<IMoby>>();
        var mobyInstanceSection = gameplayFile.QuerySection(MobyInstanceOld.ID);

        if (mobyInstanceSection.count == 0)
            return mobyInstances;

        for (int i = 0; i < mobyInstanceSection.count; i++)
        {
            long record = mobyInstanceSection.offset + (long)i * mobyInstanceSection.length;
            gameplayFile.sh.Seek(record);
            var legacyInstance = MobyInstanceOld.Read(gameplayFile.sh);

            if (_mobys.Get(legacyInstance.mobyIndex) is { } moby)
            {
                var transform = new Transform3D(legacyInstance.position, legacyInstance.rotation, legacyInstance.scale);
                // debug.dat instance names (when present) are matched by array position, not by tuid.
                string name = _debugReader.GetMobyInstanceName(i) ?? $"Moby_{legacyInstance.mobyIndex:X4}_Instance_{i}";
                // 0 or negative in the file means unlimited - normalize to -1 so callers only
                // ever need to check "< 0 = unlimited".
                float displayDistance = legacyInstance.displayDist <= 0 ? -1f : legacyInstance.displayDist;
                float updateDistance = legacyInstance.updateDist <= 0 ? -1f : legacyInstance.updateDist;
                // The class struct and the instances it names, read only: no old-engine save writes them.
                var (settings, references) = gameplay.ReadMobySettings(record);
                mobyInstances.Add(new PlacedInstance<IMoby>(moby, transform, (ulong)i, 0, name, displayDistance, updateDistance)
                {
                    Settings = settings,
                    References = references,
                    GameplayIndex = i,
                });
            }
        }

        return mobyInstances;
    }

    private List<IPlacedInstance<IMoby>> ReadMobyInstancesNew(IGFile prius, IGFile region)
    {
        var mobyInstances = new List<IPlacedInstance<IMoby>>();
        // Instances, their names, and volumes all live in gp_prius.dat - region.dat only carries
        // the region-local moby-index lookup table and zone membership/names.
        var mobyInstanceSection = prius.QuerySection(MobyInstanceNew.ID);

        if (mobyInstanceSection.count == 0)
            return mobyInstances;

        // Moby prototypes are resolved through a region-local mobyIndex -> TUID lookup table in
        // region.dat (section 0x1C600, 8 bytes/entry), not the global assetlookup.dat pointer table.
        var mobyLookupSection = region.QuerySection(0x1C600);

        var mobyMetadataSection = prius.QuerySection(InstanceMetadata.MobyInstMetadataID);
        var metadatas = new InstanceMetadata[mobyMetadataSection.count];
        var metadataNames = new string?[mobyMetadataSection.count];
        if (mobyMetadataSection.count > 0)
        {
            prius.sh.Seek(mobyMetadataSection.offset);
            for (int i = 0; i < mobyMetadataSection.count; i++)
            {
                metadatas[i] = new InstanceMetadata(prius.sh);
                // ReadString(offset) seeks into the string pool and leaves the stream there -
                // save/restore the sequential position so the next record read isn't drifted.
                if (metadatas[i].namePointer != 0)
                {
                    long nextRecordPos = prius.sh.BaseStream.Position;
                    metadataNames[i] = prius.sh.ReadString(metadatas[i].namePointer);
                    prius.sh.Seek(nextRecordPos);
                }
            }
        }

        // Read before the records: it seeks around the file.
        var settings = GameplayGroupReader.ReadMobySettings(prius);

        // The table is grouped by ascending layer: an instance's index in its layer counts from the layer's first.
        var layerFirst = new Dictionary<ushort, int>();
        for (int i = 0; i < metadatas.Length; i++)
            layerFirst.TryAdd(metadatas[i].group, i);

        prius.sh.Seek(mobyInstanceSection.offset);
        for (int i = 0; i < mobyInstanceSection.count; i++)
        {
            prius.sh.Seek(mobyInstanceSection.offset + (long)i * MobyInstanceNew.Size);
            var legacyInstance = MobyInstanceNew.Read(prius.sh);

            IMoby? moby = null;
            if (mobyLookupSection.count > 0 && legacyInstance.mobyIndex < mobyLookupSection.count)
            {
                region.sh.Seek(mobyLookupSection.offset + 0x08 * legacyInstance.mobyIndex);
                ulong mobyTUID = region.sh.ReadUInt64();
                moby = _mobys.Get(mobyTUID);
            }

            if (moby != null)
            {
                var transform = new Transform3D(legacyInstance.position, legacyInstance.rotation, legacyInstance.scale);

                ulong instanceTUID = i < metadatas.Length ? metadatas[i].TUID : (ulong)i;
                ushort group = i < metadatas.Length ? metadatas[i].group : (ushort)0;
                string name = i < metadataNames.Length && metadataNames[i] != null
                    ? metadataNames[i]!
                    : $"Moby_{legacyInstance.mobyIndex:X4}_Instance_{i}";

                float displayDistance = legacyInstance.displayDist <= 0 ? -1f : legacyInstance.displayDist;
                float updateDistance = legacyInstance.updateDist <= 0 ? -1f : legacyInstance.updateDist;
                mobyInstances.Add(new PlacedInstance<IMoby>(moby, transform, instanceTUID, group, name, displayDistance, updateDistance)
                {
                    Settings = i < settings.Count ? settings[i].Struct : [],
                    References = i < settings.Count ? settings[i].References : [],
                    SharedSettings = i < settings.Count && settings[i].Shared,
                    GameplayIndex = i,
                    Bangles = legacyInstance.Bangles,
                    BangleSet = legacyInstance.BangleSet,
                    LayerIndex = i < metadatas.Length ? i - layerFirst[group] : -1,
                });
            }
        }

        return mobyInstances;
    }

    private static Matrix4x4 ReadMatrix4x4(StreamHelper sh) => new(
        sh.ReadSingle(), sh.ReadSingle(), sh.ReadSingle(), sh.ReadSingle(),
        sh.ReadSingle(), sh.ReadSingle(), sh.ReadSingle(), sh.ReadSingle(),
        sh.ReadSingle(), sh.ReadSingle(), sh.ReadSingle(), sh.ReadSingle(),
        sh.ReadSingle(), sh.ReadSingle(), sh.ReadSingle(), sh.ReadSingle());

    private static List<Volume> ReadVolumesOld(IGFile gameplayFile, DebugReader debugReader)
    {
        var volumeSection = gameplayFile.QuerySection(0x7740);
        var volumes = new Volume[volumeSection.count];
        for (int i = 0; i < volumeSection.count; i++)
        {
            // Old-engine volume entries are 0x90 bytes each: a 0x40-byte row-major transform
            // matrix followed by 0x50 bytes of unidentified trailing data. Stride must be 0x90,
            // not 0x40, or entries decode starting inside the previous entry's trailing bytes.
            gameplayFile.sh.Seek(volumeSection.offset + i * 0x90);
            string name = debugReader.GetVolumeName(i) ?? $"Volume_{i}";
            var matrix = ReadMatrix4x4(gameplayFile.sh);
            // Primitive selector at +0x80 (0 box, 1 cylinder, 2 sphere, 3 capsule): the byte the
            // retail containment routine 0x00676468 switches on; present on all 6,807 ToD volumes.
            gameplayFile.sh.Seek(volumeSection.offset + i * 0x90 + 0x80);
            byte raw = gameplayFile.sh.ReadByte();
            var shape = raw <= (byte)VolumeShape.Capsule ? (VolumeShape)raw : VolumeShape.Box;
            // Index is the table position, which handles and instances.lua number by. Only the new engine's gp_prius writers
            // treat it as a slot of their table, and a save never runs them on an old level (GameplayWriter.Build).
            volumes[i] = new Volume((ulong)i, matrix, name, 0, shape) { Index = i };
        }
        return [.. volumes];
    }

    /// <summary>The level's game, for the class tables only that game's EBOOT gives (GameClassNames).</summary>
    private Games.GameId? Game => _fileManager.GameDefinition?.Id;

    private static List<Volume> ReadVolumesNew(IGFile prius, Games.GameId? game)
    {
        // Volumes and their names live in gp_prius.dat, not region.dat. Metadata is read first
        // into arrays (Volume.Id is init-only, so it must be known before construction).
        var volumeMetaSection = prius.QuerySection(InstanceMetadata.VolumeMetadataID);
        var metadatas = new InstanceMetadata[volumeMetaSection.count];
        var metadataNames = new string?[volumeMetaSection.count];
        if (volumeMetaSection.count > 0)
        {
            prius.sh.Seek(volumeMetaSection.offset);
            for (int i = 0; i < volumeMetaSection.count; i++)
            {
                metadatas[i] = new InstanceMetadata(prius.sh);
                if (metadatas[i].namePointer != 0)
                {
                    // Save/restore around the string-pool seek so the next sequential read stays correct.
                    long nextRecordPos = prius.sh.BaseStream.Position;
                    metadataNames[i] = prius.sh.ReadString(metadatas[i].namePointer);
                    prius.sh.Seek(nextRecordPos);
                }
            }
        }

        var volumeSection = prius.QuerySection(0x2505C);
        var volumes = new Volume[volumeSection.count];
        prius.sh.Seek(volumeSection.offset);
        for (int i = 0; i < volumeSection.count; i++)
        {
            var transform = ReadMatrix4x4(prius.sh);
            // The last word is not part of the matrix: its top byte is the shape (0 box, 1 cylinder,
            // 2 sphere, 3 capsule over every level of the four games), the rest zero. Read as a float it
            // is a denormal, which is how it hid.
            var shape = (VolumeShape)(BitConverter.SingleToUInt32Bits(transform.M44) >> 24);
            if (!Enum.IsDefined(shape)) shape = VolumeShape.Box;
            transform.M44 = 1f;
            ulong tuid = i < metadatas.Length ? metadatas[i].TUID : (ulong)i;
            ushort group = i < metadatas.Length ? metadatas[i].group : (ushort)0;
            string name = i < metadataNames.Length && metadataNames[i] != null
                ? metadataNames[i]!
                : $"Volume_{i}";
            volumes[i] = new Volume(tuid, transform, name, group, shape) { Index = i };
        }

        GameplayGroupReader.Annotate(prius, volumes, [.. volumes.Select(v => v.group)], game);
        return [.. volumes];
    }
}

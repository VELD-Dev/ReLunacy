using System.Buffers.Binary;
using ReLunacy.Engine.Importing;

namespace ReLunacy.Engine.Packing;

public static partial class TieAppender
{
    /// <summary>The TUIDs of the Tie placements of a zones.dat, by their record's offset in it.</summary>
    public static Dictionary<long, ulong> PlacementTuids(byte[] zones, byte[] lookup) =>
        ZoneObjects(zones, lookup).Ties.Values.ToDictionary(t => (long)t.Offset, t => t.Tuid);

    /// <summary>
    /// A step of a save: each stored lightmap bake (<see cref="BakeLights.Bakes"/>) whose Tie is in zones.dat at the pose it was
    /// baked at replaces that placement's lightmap pair (record +0x5A: 0x5400 colour, 0x5410 direction). Each map is encoded in
    /// its descriptor's format with a full mip chain; a chain of the size the slice holds is written over it, another is appended
    /// to the zone's lighting.dat slice (0x80 aligned) and the descriptor repointed (offset, mips, CONTROL0 max LOD, width,
    /// height). The record's scales are written (<see cref="LightmapBakeResult.Write"/>). A placement without a pair, a moved one
    /// or a format the encoder does not write is left, with a problem line.
    /// </summary>
    public static (Dictionary<string, byte[]> Files, List<string> Changes, List<string> Problems) ApplyLightmaps(Func<string, byte[]?> read,
        IReadOnlyList<LightmapBakeEntry> bakes, TieClassLayout.Kinds kind)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<string>();
        var problems = new List<string>();
        if (bakes.Count == 0) return (files, changes, problems);
        var level = new Level { Read = read };
        byte[]? zones = level.Get("zones.dat")?.ToArray(), lookup = level.Get("assetlookup.dat")?.ToArray(), lighting = level.Get("lighting.dat")?.ToArray();
        if (zones == null || lookup == null || lighting == null) return (files, changes, problems);
        var (ties, _) = ZoneObjects(zones, lookup);
        var zonePointers = Pointers(lookup, ZonePointers);
        var lightingPointers = Pointers(lookup, LightingPointers);
        bool zonesChanged = false, lightingChanged = false;

        foreach (var bake in bakes)
        {
            string name = $"Tie {bake.Tuid:X16}";
            if (!ties.TryGetValue(bake.Tuid, out var tie)) continue;
            if (!bake.Matches(tie.Pose)) { problems.Add($"{name}: moved since its lightmap bake, kept its lightmap"); continue; }
            int k = BinaryPrimitives.ReadUInt16BigEndian(zones.AsSpan(tie.Offset + 0x5A));
            var (_, zo, zl) = zonePointers.First(p => p.Tuid == tie.ZoneTuid);
            var secs = IghwRelayout.Sections(zones.AsSpan(zo, zl));
            var colour = IghwRelayout.Find(secs, Lightmaps);
            var direction = IghwRelayout.Find(secs, Directions);
            int slice = lightingPointers.FindIndex(p => p.Tuid == tie.ZoneTuid);
            if (k == 0xFFFF || colour == null || direction == null || k >= colour.Count || k >= direction.Count || slice < 0)
            {
                problems.Add($"{name}: has no lightmap pair, its bake was not written");
                continue;
            }
            int[] at = [zo + colour.Offset + 0x20 * k, zo + direction.Offset + 0x20 * k];
            // A retail pair's high mips (highmips.dat, 0x5460) would stand in for the new texels: the entry is cleared.
            if (IghwRelayout.Find(secs, HighMips) is { LengthWord: 0x10 } high && k < high.Count)
                zones.AsSpan(zo + high.Offset + 0x10 * k, 0x10).Clear();
            byte[][] texels = [bake.Result.Colour, bake.Result.Direction];
            var chains = new (byte[] Bytes, int Mips)[2];
            bool ok = true;
            for (int m = 0; m < 2; m++)
            {
                if (LightmapBake.Chain(texels[m], bake.Result.Size, zones[at[m] + 6]) is { } chain) chains[m] = chain;
                else ok = false;
            }
            if (!ok) { problems.Add($"{name}: its lightmap format is not one a bake writes, kept its lightmap"); continue; }

            for (int m = 0; m < 2; m++)
            {
                var d = zones.AsSpan(at[m], 0x20);
                var (_, so, sl) = lightingPointers[slice];
                int old = LightmapBytes(d);
                uint offset = BinaryPrimitives.ReadUInt32BigEndian(d);
                var bytes = chains[m].Bytes;
                if (old == bytes.Length && offset + old <= sl)
                    bytes.CopyTo(lighting.AsSpan(so + (int)offset));
                else
                {
                    int place = IghwRelayout.Align(sl, 0x80);
                    var grown = new byte[place + bytes.Length];
                    lighting.AsSpan(so, sl).CopyTo(grown);
                    bytes.CopyTo(grown, place);
                    lighting = Splice(lighting, lightingPointers, slice, grown);
                    offset = (uint)place;
                }
                lightingChanged = true;
                BinaryPrimitives.WriteUInt32BigEndian(d, offset);
                BinaryPrimitives.WriteUInt16BigEndian(d[4..], (ushort)chains[m].Mips);
                uint control0 = BinaryPrimitives.ReadUInt32BigEndian(d[0x0C..]);
                BinaryPrimitives.WriteUInt32BigEndian(d[0x0C..], (control0 & ~(0xFFFu << 7)) | (uint)(chains[m].Mips - 1) << 15);
                BinaryPrimitives.WriteUInt16BigEndian(d[0x18..], (ushort)bake.Result.Size);
                BinaryPrimitives.WriteUInt16BigEndian(d[0x1A..], (ushort)bake.Result.Size);
            }
            bake.Result.Write(zones.AsSpan(tie.Offset, 0x80), kind);
            zonesChanged = true;
            changes.Add($"{name}: baked lightmap pair written ({bake.Result.Size} x {bake.Result.Size})");
        }
        if (zonesChanged) level.Set("zones.dat", zones);
        if (lightingChanged)
        {
            level.Set("lighting.dat", lighting);
            Rewrite(lookup, LightingPointers, lightingPointers);
            level.Set("assetlookup.dat", lookup);
            UpdateToc(level, problems);
        }
        foreach (string name in level.Changed) files[name] = level.Files[name];
        return (files, changes, problems);
    }
}

using ReLunacy.Engine.Scene;

namespace ReLunacy.Engine.Packing;

public static partial class GameplayWriter
{
    /// <summary>
    /// Registers what the level's files must hold before the gp_prius pass: the pending shaders and textures, then the Moby classes
    /// copied from other levels (<see cref="MobyClassRegistrar"/>), whose region.dat 0x1C600 index the new Mobys take. Sets every
    /// pending Tie class's regions first: the region it was imported into and every region that loads a zone one of its placements
    /// is in.
    /// </summary>
    private static void RegisterPendingAssets(IReadOnlyList<EntityRegion> regions, Func<string, byte[]?> read, SavePlan plan,
        Dictionary<string, byte[]> current, List<Action>? afterSave)
    {
        var ties = new Dictionary<ulong, (PendingTieClass Class, EntityRegion Owner)>();
        foreach (var region in regions)
            foreach (var c in region.PendingTieClasses) ties.TryAdd(c.Tuid, (c, region));
        foreach (var (c, owner) in ties.Values)
        {
            var names = new List<string> { owner.RegionName };
            foreach (var region in regions)
                foreach (var zone in region.Zones)
                {
                    if (!zone.TieInstances.Entities.OfType<EntityTie>().Any(t => t.IsNew && t.New!.AssetId == c.Tuid)) continue;
                    names.Add(region.RegionName);
                    names.AddRange(regions.Where(r => r.Zones.Any(z => z.ZoneTUID == zone.ZoneTUID)).Select(r => r.RegionName));
                }
            c.Regions.Clear();
            c.Regions.AddRange(names.Distinct());
        }

        // A copied Moby class loads in the region it was added to and in every region with a new Moby of it.
        var mobys = new Dictionary<ulong, (PendingMobyClass Class, EntityRegion Owner)>();
        foreach (var region in regions)
            foreach (var c in region.PendingMobyClasses) mobys.TryAdd(c.Tuid, (c, region));
        foreach (var (c, owner) in mobys.Values)
        {
            var names = new List<string> { owner.RegionName };
            names.AddRange(regions.Where(r => r.MobyInstances.Entities.OfType<EntityMoby>().Any(m => m.IsNew && m.New!.AssetId == c.Tuid))
                .Select(r => r.RegionName));
            c.Regions.Clear();
            c.Regions.AddRange(names.Distinct());
        }

        RegisterPendingShaders(regions, [.. ties.Values.Select(p => (p.Class.Render.ShaderTuids.AsEnumerable(), (IEnumerable<string>)p.Class.Regions)),
            .. mobys.Values.Select(p => (p.Class.ShaderTuids.AsEnumerable(), (IEnumerable<string>)p.Class.Regions))], read, plan, current, afterSave);
        if (mobys.Count == 0) return;
        var result = MobyClassRegistrar.Register(read, mobys.Values.Select(p => p.Class).ToList());
        plan.Changes.AddRange(result.Changes);
        plan.Problems.AddRange(result.Problems.Select(p => $"assets: {p}"));
        plan.Problems.AddRange(result.Refused.Select(r => $"Moby class {r.Class.Name}: not saved, {r.Reason}"));
        foreach (var (name, bytes) in result.Files) { plan.Entries[name] = bytes; current[name] = bytes; }
        if (result.Registered.Count > 0)
        {
            plan.Structural = true;
            afterSave?.Add(() =>
            {
                foreach (var region in regions)
                    region.PendingMobyClasses.RemoveAll(c => result.Registered.Contains(c.Tuid));
            });
        }
    }

    /// <summary>
    /// Registers the regions' pending Tie classes (<see cref="TieClassRegistrar"/>) on the files <paramref name="read"/> gives, before
    /// the new Ties that place them (their shaders and regions: <see cref="RegisterPendingAssets"/>). Returns what
    /// <see cref="TieAppender.Append(Func{string, byte[]?}, IReadOnlyList{TieAppendRequest}, IReadOnlyDictionary{ulong, RegisteredTieClass})"/>
    /// needs, null when no class is pending. The save is structural: the level is read again.
    /// </summary>
    private static IReadOnlyDictionary<ulong, RegisteredTieClass>? RegisterPendingClasses(IReadOnlyList<EntityRegion> regions,
        Func<string, byte[]?> read, SavePlan plan, Dictionary<string, byte[]> current, List<Action>? afterSave)
    {
        var pending = new Dictionary<ulong, PendingTieClass>();
        foreach (var region in regions)
            foreach (var c in region.PendingTieClasses) pending.TryAdd(c.Tuid, c);
        if (pending.Count == 0) return null;

        var result = TieClassRegistrar.Register(read, pending.Values.ToList());
        plan.Changes.AddRange(result.Changes);
        plan.Problems.AddRange(result.Problems.Select(p => $"assets: {p}"));
        plan.Problems.AddRange(result.Refused.Select(r => $"Tie class {r.Class.Name}: not saved, {r.Reason}"));
        foreach (var (name, bytes) in result.Files) { plan.Entries[name] = bytes; current[name] = bytes; }
        if (result.Registered.Count > 0)
        {
            plan.Structural = true;
            afterSave?.Add(() =>
            {
                foreach (var region in regions)
                    region.PendingTieClasses.RemoveAll(c => result.Registered.Any(r => r.Tuid == c.Tuid));
            });
        }
        return result.ByTuid;
    }

    /// <summary>
    /// Registers the regions' pending shaders and their textures (<see cref="ShaderRegistrar"/>) before the classes that use them:
    /// <see cref="TieClassRegistrar"/> refuses a class whose shaders are not in its regions' 0x1C100 and in assetlookup 0x1D100. A
    /// shader loads in the region it was made in and in every region of a pending class (Tie or Moby) that uses it.
    /// <paramref name="read"/> sees the result through <paramref name="current"/>.
    /// </summary>
    private static void RegisterPendingShaders(IReadOnlyList<EntityRegion> regions,
        IReadOnlyList<(IEnumerable<ulong> Shaders, IEnumerable<string> Regions)> classes,
        Func<string, byte[]?> read, SavePlan plan, Dictionary<string, byte[]> current, List<Action>? afterSave)
    {
        var pending = new Dictionary<ulong, (PendingShader Shader, EntityRegion Owner)>();
        foreach (var region in regions)
            foreach (var s in region.PendingShaders) pending.TryAdd(s.Tuid, (s, region));
        var textures = regions.SelectMany(r => r.PendingTextures.Select(t => (Texture: t, Region: r.RegionName))).ToList();
        if (pending.Count == 0 && textures.Count == 0) return;
        foreach (var (s, owner) in pending.Values)
        {
            var names = new List<string> { owner.RegionName };
            foreach (var c in classes.Where(c => c.Shaders.Contains(s.Tuid))) names.AddRange(c.Regions);
            s.Regions.Clear();
            s.Regions.AddRange(names.Distinct());
        }

        var result = ShaderRegistrar.Register(read, pending.Values.Select(p => p.Shader).ToList(), textures);
        plan.Changes.AddRange(result.Changes);
        plan.Problems.AddRange(result.Problems.Select(p => $"assets: {p}"));
        plan.Problems.AddRange(result.Refused.Select(r => $"shader {r.Shader.Name}: not saved, {r.Reason}"));
        plan.Problems.AddRange(result.RefusedTextures.Select(r => $"texture {r.Texture.Name}: not saved, {r.Reason}"));
        foreach (var (name, bytes) in result.Files) { plan.Entries[name] = bytes; current[name] = bytes; }
        if (result.Registered.Count > 0 || result.RegisteredTextures.Count > 0)
        {
            plan.Structural = true;
            afterSave?.Add(() =>
            {
                foreach (var region in regions)
                {
                    region.PendingShaders.RemoveAll(s => result.Registered.Contains(s.Tuid));
                    region.PendingTextures.RemoveAll(t => result.RegisteredTextures.Contains(t.Tuid));
                }
            });
        }
    }
}

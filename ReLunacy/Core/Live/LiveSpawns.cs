using System.Numerics;
using ReLunacy.Engine.Assets.Geometry;
using ReLunacy.Engine.Assets.Interfaces;
using ReLunacy.Engine.Live;
using ReLunacy.Engine.Rendering;
using ReLunacy.Engine.Scene;

namespace ReLunacy.Core.Live;

/// <summary>Draws the Mobys the running game spawned rather than read from the level (bolts, Ratchet's wrench, Clank on
/// his back, gadgets): each live Moby no level instance became, whose class the level holds, gets an editor Moby of
/// that class at its matrix, with its bangles and animation. Entities are pooled by class: the scene is rebuilt only
/// when a class needs more than its pool holds, and unused ones are hidden.</summary>
public static class LiveSpawns
{
    private static readonly Dictionary<ulong, List<EntityMoby>> Pool = [];
    private static readonly HashSet<EntityMoby> Shown = new(ReferenceEqualityComparer.Instance);
    /// <summary>Classes the level does not hold: not looked up again.</summary>
    private static readonly HashSet<ulong> Missing = [];
    private static object? _scene;
    private static object? _level;
    private static readonly Dictionary<EntityMoby, LiveMoby> Live = new(ReferenceEqualityComparer.Instance);

    /// <summary>Spawned Mobys drawn now.</summary>
    public static int Count => Shown.Count;

    /// <summary>After a poll: the snapshot's Mobys that no followed level instance stands for.</summary>
    public static void Update(LiveSnapshot snap, IReadOnlySet<uint> followed, AssetManager? assets)
    {
        if (assets == null) return;
        // Another level: its entity list started empty and its classes are other ones.
        var level = LunaWindow.Instance.Level;
        if (!ReferenceEquals(level, _level))
        {
            Pool.Clear();
            Shown.Clear();
            Missing.Clear();
            Live.Clear();
            _level = level;
        }
        if (!Program.Settings.LiveShowSpawned)
        {
            Clear(assets);
            return;
        }

        var wanted = new Dictionary<ulong, List<LiveMoby>>();
        foreach (var live in snap.Mobys)
        {
            if (live.Deactivated || live.ClassTuid == 0 || followed.Contains(live.Handle) || Missing.Contains(live.ClassTuid))
                continue;
            if (!Pool.ContainsKey(live.ClassTuid) && Class(live.ClassTuid) == null)
            {
                Missing.Add(live.ClassTuid);
                continue;
            }
            if (!wanted.TryGetValue(live.ClassTuid, out var list)) wanted[live.ClassTuid] = list = [];
            list.Add(live);
        }

        bool grown = false;
        foreach (var (tuid, lives) in wanted)
        {
            if (!Pool.TryGetValue(tuid, out var pool)) Pool[tuid] = pool = [];
            if (pool.Count >= lives.Count) continue;
            if (Class(tuid) is not { } asset) continue;
            assets.GetOrBuildMoby(asset);
            // A little room above what is asked for, so a few more bolts do not rebuild the scene again.
            int target = lives.Count + Math.Max(2, lives.Count / 4);
            while (pool.Count < target)
            {
                string name = (asset.Name ?? $"Moby_{tuid:X}").Split('/')[^1];
                if (name.EndsWith(".entity.irb")) name = name[..^".entity.irb".Length];
                var placed = new PlacedInstance<IMoby>(asset, Vector3.Zero, Vector3.Zero, 1f, 0, 0, name);
                var moby = new EntityMoby(placed, assets) { Runtime = true };
                pool.Add(moby);
                EntityManager.Singleton.LiveSpawned.Add(moby);
            }
            grown = true;
        }
        if (grown) assets.InvalidateSceneRenderer();

        // A rebuilt scene draws every pool entry, at the origin: hide the unused ones again, show the rest anew.
        bool newScene = !ReferenceEquals(assets.SceneRenderer, _scene);
        _scene = assets.SceneRenderer;
        if (newScene) Shown.Clear();

        // Each spawned Moby keeps its entity while it lives, so a selection stays on it.
        var shownNow = new HashSet<EntityMoby>(ReferenceEqualityComparer.Instance);
        var assigned = new Dictionary<EntityMoby, LiveMoby>(ReferenceEqualityComparer.Instance);
        foreach (var (tuid, pool) in Pool)
        {
            var lives = wanted.GetValueOrDefault(tuid) ?? [];
            var byHandle = lives.ToDictionary(l => l.Handle);
            var free = new Queue<EntityMoby>();
            foreach (var moby in pool)
                if (Live.TryGetValue(moby, out var was) && byHandle.Remove(was.Handle, out var now)) assigned[moby] = now;
                else free.Enqueue(moby);
            foreach (var live in lives)
                if (byHandle.ContainsKey(live.Handle) && free.TryDequeue(out var moby)) assigned[moby] = live;

            foreach (var moby in pool)
            {
                if (assigned.TryGetValue(moby, out var live))
                {
                    bool bangles = moby.LiveBangles != live.Bangles || !Shown.Contains(moby);
                    moby.LiveWorld = live.World;
                    moby.LiveBangles = live.Bangles;
                    assets.UpdateEntityTransforms(moby);
                    if (bangles) assets.UpdateEntityBangles(moby);
                    MobyAnimations.ApplyLive(moby, snap.Animations.TryGetValue(live.Handle, out var animation) ? animation : null);
                    shownNow.Add(moby);
                }
                else if (Shown.Contains(moby) || newScene)
                {
                    Hide(moby, assets);
                }
            }
        }
        Shown.Clear();
        Shown.UnionWith(shownNow);
        bool changed = assigned.Count != Live.Count || assigned.Keys.Any(m => !Live.ContainsKey(m));
        Live.Clear();
        foreach (var (moby, live) in assigned) Live[moby] = live;
        if (changed) Version++;
        // A selected Moby the game dropped goes out of the selection with it.
        foreach (var moby in EntityManager.Singleton.LiveSpawned)
            if (!Live.ContainsKey(moby) && moby.selected) Unselect(moby);
    }

    /// <summary>Bumped when the set of shown spawned Mobys changes.</summary>
    public static int Version { get; private set; }

    /// <summary>The spawned Mobys shown now.</summary>
    public static IEnumerable<EntityMoby> Mobys => Live.Keys;

    /// <summary>The live Moby a spawned entity is drawn from; null when it is hidden or not one.</summary>
    public static LiveMoby? Of(EntityMoby moby) => Live.TryGetValue(moby, out var live) ? live : null;

    /// <summary>The spawned entity drawn from the live Moby this word names (handle, address or update object).</summary>
    public static EntityMoby? MobyOf(uint word)
    {
        foreach (var (moby, live) in Live)
            if (live.Handle == word || live.Address == word || live.Object == word) return moby;
        return null;
    }

    /// <summary>The shown spawned entity of this id, for picking.</summary>
    public static EntityMoby? Picked(uint id)
    {
        foreach (var moby in Live.Keys)
            if ((uint)moby.ID == id) return moby;
        return null;
    }

    /// <summary>Every spawned Moby out of the scene (unhooked, the setting off).</summary>
    public static void Clear(AssetManager? assets)
    {
        if (Pool.Count == 0 && Missing.Count == 0) return;
        foreach (var moby in EntityManager.Singleton.LiveSpawned)
        {
            MobyAnimations.ReleaseLive(moby, assets, startDefault: false);
            if (moby.selected) Unselect(moby);
        }
        Live.Clear();
        Version++;
        EntityManager.Singleton.LiveSpawned.Clear();
        bool had = Pool.Count > 0;
        Pool.Clear();
        Shown.Clear();
        Missing.Clear();
        if (had) assets?.InvalidateSceneRenderer();
    }

    /// <summary>The level's class of that TUID, read on demand: a level ships the classes the game spawns (the wrench,
    /// Clank, gadgets) but places none, so they are not read with the region.</summary>
    private static Engine.Assets.Mobys.Moby? Class(ulong tuid)
    {
        var library = LunaWindow.Instance.Level?.MobyLibrary;
        if (library == null || !library.Contains(tuid)) return null;
        try { return library.Get(tuid); }
        catch (Exception e)
        {
            Utility.LunaLog.LogDebug($"Live spawn: class {tuid:X16} did not load: {e.Message}");
            return null;
        }
    }

    private static void Unselect(EntityMoby moby)
    {
        var selection = Selection.SelectionManager.Singleton;
        selection.Set(selection.Selection.Where(e => !ReferenceEquals(e, moby)).ToList(),
            ReferenceEquals(selection.SelectedEntity, moby) ? null : selection.SelectedEntity);
    }

    private static void Hide(EntityMoby moby, AssetManager assets)
    {
        MobyAnimations.ReleaseLive(moby, assets, startDefault: false);
        assets.SceneRenderer?.SetOwnerHidden(moby, _ => true);
    }
}

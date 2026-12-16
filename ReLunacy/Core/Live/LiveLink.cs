using System.Buffers.Binary;
using ReLunacy.Core.Project;
using ReLunacy.Engine.Live;
using ReLunacy.Engine.Rendering;
using ReLunacy.Engine.Scene;

namespace ReLunacy.Core.Live;

/// <summary>Follows the running game in the 3D View: each level Moby the game has spawned is drawn where the game
/// has it, with the bangles it shows. Render-only: the instances' transforms and the level files never change.</summary>
public sealed class LiveLink
{
    public static LiveLink Singleton { get; } = new();

    public LiveSession? Session { get; private set; }
    /// <summary>Why the last attach failed or the link dropped; null otherwise.</summary>
    public string? Error { get; private set; }
    public bool Attached => Session != null;

    /// <summary>The level cannot be edited while hooked: the scene shows the game, and leaving the hook puts every
    /// Moby back where the level (or the project) has it.</summary>
    public static bool Locked => Singleton.Attached;

    /// <summary>Level Mobys drawn from the game, and those whose live Moby is another class (left as in the file).</summary>
    public int Following => _following.Count;
    public int Mismatched { get; private set; }
    public int LiveMobys { get; private set; }
    public uint GameLevel { get; private set; }

    private readonly HashSet<EntityMoby> _following = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<EntityMoby, LiveMoby> _live = new(ReferenceEqualityComparer.Instance);
    private List<EntityMoby> _mobys = [];
    private object? _scene;
    private long _sequence = -1;

    private LiveLink() { }

    public static bool IsSupported(Engine.Games.GameId? game) => Rpcs3Memory.IsSupported && LiveProfile.For(game) != null;

    public void Attach()
    {
        Detach();
        Error = null;
        var profile = LiveProfile.For(ProjectSession.Game);
        if (profile == null)
        {
            Error = "This game has no live link.";
            return;
        }
        try
        {
            Session = LiveSession.Attach(profile);
        }
        catch (LiveMemoryException e)
        {
            Error = e.Message;
        }
    }

    public void Detach()
    {
        Session?.Dispose();
        Session = null;
        Restore();
        LiveSpawns.Clear(LunaWindow.Instance.AssetManager);
        _mobys = [];
        _scene = null;
        _sequence = -1;
        LiveMobys = 0;
        Mismatched = 0;
    }

    /// <summary>The live Moby a level Moby is drawn from; null when it is not followed.</summary>
    public LiveMoby? Of(EntityMoby moby) => _live.TryGetValue(moby, out var live) ? live : LiveSpawns.Of(moby);

    /// <summary>The level Moby drawn from the live Moby this word names: its handle, its address or its update
    /// object's address. Null when none is.</summary>
    public EntityMoby? MobyOf(uint word)
    {
        if (word == 0) return null;
        foreach (var (moby, live) in _live)
            if (live.Handle == word || live.Address == word || live.Object == word) return moby;
        return LiveSpawns.MobyOf(word);
    }

    /// <summary>Once a frame, before the scene is drawn: applies the latest poll.</summary>
    public void Update(AssetManager? assets)
    {
        if (Session == null) return;
        Session.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Program.Settings.LiveMobyIntervalMs));
        if (Session.Error != null)
        {
            string why = Session.Error;
            Detach();
            Error = why;
            return;
        }

        // A level load or a rebuilt scene starts over: other entities, other captured instances.
        object? scene = assets?.SceneRenderer;
        if (!ReferenceEquals(scene, _scene) || _mobys.Count == 0)
        {
            Restore();
            _scene = scene;
            Collect();
            _sequence = -1;
        }

        var snap = Session.Snapshot;
        if (snap == null || snap.Sequence == _sequence) return;
        _sequence = snap.Sequence;
        GameLevel = snap.Level;
        LiveMobys = snap.Mobys.Count;

        int mismatched = 0;
        foreach (var moby in _mobys)
        {
            var live = snap.Find(moby.Group, moby.LayerIndex);
            bool same = live is { } l && moby.Settings.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(moby.Settings) == l.Class;
            if (live != null && !same) mismatched++;
            if (same) Follow(moby, live!.Value, snap.Animations.TryGetValue(live!.Value.Handle, out var animation) ? animation : null, assets);
            else if (_following.Contains(moby)) Release(moby, assets);
        }
        Mismatched = mismatched;
        LiveSpawns.Update(snap, _live.Values.Select(l => l.Handle).ToHashSet(), assets);
    }

    private void Collect()
    {
        _mobys = EntityManager.Singleton.Regions
            .SelectMany(r => r.MobyInstances.Entities.OfType<EntityMoby>())
            .Where(m => m.LayerIndex >= 0)
            .ToList();
        var wanted = new Dictionary<ushort, int>();
        foreach (var m in _mobys)
            wanted[m.Group] = Math.Max(wanted.GetValueOrDefault(m.Group), m.LayerIndex + 1);
        Session?.SetWanted(wanted);
    }

    private void Follow(EntityMoby moby, LiveMoby live, LiveAnimation? animation, AssetManager? assets)
    {
        MobyAnimations.ApplyLive(moby, animation);
        bool bangles = moby.LiveBangles != live.Bangles || !_following.Contains(moby);
        moby.LiveWorld = live.World;
        moby.LiveBangles = live.Bangles;
        _following.Add(moby);
        _live[moby] = live;
        assets?.UpdateEntityTransforms(moby);
        if (bangles) assets?.UpdateEntityBangles(moby);
    }

    private void Release(EntityMoby moby, AssetManager? assets)
    {
        MobyAnimations.ReleaseLive(moby, assets);
        moby.LiveWorld = null;
        moby.LiveBangles = null;
        _following.Remove(moby);
        _live.Remove(moby);
        assets?.UpdateEntityTransforms(moby);
        assets?.UpdateEntityBangles(moby);
    }

    /// <summary>Every followed Moby back to the level file's state.</summary>
    private void Restore()
    {
        var assets = LunaWindow.Instance.AssetManager;
        foreach (var moby in _following.ToList()) Release(moby, assets);
    }
}

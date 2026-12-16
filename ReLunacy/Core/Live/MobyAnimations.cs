using System.Numerics;
using ReLunacy.Engine.Assets.Animations;
using ReLunacy.Engine.Assets.Interfaces;
using ReLunacy.Engine.Live;
using ReLunacy.Engine.Rendering;
using ReLunacy.Engine.Scene;

namespace ReLunacy.Core.Live;

/// <summary>Who plays each Moby's animation in the 3D View: the inspector, the running game (Hook on RPCS3) or the
/// default (its idle clip, when Editor Settings ask for it). The inspector wins over the default; the game wins over
/// both while it plays the Moby.</summary>
public static class MobyAnimations
{
    private static readonly HashSet<EntityMoby> Defaults = [];
    private static readonly HashSet<EntityMoby> Live = [];
    private static readonly HashSet<EntityMoby> User = [];
    /// <summary>The game's frame at the last poll, for the Mobys it plays, and how many polls in a row it stayed.</summary>
    private static readonly Dictionary<EntityMoby, (float Frame, int Same)> LiveFrames = [];
    /// <summary>Poses of default and live clips, one per whole frame, shared by every copy of a Moby.</summary>
    private static readonly Dictionary<(AnimationClip Clip, ISkeleton Skeleton, int Frame), Matrix4x4[]> Poses = [];
    private const int MaxPoses = 20000;
    private static readonly AnimationPlayer Sampler = new() { Loop = true };
    private static object? _scene;
    private static bool _defaultsOn;

    private static List<EntityMoby> Playing => EntityManager.Singleton.PlayingMobyAnimations;

    /// <summary>The game plays this Moby's animation.</summary>
    public static bool IsLive(EntityMoby moby) => Live.Contains(moby);

    /// <summary>The inspector picked, played or stopped its animation: the default leaves it alone.</summary>
    public static void TakenByUser(EntityMoby moby)
    {
        Defaults.Remove(moby);
        User.Add(moby);
    }

    /// <summary>Once a frame, before the animated Mobys are posed.</summary>
    public static void Update(AssetManager? assets)
    {
        object? scene = assets?.SceneRenderer;
        if (!ReferenceEquals(scene, _scene))
        {
            _scene = scene;
            Defaults.Clear();
            Live.Clear();
            LiveFrames.Clear();
            User.Clear();
            Poses.Clear();
            _defaultsOn = false;
        }
        if (scene == null) return;

        bool wanted = Program.Settings.PlayDefaultAnimations;
        if (wanted == _defaultsOn) return;
        _defaultsOn = wanted;
        if (wanted)
        {
            foreach (var moby in EntityManager.Singleton.Regions.SelectMany(r => r.MobyInstances.Entities.OfType<EntityMoby>()))
                StartDefault(moby);
        }
        else
        {
            foreach (var moby in Defaults.ToList()) Stop(moby, assets);
            Defaults.Clear();
        }
    }

    /// <summary>The pose of a default or live clip at its current whole frame, from the cache; null for clips the
    /// inspector plays (those are sampled between frames) and for poses with partial layers.</summary>
    public static Matrix4x4[]? CachedPose(EntityMoby moby, ISkeleton skeleton)
    {
        if (!Defaults.Contains(moby) && !Live.Contains(moby)) return null;
        if (moby.AnimationPlayer.Clip is not { } clip || moby.AnimationPlayer.Layers.Count > 0) return null;
        var key = (clip, skeleton, moby.AnimationPlayer.CurrentFrame);
        if (Poses.TryGetValue(key, out var pose)) return pose;
        if (Poses.Count >= MaxPoses) Poses.Clear();
        Sampler.SetClip(clip);
        Sampler.SeekToFrame(key.CurrentFrame);
        pose = Sampler.SamplePose(skeleton);
        Poses[key] = pose;
        return pose;
    }

    /// <summary>The live Moby's animation, from the latest poll; null keeps what plays.</summary>
    public static void ApplyLive(EntityMoby moby, LiveAnimation? animation)
    {
        if (animation is not { } live || Match(moby, live.Name, live.LocalIndex, live.Frames) is not { } clip) return;
        var player = moby.AnimationPlayer;
        Defaults.Remove(moby);
        User.Remove(moby);
        Live.Add(moby);

        // A poll can land twice within one game frame: held takes two unchanged polls in a row.
        int same = LiveFrames.TryGetValue(moby, out var last) && last.Frame == live.Frame ? last.Same + 1 : 0;
        LiveFrames[moby] = (live.Frame, same);
        bool held = same >= 2;

        if (!ReferenceEquals(player.Clip, clip))
        {
            player.SetClip(clip);
            player.Loop = clip.Looping;
            player.SeekToFrame(live.Frame);
        }
        else
        {
            // Between polls the clip runs on here; it is set back only when it drifts.
            float drift = MathF.Abs(player.Time * clip.FrameRate - live.Frame);
            if (clip.Looping) drift = MathF.Min(drift, clip.NumFrames - drift);
            if (held || drift > 2f) player.SeekToFrame(live.Frame);
        }
        // The game holds a clip still when it does not update the Moby (far away, paused).
        if (held) player.Pause();
        else if (!player.IsPlaying && (clip.Looping || live.Frame < clip.NumFrames - 1)) player.Play();
        SyncPartials(moby, player, live.Partials, held);
        if (!Playing.Contains(moby)) Playing.Add(moby);
    }

    /// <summary>The player's layers become the game's partial layers: same clips, weights and frames.</summary>
    private static void SyncPartials(EntityMoby moby, AnimationPlayer player, IReadOnlyList<LivePartial> partials, bool held)
    {
        var kept = new List<AnimationLayer>(partials.Count);
        foreach (var partial in partials)
        {
            if (Match(moby, partial.Name, partial.LocalIndex, partial.Frames) is not { } clip) continue;
            var layer = player.Layers.FirstOrDefault(l => ReferenceEquals(l.Clip, clip) && !kept.Contains(l))
                ?? new AnimationLayer { Clip = clip, Loop = clip.Looping };
            float drift = MathF.Abs(layer.Time * clip.FrameRate - partial.Frame);
            if (clip.Looping) drift = MathF.Min(drift, clip.NumFrames - drift);
            if (held || drift > 2f || !player.Layers.Contains(layer)) layer.SeekToFrame(partial.Frame);
            layer.Weight = partial.Weight;
            kept.Add(layer);
        }
        player.Layers.Clear();
        player.Layers.AddRange(kept);
    }

    /// <summary>The game no longer drives the Moby: back to its default, or still.</summary>
    public static void ReleaseLive(EntityMoby moby, AssetManager? assets, bool startDefault = true)
    {
        LiveFrames.Remove(moby);
        if (!Live.Remove(moby)) return;
        Stop(moby, assets);
        if (_defaultsOn && startDefault) StartDefault(moby);
    }

    /// <summary>A clip the game plays, found in the Moby's own set by name, else by index and length.</summary>
    private static AnimationClip? Match(EntityMoby moby, string name, int localIndex, int frames)
    {
        if (moby.BaseMoby.Skeleton == null) return null;
        var clips = moby.BaseMoby.Animations;
        foreach (var clip in clips)
            if (clip.Name == name) return clip;
        foreach (var clip in clips)
            if (clip.LocalIndex == localIndex && clip.NumFrames == frames) return clip;
        return null;
    }

    /// <summary>A looping idle clip (lowest index), else the first looping clip.</summary>
    private static AnimationClip? DefaultClip(EntityMoby moby)
    {
        if (moby.BaseMoby.Skeleton == null) return null;
        var playable = moby.BaseMoby.Animations
            .Where(c => c is { Additive: false, Looping: true, NumFrames: > 1, FrameRate: > 0f })
            .OrderBy(c => c.LocalIndex)
            .ToList();
        return playable.FirstOrDefault(c => c.Name.Contains("idle", StringComparison.OrdinalIgnoreCase))
            ?? playable.FirstOrDefault();
    }

    private static void StartDefault(EntityMoby moby)
    {
        if (User.Contains(moby) || Live.Contains(moby) || Playing.Contains(moby)) return;
        if (DefaultClip(moby) is not { } clip) return;
        var player = moby.AnimationPlayer;
        player.SetClip(clip);
        player.Loop = true;
        // Copies of one Moby start at different points, so they do not move in step.
        uint spread = (uint)HashCode.Combine(moby.Group, moby.LayerIndex, moby.Name);
        player.SeekToFrame(spread % 1000 / 1000f * clip.NumFrames);
        player.Play();
        Playing.Add(moby);
        Defaults.Add(moby);
    }

    private static void Stop(EntityMoby moby, AssetManager? assets)
    {
        moby.AnimationPlayer.Stop();
        Playing.Remove(moby);
        assets?.SceneRenderer?.ClearAnimatedInstance(moby);
    }
}

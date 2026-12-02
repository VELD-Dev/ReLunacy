using System.Buffers.Binary;
using System.Numerics;
using ReLunacy.Engine.Importing;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Loading.Readers;
using ReLunacy.Engine.Scene;

namespace ReLunacy.Engine.Packing;

/// <summary>A Tie a lightmap bake can take: saved, lightmapped, not where retail put it. <paramref name="Tuid"/> is the placement's
/// TUID in zones.dat (<see cref="EntityTie.Tuid"/> is its index in its zone).</summary>
public sealed record LightmapBakeItem(EntityTie Tie, ulong Tuid, EntityRegion Region, Matrix4x4 Pose, bool Baked);

/// <summary>
/// Lightmap bakes of a level (Bake > Lightmaps): which Ties take one and baking them with the visible bake lights of their
/// region (<see cref="EntityBakeLight"/>), the region's sun and ambient, shadowed by the Tie itself at the pose it is baked for,
/// the visible Ties and UFrags between it and a light (where they are now), and the region's collision for what is further
/// (the Tie's own left out). Mobys cast no shadow. Results go to the project (<see cref="BakeLights.Store(string, LightmapBakeEntry)"/>);
/// a save writes them (<see cref="TieAppender.ApplyLightmaps"/>).
/// </summary>
public sealed class LightmapBakeJob
{
    public string Level { get; }
    public TieClassLayout.Kinds Kind { get; }
    public List<LightmapBakeItem> Items { get; } = [];
    /// <summary>New Ties not saved yet (they get their TUID and lightmap pair at save).</summary>
    public int Unsaved { get; private set; }
    /// <summary>Saved new or moved Ties without a lightmap pair (unlit classes, or copies of unbaked placements).</summary>
    public int Unlit { get; private set; }

    public bool IncludeSun { get; set; } = true;
    public bool IncludeAmbient { get; set; } = true;

    private readonly FileManager _files;
    private readonly Dictionary<string, OcclusionScene?> _scenes = new();

    /// <summary>How far along a directional light (or the sun) a Tie or UFrag can shadow from; the collision covers the rest.</summary>
    private const float DirectionalReach = 256f;

    private LightmapBakeJob(FileManager files, TieClassLayout.Kinds kind)
    {
        _files = files;
        Kind = kind;
        Level = OcclusionBake.LevelName(files);
    }

    /// <summary>The level's Ties a bake can take; null when the game's Ties cannot be written.</summary>
    public static LightmapBakeJob? Survey(FileManager files, IReadOnlyList<EntityRegion> regions)
    {
        if (files.isOld || files.GameDefinition is not { } game || TieClassLayout.For(game.Id) is not { } layout) return null;
        var job = new LightmapBakeJob(files, layout.Kind);
        byte[]? zones = files.ReadOriginal("zones.dat"), lookup = files.ReadOriginal("assetlookup.dat");
        if (zones == null || lookup == null) return job;
        // Without a project the loaded files are the pristine ones.
        var retail = files.ReadPristine("zones.dat") is { } pz && files.ReadPristine("assetlookup.dat") is { } pl
            ? TieAppender.ZoneObjects(pz, pl).Ties : TieAppender.ZoneObjects(zones, lookup).Ties;
        var byOffset = TieAppender.ZoneObjects(zones, lookup).Ties.Values.ToDictionary(t => (long)t.Offset);
        var baked = BakeLights.Bakes(job.Level).ToDictionary(b => b.Tuid);
        foreach (var region in regions)
            foreach (var zone in region.Zones)
                foreach (var tie in zone.TieInstances.Entities.OfType<EntityTie>())
                {
                    tie.InBakeSurvey = false;
                    if (tie.IsNew) { job.Unsaved++; continue; }
                    if (!byOffset.TryGetValue(tie.SourceOffset, out var held) || ZoneWriter.TiePose(zones, tie) is not var (matrix, _)) continue;
                    var pose = OcclusionBake.Pose(matrix);
                    if (retail.TryGetValue(held.Tuid, out var r) && LightmapBakeEntry.Same(r.Pose, pose)) continue;
                    tie.InBakeSurvey = true;
                    if (BinaryPrimitives.ReadUInt16BigEndian(zones.AsSpan((int)tie.SourceOffset + 0x5A)) == 0xFFFF) { job.Unlit++; continue; }
                    job.Items.Add(new LightmapBakeItem(tie, held.Tuid, region, matrix, baked.TryGetValue(held.Tuid, out var b) && b.Matches(pose)));
                }
        return job;
    }

    /// <summary>Bakes one Tie and stores the result; false when it has nothing to bake (no unwrap) or was cancelled.</summary>
    public bool Bake(LightmapBakeItem item, Action<float>? progress = null, CancellationToken cancel = default)
    {
        var surface = LightmapBake.Gather(item.Tie.BaseTie, item.Pose);
        if (surface.Triangles == 0) return false;
        var lights = item.Region.BakeLights.Where(l => l.allowRender).Select(BakeLightSource.Of).ToList();
        BakeLightSource? sun = null;
        Vector3 ambient = Vector3.Zero;
        if ((IncludeSun || IncludeAmbient) && LightingEnvironmentReader.ReadNewEngineSunPresentation(_files, item.Region.RegionName) is { } env)
        {
            if (IncludeSun && env.Lights.Count > 0) sun = BakeLightSource.Sun(env.Lights[0].Direction, env.Lights[0].Colour);
            if (IncludeAmbient) ambient = env.Ambient;
        }
        var shadows = new List<(OcclusionScene, IReadOnlySet<int>?)>
        {
            (OcclusionScene.FromTriangles(LightmapBake.Triangles(item.Tie.BaseTie, item.Pose), -1), null),
        };
        if (Casters(item, lights, sun) is { } casters) shadows.Add((casters, null));
        if (Scene(item.Region.RegionName) is { } scene) shadows.Add((scene, OwnCollision(scene, item.Pose, item.Tie.BaseTie.Id)));
        var result = LightmapBake.Bake(surface, LightmapBake.SizeFor(surface, Kind), lights, new LightmapBakeOptions(sun, ambient,
            IncludeAmbient ? 24 : 0), shadows, Kind, progress, cancel);
        if (result == null) return false;
        BakeLights.Store(Level, new LightmapBakeEntry(item.Tuid, item.Region.RegionName, OcclusionBake.Pose(item.Pose), result));
        return true;
    }

    private OcclusionScene? Scene(string region)
    {
        lock (_scenes)
        {
            if (!_scenes.TryGetValue(region, out var scene))
                _scenes[region] = scene = _files.ReadOriginal($"{region}/collision.dat") is { } file ? OcclusionScene.FromCollisionFile(file) : null;
            return scene;
        }
    }

    /// <summary>The collision instances of the Tie placed by <paramref name="pose"/> (its class <paramref name="classTuid"/>).</summary>
    private static HashSet<int> OwnCollision(OcclusionScene scene, Matrix4x4 pose, ulong classTuid)
    {
        var set = new HashSet<int>();
        var collision = scene.Collision;
        for (int i = 0; i < collision.Instances.Count; i++)
        {
            var instance = collision.Instances[i];
            if (!instance.IsTie || Vector3.DistanceSquared(instance.Transform.Translation, pose.Translation) > 1e-4f) continue;
            if (instance.Id < collision.TieClassTuids.Count && collision.TieClassTuids[(int)instance.Id] != classTuid) continue;
            set.Add(i);
        }
        return set;
    }

    /// <summary>The visible Ties and UFrags of the region (where they are now, the baked Tie left out) that can stand between the
    /// baked Tie and a light: their bounds reach the capsule from it to each point or spot light, or along each directional light
    /// and the sun for <see cref="DirectionalReach"/>, or its ambient occlusion distance. Mobys cast no shadow.</summary>
    private OcclusionScene? Casters(LightmapBakeItem item, IReadOnlyList<BakeLightSource> lights, BakeLightSource? sun)
    {
        var (localCentre, localRadius) = item.Tie.BaseTie.GetBoundingSphere();
        var centre = Vector3.Transform(localCentre, item.Pose);
        float radius = localRadius * new Vector3(item.Pose.M11, item.Pose.M12, item.Pose.M13).Length();
        var ends = new List<Vector3> { centre };
        foreach (var light in lights.Append(sun))
        {
            if (light == null) continue;
            if (light.Kind == BakeLightKind.Directional) ends.Add(centre - light.Direction * DirectionalReach);
            else if (Vector3.Distance(light.Position, centre) <= light.Radius + radius) ends.Add(light.Position);
        }
        float near = radius + 4f;

        bool Reaches(Vector3 c, float r)
        {
            foreach (var end in ends)
            {
                var axis = end - centre;
                float t = axis.LengthSquared() > 1e-8f ? Math.Clamp(Vector3.Dot(c - centre, axis) / axis.LengthSquared(), 0f, 1f) : 0f;
                if (Vector3.Distance(c, centre + axis * t) <= r + near) return true;
            }
            return false;
        }

        var points = new List<Vector3>();
        foreach (var zone in item.Region.Zones)
        {
            if (!zone.allowRender) continue;
            foreach (var tie in zone.TieInstances.Entities.OfType<EntityTie>())
            {
                if (!tie.allowRender || ReferenceEquals(tie, item.Tie)) continue;
                var world = tie.Transform.GetMatrix();
                var (c, r) = tie.BaseTie.GetBoundingSphere();
                if (Reaches(Vector3.Transform(c, world), r * MathF.Max(tie.Transform.Scale.X, MathF.Max(tie.Transform.Scale.Y, tie.Transform.Scale.Z))))
                    points.AddRange(LightmapBake.Triangles(tie.BaseTie, world));
            }
            foreach (var ufrag in zone.UFrags.Entities.OfType<EntityUFrag>())
            {
                if (!ufrag.allowRender) continue;
                var (c, r) = Bounds(ufrag);
                if (Reaches(c, r)) points.AddRange(UFragTriangles(ufrag));
            }
        }
        return points.Count > 0 ? OcclusionScene.FromTriangles(points, -2) : null;
    }

    private readonly Dictionary<EntityUFrag, (Vector3 Centre, float Radius)> _ufragBounds = new(ReferenceEqualityComparer.Instance);

    /// <summary>A UFrag's sphere where it is now, from its vertices (its file sphere is not in the same space on every game).</summary>
    private (Vector3 Centre, float Radius) Bounds(EntityUFrag ufrag)
    {
        lock (_ufragBounds)
        {
            if (_ufragBounds.TryGetValue(ufrag, out var held)) return held;
            var world = ufrag.Transform.GetMatrix();
            var p = ufrag.UFrag.GetVertexPositions();
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            for (int i = 0; i + 2 < p.Length; i += 3)
            {
                var v = Vector3.Transform(new Vector3(p[i], p[i + 1], p[i + 2]), world);
                lo = Vector3.Min(lo, v);
                hi = Vector3.Max(hi, v);
            }
            return _ufragBounds[ufrag] = p.Length < 3 ? (world.Translation, 0f) : ((lo + hi) / 2f, (hi - lo).Length() / 2f);
        }
    }

    private static List<Vector3> UFragTriangles(EntityUFrag entity)
    {
        var list = new List<Vector3>();
        var world = entity.Transform.GetMatrix();
        var p = entity.UFrag.GetVertexPositions();
        var idx = entity.UFrag.GetIndices();
        int vertices = p.Length / 3;
        for (int i = 0; i + 2 < idx.Length; i += 3)
        {
            if (idx[i] >= vertices || idx[i + 1] >= vertices || idx[i + 2] >= vertices) continue;
            for (int c = 0; c < 3; c++)
            {
                int v = (int)idx[i + c];
                list.Add(Vector3.Transform(new Vector3(p[3 * v], p[3 * v + 1], p[3 * v + 2]), world));
            }
        }
        return list;
    }
}

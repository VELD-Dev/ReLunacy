using System.Numerics;
using ReLunacy.Engine.Assets.Geometry;
using ReLunacy.Engine.Rendering.Resources;
using ReLunacy.Engine.Assets.Interfaces;
using ReLunacy.Engine.Rendering;
using NeoVeldrid;

namespace ReLunacy.Engine.Scene;

public class EntityTie : Entity
{
    public readonly ITie BaseTie;

    /// <summary>The placement's TUID (its 0x72C0 name record), which the planet occlusion's Tie records are found by.</summary>
    public ulong Tuid { get; }

    public override Vector4 BoundingSphere { get; set; }
    public override string Name { get; protected set; }

    public RenderModel? Model { get; private set; }

    /// <summary>The class has no meshes (collision only): the viewport marks it with a billboard.</summary>
    public bool IsMeshless => BaseTie.Meshes.Count == 0;

    /// <summary>The placement's matrix as the file stores it, before the decompose into
    /// <see cref="Entity.Transform"/> (which does not rebuild a mirrored placement exactly). A Tie's
    /// collision instance carries this same matrix, which is how the two are matched.</summary>
    public Matrix4x4 PlacementMatrix { get; }

    /// <summary>Where the placement's record is in its file (see PlacedInstance.SourceOffset); -1 when unknown.</summary>
    public long SourceOffset { get; }

    /// <summary>The editor's matrix (<see cref="Entity.Transform"/>) as the file last held it: as loaded, then as last
    /// saved. A save writes the file's own matrix moved by the edit since (file x saved^-1 x now), which keeps a
    /// mirrored or sheared placement exactly; <see cref="MarkSaved"/> must follow every save, or the next one would
    /// apply the edit twice.</summary>
    public Matrix4x4 SavedMatrix { get; private set; }

    public void MarkSaved() => SavedMatrix = Transform.GetMatrix();

    private readonly Transform _loaded;

    /// <summary>The last lightmap survey (<see cref="Packing.LightmapBakeJob.Survey"/>) took this placement: new or moved since retail.</summary>
    public bool InBakeSurvey { get; set; }

    /// <summary>A lightmap bake would take this placement (made in the editor, moved, or surveyed): the viewport previews the
    /// bake lights on it.</summary>
    public bool TakesBakeLights => New != null || InBakeSurvey || Transform.Translation != _loaded.Translation
        || Transform.Rotation != _loaded.Rotation || Transform.Scale != _loaded.Scale;

    /// <summary>Planet regions: the occlusion grid never hides this placement (its bit cleared in every cell, far
    /// distances grown to reach it); cleared again, it gets its retail or baked bits back. A plain value: the editor's undo
    /// sets it back; it is kept in the project by a save and set at load by <see cref="Packing.OcclusionBake.LoadFlags"/>.</summary>
    public bool NeverCulled { get; set; }

    public EntityTie(IPlacedInstance<ITie> tieInstance, AssetManager assetManager)
    {
        BaseTie = tieInstance.Asset;
        Tuid = tieInstance.ID;

        // Ties are placed via a raw affine matrix; decomposed directly rather than through
        // IPlacedInstance's Euler-angle properties, which are lossy and collapse anisotropic scale
        // into a single averaged float.
        PlacementMatrix = tieInstance.GetTransformMatrix();
        Matrix4x4.Decompose(PlacementMatrix, out var scale, out var rotation, out var translation);

        Transform = new Transform
        {
            Translation = translation,
            Rotation = rotation,
            Scale = scale
        };

        SourceOffset = (tieInstance as Assets.Geometry.PlacedInstance<ITie>)?.SourceOffset ?? -1;
        SavedMatrix = Transform.GetMatrix();
        _loaded = new Transform { Translation = translation, Rotation = rotation, Scale = scale };

        var (center, radius) = BaseTie.GetBoundingSphere();
        BoundingSphere = new Vector4(center, radius);

        Name = !string.IsNullOrEmpty(tieInstance.Name) ? tieInstance.Name.Split('/')[^1] : $"Tie_{BaseTie.Id:X}_{ID}";

        assetManager.Ties.TryGetValue(BaseTie.Id, out var model);
        Model = model;

        _assetManager = assetManager;

        OldBakedLightScale = tieInstance.OldBakedLightScale;
        NewEngineBakedLight = tieInstance.NewEngineBakedLight;
        NewEngineCubeTuid = tieInstance.NewEngineCubeTuid;
        NewEnginePrelight = tieInstance.NewEnginePrelight;
        NewEnginePrelightOldEncoding = tieInstance.NewEnginePrelightOldEncoding;
        OldEnginePrelight = tieInstance.OldEnginePrelight;
        FallOfManBake = (tieInstance as PlacedInstance<ITie>)?.FallOfManBake;
        FallOfManTiePrelight = (tieInstance as PlacedInstance<ITie>)?.FallOfManTiePrelight;
        FallOfManCubeIndex = (tieInstance as PlacedInstance<ITie>)?.FallOfManCubeIndex;
        NewEnginePrelightBaked = tieInstance.NewEnginePrelightBaked;

        // The game reads this as a BE ushort at instance+0x5A, then sanitizes values outside the
        // available 0x5400/0x5410 lists to 0xFFFF. Mirror that where both decoded lists are known.
        ushort candidateLightmap = tieInstance.LightmapIndex;
        LightmapIndex = assetManager.HasLightmap(candidateLightmap)
            && (!assetManager.UsesFallOfManLightmaps || FallOfManBake != null)
                ? candidateLightmap
                : Loading.Objects.Instances.TieInstance.NoLightmap;
    }

    /// <summary>
    /// Whether a mesh carries a lightmap UV for every one of its vertices.
    ///
    /// The same test <see cref="EntityUFrag"/> applies to UFrags, for the same reason: a short or
    /// absent array is not a bake this mesh can sample, and binding the atlas anyway reads a texel
    /// nothing authored.
    /// </summary>
    private static bool HasLightmapUVs(Assets.Interfaces.IMesh mesh)
    {
        var uvs = mesh.Geometry.GetLightmapUVs();
        if (uvs is null) return false;
        int vertexCount = mesh.Geometry.GetVertexPositions().Length / 3;
        return vertexCount > 0 && uvs.Length == vertexCount * 2;
    }

    private readonly AssetManager _assetManager;

    /// <summary>This placement's sanitized baked lighting entry, or 0xFFFF for none - see
    /// IPlacedInstance.LightmapIndex.</summary>
    public ushort LightmapIndex { get; }

    /// <summary>Old engine: per-instance baked light scale (TieInstance +0x60), or null.</summary>
    public float? OldBakedLightScale { get; }

    /// <summary>New engine: this placement's baked-light vertex constant c[4], or null.</summary>
    public Vector4? NewEngineBakedLight { get; }

    /// <summary>New engine: the cubemaps.dat resource this placement reflects, 0 for the region's default.</summary>
    public ulong NewEngineCubeTuid { get; }

    /// <summary>New engine: this placement's prelight words, or null (see IPlacedInstance).</summary>
    public byte[]? NewEnginePrelight { get; }

    /// <summary>Whether <see cref="NewEnginePrelight"/> holds Tools of Destruction's word encoding (Resistance 2).</summary>
    public bool NewEnginePrelightOldEncoding { get; }

    /// <summary>Old engine: this placement's prelight words, or null (see IPlacedInstance).</summary>
    public byte[]? OldEnginePrelight { get; }
    public Assets.Lighting.FallOfManBake? FallOfManBake { get; }
    public Assets.Lighting.FallOfManTiePrelight? FallOfManTiePrelight { get; }
    public byte? FallOfManCubeIndex { get; }

    /// <summary>New engine: whether the placement record carries a bake (+0x5A != 0xFFFF).</summary>
    public bool NewEnginePrelightBaked { get; }

    protected override void EnsureRenderables()
    {
        if (!IsDirty || Model is null) return;
        cachedRenderables.Clear();
        // Baked lighting is per-placement while the model is shared across instances, so lit
        // instances get their own material via Renderable's override constructor; unlit instances
        // share the mesh's own material.
        bool lit = LightmapIndex != Loading.Objects.Instances.TieInstance.NoLightmap;
        for (int i = 0; i < Model.Meshes.Length; i++)
        {
            var mesh = Model.Meshes[i];
            // The index says this PLACEMENT has a bake; the UVs say this MESH can sample it. Both
            // are needed. A mesh whose lightmap UV slice is missing, which TieReader leaves null
            // per mesh, otherwise binds the real atlas and samples it at (0,0) - a black texel,
            // drawn as though it were the light reaching that surface.
            if (lit && i < BaseTie.Meshes.Count && HasLightmapUVs(BaseTie.Meshes[i])
                && (FallOfManBake == null || (mesh.SourceVertexBase >= 0
                    && (mesh.SourceVertexBase + mesh.VertexCount) * 2 <= FallOfManBake.Chroma.Length)))
            {
                var perInstance = _assetManager.GetOrBuildMaterial(BaseTie.Meshes[i].Material, LightmapIndex);
                cachedRenderables.Add(new Renderable(mesh, Transform, perInstance));
            }
            else
            {
                cachedRenderables.Add(new Renderable(mesh, Transform));
            }
        }
        IsDirty = false;
    }

}

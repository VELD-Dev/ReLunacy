using System.Numerics;
using ReLunacy.Engine.Rendering.Resources;
using ReLunacy.Engine.Assets.Animations;
using ReLunacy.Engine.Assets.Interfaces;
using ReLunacy.Engine.Diagnostics;
using ReLunacy.Engine.Rendering;
using NeoVeldrid;

namespace ReLunacy.Engine.Scene;

public class EntityMoby : Entity
{
    public readonly IMoby BaseMoby;
    public override string Name { get; protected set; }
    public RenderModel[]? Models { get; private set; }

    /// <summary>The class has no meshes (a controller or collision-only Moby): the viewport marks it with a billboard.</summary>
    public bool IsMeshless => BaseMoby.Bangles.All(b => b.Meshes.Count == 0);

    /// <summary>Lazily created on first use - most Mobys never play an animation in the 3D View, so
    /// there is no reason for every instance to carry one. See EntityManager.PlayingMobyAnimations
    /// for the per-frame update/GPU-push loop that drives this once playback starts.</summary>
    public AnimationPlayer AnimationPlayer => _animationPlayer ??= new AnimationPlayer();
    private AnimationPlayer? _animationPlayer;
    public bool IsPlayingAnimation => _animationPlayer?.IsPlaying ?? false;

    public override Vector4 BoundingSphere { get; set; }

    /// <summary>In-game display distance for this instance (units), &lt; 0 = unlimited. Read straight from the level's own gameplay data - see MobyInstanceOld/New.</summary>
    public float DisplayDistance { get; set; }

    /// <summary>In-game update distance for this instance (units), &lt; 0 = unlimited - gates the
    /// game's own logic updates, not rendering. Not used by ReLunacy's own rendering/culling; kept
    /// for the Property Inspector.</summary>
    public float UpdateDistance { get; set; }

    /// <summary>The editor layer the instance was placed in, an index into <see cref="EntityRegion.Layers"/> (0 on the old engine).</summary>
    public ushort Group { get; set; }

    /// <summary>The instance's TUID (its gp_prius metadata), which a save finds its record by.</summary>
    public readonly ulong Tuid;

    /// <summary>The instance's settings (new engine) and the fields of them that name another instance; see
    /// PlacedInstance.Settings. Empty when it has none.</summary>
    public byte[] Settings { get; } = [];
    public IReadOnlyList<Assets.LevelElements.ClueReference> References { get; private set; } = [];
    internal void SetReferences(IReadOnlyList<Assets.LevelElements.ClueReference> references) => References = references;
    /// <summary>The instance's place in the region's Moby table (see PlacedInstance.GameplayIndex).</summary>
    public int GameplayIndex { get; } = -1;

    /// <summary>The bangles the level shows, bit n = file bangle n: the class's default ANDed with the instance's
    /// own mask, as the game does when it spawns the Moby. All set when unknown.</summary>
    public ulong Bangles { get; }
    /// <summary>The bangle set (shader variant) drawn, the instance's record +0x32.</summary>
    public byte BangleSet { get; }
    /// <summary>Its index in its gameplay layer (<see cref="Group"/>); -1 when unknown.</summary>
    public int LayerIndex { get; } = -1;

    /// <summary>Where the running game has this Moby (scale, rotation and position) while the live link follows
    /// it; render-only, so Transform and a save never see it. Null draws Transform.</summary>
    public Matrix4x4? LiveWorld { get; set; }

    /// <summary>The running game's bangle mask (Moby +0x118) while the live link follows this Moby; render-only,
    /// never saved. Null shows <see cref="Bangles"/>.</summary>
    public ulong? LiveBangles { get; set; }

    /// <summary>Spawned by the running game (Hook on RPCS3), not read from the level: shown and selectable, never edited or saved.</summary>
    public bool Runtime { get; init; }

    public override bool IsReadOnly => Runtime;

    /// <summary>Whether file bangle <paramref name="index"/> is drawn: a bit of the live mask while live, else of
    /// <see cref="Bangles"/>. Bangles past bit 63, or of unknown index, are always drawn.</summary>
    public bool IsBangleShown(int index) =>
        index is < 0 or >= 64 || ((LiveBangles ?? Bangles) >> index & 1) != 0;

    // File bangle index of each renderable, in GetRenderablesForVk order.
    private readonly List<int> _renderableBangles = [];

    /// <summary>Whether renderable <paramref name="index"/> (GetRenderablesForVk order) is drawn.</summary>
    public bool IsRenderableShown(int index)
    {
        EnsureRenderables();
        return index < 0 || index >= _renderableBangles.Count || IsBangleShown(_renderableBangles[index]);
    }

    public EntityMoby(IPlacedInstance<IMoby> mobyInstance, AssetManager assetManager)
    {
        BaseMoby = mobyInstance.Asset;
        // Rotation is ZYX Euler angles in radians, composed as Qz * Qy * Qx (rotate X first, then Y,
        // then Z) - not the same composition as CreateFromYawPitchRoll.
        var rotationQuat = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, mobyInstance.Rotation.Z)
                          * Quaternion.CreateFromAxisAngle(Vector3.UnitY, mobyInstance.Rotation.Y)
                          * Quaternion.CreateFromAxisAngle(Vector3.UnitX, mobyInstance.Rotation.X);

        Transform = new Transform
        {
            Translation = mobyInstance.Position,
            Rotation = rotationQuat,
            Scale = new Vector3(mobyInstance.Scale)
        };

        var (center, radius) = BaseMoby.GetBoundingSphere();
        BoundingSphere = new Vector4(center, radius);

        DisplayDistance = mobyInstance.DisplayDistance;
        Group = mobyInstance.Group;
        Tuid = mobyInstance.ID;
        if (mobyInstance is Assets.Geometry.PlacedInstance<IMoby> placed)
        {
            Settings = placed.Settings;
            References = placed.References;
            GameplayIndex = placed.GameplayIndex;
            Bangles = BaseMoby.DefaultBangles & placed.Bangles;
            BangleSet = placed.BangleSet;
            LayerIndex = placed.LayerIndex;
        }
        else Bangles = BaseMoby.DefaultBangles;
        UpdateDistance = mobyInstance.UpdateDistance;

        Name = !string.IsNullOrEmpty(mobyInstance.Name) ? mobyInstance.Name.Split('/')[^1] : $"Moby_{BaseMoby.Id:X}_{mobyInstance.Group}";

        assetManager.Mobys.TryGetValue(BaseMoby.Id, out var models);
        Models = BangleSet != 0 && assetManager.GetMobyVariantModels(BaseMoby, BangleSet) is { } variant ? variant : models;
    }

    public override IEnumerable<(RenderMesh mesh, RenderMaterial material, Matrix4x4 world, Vector4 sphere)> GetRenderablesForVk()
    {
        if (LiveWorld is not { } live) return base.GetRenderablesForVk();
        var local = BoundingSphere;
        var centre = Vector3.Transform(new Vector3(local.X, local.Y, local.Z), live);
        float scale = MathF.Max(new Vector3(live.M11, live.M12, live.M13).Length(),
            MathF.Max(new Vector3(live.M21, live.M22, live.M23).Length(), new Vector3(live.M31, live.M32, live.M33).Length()));
        var sphere = new Vector4(centre, local.W * scale);
        return base.GetRenderablesForVk().Select(r => (r.mesh, r.material, live, sphere)).ToList();
    }

    protected override void EnsureRenderables()
    {
        if (!IsDirty || Models is null) return;
        cachedRenderables.Clear();
        _renderableBangles.Clear();
        // Every bangle is captured, hidden ones too, so a live change only flips their visibility
        // (AssetManager.UpdateEntityBangles).
        for (int b = 0; b < Models.Length; b++)
        {
            int bangle = b < BaseMoby.Bangles.Count ? BaseMoby.Bangles[b].Index : -1;
            foreach (var mesh in Models[b].Meshes)
            {
                cachedRenderables.Add(new Renderable(mesh, Transform));
                _renderableBangles.Add(bangle);
            }
        }
        IsDirty = false;
    }

}

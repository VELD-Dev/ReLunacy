using System.Numerics;
using ReLunacy.Engine.Assets.Interfaces;
using ReLunacy.Engine.Assets.Primitives;

namespace ReLunacy.Engine.Assets.Geometry;

public sealed class PlacedInstance<TAsset> : IPlacedInstance<TAsset> where TAsset : IAsset
{
    public ulong ID { get; set; }
    public string Name { get; set; }
    public TAsset Asset { get; init; }
    public Vector3 Position { get; init; }
    public Vector3 Rotation { get; init; }
    public float Scale { get; init; }
    public ushort Group { get; init; }
    public float DisplayDistance { get; init; } = -1f;
    public float UpdateDistance { get; init; } = -1f;
    public ushort LightmapIndex { get; init; } = 0xFFFF;
    public float? OldBakedLightScale { get; init; }
    public Assets.Lighting.FallOfManBake? FallOfManBake { get; init; }
    public Assets.Lighting.FallOfManTiePrelight? FallOfManTiePrelight { get; init; }
    public byte? FallOfManCubeIndex { get; init; }
    public Vector4? NewEngineBakedLight { get; init; }
    public ulong NewEngineCubeTuid { get; init; }
    public byte[]? NewEnginePrelight { get; init; }
    public bool NewEnginePrelightOldEncoding { get; init; }
    /// <summary>Old engine: this placement's prelight words, one per vertex of its Tie (see IPlacedInstance).</summary>
    public byte[]? OldEnginePrelight { get; init; }
    /// <summary>Record +0x54: where <see cref="NewEnginePrelight"/> starts in the zone's lighting.dat slice.</summary>
    public uint NewEnginePrelightOffset { get; init; } = 0xFFFFFFFF;
    public bool NewEnginePrelightBaked { get; init; }
    /// <summary>Shrub placements: the baked light at the placement, record +0x30 (see Loading.Objects.ShrubInstance).</summary>
    public Vector3? ShrubLight { get; init; }
    /// <summary>Shrub placements: record +0x1C, 0-31, read as the placement's sway phase.</summary>
    public byte ShrubPhase { get; init; }

    private readonly Matrix4x4? _rawMatrix;

    /// <summary>Where a Tie placement's 0x80-byte record starts in the file it was read from (zones.dat on the new
    /// engine, main.dat on the old), for a save to write it back; -1 when unknown.</summary>
    public long SourceOffset { get; init; } = -1;

    /// <summary>New engine, a Moby's instance settings: its class struct (starting with the class number), edited
    /// in place by the inspector and written back by a save, and the fields that name another instance.</summary>
    public byte[] Settings { get; init; } = [];
    public IReadOnlyList<Assets.LevelElements.ClueReference> References { get; init; } = [];
    /// <summary>New engine: the Moby's settings block is its class's default one (gp_prius 0x25030, shared), as the file
    /// holds it. Read once at load; what <see cref="Scene.ClassDefaults"/> is built from.</summary>
    public bool SharedSettings { get; init; }
    /// <summary>New engine, a Moby's place in the region's Moby table, which is what a reference names it by; -1
    /// when unknown.</summary>
    public int GameplayIndex { get; init; } = -1;
    /// <summary>New-engine Moby: the bangles the instance allows (its record +0x38); all set otherwise.</summary>
    public ulong Bangles { get; init; } = ulong.MaxValue;
    /// <summary>New-engine Moby: its index within its gameplay layer (<see cref="Group"/>), the low half of the handle
    /// the game gives it; -1 when unknown.</summary>
    public int LayerIndex { get; init; } = -1;
    /// <summary>New-engine Moby: the bangle set (shader variant) it draws, its record +0x32.</summary>
    public byte BangleSet { get; init; }

    public PlacedInstance(TAsset asset, Transform3D transform, ulong tuid, ushort group = 0, string name = "", float displayDistance = -1f, float updateDistance = -1f)
    {
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        Position = transform.Position;
        Rotation = transform.Rotation;
        Scale = transform.Scale;
        Group = group;
        Name = name;
        ID = tuid;
        DisplayDistance = displayDistance;
        UpdateDistance = updateDistance;
    }

    public PlacedInstance(TAsset asset, Vector3 position, Vector3 rotation, float scale, ulong tuid, ushort group = 0, string name = "")
    {
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        Position = position;
        Rotation = rotation;
        Scale = scale;
        Group = group;
        Name = name;
        ID = tuid;
    }

    public PlacedInstance(TAsset asset, Matrix4x4 rawMatrix, ulong tuid, ushort group = 0, string name = "")
    {
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        _rawMatrix = rawMatrix;
        Matrix4x4.Decompose(rawMatrix, out var scale, out var rotation, out var translation);
        Position = translation;
        Scale = (scale.X + scale.Y + scale.Z) / 3.0f;
        Rotation = QuaternionToEuler(rotation);
        Group = group;
        Name = name;
        ID = tuid;
    }

    public Matrix4x4 GetTransformMatrix() => _rawMatrix ?? new Transform3D(Position, Rotation, Scale).ToMatrix();

    private static Vector3 QuaternionToEuler(Quaternion q)
    {
        const float Rad2Deg = 180f / MathF.PI;
        float sinP = 2f * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Abs(sinP) >= 1f ? MathF.CopySign(MathF.PI / 2f, sinP) : MathF.Asin(sinP);
        float yaw = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float roll = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch * Rad2Deg, yaw * Rad2Deg, roll * Rad2Deg);
    }
}

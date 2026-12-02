using System.Numerics;

namespace ReLunacy.Engine.Scene;

public enum BakeLightKind { Point, Spot, Directional }

/// <summary>
/// A light the editor alone has: placed in a region and a layer like an instance, kept in the project
/// (<see cref="Packing.BakeLights"/>), never written to the level's files. It lights only lightmap bakes of new Ties
/// (<see cref="Packing.LightmapBake"/>) and, until they are baked, their preview in the 3D view.
///
/// It shines along <see cref="Transform.Forward"/> (spot, directional). Light reaching a point is
/// <see cref="Colour"/> x <see cref="Intensity"/> x <see cref="Attenuation"/> (x the cone for a spot), in the units of the
/// region's own light colours: a directional light of intensity 1 and colour white lights a surface facing it as a
/// region sun of colour (1, 1, 1) does.
/// </summary>
public sealed class EntityBakeLight : Entity
{
    /// <summary>The project's handle of the light (32 hex digits), kept across saves.</summary>
    public string Id { get; }
    public BakeLightKind Kind { get; set; }
    /// <summary>Linear colour, each channel 0 to 1.</summary>
    public Vector3 Colour { get; set; } = Vector3.One;
    /// <summary>Light at one world unit (point, spot) or on a surface facing it (directional).</summary>
    public float Intensity { get; set; }
    /// <summary>Distance past which a point or spot light gives nothing.</summary>
    public float Radius { get; set; } = 20f;
    /// <summary>A spot's full-strength and zero-strength half-angles, in degrees.</summary>
    public float InnerAngle { get; set; } = 20f;
    public float OuterAngle { get; set; } = 35f;
    /// <summary>How light falls with distance: 1 / distance^this. 2 is a real light's inverse square law.</summary>
    public float Falloff { get; set; } = DefaultFalloff;

    /// <summary>The editor layer of its region it is in; null for none. Hiding the layer hides the light and leaves it out
    /// of bakes.</summary>
    public string? Layer { get; set; }

    public const float DefaultFalloff = 2f;
    /// <summary>The distance under which a point or spot light stops growing (so a surface touching it is not infinitely lit).</summary>
    public const float MinDistance = 0.25f;

    public override string Name { get; protected set; }

    public override Vector4 BoundingSphere
    {
        get => new(0f, 0f, 0f, MarkerRadius);
        set { }
    }

    /// <summary>The marker's half-size, in metres, following the camera model's size setting.</summary>
    public static float MarkerRadius => 0.8f * EntityCamera.ModelScale;

    public EntityBakeLight(BakeLightKind kind, string name, string? id = null)
    {
        Id = id ?? Guid.NewGuid().ToString("N");
        Kind = kind;
        Name = name;
        Intensity = DefaultIntensity(kind);
    }

    /// <summary>A light that lights a surface 4 units away (point, spot) or facing it (directional) about as a region sun does.</summary>
    public static float DefaultIntensity(BakeLightKind kind) => kind == BakeLightKind.Directional ? 1f : 25f;

    /// <summary>The way a spot or directional light shines.</summary>
    public Vector3 Direction => Vector3.Normalize(Transform.Forward);

    /// <summary>The share of <see cref="Intensity"/> left at <paramref name="distance"/>: 1 / distance^<see cref="Falloff"/>,
    /// brought smoothly to 0 at <see cref="Radius"/> ((1 - (d / r)^4)^2, so the light ends without a visible edge).</summary>
    public static float Attenuation(float distance, float radius, float falloff)
    {
        if (radius <= 0f || distance >= radius) return 0f;
        float r = distance / radius, window = 1f - r * r * r * r;
        return window * window / MathF.Pow(MathF.Max(distance, MinDistance), falloff);
    }

    /// <summary>A spot's strength along <paramref name="cosine"/> (between its axis and the way to the point): 1 inside
    /// the inner angle, 0 outside the outer, smooth between.</summary>
    public static float Cone(float cosine, float innerDegrees, float outerDegrees)
    {
        float outer = MathF.Cos(float.DegreesToRadians(Math.Clamp(outerDegrees, 0.1f, 89.9f)));
        float inner = MathF.Cos(float.DegreesToRadians(Math.Clamp(MathF.Min(innerDegrees, outerDegrees), 0f, 89.9f)));
        float t = Math.Clamp((cosine - outer) / MathF.Max(inner - outer, 1e-4f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>The light's marker as lines (unit X segments placed in the world, as <see cref="EntityController.MarkerEdges"/>): a
    /// star at its position.</summary>
    public IEnumerable<Matrix4x4> MarkerEdges()
    {
        float r = MarkerRadius;
        var centre = Transform.Translation;
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Normalize(new Vector3(1, 1, 1)), Vector3.Normalize(new Vector3(-1, 1, 1)) })
            yield return Line(centre - axis * r, centre + axis * r);
    }

    /// <summary>What the light reaches, as lines: a point light's radius as a globe, a spot's cone to its radius (outer angle with
    /// spokes, inner angle as a ring), a directional light's arrow along the way its light goes, with parallel rays.</summary>
    public IEnumerable<Matrix4x4> ReachEdges()
    {
        float r = MarkerRadius;
        var centre = Transform.Translation;
        var d = Direction;
        var u = Vector3.Normalize(Vector3.Cross(d, MathF.Abs(d.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var v = Vector3.Cross(d, u);
        switch (Kind)
        {
            case BakeLightKind.Point:
                foreach (var edge in EntityVolume.GlobeEdges(centre, Radius)) yield return edge;
                break;
            case BakeLightKind.Spot:
                foreach (var (angle, spokes) in new[] { (OuterAngle, true), (MathF.Min(InnerAngle, OuterAngle), false) })
                {
                    float a = float.DegreesToRadians(Math.Clamp(angle, 0.1f, 89.9f));
                    var ring = centre + d * (Radius * MathF.Cos(a));
                    float rr = Radius * MathF.Sin(a);
                    const int segments = 32;
                    for (int i = 0; i < segments; i++)
                    {
                        float a0 = MathF.Tau * i / segments, a1 = MathF.Tau * (i + 1) / segments;
                        var p0 = ring + (u * MathF.Cos(a0) + v * MathF.Sin(a0)) * rr;
                        yield return Line(p0, ring + (u * MathF.Cos(a1) + v * MathF.Sin(a1)) * rr);
                        if (spokes && i % 8 == 0) yield return Line(centre, p0);
                    }
                }
                yield return Line(centre, centre + d * Radius);
                break;
            case BakeLightKind.Directional:
            {
                // The arrow, and four parallel rays around it: the light comes from everywhere along this way.
                float length = r * 8f, head = r * 1.8f;
                var tip = centre + d * length;
                yield return Line(centre, tip);
                foreach (var side in new[] { u, -u, v, -v })
                {
                    yield return Line(tip, tip - d * head + side * head * 0.5f);
                    var from = centre + side * r * 2.5f;
                    var end = from + d * length * 0.6f;
                    yield return Line(from, end);
                    yield return Line(end, end - d * head * 0.6f + side * head * 0.3f);
                    yield return Line(end, end - d * head * 0.6f - side * head * 0.3f);
                }
                break;
            }
        }
    }

    private static Matrix4x4 Line(Vector3 from, Vector3 to)
    {
        var d = to - from;
        float length = d.Length();
        if (length < 1e-6f) return Matrix4x4.CreateScale(0f) * Matrix4x4.CreateTranslation(from);
        return Matrix4x4.CreateScale(length, 1f, 1f) * Matrix4x4.CreateFromQuaternion(EntityVolume.AlignUnitXTo(d / length))
               * Matrix4x4.CreateTranslation((from + to) * 0.5f);
    }

    /// <summary>What a bake depends on: a change to any of it makes the bakes it lit stale.</summary>
    public string Signature()
    {
        var t = Transform;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return string.Join(",", new object[]
        {
            (int)Kind, t.Translation.X, t.Translation.Y, t.Translation.Z, t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W,
            Colour.X, Colour.Y, Colour.Z, Intensity, Radius, InnerAngle, OuterAngle, Falloff,
        }.Select(o => Convert.ToString(o, c)));
    }

    /// <summary>A copy with a new handle (duplicate).</summary>
    public EntityBakeLight Clone(string name) => new(Kind, name)
    {
        Colour = Colour, Intensity = Intensity, Radius = Radius, InnerAngle = InnerAngle, OuterAngle = OuterAngle, Falloff = Falloff,
        Layer = Layer, Transform = new Rendering.Resources.Transform { Translation = Transform.Translation, Rotation = Transform.Rotation },
    };
}

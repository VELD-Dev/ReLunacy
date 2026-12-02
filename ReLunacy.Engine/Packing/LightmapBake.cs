using System.Numerics;
using ReLunacy.Engine.Assets.Geometry;
using ReLunacy.Engine.Assets.Interfaces;
using ReLunacy.Engine.Importing;
using ReLunacy.Engine.Scene;

namespace ReLunacy.Engine.Packing;

/// <summary>A light of a lightmap bake, in world space: a placed <see cref="EntityBakeLight"/> or the region's sun.</summary>
public sealed record BakeLightSource(BakeLightKind Kind, Vector3 Position, Vector3 Direction, Vector3 Colour, float Intensity, float Radius,
    float InnerAngle, float OuterAngle, float Falloff)
{
    public static BakeLightSource Of(EntityBakeLight l) => new(l.Kind, l.Transform.Translation, l.Direction, l.Colour, l.Intensity, l.Radius,
        l.InnerAngle, l.OuterAngle, l.Falloff);

    /// <summary>A sun shining towards <paramref name="towardsLight"/>'s opposite (the region lighting's direction is the way to the sun).</summary>
    public static BakeLightSource Sun(Vector3 towardsLight, Vector3 colour) =>
        new(BakeLightKind.Directional, Vector3.Zero, -Vector3.Normalize(towardsLight), colour, 1f, 0f, 0f, 0f, 0f);

    public Vector3 Incoming(Vector3 point, out Vector3 toLight, out float distance)
    {
        if (Kind == BakeLightKind.Directional)
        {
            toLight = -Direction;
            distance = float.PositiveInfinity;
            return Colour * Intensity;
        }
        var d = Position - point;
        distance = d.Length();
        toLight = distance > 1e-6f ? d / distance : Vector3.UnitY;
        float a = EntityBakeLight.Attenuation(distance, Radius, Falloff);
        if (Kind == BakeLightKind.Spot) a *= EntityBakeLight.Cone(Vector3.Dot(-toLight, Direction), InnerAngle, OuterAngle);
        return Colour * (Intensity * a);
    }
}

/// <summary>What a bake takes besides the lights: the region's sun (its own term: baked into the colour on A Crack in Time and
/// Resistance 2, a visibility in the colour's alpha on the QForce games) and ambient, and how ambient occlusion is sampled.</summary>
public sealed record LightmapBakeOptions(BakeLightSource? Sun, Vector3 Ambient, int OcclusionRays = 24, float OcclusionDistance = 4f)
{
    public static readonly LightmapBakeOptions None = new(null, Vector3.Zero, 0);
}

/// <summary>
/// One Tie placement's lightmap pair as a bake makes it: mip 0 of the colour and direction maps as RGBA8, in the values
/// the game's texture holds (gamma applied where its sampler has it, direction biased or RNM weights), and the scales the
/// placement record takes (<see cref="Write"/>).
/// </summary>
public sealed record LightmapBakeResult(int Size, byte[] Colour, byte[] Direction, float ScaleRnm, float ScaleFlat)
{
    /// <summary>Writes the scales into a Tie placement record (0x80 bytes) as the game reads them:
    ///   - A Crack in Time: u16 +0x64 and +0x66 in units of <see cref="Loading.Objects.NewEngineBakedLighting.ScaleUnit"/> (the
    ///     editor and the game take +0x66 for both routes);
    ///   - QForce: u16 +0x64 (normal-mapped, RNM route) and +0x66 (flat route), same unit;
    ///   - Resistance 2: the equal float pair +0x60 / +0x64.</summary>
    public void Write(Span<byte> record, TieClassLayout.Kinds kind)
    {
        static ushort U(float v) => (ushort)Math.Clamp((int)MathF.Ceiling(v / Loading.Objects.NewEngineBakedLighting.ScaleUnit), 1, 0xFFFF);
        switch (kind)
        {
            case TieClassLayout.Kinds.Resistance2:
                System.Buffers.Binary.BinaryPrimitives.WriteSingleBigEndian(record[0x60..], ScaleFlat);
                System.Buffers.Binary.BinaryPrimitives.WriteSingleBigEndian(record[0x64..], ScaleFlat);
                break;
            case TieClassLayout.Kinds.QForce:
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(record[0x64..], U(ScaleRnm));
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(record[0x66..], U(ScaleFlat));
                break;
            default:
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(record[0x64..], U(ScaleFlat));
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(record[0x66..], U(ScaleFlat));
                break;
        }
    }
}

/// <summary>
/// Bakes a Tie placement's lightmap pair (read from the retail textures and shaders of each game, see the decode notes on
/// <see cref="Encode"/>): the texels of the class's lightmap unwrap are put in the world through the placement, each gets the
/// light of the bake lights, the sun and the ambient, with shadow rays through <paramref name="shadows"/> (the region's
/// collision and the Tie itself), and the result is written in the game's encoding.
///
/// Size: retail sizes are authored, not a function of area, so the bake keeps the texel density of the game's levels: the
/// median measured over their lit placements (A Crack in Time 8.1 texels per unit, QForce 3.8, Resistance 2 4.5) over the
/// placement's lit surface, rounded to a power of two and kept within retail's sizes (8 to 512, 64 on Resistance 2).
/// </summary>
public static class LightmapBake
{
    /// <summary>Texels per world unit, the median of retail lit Tie placements (axiom_city, polar_sea, bryce_canyon).</summary>
    public static float Density(TieClassLayout.Kinds kind) => kind switch
    {
        TieClassLayout.Kinds.QForce => 3.79f,
        TieClassLayout.Kinds.Resistance2 => 4.47f,
        _ => 8.11f,
    };

    public static int MaxSize(TieClassLayout.Kinds kind) => kind == TieClassLayout.Kinds.Resistance2 ? 64 : 512;

    /// <summary>The colour map's sampler applies gamma (address word 0x00730303) on A Crack in Time and QForce, not on Resistance 2.</summary>
    public static bool Gamma(TieClassLayout.Kinds kind) => kind != TieClassLayout.Kinds.Resistance2;

    /// <summary>The lit triangles of a Tie class: world positions, normals, tangents and lightmap UVs per corner.</summary>
    public sealed class Surface
    {
        public readonly List<Vector3> Positions = [], Normals = [];
        public readonly List<Vector4> Tangents = [];
        public readonly List<Vector2> Uvs = [];
        public int Triangles => Positions.Count / 3;
        public float WorldArea, UvArea;
    }

    /// <summary>The lightmapped primitives of <paramref name="tie"/> placed by <paramref name="world"/>; empty when it has no
    /// lightmap unwrap.</summary>
    public static Surface Gather(ITie tie, Matrix4x4 world)
    {
        var s = new Surface();
        Matrix4x4.Invert(world, out var inverse);
        var normalMatrix = Matrix4x4.Transpose(inverse);
        foreach (var mesh in tie.Meshes)
        {
            if (mesh is Mesh { NewEngineTiePrimitive: { Lightmapped: false } }) continue;
            var g = mesh.Geometry;
            if (g.GetLightmapUVs() is not { } uv) continue;
            var p = g.GetVertexPositions();
            var n = g.GetNormals();
            var t = g.GetTangents();
            var idx = g.GetIndices();
            int vertices = p.Length / 3;
            if (uv.Length < 2 * vertices) continue;
            for (int i = 0; i + 2 < idx.Length; i += 3)
            {
                Span<int> c = [(int)idx[i], (int)idx[i + 1], (int)idx[i + 2]];
                if (c[0] >= vertices || c[1] >= vertices || c[2] >= vertices) continue;
                Vector3 a = Vector3.Transform(new(p[3 * c[0]], p[3 * c[0] + 1], p[3 * c[0] + 2]), world);
                Vector3 b = Vector3.Transform(new(p[3 * c[1]], p[3 * c[1] + 1], p[3 * c[1] + 2]), world);
                Vector3 d = Vector3.Transform(new(p[3 * c[2]], p[3 * c[2] + 1], p[3 * c[2] + 2]), world);
                var face = Vector3.Cross(b - a, d - a);
                float area = face.Length() * 0.5f;
                if (area <= 0f) continue;
                face /= 2f * area;
                Vector2 ua = new(uv[2 * c[0]], uv[2 * c[0] + 1]), ub = new(uv[2 * c[1]], uv[2 * c[1] + 1]), ud = new(uv[2 * c[2]], uv[2 * c[2] + 1]);
                float uvArea = MathF.Abs((ub.X - ua.X) * (ud.Y - ua.Y) - (ud.X - ua.X) * (ub.Y - ua.Y)) * 0.5f;
                if (uvArea <= 0f) continue;
                s.WorldArea += area;
                s.UvArea += uvArea;
                s.Positions.Add(a); s.Positions.Add(b); s.Positions.Add(d);
                s.Uvs.Add(ua); s.Uvs.Add(ub); s.Uvs.Add(ud);
                foreach (int v in c)
                {
                    var normal = n != null && n.Length >= 3 * vertices
                        ? Vector3.TransformNormal(new(n[3 * v], n[3 * v + 1], n[3 * v + 2]), normalMatrix) : face;
                    s.Normals.Add(normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : face);
                    if (t != null && t.Length >= 4 * vertices)
                    {
                        var tangent = Vector3.TransformNormal(new(t[4 * v], t[4 * v + 1], t[4 * v + 2]), world);
                        s.Tangents.Add(new Vector4(tangent, t[4 * v + 3] < 0 ? -1f : 1f));
                    }
                    else s.Tangents.Add(Vector4.Zero);
                }
            }
        }
        return s;
    }

    /// <summary>Every triangle of <paramref name="tie"/> placed by <paramref name="world"/>, lit or not (what shadows the Tie itself).</summary>
    public static List<Vector3> Triangles(ITie tie, Matrix4x4 world)
    {
        var list = new List<Vector3>();
        foreach (var mesh in tie.Meshes)
        {
            var p = mesh.Geometry.GetVertexPositions();
            var idx = mesh.Geometry.GetIndices();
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
        }
        return list;
    }

    /// <summary>The size a bake gives <paramref name="surface"/>: <see cref="Density"/> texels per unit over its lit area, as a
    /// power of two within 8 and <see cref="MaxSize"/>.</summary>
    public static int SizeFor(Surface surface, TieClassLayout.Kinds kind)
    {
        if (surface.UvArea <= 0f) return 8;
        float side = Density(kind) * MathF.Sqrt(surface.WorldArea / surface.UvArea);
        int size = 8;
        while (size < MaxSize(kind) && size * 1.41421356f < side) size *= 2;
        return size;
    }

    /// <summary>
    /// Bakes <paramref name="surface"/> at <paramref name="size"/> texels a side. <paramref name="shadows"/> are tested in
    /// order, each without the collision instances its set holds (the Tie's own); a light is cut when any blocks the segment from the texel (moved off the surface along its normal) to it.
    /// <paramref name="progress"/> gets the share of rows done; <paramref name="cancel"/> stops the bake (null result).
    /// </summary>
    public static LightmapBakeResult? Bake(Surface surface, int size, IReadOnlyList<BakeLightSource> lights, LightmapBakeOptions options,
        IReadOnlyList<(OcclusionScene Scene, IReadOnlySet<int>? Ignore)> shadows, TieClassLayout.Kinds kind, Action<float>? progress = null, CancellationToken cancel = default)
    {
        int texels = size * size;
        // Per texel: the light on a surface facing the normal (rgb), the luminance-weighted way the light comes from in
        // tangent space (direction maps), the RNM basis weights (QForce) and the sun's visibility.
        var flat = new Vector3[texels];
        var dir = new Vector3[texels];
        var rnm = new Vector3[texels];
        var sunSeen = new float[texels];
        var covered = new bool[texels];
        var where = new (int Triangle, Vector3 Bary)[texels];

        // Rasterise the unwrap: each texel takes the triangle its centre is in; the rest are filled from their neighbours (Dilate).
        for (int tri = 0; tri < surface.Triangles; tri++)
        {
            Vector2 a = surface.Uvs[3 * tri] * size, b = surface.Uvs[3 * tri + 1] * size, c = surface.Uvs[3 * tri + 2] * size;
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) - 1)), x1 = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)) + 1));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 1)), y1 = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) + 1));
            float den = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
            if (MathF.Abs(den) < 1e-12f) continue;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var q = new Vector2(x + 0.5f, y + 0.5f);
                    float w0 = ((b.Y - c.Y) * (q.X - c.X) + (c.X - b.X) * (q.Y - c.Y)) / den;
                    float w1 = ((c.Y - a.Y) * (q.X - c.X) + (a.X - c.X) * (q.Y - c.Y)) / den;
                    float w2 = 1f - w0 - w1;
                    int k = y * size + x;
                    if (covered[k] || w0 < 0 || w1 < 0 || w2 < 0) continue;
                    where[k] = (tri, new Vector3(w0, w1, w2));
                    covered[k] = true;
                }
        }

        Vector3[] basis = [new(-0.40824829f, 0.70710678f, 0.57735027f), new(-0.40824829f, -0.70710678f, 0.57735027f), new(0.81649658f, 0f, 0.57735027f)];
        var directions = Hemisphere(options.OcclusionRays);
        int done = 0;
        var parallel = new ParallelOptions { CancellationToken = cancel };
        try
        {
            Parallel.For(0, size, parallel, y =>
            {
                for (int x = 0; x < size; x++)
                {
                    int k = y * size + x;
                    if (!covered[k]) continue;
                    var (tri, w) = where[k];
                    var P = surface.Positions[3 * tri] * w.X + surface.Positions[3 * tri + 1] * w.Y + surface.Positions[3 * tri + 2] * w.Z;
                    var N = Vector3.Normalize(surface.Normals[3 * tri] * w.X + surface.Normals[3 * tri + 1] * w.Y + surface.Normals[3 * tri + 2] * w.Z);
                    var (T, B) = Frame(surface, tri, w, N);
                    var origin = P + N * 0.02f;
                    Vector3 sum = Vector3.Zero, way = Vector3.Zero, weights = Vector3.Zero;

                    void Light(Vector3 colour, Vector3 toLight, float distance)
                    {
                        float cos = Vector3.Dot(N, toLight);
                        if (cos <= 0f || colour == Vector3.Zero) return;
                        var end = float.IsInfinity(distance) ? origin + toLight * 2000f : origin + toLight * MathF.Max(0f, distance - 0.02f);
                        foreach (var (scene, ignore) in shadows) if (scene.Blocked(origin, end, ignore)) return;
                        var e = colour * cos;
                        sum += e;
                        float lum = Luminance(e);
                        var local = new Vector3(Vector3.Dot(toLight, T), Vector3.Dot(toLight, B), Vector3.Dot(toLight, N));
                        way += local * lum;
                        float l = Luminance(colour);
                        weights += new Vector3(Square(Vector3.Dot(local, basis[0])), Square(Vector3.Dot(local, basis[1])), Square(Vector3.Dot(local, basis[2]))) * l;
                    }

                    foreach (var light in lights)
                    {
                        var c = light.Incoming(P, out var toLight, out float distance);
                        Light(c, toLight, distance);
                    }
                    if (options.Sun is { } sun)
                    {
                        var c = sun.Incoming(P, out var toLight, out _);
                        bool seen = Vector3.Dot(N, toLight) > 0f && !shadows.Any(s => s.Scene.Blocked(origin, origin + toLight * 2000f, s.Ignore));
                        sunSeen[k] = seen ? 1f : 0f;
                        // QForce adds its sun at run time, through the alpha; the others have it in the colour.
                        if (kind != TieClassLayout.Kinds.QForce) Light(c, toLight, float.PositiveInfinity);
                    }
                    else sunSeen[k] = 1f;
                    if (options.Ambient != Vector3.Zero)
                    {
                        float open = 1f;
                        if (directions.Length > 0)
                        {
                            int free = 0;
                            foreach (var d in directions)
                            {
                                var ray = T * d.X + B * d.Y + N * d.Z;
                                if (!shadows.Any(s => s.Scene.Blocked(origin, origin + ray * options.OcclusionDistance, s.Ignore))) free++;
                            }
                            open = (float)free / directions.Length;
                        }
                        var a = options.Ambient * open;
                        sum += a;
                        float lum = Luminance(a);
                        way += new Vector3(0, 0, 1) * lum;
                        weights += new Vector3(1f / 3f) * lum;
                    }
                    flat[k] = sum;
                    dir[k] = way;
                    rnm[k] = weights;
                }
                progress?.Invoke(Interlocked.Increment(ref done) / (float)size);
            });
        }
        catch (OperationCanceledException) { return null; }

        Dilate(covered, size, flat, dir, rnm, sunSeen);
        return Encode(size, flat, dir, rnm, sunSeen, kind);
    }

    /// <summary>
    /// The texels in the game's encoding (from the retail Tie fragment programs and the lightmap samplers):
    ///   - A Crack in Time, Resistance 2: lit = colour x sat(N . D) / D.z x scale, D the direction map biased (rgb x 2 - 1, tangent
    ///     space). D is the luminance-weighted way the light comes from, so a flat normal gets the colour x scale: colour = light / scale;
    ///   - QForce: indirect = colour x dot(sat(N . b_i)^2, w) x c[4].x with the Half-Life 2 basis b_i and w the direction map
    ///     (not biased), plus sun x alpha x sat(N . sun): w = the basis weights over their largest, colour = light x 3 / (sum w x
    ///     scale), and the flat route's c[4].y = scale x mean(sum w / 3), so both routes light a flat surface alike.
    /// The scale is the largest channel (<see cref="Peak"/>), so the colour fills the texture's range.
    /// </summary>
    private static LightmapBakeResult Encode(int size, Vector3[] flat, Vector3[] dir, Vector3[] rnm, float[] sunSeen, TieClassLayout.Kinds kind)
    {
        int texels = size * size;
        var colour = new byte[4 * texels];
        var direction = new byte[4 * texels];
        bool gamma = Gamma(kind);
        if (kind == TieClassLayout.Kinds.QForce)
        {
            var light = new Vector3[texels];
            float weightSum = 0f;
            int counted = 0;
            for (int k = 0; k < texels; k++)
            {
                var w = rnm[k];
                float most = MathF.Max(w.X, MathF.Max(w.Y, w.Z));
                w = most > 0 ? w / most : Vector3.One;
                rnm[k] = w;
                float sum = w.X + w.Y + w.Z;
                light[k] = flat[k] * (3f / sum);
                if (flat[k] != Vector3.Zero) { weightSum += sum / 3f; counted++; }
            }
            float scale = Quantise(Peak(light));
            for (int k = 0; k < texels; k++)
            {
                Put(colour, k, light[k] / scale, gamma, sunSeen[k]);
                Put(direction, k, rnm[k], false, 1f);
            }
            return new LightmapBakeResult(size, colour, direction, scale, scale * (counted > 0 ? weightSum / counted : 1f));
        }
        float max = Peak(flat);
        float s = kind == TieClassLayout.Kinds.Resistance2 ? max : Quantise(max);
        for (int k = 0; k < texels; k++)
        {
            Put(colour, k, flat[k] / s, gamma, 1f);
            var d = dir[k];
            d = d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitZ;
            if (d.Z < 0.05f) d = Vector3.Normalize(new Vector3(d.X, d.Y, 0.05f));
            Put(direction, k, d * 0.5f + new Vector3(0.5f), false, 1f);
        }
        return new LightmapBakeResult(size, colour, direction, s, s);
    }

    /// <summary>The brightest channel of the lit texels but the brightest 0.5% (a light touching the surface would otherwise
    /// darken the rest; those few clip).</summary>
    private static float Peak(Vector3[] light)
    {
        var values = light.Select(e => MathF.Max(e.X, MathF.Max(e.Y, e.Z))).Where(v => v > 0f).ToArray();
        if (values.Length == 0) return 1e-4f;
        Array.Sort(values);
        return MathF.Max(1e-4f, values[Math.Min(values.Length - 1, (int)(values.Length * 0.995f))]);
    }

    /// <summary>The scale rounded up to the record's u16 unit, so no texel overflows.</summary>
    private static float Quantise(float v)
    {
        float unit = Loading.Objects.NewEngineBakedLighting.ScaleUnit;
        return Math.Clamp(MathF.Ceiling(v / unit), 1, 0xFFFF) * unit;
    }

    private static void Put(byte[] rgba, int k, Vector3 v, bool gamma, float alpha)
    {
        static byte B(float f) => (byte)Math.Clamp((int)MathF.Round(f * 255f), 0, 255);
        if (gamma) v = new(MathF.Pow(MathF.Max(v.X, 0), 1f / 2.2f), MathF.Pow(MathF.Max(v.Y, 0), 1f / 2.2f), MathF.Pow(MathF.Max(v.Z, 0), 1f / 2.2f));
        rgba[4 * k] = B(v.X); rgba[4 * k + 1] = B(v.Y); rgba[4 * k + 2] = B(v.Z); rgba[4 * k + 3] = B(alpha);
    }

    /// <summary>Texels no triangle covers take their covered neighbours' average, a few texels out, so filtering and mips do not
    /// pull black into the seams.</summary>
    private static void Dilate(bool[] covered, int size, Vector3[] flat, Vector3[] dir, Vector3[] rnm, float[] sun)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            var add = new List<int>();
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int k = y * size + x;
                    if (covered[k]) continue;
                    Vector3 f = Vector3.Zero, d = Vector3.Zero, r = Vector3.Zero;
                    float s = 0;
                    int n = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= size || ny >= size || !covered[ny * size + nx]) continue;
                            int j = ny * size + nx;
                            f += flat[j]; d += dir[j]; r += rnm[j]; s += sun[j]; n++;
                        }
                    if (n == 0) continue;
                    flat[k] = f / n; dir[k] = d / n; rnm[k] = r / n; sun[k] = s / n;
                    add.Add(k);
                }
            foreach (int k in add) covered[k] = true;
        }
        // What is still empty is never sampled: neutral values.
        for (int k = 0; k < covered.Length; k++)
            if (!covered[k]) { sun[k] = 1f; dir[k] = Vector3.UnitZ; rnm[k] = Vector3.One; }
    }

    private static (Vector3 T, Vector3 B) Frame(Surface s, int tri, Vector3 w, Vector3 N)
    {
        var t4 = s.Tangents[3 * tri] * w.X + s.Tangents[3 * tri + 1] * w.Y + s.Tangents[3 * tri + 2] * w.Z;
        var t = new Vector3(t4.X, t4.Y, t4.Z);
        t -= N * Vector3.Dot(N, t);
        if (t.LengthSquared() < 1e-8f)
        {
            t = Vector3.Cross(MathF.Abs(N.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, N);
            return (Vector3.Normalize(t), Vector3.Cross(N, Vector3.Normalize(t)));
        }
        t = Vector3.Normalize(t);
        return (t, Vector3.Cross(N, t) * (s.Tangents[3 * tri].W < 0 ? -1f : 1f));
    }

    /// <summary>Cosine-weighted directions over the +Z hemisphere (a fixed spiral, so bakes repeat).</summary>
    private static Vector3[] Hemisphere(int count)
    {
        var list = new Vector3[Math.Max(0, count)];
        float golden = MathF.PI * (3f - MathF.Sqrt(5f));
        for (int i = 0; i < list.Length; i++)
        {
            float r = MathF.Sqrt((i + 0.5f) / list.Length), a = i * golden;
            list[i] = new Vector3(r * MathF.Cos(a), r * MathF.Sin(a), MathF.Sqrt(MathF.Max(0f, 1f - r * r)));
        }
        return list;
    }

    private static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;
    private static float Square(float v) { v = MathF.Max(0f, v); return v * v; }

    // ----- Texture chains -----

    /// <summary>The full mip chain of a bake's map (down to 4 x 4), each level the average of the one above, in the texture's
    /// format: DXT1 (0x86), DXT5 (0x88) or swizzled A8R8G8B8 (0x85). Null for another format.</summary>
    public static (byte[] Bytes, int Mips)? Chain(byte[] rgba, int size, byte format)
    {
        var levels = new List<byte[]>();
        int s = size;
        var level = rgba;
        while (true)
        {
            byte[]? encoded = (format & 0x1F) switch
            {
                0x06 => BcEncoder.EncodeBc1(level, s, s),
                0x08 => BcEncoder.EncodeBc3(level, s, s),
                0x05 => TextureImporter.SwizzleArgb(level, s, s),
                _ => null,
            };
            if (encoded == null) return null;
            levels.Add(encoded);
            if (s <= 4) break;
            int h = s / 2;
            var next = new byte[4 * h * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < h; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int sum = level[4 * ((2 * y) * s + 2 * x) + c] + level[4 * ((2 * y) * s + 2 * x + 1) + c]
                                + level[4 * ((2 * y + 1) * s + 2 * x) + c] + level[4 * ((2 * y + 1) * s + 2 * x + 1) + c];
                        next[4 * (y * h + x) + c] = (byte)((sum + 2) / 4);
                    }
            level = next;
            s = h;
        }
        return (levels.SelectMany(l => l).ToArray(), levels.Count);
    }
}

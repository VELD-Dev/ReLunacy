using System.IO.Compression;
using System.Numerics;
using System.Text.Json.Nodes;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Projects;
using ReLunacy.Engine.Scene;

namespace ReLunacy.Engine.Packing;

/// <summary>A stored lightmap bake of one Tie placement: its TUID, the pose it was baked at (<see cref="OcclusionBake.Pose"/>),
/// and the texels and scales (<see cref="LightmapBakeResult"/>).</summary>
public sealed record LightmapBakeEntry(ulong Tuid, string Region, float[] Pose, LightmapBakeResult Result)
{
    public bool Matches(float[] pose) => Same(pose, Pose);

    public static bool Same(float[] a, float[] b) => a.Length == b.Length && a.Zip(b).All(p => MathF.Abs(p.First - p.Second) <= 1e-3f);
}

/// <summary>
/// The editor's bake lights (<see cref="EntityBakeLight"/>) and lightmap bakes, kept in the project and never in the level's
/// files. Lights are in the manifest's editor.bakeLights (one object per light: level, region, layer and its settings); bakes
/// in editor.lightmaps (per level: TUID, region, pose, size, scales) with their texels in the project folder (lightmaps/,
/// deflated). Without a project, both live in memory until the level is closed.
/// </summary>
public static class BakeLights
{
    private static readonly JsonObject Memory = new() { ["bakeLights"] = new JsonArray(), ["lightmaps"] = new JsonObject() };
    private static readonly Dictionary<string, byte[]> MemoryTexels = new();
    private static readonly object Gate = new();
    private static LunaProject? Project => GameFileOverlay.Current as LunaProject;

    private static T WithEditor<T>(Func<JsonObject, T> action)
    {
        if (Project is { } project)
            lock (project.Manifest) return action(project.Manifest.Editor);
        lock (Gate) return action(Memory);
    }

    // ----- Lights -----

    /// <summary>Puts the level's stored lights in their regions (a region the level no longer has drops its lights).</summary>
    public static void Load(FileManager files, IReadOnlyList<EntityRegion> regions)
    {
        string level = OcclusionBake.LevelName(files);
        foreach (var region in regions) region.BakeLights.Clear();
        WithEditor(editor =>
        {
            if (editor["bakeLights"] is not JsonArray list) return 0;
            foreach (var item in list)
            {
                if (item?["level"]?.ToString() != level) continue;
                if (regions.FirstOrDefault(r => r.RegionName == item["region"]?.ToString()) is not { } region || Parse(item) is not { } light) continue;
                region.BakeLights.Add(light);
            }
            return 0;
        });
    }

    /// <summary>Makes the project's lights of the level's <paramref name="regions"/> (those loaded) theirs, and writes the manifest.</summary>
    public static void Store(FileManager files, IReadOnlyList<EntityRegion> regions)
    {
        string level = OcclusionBake.LevelName(files);
        var names = regions.Select(r => r.RegionName).ToHashSet();
        WithEditor(editor =>
        {
            if (editor["bakeLights"] is not JsonArray list) editor["bakeLights"] = list = new JsonArray();
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i]?["level"]?.ToString() == level && names.Contains(list[i]?["region"]?.ToString() ?? "")) list.RemoveAt(i);
            foreach (var region in regions)
                foreach (var light in region.BakeLights) list.Add(Node(level, region.RegionName, light));
            return 0;
        });
        OcclusionBake.Persist();
    }

    private static JsonObject Node(string level, string region, EntityBakeLight l)
    {
        static JsonArray Floats(params float[] v) => new([.. v.Select(f => (JsonNode)JsonValue.Create(f))]);
        var t = l.Transform;
        return new JsonObject
        {
            ["level"] = level, ["region"] = region, ["layer"] = l.Layer, ["id"] = l.Id, ["name"] = l.Name, ["kind"] = l.Kind.ToString(),
            ["position"] = Floats(t.Translation.X, t.Translation.Y, t.Translation.Z),
            ["rotation"] = Floats(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W),
            ["colour"] = Floats(l.Colour.X, l.Colour.Y, l.Colour.Z),
            ["intensity"] = l.Intensity, ["radius"] = l.Radius, ["inner"] = l.InnerAngle, ["outer"] = l.OuterAngle, ["falloff"] = l.Falloff,
        };
    }

    private static EntityBakeLight? Parse(JsonNode item)
    {
        try
        {
            if (!Enum.TryParse<BakeLightKind>(item["kind"]?.ToString(), out var kind)) return null;
            var p = item["position"]!.AsArray().Select(Number).ToArray();
            var r = item["rotation"]!.AsArray().Select(Number).ToArray();
            var c = item["colour"]!.AsArray().Select(Number).ToArray();
            var light = new EntityBakeLight(kind, item["name"]?.ToString() ?? kind.ToString(), item["id"]?.ToString())
            {
                Layer = item["layer"]?.ToString(),
                Colour = new Vector3(c[0], c[1], c[2]),
                Intensity = Number(item["intensity"]), Radius = Number(item["radius"]),
                InnerAngle = Number(item["inner"]), OuterAngle = Number(item["outer"]), Falloff = Number(item["falloff"]),
            };
            light.Transform.Translation = new Vector3(p[0], p[1], p[2]);
            light.Transform.Rotation = Quaternion.Normalize(new Quaternion(r[0], r[1], r[2], r[3]));
            return light;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or IndexOutOfRangeException or NullReferenceException)
        {
            return null;
        }
    }

    private static float Number(JsonNode? node) =>
        float.Parse(node!.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What the lights of <paramref name="regions"/> are now (names, layers, settings): <see cref="Store"/> when it changes.</summary>
    public static string Signature(IReadOnlyList<EntityRegion> regions) =>
        string.Join("|", regions.SelectMany(r => r.BakeLights.Select(l => $"{r.RegionName};{l.Id};{l.Name};{l.Layer};{l.Signature()}")));

    // ----- Lightmap bakes -----

    /// <summary>The level's stored bakes.</summary>
    public static List<LightmapBakeEntry> Bakes(string level)
    {
        var entries = new List<(ulong Tuid, string Region, float[] Pose, int Size, float Rnm, float Flat, string File)>();
        WithEditor(editor =>
        {
            if (editor["lightmaps"]?[level] is not JsonArray list) return 0;
            foreach (var item in list)
            {
                try
                {
                    entries.Add((Convert.ToUInt64(item!["tuid"]!.ToString(), 16), item["region"]!.ToString(),
                        item["pose"]!.AsArray().Select(Number).ToArray(), (int)Number(item["size"]), Number(item["rnm"]), Number(item["flat"]),
                        item["file"]!.ToString()));
                }
                catch (Exception e) when (e is InvalidOperationException or FormatException or NullReferenceException or OverflowException) { }
            }
            return 0;
        });
        var bakes = new List<LightmapBakeEntry>();
        foreach (var e in entries)
        {
            if (ReadTexels(e.File) is not { } texels || texels.Length != 8 * e.Size * e.Size) continue;
            int half = 4 * e.Size * e.Size;
            bakes.Add(new LightmapBakeEntry(e.Tuid, e.Region, e.Pose,
                new LightmapBakeResult(e.Size, texels[..half], texels[half..], e.Rnm, e.Flat)));
        }
        return bakes;
    }

    /// <summary>Stores a bake (replacing the Tie's earlier one) and writes the manifest.</summary>
    public static void Store(string level, LightmapBakeEntry entry)
    {
        string file = $"{level}_{entry.Tuid:X16}.bin";
        WriteTexels(file, [.. entry.Result.Colour, .. entry.Result.Direction]);
        WithEditor(editor =>
        {
            if (editor["lightmaps"] is not JsonObject levels) editor["lightmaps"] = levels = new JsonObject();
            if (levels[level] is not JsonArray list) levels[level] = list = new JsonArray();
            string tuid = entry.Tuid.ToString("X16");
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i]?["tuid"]?.ToString() == tuid) list.RemoveAt(i);
            list.Add(new JsonObject
            {
                ["tuid"] = tuid, ["region"] = entry.Region,
                ["pose"] = new JsonArray([.. entry.Pose.Select(f => (JsonNode)JsonValue.Create(f))]),
                ["size"] = entry.Result.Size, ["rnm"] = entry.Result.ScaleRnm, ["flat"] = entry.Result.ScaleFlat, ["file"] = file,
            });
            return 0;
        });
        OcclusionBake.Persist();
    }

    /// <summary>Drops the level's bakes; a save then leaves those Ties with the lightmaps they have.</summary>
    public static void Forget(string level)
    {
        WithEditor(editor => { (editor["lightmaps"] as JsonObject)?.Remove(level); return 0; });
        OcclusionBake.Persist();
    }

    private static string? TexelPath(string file) => Project is { } p ? Path.Combine(p.DataFolder, "lightmaps", file) : null;

    private static void WriteTexels(string file, byte[] bytes)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(bytes);
        if (TexelPath(file) is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, buffer.ToArray());
        }
        else lock (Gate) MemoryTexels[file] = buffer.ToArray();
    }

    private static byte[]? ReadTexels(string file)
    {
        byte[]? packed;
        if (TexelPath(file) is { } path) packed = File.Exists(path) ? File.ReadAllBytes(path) : null;
        else lock (Gate) packed = MemoryTexels.GetValueOrDefault(file);
        if (packed == null) return null;
        try
        {
            using var deflate = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
            using var output = new MemoryStream();
            deflate.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException) { return null; }
    }
}

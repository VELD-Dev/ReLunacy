using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReLunacy.Engine.Packing;

namespace ReLunacy.Engine.Ui;

/// <summary>A movie a mod loads into a running screen: the LunaSDK loader attaches it to the screen's _root as
/// its own clip. Several mods can inject into the same screen; the loader picks each clip's depth.</summary>
public sealed record UiInjection(string Screen, string Movie);

/// <summary>A mod as its mod.json describes it, and the screens its movies load over.</summary>
public sealed record UiModInfo(string Guid, string Name, string Version, string Author, string Description)
{
    public List<UiInjection> Injections { get; } = [];
    public string? Lang { get; private set; }
    /// <summary>Only a mod with a module can have settings.</summary>
    public bool HasCode { get; init; } = true;

    public static UiModInfo? Read(string folder)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "mod.json"))) is not JsonObject o || Text(o, "guid") is not { Length: > 0 } guid) return null;
            var mod = new UiModInfo(guid, Text(o, "name") ?? guid, Text(o, "version") ?? "", Text(o, "author") ?? "", Text(o, "description") ?? "") { HasCode = Text(o, "module") is { Length: > 0 } };
            if (o["ui"] is not JsonObject ui) return mod;
            mod.Lang = Text(ui, "lang");
            foreach (var entry in ui["inject"] as JsonArray ?? [])
                if (entry is JsonObject i && Text(i, "screen") is { } screen && Text(i, "movie") is { } movie) mod.Injections.Add(new(screen, movie));
            return mod;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>The mod's texts in a language, English for those it lacks, by the tag a movie asks for.</summary>
    public Dictionary<string, string> Texts(string folder, string language)
    {
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Lang == null) return texts;
        foreach (string code in new[] { "en", language is "us" or "gb" ? "en" : language })
            try
            {
                string path = Path.Combine(folder, Lang, code + ".json");
                if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o)
                    foreach (var (key, _) in o) if (Text(o, key) is { } text) texts[$"luna.{Guid}.{key}"] = text;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return texts;
    }
}

/// <summary>
/// What a mod adds to a game's UI, as the LunaSDK loader reads it: the "ui" block of the mod's mod.json, with the
/// movies and string files it names, under the mod folder.
///
/// Version 1: "inject" (movies loaded into a screen, stacking), "override" (retail movie file → a whole
/// replacement; one wins per file), "lang" (folder of &lt;code&gt;.json string files answering
/// fscommand("Localize2", "luna.&lt;guid&gt;.&lt;key&gt;:&lt;var&gt;")).
/// </summary>
public sealed class UiPatch
{
    public const int Version = 1;

    public string Guid = "";
    public string Name = "";
    public string ModVersion = "1.0.0";
    public string Author = "";
    public string Description = "";
    /// <summary>The project the mod is made in: what it says of itself goes over what the mod.json says.</summary>
    public Projects.LunaProject? Project;
    /// <summary>LunaSDK game ranges, as mod.json writes them.</summary>
    public List<string> Games = ["NPUA80966:[01.20,01.20]"];

    public List<UiInjection> Injections = [];
    /// <summary>Movies by path in the mod folder (ui/luna_mods.swf).</summary>
    public Dictionary<string, SwfMovie> Movies = [];
    /// <summary>Other files the movies load, by path in the mod folder (ui/picture.tga).</summary>
    public Dictionary<string, byte[]> Files = [];
    /// <summary>Retail movie file name → path of its replacement in <see cref="Movies"/>.</summary>
    public Dictionary<string, string> Overrides = [];
    /// <summary>Language code (en, fr...) → key → text.</summary>
    public Dictionary<string, Dictionary<string, string>> Strings = [];

    /// <summary>Everything a project does to the UI: the game's movies it changed, whole, and its own movies, each over its
    /// screen, with the pictures both load.</summary>
    public static UiPatch FromProject(Projects.LunaProject project)
    {
        var mod = project.UiMod;
        var patch = new UiPatch { Guid = mod.Guid, Name = project.Name, Project = project };
        static bool IsMovie(string path) => path.EndsWith(".swf", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".gfx", StringComparison.OrdinalIgnoreCase);
        static string Folder(string path) => path[..(path.LastIndexOf('/') + 1)];
        foreach (var archive in project.Archives())
        {
            var movies = archive.Entries.Where(e => IsMovie(e.Path)).ToList();
            var folders = movies.Select(m => Folder(m.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                bool movie = IsMovie(entry.Path);
                if (!movie && !(entry.Path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) && folders.Contains(Folder(entry.Path)))) continue;
                if (project.Read(project.Absolute(archive.Path), entry.Path) is not { } bytes) continue;
                string path = "ui/" + Path.GetFileName(entry.Path);
                if (!movie) { patch.Files[path] = bytes; continue; }
                patch.Movies[path] = SwfMovie.Parse(bytes);
                patch.Overrides["/" + entry.Path.TrimStart('/')] = path;
            }
        }
        foreach (string file in project.UiFiles())
        {
            byte[] bytes = project.UiFile(file)!;
            string path = "ui/" + file;
            if (!IsMovie(file)) { patch.Files[path] = bytes; continue; }
            patch.Movies[path] = SwfMovie.Parse(bytes);
            if (mod.Screens.GetValueOrDefault(file) is { Length: > 0 } screen) patch.Injections.Add(new UiInjection(screen, path));
        }
        return patch;
    }

    public JsonObject UiBlock()
    {
        var ui = new JsonObject { ["version"] = Version };
        if (Injections.Count > 0)
            ui["inject"] = new JsonArray(Injections.Select(i => (JsonNode)new JsonObject { ["screen"] = i.Screen, ["movie"] = i.Movie }).ToArray());
        if (Overrides.Count > 0)
        {
            var o = new JsonObject();
            foreach (var (k, v) in Overrides) o[k] = v;
            ui["override"] = o;
        }
        if (Strings.Count > 0) ui["lang"] = "ui/lang";
        return ui;
    }

    /// <summary>Writes the mod folder: mod.json (kept and merged when it exists, only "ui" replaced), the movies
    /// and the string files. Returns the files written.</summary>
    public List<string> Export(string modFolder)
    {
        Directory.CreateDirectory(modFolder);
        var written = new List<string>();
        string manifestPath = Path.Combine(modFolder, "mod.json");
        JsonObject manifest;
        if (File.Exists(manifestPath))
        {
            manifest = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject ?? new JsonObject();
            Backups.Create(manifestPath);
        }
        else manifest = new JsonObject();

        manifest["api"] ??= 2;
        manifest["guid"] ??= Guid;
        manifest["name"] ??= Name;
        manifest["version"] ??= ModVersion;
        if (Author.Length > 0) manifest["author"] ??= Author;
        manifest["description"] ??= Description;
        if (Project?.Info is { } info)
        {
            if (Project.Renamed) manifest["name"] = info.Name;
            if (info.Version.Length > 0) manifest["version"] = info.Version;
            if (info.Author.Length > 0) manifest["author"] = info.Author;
            if (info.Description.Length > 0) manifest["description"] = info.Description;
        }
        manifest["games"] ??= new JsonArray(Games.Select(g => (JsonNode)JsonValue.Create(g)!).ToArray());
        // Translations already in the folder stay in use.
        var lang = (manifest["ui"] as JsonObject)?["lang"]?.DeepClone();
        var block = UiBlock();
        if (lang != null) block["lang"] ??= lang;
        manifest["ui"] = block;
        File.WriteAllText(manifestPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        written.Add(manifestPath);

        foreach (var (path, movie) in Movies)
        {
            string full = Path.Combine(modFolder, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (File.Exists(full)) Backups.Create(full);
            File.WriteAllBytes(full, movie.Write());
            written.Add(full);
        }

        foreach (var (path, bytes) in Files)
        {
            string full = Path.Combine(modFolder, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (File.Exists(full)) Backups.Create(full);
            File.WriteAllBytes(full, bytes);
            written.Add(full);
        }

        foreach (var (code, table) in Strings)
        {
            string full = Path.Combine(modFolder, "ui", "lang", code + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var o = new JsonObject();
            foreach (var (k, v) in table) o[k] = v;
            File.WriteAllText(full, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            written.Add(full);
        }
        return written;
    }
}

/// <summary>Makes movies from code: a one-frame SWF 8 whose frame script is ActionScript compiled by
/// <see cref="As2Compiler"/>. Plain "FWS" Flash, which GFx loads like its own "GFX" files.</summary>
public static class UiMovies
{
    public static SwfMovie FromScript(string actionScript, int width = 1280, int height = 720)
    {
        var movie = new SwfMovie
        {
            Signature = "FWS", Version = 8, Stage = new SwfRect(0, width * 20, 0, height * 20), FrameRate = 60 << 8, FrameCount = 1,
        };
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.FileAttributes, Body = [0, 0, 0, 0] });
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.SetBackgroundColor, Body = [0, 0, 0] });
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.DoAction, Body = As2Compiler.Compile(actionScript) });
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.ShowFrame });
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.End });
        return movie;
    }

    /// <summary>
    /// A movie showing one external image, the way retail movies reference their .tga files (GFx tag 1001, fetched
    /// through the game's file opener relative to the movie): a mod's icon on the Mods screen. "GFX" v8 with
    /// retail's exporter info; the image is a shape with a clipped bitmap fill, placed at depth 1, at (0, 0).
    /// The .tga is 32-bit uncompressed, top-left origin (descriptor 0x28), like retail's key_*.tga.tga.
    /// </summary>
    public static SwfMovie ImageMovie(string fileName, int width, int height)
    {
        var movie = new SwfMovie
        {
            Signature = "GFX", Version = 8, Stage = new SwfRect(0, width * 20, 0, height * 20), FrameRate = 60 << 8, FrameCount = 1,
        };
        var info = new SwfWriter();
        info.U16(0x020E);
        info.U32(0);
        info.U16(13);
        info.U8(0);
        info.U8(4);
        info.Bytes("Icon"u8);
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.GfxExporterInfo, Body = info.ToArray() });
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.FileAttributes, Body = [0, 0, 0, 0] });

        var image = new SwfWriter();
        image.U16(1);
        image.U16(13);
        image.U16(width);
        image.U16(height);
        byte[] name = Encoding.UTF8.GetBytes(fileName);
        image.U8(name.Length);
        image.Bytes(name);
        image.U8(name.Length);
        image.Bytes(name);
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.GfxDefineExternalImage, Body = image.ToArray(), LongHeader = true });

        int w = width * 20, h = height * 20;
        var shape = new SwfWriter();
        shape.U16(2);
        shape.Rect(new SwfRect(0, w, 0, h));
        shape.U8(1);
        shape.U8(0x41);
        shape.U16(1);
        shape.Matrix(SwfMatrix.Identity with { ScaleX = 20, ScaleY = 20 });
        shape.U8(0);
        shape.UB(4, 1);
        shape.UB(4, 0);
        // Style change: fill style 1 on the right, move to (0, 0).
        shape.UB(1, 0);
        shape.UB(5, 0b00101);
        shape.UB(5, 1);
        shape.SB(1, 0);
        shape.SB(1, 0);
        shape.UB(1, 1);
        void Line(int dx, int dy)
        {
            int bits = Math.Max(2, SwfWriter.SignedBits(dx, dy));
            shape.UB(1, 1);
            shape.UB(1, 1);
            shape.UB(4, (uint)(bits - 2));
            if (dx != 0 && dy != 0) { shape.UB(1, 1); shape.SB(bits, dx); shape.SB(bits, dy); }
            else { shape.UB(1, 0); shape.UB(1, dx == 0 ? 1u : 0u); shape.SB(bits, dx == 0 ? dy : dx); }
        }
        Line(w, 0);
        Line(0, h);
        Line(-w, 0);
        Line(0, -h);
        shape.UB(6, 0);
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.DefineShape, Body = shape.ToArray() });
        movie.Tags.Add(new SwfPlace { Depth = 1, CharacterId = 2 }.ToTag());
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.ShowFrame });
        movie.Tags.Add(new SwfTag { Code = (int)SwfTagCode.End });
        return movie;
    }

    /// <summary>A template's ActionScript (Ui/Templates/&lt;name&gt;.as) with %KEY% placeholders filled.</summary>
    public static string Template(string name, IReadOnlyDictionary<string, string>? values = null)
    {
        using var s = typeof(UiMovies).Assembly.GetManifestResourceStream($"ReLunacy.Engine.Ui.Templates.{name}.as")
            ?? throw new FileNotFoundException($"No UI template {name}.");
        string text = new StreamReader(s, Encoding.UTF8).ReadToEnd();
        if (values != null)
            foreach (var (k, v) in values) text = text.Replace($"%{k}%", v);
        return text;
    }

    public static IEnumerable<string> Templates() =>
        typeof(UiMovies).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("ReLunacy.Engine.Ui.Templates.") && n.EndsWith(".as"))
            .Select(n => n["ReLunacy.Engine.Ui.Templates.".Length..^3]);

    /// <summary>The Mods screen demo for A Crack in Time: a "MODS" entry in the main menu listing installed mods.</summary>
    public static UiPatch ModsScreen(string guid = "luna.mods_screen")
    {
        var patch = new UiPatch
        {
            Guid = guid,
            Name = "Mods Screen",
            Description = "Adds a MODS entry to the main menu that lists the installed mods.",
        };
        patch.Movies["ui/luna_mods.swf"] = FromScript(Template("ModsScreen", new Dictionary<string, string> { ["GUID"] = guid }));
        patch.Injections.Add(new UiInjection("MainMenu", "ui/luna_mods.swf"));
        patch.Strings["en"] = new() { ["mods"] = "MODS", ["none"] = "NO MODS INSTALLED", ["by"] = "BY " };
        patch.Strings["fr"] = new() { ["mods"] = "MODS", ["none"] = "AUCUN MOD INSTALLÉ", ["by"] = "PAR " };
        return patch;
    }
}

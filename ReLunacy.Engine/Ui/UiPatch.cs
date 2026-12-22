using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReLunacy.Engine.Packing;

namespace ReLunacy.Engine.Ui;

/// <summary>A movie a mod loads into a running screen: the LunaSDK loader attaches it to the screen's _root as
/// its own clip. Several mods can inject into the same screen; the loader picks each clip's depth.</summary>
public sealed record UiInjection(string Screen, string Movie);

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
    /// <summary>LunaSDK game ranges, as mod.json writes them.</summary>
    public List<string> Games = ["NPUA80966:[01.20,01.20]"];

    public List<UiInjection> Injections = [];
    /// <summary>Movies by path in the mod folder (ui/luna_mods.swf).</summary>
    public Dictionary<string, SwfMovie> Movies = [];
    /// <summary>Retail movie file name → path of its replacement in <see cref="Movies"/>.</summary>
    public Dictionary<string, string> Overrides = [];
    /// <summary>Language code (en, fr...) → key → text.</summary>
    public Dictionary<string, Dictionary<string, string>> Strings = [];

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
        manifest["games"] ??= new JsonArray(Games.Select(g => (JsonNode)JsonValue.Create(g)!).ToArray());
        manifest["ui"] = UiBlock();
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

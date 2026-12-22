using ReLunacy.Engine.Games;
using ReLunacy.Engine.Text;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// What a game's movies reach outside themselves, read from its archives: pictures beside the movie, the textures the
/// game registers for them by name, other movies, fonts, and the text tables.
/// </summary>
public sealed class GameMovieHost(GameMovieRef? movie, string? moviePath, GameId? game, string? gameFolder)
{
    /// <summary>A Crack in Time's sets, named from the code that registers them (0x4C8590 the main menu, 0x32ED24
    /// the button icons, 0x4A6C04 the pause menu).</summary>
    private const string MenuSet = "78d2f96402388bb3", IconSet = "34068c590791cf44", ControllerSet = "976ab9990224a8c8";
    private static readonly Dictionary<string, (string Set, int Index, bool Icon)> CrackInTime = new(StringComparer.OrdinalIgnoreCase)
    {
        ["frontendBG"] = (MenuSet, 0, false), ["e3_demo_background"] = (MenuSet, 1, false), ["e3_rcfacit_logo"] = (MenuSet, 6, false),
        ["insomniacgames"] = (MenuSet, 7, false), ["sce_presents"] = (MenuSet, 8, false), ["e3_demo_2009"] = (MenuSet, 9, false),
        ["esrb_rp_slate"] = (MenuSet, 12, false), ["e3_demo_background_blur"] = (MenuSet, 13, false), ["brightness_image"] = (MenuSet, 14, false),
        ["controller_image"] = (ControllerSet, 0, false),
        ["key_back"] = (IconSet, 0xCC, true), ["key_dpad"] = (IconSet, 0xCD, true), ["key_down"] = (IconSet, 0xCE, true), ["key_left"] = (IconSet, 0xCF, true),
        ["key_right"] = (IconSet, 0xD0, true), ["key_up"] = (IconSet, 0xD1, true), ["key_l1"] = (IconSet, 0xD2, true), ["key_l2"] = (IconSet, 0xD3, true),
        ["key_l3"] = (IconSet, 0xD4, true), ["key_lstick"] = (IconSet, 0xD5, true), ["key_r1"] = (IconSet, 0xD6, true), ["key_r2"] = (IconSet, 0xD7, true),
        ["key_r3"] = (IconSet, 0xD8, true), ["key_rstick"] = (IconSet, 0xD9, true), ["key_select"] = (IconSet, 0xDA, true), ["key_start"] = (IconSet, 0xDB, true),
        ["key_triangle"] = (IconSet, 0xDC, true), ["key_enter"] = (IconSet, 0xDD, true), ["key_square"] = (IconSet, 0xDE, true),
    };

    private readonly Dictionary<string, SwfLibrary?> _movies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(SwfLibrary, int), SwfBitmap?> _bitmaps = [];
    private readonly Dictionary<string, UiTextureSet?> _sets = [];
    private readonly Dictionary<string, SwfBitmap?> _images = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string>? _text;
    private string _language = "us";

    /// <summary>The code of the language text tags show in: us, fr...</summary>
    public string Language
    {
        get => _language;
        set { if (_language != value) { _language = value; _text = null; } }
    }

    public SwfFonts Fonts => field ??= new SwfFonts(OpenMovie);

    public MoviePlayerHost ForPlayer(Func<string, string, bool>? command = null) => new()
    {
        Bitmap = Bitmap, OpenMovie = OpenMovie, Image = Image, Localize = Localize, Command = command ?? ((_, _) => false),
    };

    private readonly Dictionary<string, byte[]> _provided = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gives a file that will be beside the movie once it is saved.</summary>
    public void Provide(string file, byte[] bytes)
    {
        _provided[file] = bytes;
        _images.Remove(file);
        ForgetBitmaps();
    }

    /// <summary>A file next to the movie, whatever the case of its name.</summary>
    public byte[]? Beside(string file)
    {
        file = Path.GetFileName(file.Replace('\\', '/'));
        if (_provided.TryGetValue(file, out var given)) return given;
        if (movie != null) return GameMovies.ReadBeside(movie, file) ?? GameMovies.ReadBeside(movie, file.ToLowerInvariant()) ?? GameMovies.ReadBeside(movie, "fonts/" + file.ToLowerInvariant());
        if (moviePath == null || Path.GetDirectoryName(moviePath) is not { } folder || !Directory.Exists(folder)) return null;
        string? found = Directory.EnumerateFiles(folder).FirstOrDefault(f => Path.GetFileName(f).Equals(file, StringComparison.OrdinalIgnoreCase));
        return found != null ? File.ReadAllBytes(found) : null;
    }

    public SwfLibrary? OpenMovie(string file)
    {
        file = Path.GetFileName(file.Replace('\\', '/'));
        if (_movies.TryGetValue(file, out var library)) return library;
        try { library = Beside(file) is { } bytes ? new SwfLibrary(SwfMovie.Parse(bytes)) : null; }
        catch (Exception e) when (e is IOException or InvalidDataException or IndexOutOfRangeException) { library = null; }
        return _movies[file] = library;
    }

    /// <summary>A bitmap character. Safe from the renderer's threads.</summary>
    public SwfBitmap? Bitmap(SwfLibrary library, int id)
    {
        lock (_bitmaps)
        {
            if (_bitmaps.TryGetValue((library, id), out var bitmap)) return bitmap;
            if (library.ExternalImages.TryGetValue(id, out var image)) bitmap = GameMovies.Decode(Beside(image.FileName));
            return _bitmaps[(library, id)] = bitmap;
        }
    }

    public void ForgetBitmaps() { lock (_bitmaps) _bitmaps.Clear(); }

    /// <summary>An img:// picture: a texture the game registers under that name, or a file beside the movie.</summary>
    public SwfBitmap? Image(string name)
    {
        if (_images.TryGetValue(name, out var image)) return image;
        if (game == GameId.ACrackInTime && CrackInTime.TryGetValue(name, out var texture) && Set(texture.Set) is { } set)
            image = texture.Icon ? set.Icon(texture.Index) : set.Decode(texture.Index);
        image ??= GameMovies.Decode(Beside(name) ?? Beside(name + ".tga") ?? Beside(name + ".tga.tga") ?? Beside(name + ".png"));
        return _images[name] = image;
    }

    private UiTextureSet? Set(string tuid)
    {
        if (_sets.TryGetValue(tuid, out var set)) return set;
        string folder = $"built/tuids/{tuid[..3]}/{tuid}/";
        string? archive = movie?.ArchivePath ?? (gameFolder != null ? Path.Combine(gameFolder, "global_cached.psarc") : null);
        try
        {
            if (archive != null && File.Exists(archive) && Read(archive, folder + "header.dat") is { } header && Read(archive, folder + "texel.dat") is { } texels)
                set = new UiTextureSet(header, texels);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { }
        return _sets[tuid] = set;

        static byte[]? Read(string archive, string path)
        {
            try { return Projects.GameFileOverlay.ReadEntry(archive, path) ?? Projects.GameFileOverlay.ReadEntry(archive, "/" + path); }
            catch (KeyNotFoundException) { return null; }
        }
    }

    public string? Localize(string tag) => Text.GetValueOrDefault(tag);

    private Dictionary<string, string> Text
    {
        get
        {
            if (_text != null) return _text;
            _text = new(StringComparer.OrdinalIgnoreCase);
            if (gameFolder == null || !Directory.Exists(gameFolder)) return _text;
            try
            {
                var tables = GameText.List(gameFolder);
                if ((tables.Find(t => t.Language == _language) ?? tables.FirstOrDefault()) is not { } source) return _text;
                var table = GameText.Read(source);
                for (int id = 0; id < table.Entries.Count; id++)
                    if (GameText.TagName(game, id) is { Length: > 0 } tag && table.Entries[id].Text is { } text) _text.TryAdd(tag, text);
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { }
            return _text;
        }
    }
}

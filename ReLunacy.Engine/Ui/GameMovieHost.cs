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
        ["upgrade_ammo"] = (IconSet, 0xDF, true), ["upgrade_bolts"] = (IconSet, 0xE0, true), ["upgrade_damage"] = (IconSet, 0xE1, true),
        ["upgrade_range"] = (IconSet, 0xE2, true), ["upgrade_speed"] = (IconSet, 0xE3, true),
        ["icon_base"] = (IconSet, 0x35, true), ["icon_zoni"] = (IconSet, 0x99, true), ["icon_gold_bolt"] = (IconSet, 0xF5, true),
        ["icon_blueprint"] = (IconSet, 0x124, true), ["icon_basher"] = (IconSet, 0x16, true), ["icon_mapper"] = (IconSet, 0x28, true),
        ["icon_magnetizer"] = (IconSet, 0x13, true), ["icon_card"] = (IconSet, 0x29, true), ["icon_armor"] = (IconSet, 0x12E, true),
        ["greatclock"] = (IconSet, 0x110, true), ["lumos"] = (IconSet, 0x111, true), ["moon"] = (IconSet, 0x112, true), ["morklon"] = (IconSet, 0x113, true),
        ["museum"] = (IconSet, 0x114, true), ["nefarious"] = (IconSet, 0x115, true), ["quantos"] = (IconSet, 0x116, true), ["stars0"] = (IconSet, 0x117, true),
        ["stars1"] = (IconSet, 0x118, true), ["stars2"] = (IconSet, 0x119, true), ["terachnos"] = (IconSet, 0x11A, true), ["torreniv"] = (IconSet, 0x11B, true),
        ["vapedia"] = (IconSet, 0x11C, true), ["vorselon"] = (IconSet, 0x11D, true), ["zanifar"] = (IconSet, 0x11E, true), ["arena"] = (IconSet, 0x11F, true),
        ["space_hud_custompart"] = (IconSet, 0x122, true), ["space_hud_goldbolt"] = (IconSet, 0x123, true), ["space_hud_rynopart"] = (IconSet, 0x124, true),
        ["space_hud_zoni"] = (IconSet, 0x125, true),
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
        Bitmap = Bitmap, OpenMovie = OpenMovie, Image = Image, Localize = Localize, Command = command ?? ((_, _) => false), Mods = Mods,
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
        if (movie != null && (GameMovies.ReadBeside(movie, file) ?? GameMovies.ReadBeside(movie, file.ToLowerInvariant()) ?? GameMovies.ReadBeside(movie, "fonts/" + file.ToLowerInvariant())) is { } own) return own;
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
        if (LevelPictures.Contains(name, StringComparer.OrdinalIgnoreCase)) ShowsLevel |= _dynamic < 0;
        if (_images.TryGetValue(name, out var image)) return image;
        if (name.Equals(ModelImage, StringComparison.OrdinalIgnoreCase)) return _model;
        if (game == GameId.ACrackInTime)
        {
            if (CrackInTime.TryGetValue(name, out var texture) && Set(texture.Set) is { } set)
                image = texture.Icon ? set.Icon(texture.Index) : set.Decode(texture.Index);
            else if (name.StartsWith("icon_", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(5), out int item) && item >= 0 && item < CrackInTimeUi.Items.Count)
                image = Set(IconSet)?.Icon(CrackInTimeUi.Items[item].Icon);
            else if (Record(name) is var (record, index) && record >= 0 && record < PictureSets.Count)
                image = Set(PictureSets[record])?.Decode(index);
        }
        image ??= GameMovies.Decode(Beside(name) ?? Beside(name + ".tga") ?? Beside(name + ".tga.tga") ?? Beside(name + ".png"));
        return _images[name] = image;
    }

    /// <summary>The picture the game renders a model into.</summary>
    public const string ModelImage = "moby_image";
    private SwfBitmap? _model;
    private int _level = 2, _dynamic = -1;

    /// <summary>The level the menus are shown in, by number (<see cref="CrackInTimeUi.Levels"/>, from 1).</summary>
    public int Level
    {
        get => _level;
        set { _level = value; foreach (string name in LevelPictures) _images.Remove(name); }
    }

    /// <summary>Whether a picture of the level's was asked for.</summary>
    public bool ShowsLevel { get; private set; }

    /// <summary>The model picture as rendered now; null while there is none.</summary>
    public void SetModel(SwfBitmap? image) => _model = image;

    /// <summary>setDynamicImage: the picture record shown as dynamicImage, until <see cref="Restart"/>.</summary>
    public void SetDynamicImage(int record)
    {
        _dynamic = record;
        _images.Remove("dynamicImage");
    }

    /// <summary>The movie starts over: no model, no picture chosen.</summary>
    public void Restart()
    {
        _model = null;
        ShowsLevel = false;
        SetDynamicImage(-1);
    }

    private static readonly string[] LevelPictures = ["overviewbg", "inventorybg", "levelPreview", "dynamicImage"];

    /// <summary>The picture record and the texture in it a name stands for, or -1: the pause menu's are its level's (0x4A6C04).</summary>
    private (int Record, int Index) Record(string name)
    {
        int level = _level >= 1 && _level <= CrackInTimeUi.Levels.Count ? CrackInTimeUi.Levels[_level - 1].Pictures : -1;
        return name.ToLowerInvariant() switch
        {
            "vendorbg" => (0, 0),
            "creditchallenge" => (4, 0), "creditclank" => (5, 0), "creditratchet" => (6, 0), "creditreturn" => (7, 0),
            "overviewbg" => (level, 0), "inventorybg" => (level, 1), "levelpreview" => (level, 2),
            // Until a menu picks one, the loading screens' own.
            "dynamicimage" => (_dynamic >= 0 ? _dynamic : CrackInTimeUi.LoadingPicture(_level), 0),
            _ => (-1, 0),
        };
    }

    private IReadOnlyList<string>? _pictureSets;
    private IReadOnlyList<string> PictureSets
    {
        get
        {
            if (_pictureSets != null) return _pictureSets;
            _pictureSets = [];
            string? archive = movie?.ArchivePath ?? (gameFolder != null ? Path.Combine(gameFolder, "global_cached.psarc") : null);
            try
            {
                if (archive != null && File.Exists(archive) && Projects.GameFileOverlay.ReadEntry(archive, "/packed/game/global_cached.toc") is { } toc)
                    _pictureSets = CrackInTimeUi.PictureSets(toc);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or KeyNotFoundException or ArgumentException) { }
            return _pictureSets;
        }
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

    public string? Localize(string tag) => ModText.GetValueOrDefault(tag) ?? Text.GetValueOrDefault(tag);

    /// <summary>The edited mod's own texts, by the tag its movie asks for.</summary>
    public Dictionary<string, string> ModText = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a Mods screen lists: the mods beside the game, or made-up ones when there are none.</summary>
    private List<UiModInfo> Mods()
    {
        var list = new List<UiModInfo>();
        for (var folder = gameFolder != null ? new DirectoryInfo(gameFolder) : null; folder != null && list.Count == 0; folder = folder.Parent)
        {
            string mods = Path.Combine(folder.FullName, "mods");
            if (Directory.Exists(mods)) list = Directory.EnumerateDirectories(mods).Order().Select(UiModInfo.Read).OfType<UiModInfo>().Take(30).ToList();
            if (folder.Name == "USRDIR") break;
        }
        return list.Count > 0 ? list :
        [
            new("sample.one", "First mod", "1.0.0", "Somebody", "A short description."),
            new("sample.two", "Second mod", "0.3.1", "Somebody else", "Another mod, with a longer description than the first one."),
            new("sample.three", "Third mod", "2.1.0", "Nobody", "") { HasCode = false },
        ];
    }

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

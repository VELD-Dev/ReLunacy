using System.Numerics;
using ReLunacy.Core.Frames.Modals;
using ReLunacy.Core.Project;
using ReLunacy.Engine.Games;
using ReLunacy.Engine.Packing;
using ReLunacy.Engine.Projects;
using ReLunacy.Engine.Rendering.Resources;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>
/// View > UI Editor: the game's Scaleform menu movies (scaleform/*.swf in A Crack in Time, ui/screens/*.swf in All 4
/// One and Into the Nexus).
///
/// Two views share the stage. Preview runs the movie's ActionScript (<see cref="MoviePlayer"/>), since the menus build
/// themselves from code, and shows the clips that made. Edit shows one symbol's timeline as the movie stores it,
/// in its place on the running menu, with the tools that change it. Both draw the tree of what is on the stage; an object a timeline placed can be moved
/// in either. Scripts are edited in place, decompiled and compiled back into the same tag. Everything saves into the
/// project, or exports as a LunaSDK UI patch.
/// </summary>
public sealed partial class UiEditorFrame : DockedFrame, IDisposable
{
    protected override ImGuiCond DockingConditions { get; set; } = ImGuiCond.Appearing;
    protected override Vector2 DefaultPosition { get; set; } = ImGui.GetWorkCenter(ImGui.GetMainViewport());
    protected override ImGuiWindowFlags WindowFlags { get; set; } = ImGuiWindowFlags.None;

    private string? _gameFolder;
    private List<GameMovieRef> _movies = [];
    private GameMovieRef? _movieRef;
    private string? _moviePath;
    private string _movieName = "";
    private SwfMovie? _movie;
    private SwfLibrary? _library;
    private GameMovieHost? _host;
    /// <summary>Pictures added to the movie, saved beside it.</summary>
    private readonly Dictionary<string, byte[]> _added = new(StringComparer.OrdinalIgnoreCase);
    private bool _dirty;
    private string? _status;
    private GameCacheNotice? _exportCache;

    private float _leftWidth = 290f, _rightWidth = 320f, _codeHeight = 320f;

    private int _timeline;
    private int _frame;
    private readonly List<int> _back = [];

    private string _modGuid = "";
    private string _modFolder = "";
    private string _newName = "my_menu";
    private int _newWidth = 1280, _newHeight = 720;

    public bool Focused { get; private set; }
    /// <summary>With no project open the edits wait here for one, rather than hold up its opening.</summary>
    public bool Dirty => Unsaved && ProjectSession.Current != null;
    private bool Unsaved => _dirty || _drafts.Count > 0;

    public UiEditorFrame()
    {
        FrameName = LM.Get("GUI_Frame_UiEditor");
        SetUpCode();
    }

    public void Dispose()
    {
        if (ProjectSession.Current != null && Unsaved) Save();
        Release();
        _model.Dispose();
    }

    // ---- Loading ----------------------------------------------------------------------------------------------

    /// <summary>The game the movies are from: known from its folder before a level is open.</summary>
    private GameId? Game => ProjectSession.Game ?? _folderGame;
    private GameId? _folderGame;

    private void Scan()
    {
        if (!ReferenceEquals(_project, ProjectSession.Current)) OnProject(ProjectSession.Current);
        string? folder = ProjectSession.GameFolder;
        if (folder == _gameFolder) return;
        _gameFolder = folder;
        _movies = folder != null ? GameMovies.List(folder) : [];
        string levels = Path.Combine(folder ?? "", "..", "levels");
        _folderGame = folder != null && Directory.Exists(levels)
            ? Directory.EnumerateDirectories(levels).Select(l => GameDefinitions.FromLevelPath(Path.GetFullPath(l))).FirstOrDefault(g => g != null)?.Id : null;
    }

    private void Open(SwfMovie movie, GameMovieRef? source, string? path, string name)
    {
        _movie = movie;
        _library = new SwfLibrary(movie);
        _movieRef = source;
        _moviePath = path;
        _movieName = name;
        // The menus as the open level shows them.
        if (LunaWindow.Instance.fileManager?.SourcePath is { } source0)
        {
            int open = CrackInTimeUi.Levels.ToList().FindIndex(l => Path.GetFullPath(source0).Split('/', '\\').Contains(l.Level, StringComparer.OrdinalIgnoreCase));
            if (open >= 0) _level = open + 1;
        }
        _added.Clear();
        if (path != null) FindMod(path);
        SetUpHost();
        _timeline = 0;
        _frame = 0;
        _back.Clear();
        _selectedSymbol = -1;
        _picked = null;
        _selection.Clear();
        _hidden.Clear();
        _undo.Clear();
        _redo.Clear();
        _pins.Clear();
        _layers.Clear();
        _rolling = false;
        _dirty = false;
        _fit = true;
        _status = null;
        ListScripts(true);
        // A movie that draws nothing by itself is a menu its scripts build.
        _preview = true;
        _clip = null;
        _startScript = null;
        StartPreview();
    }

    // ---- A mod's movie over the game's screen

    /// <summary>The game's movie the edited one is loaded over.</summary>
    private GameMovieRef? _overRef;
    private SwfLibrary? _over;

    private GameMovieRef? MovieOf(string screen) => _movies.Find(m => Path.GetFileNameWithoutExtension(m.Name).Equals(screen, StringComparison.OrdinalIgnoreCase));

    /// <summary>A movie in a mod's folder: the mod says which screen it goes over.</summary>
    private void FindMod(string path)
    {
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(path)); folder != null; folder = Path.GetDirectoryName(folder))
        {
            if (!File.Exists(Path.Combine(folder, "mod.json"))) continue;
            if (UiModInfo.Read(folder) is not { } mod) return;
            string file = Path.GetRelativePath(folder, Path.GetFullPath(path)).Replace('\\', '/');
            if (mod.Injections.Find(i => i.Movie.Equals(file, StringComparison.OrdinalIgnoreCase)) is not { } over) return;
            _screens[_movieName] = over.Screen;
            if (_modGuid.Length == 0) (_modGuid, _modFolder) = (mod.Guid, folder);
            return;
        }
    }

    /// <summary>What the preview reads from: the game's files, and those beside the movie.</summary>
    private void SetUpHost()
    {
        _over = null;
        _overRef = _movieRef == null && _screens.GetValueOrDefault(_movieName) is { Length: > 0 } screen ? MovieOf(screen) : null;
        if (_overRef != null)
            try { _over = new SwfLibrary(SwfMovie.Parse(GameMovies.Read(_overRef))); }
            catch (Exception e) when (e is IOException or InvalidDataException) { _status = e.Message; _overRef = null; }
        // A movie of the project's own takes its fonts from the game's.
        _host = new GameMovieHost(_movieRef ?? _overRef ?? (_moviePath == null ? _movies.FirstOrDefault() : null), _moviePath, Game, _gameFolder) { Language = _language, Level = _level };
        if (_movieRef == null && _moviePath == null && _project != null)
            foreach (string file in _project.UiFiles()) if (!IsMovie(file)) _host.Provide(file, _project.UiFile(file)!);
        foreach (var (file, bytes) in _added) _host.Provide(file, bytes);
    }

    private void SetScreen(string screen)
    {
        _screens[_movieName] = screen;
        SaveMod();
        SetUpHost();
        _startScript = null;
        StartPreview();
        _clip = _player!.Instance(_timeline);
    }

    private void OpenGame(GameMovieRef movie)
    {
        try { Open(SwfMovie.Parse(GameMovies.Read(movie)), movie, null, movie.Name); }
        catch (Exception e) when (e is IOException or InvalidDataException) { _status = e.Message; }
    }

    private void OpenFile(string path)
    {
        try { Open(SwfMovie.Parse(File.ReadAllBytes(path)), null, path, Path.GetFileName(path)); }
        catch (Exception e) when (e is IOException or InvalidDataException) { _status = e.Message; }
    }

    // ---- Project ------------------------------------------------------------------------------------------------

    private LunaProject? _project;
    private bool _saveWhenOpen;
    private Dictionary<string, string> _screens = [];

    /// <summary>A project was opened, closed or changed: its mod settings come in, and the open movie as it holds it.</summary>
    private void OnProject(LunaProject? project)
    {
        _project = project;
        var mod = project?.UiMod;
        bool save = _saveWhenOpen && project != null;
        var (guid, folder, screen) = (_modGuid, _modFolder, _screens.GetValueOrDefault(_movieName));
        _modGuid = mod?.Guid ?? "";
        _modFolder = mod?.Folder ?? "";
        _screens = mod?.Screens ?? [];
        // The movie on screen goes in with its screen, and its mod when the project has none.
        if (save && _movieRef == null)
        {
            if (screen != null) _screens[_movieName] = screen;
            if (_modGuid.Length == 0) (_modGuid, _modFolder) = (guid, folder);
        }
        _saveWhenOpen = false;
        if (save) Save();
        else if (!Unsaved && _movieRef is { } movie) OpenGame(movie);
    }

    private void SaveMod()
    {
        if (_project == null) return;
        try { _project.UiMod = new ProjectUiMod(_modGuid, _modFolder, _screens); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status = e.Message; }
    }

    private static bool IsMovie(string file) => file.EndsWith(".swf", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".gfx", StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens a movie made in the project, with the pictures kept beside it.</summary>
    private void OpenOwn(string name)
    {
        try
        {
            if (_project?.UiFile(name) is not { } bytes) return;
            Open(SwfMovie.Parse(bytes), null, null, name);
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { _status = e.Message; }
    }

    // ---- Undo -------------------------------------------------------------------------------------------------

    private readonly record struct Snapshot(byte[] Movie, int Timeline, int Frame, string What, Dictionary<int, Dictionary<int, (int Frame, bool Tween)[]>> Pins);
    private readonly List<Snapshot> _undo = [], _redo = [];
    private string _lastChange = "";
    private long _lastChangeAt;

    private Snapshot Take(string what) => new(_movie!.Write(), _timeline, _frame, what, _pins.ToDictionary(p => p.Key, p => new Dictionary<int, (int Frame, bool Tween)[]>(p.Value)));

    /// <summary>Call ahead of a change. Changes of the same kind in quick succession (a dragged value) undo as one.</summary>
    private void Before(string what)
    {
        long now = Environment.TickCount64;
        bool same = what == _lastChange && now - _lastChangeAt < 900 && _undo.Count > 0;
        _lastChange = what;
        _lastChangeAt = now;
        if (same) return;
        _undo.Add(Take(what));
        if (_undo.Count > 100) _undo.RemoveAt(0);
        _redo.Clear();
    }

    private void History(List<Snapshot> from, List<Snapshot> to)
    {
        if (from.Count == 0 || _movie == null) return;
        var s = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(Take(s.What));
        _movie = SwfMovie.Parse(s.Movie);
        _library = new SwfLibrary(_movie);
        _timeline = s.Timeline == 0 || _library.Characters.ContainsKey(s.Timeline) ? s.Timeline : 0;
        _frame = s.Frame;
        _pins = s.Pins;
        if (_clip?.CharacterId != _timeline) _clip = _player?.Instance(_timeline);
        _lastChange = "";
        _dirty = true;
        Restructured();
    }

    /// <summary>A value changed: what is drawn is out of date.</summary>
    private void Changed()
    {
        _dirty = true;
        _redraw = true;
        _objects = null;
        _layers.Clear();
        _changedAt = Environment.TickCount64;
        _next = null;
        if (!_preview) _previewStale = true;
    }

    /// <summary>Tags came or went.</summary>
    private void Restructured()
    {
        _library!.Refresh();
        ListScripts(false);
        Changed();
        if (_preview) Reload(); else _previewStale = true;
    }

    // ---- Layout -----------------------------------------------------------------------------------------------

    protected override void Render(double deltaTime)
    {
        Focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        Scan();
        DrawToolbar();
        if (_movie == null)
        {
            ImGui.TextDisabled(_movies.Count == 0 ? LM.Get("GUI_UiEditor_NoMovies") : LM.Get("GUI_UiEditor_PickMovie"));
            return;
        }
        PollScripts();
        Shortcuts();
        DrawOutside();

        var avail = ImGui.GetContentRegionAvail();
        float grip = 6f;
        _leftWidth = Math.Clamp(_leftWidth, 160f, Math.Max(160f, avail.X * 0.45f));
        _rightWidth = Math.Clamp(_rightWidth, 180f, Math.Max(180f, avail.X * 0.45f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, 0));
        ImGui.BeginGroup();
        ImGui.PopStyleVar();

        if (ImGui.BeginChild("##ui_left", new Vector2(_leftWidth, avail.Y), ImGuiChildFlags.Borders)) DrawLeft();
        ImGui.EndChild();
        ImGui.SameLine(0, 0);
        Splitter("##ui_split_left", new Vector2(grip, avail.Y), d => _leftWidth += d.X, ImGuiMouseCursor.ResizeEw);
        ImGui.SameLine(0, 0);

        float middle = Math.Max(120f, avail.X - _leftWidth - _rightWidth - grip * 2);
        if (ImGui.BeginChild("##ui_middle", new Vector2(middle, avail.Y), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            bool code = _open != null;
            _logHeight = Math.Clamp(_logHeight, 90f, Math.Max(90f, avail.Y - 300f));
            float height = _showLog ? avail.Y - _logHeight - grip : avail.Y;
            if (!code || !_codeOnly)
            {
                _codeHeight = Math.Clamp(_codeHeight, 100f, Math.Max(100f, height - 160f));
                float stage = code ? height - _codeHeight - grip : height;
                bool timeline = TimelineShown;
                if (timeline)
                {
                    _timelineHeight = Math.Clamp(_timelineHeight, 90f, Math.Max(90f, stage - 140f));
                    stage -= _timelineHeight + grip;
                }
                if (ImGui.BeginChild("##ui_stage", new Vector2(middle, stage), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoNavInputs))
                    DrawStage(deltaTime);
                ImGui.EndChild();
                if (timeline)
                {
                    Splitter("##ui_split_timeline", new Vector2(middle, grip), d => _timelineHeight -= d.Y, ImGuiMouseCursor.ResizeNs);
                    if (ImGui.BeginChild("##ui_timeline", new Vector2(middle, _timelineHeight), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoNavInputs) && !_preview)
                        DrawTimeline(deltaTime);
                    ImGui.EndChild();
                }
                if (code) Splitter("##ui_split_code", new Vector2(middle, grip), d => _codeHeight -= d.Y, ImGuiMouseCursor.ResizeNs);
            }
            if (code)
            {
                if (ImGui.BeginChild("##ui_code", new Vector2(middle, _showLog ? _codeOnly ? height : _codeHeight : ImGui.GetContentRegionAvail().Y), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                    DrawCode(deltaTime);
                ImGui.EndChild();
            }
            if (_showLog)
            {
                Splitter("##ui_split_log", new Vector2(middle, grip), d => _logHeight -= d.Y, ImGuiMouseCursor.ResizeNs);
                if (ImGui.BeginChild("##ui_log_pane", new Vector2(middle, ImGui.GetContentRegionAvail().Y), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)) DrawLog();
                ImGui.EndChild();
            }
        }
        ImGui.EndChild();
        ImGui.SameLine(0, 0);
        Splitter("##ui_split_right", new Vector2(grip, avail.Y), d => _rightWidth -= d.X, ImGuiMouseCursor.ResizeEw);
        ImGui.SameLine(0, 0);
        if (ImGui.BeginChild("##ui_inspector", new Vector2(0, avail.Y), ImGuiChildFlags.Borders)) DrawInspector();
        ImGui.EndChild();
        ImGui.EndGroup();
    }

    private static void Splitter(string id, Vector2 size, Action<Vector2> drag, ImGuiMouseCursor cursor)
    {
        ImGui.InvisibleButton(id, size);
        if (ImGui.IsItemHovered() || ImGui.IsItemActive()) ImGui.SetMouseCursor(cursor);
        if (ImGui.IsItemActive()) drag(ImGui.GetIO().MouseDelta);
        uint colour = ImGui.GetColorU32(ImGui.IsItemActive() ? ImGuiCol.SeparatorActive : ImGui.IsItemHovered() ? ImGuiCol.SeparatorHovered : ImGuiCol.Separator);
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax(), mid = (min + max) / 2;
        if (size.X < size.Y) ImGui.GetWindowDrawList().AddLine(new Vector2(mid.X, min.Y), new Vector2(mid.X, max.Y), colour);
        else ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, mid.Y), new Vector2(max.X, mid.Y), colour);
    }

    private static void Tip(string key)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get(key));
    }

    private static bool Toggle(string icon, string id, ref bool on)
    {
        bool was = on;
        if (was) ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
        bool clicked = ImGuiPlus.IconButton(icon, id);
        if (was) ImGui.PopStyleColor();
        if (clicked) on = !on;
        return clicked;
    }

    private void Shortcuts()
    {
        var io = ImGui.GetIO();
        if (!Focused || _code.HasFocus || io.WantTextInput) return;
        if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Z)) { if (io.KeyShift) History(_redo, _undo); else History(_undo, _redo); }
        else if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Y)) History(_redo, _undo);
        else if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.D)) Duplicate();
        else if (ImGui.IsKeyPressed(ImGuiKey.Delete)) RemoveSelected();
        else if (TimelineShown) TimelineKeys();
    }

    // ---- Toolbar ------------------------------------------------------------------------------------------------

    private void DrawToolbar()
    {
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo("##ui_movie", _movie == null ? LM.Get("GUI_UiEditor_Movie") : (Unsaved ? "* " : "") + _movieName, ImGuiComboFlags.HeightLargest))
        {
            var own = _project?.UiFiles().Where(IsMovie).ToList() ?? [];
            if (own.Count > 0) ImGui.SeparatorText(LM.Get("GUI_UiEditor_ProjectMovies"));
            foreach (string name in own)
                if (ImGui.Selectable($"{name}##own", _movieRef == null && _movieName == name)) Ask(() => OpenOwn(name));
            if (own.Count > 0) ImGui.SeparatorText(LM.Get("GUI_UiEditor_GameMovies"));
            foreach (var m in _movies)
                if (ImGui.Selectable($"{m.Name}##{m.EntryPath}", ReferenceEquals(m, _movieRef)) && !ReferenceEquals(m, _movieRef)) Ask(() => OpenGame(m));
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Plus, "ui_new")) ImGui.OpenPopup("##ui_new_popup");
        Tip("GUI_UiEditor_NewMovie");
        DrawNewPopup();
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.FolderOpen, "ui_open") && Pick.File("swf,gfx") is { } path) Ask(() => OpenFile(path));
        Tip("GUI_UiEditor_OpenFile");
        ImGui.SameLine();
        ImGui.BeginDisabled(_movie == null || !Savable);
        if (ImGuiPlus.IconButton(Icons.Save, "ui_save")) Save();
        ImGui.EndDisabled();
        Tip("GUI_UiEditor_SaveProject");
        ImGui.SameLine();
        ImGui.BeginDisabled(_movie == null);
        if (ImGuiPlus.IconButton(Icons.Download, "ui_save_file")) SaveFile();
        Tip("GUI_UiEditor_SaveFile");
        ImGui.SameLine();
        ImGui.BeginDisabled(_undo.Count == 0);
        if (ImGuiPlus.IconButton(Icons.Undo, "ui_undo")) History(_undo, _redo);
        ImGui.EndDisabled();
        if (_undo.Count > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_MenuItem_UndoWhat", _undo[^1].What));
        ImGui.SameLine();
        ImGui.BeginDisabled(_redo.Count == 0);
        if (ImGuiPlus.IconButton(Icons.Redo, "ui_redo")) History(_redo, _undo);
        ImGui.EndDisabled();
        if (_redo.Count > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_MenuItem_RedoWhat", _redo[^1].What));
        ImGui.SameLine();
        if (ImGui.Button(ImGuiPlus.Label(Icons.Plus, LM.Get("GUI_UiEditor_Add")))) ImGui.OpenPopup("##ui_add");
        DrawAddPopup();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(ImGuiPlus.Label(Icons.Upload, LM.Get("GUI_UiEditor_Export")))) ImGui.OpenPopup("##ui_export");
        DrawExportPopup();
        DrawSaved();
        if (_status != null)
        {
            ImGui.SameLine(0, 16);
            ImGui.TextDisabled(_status);
        }
        DrawDiscardPopup();
    }

    /// <summary>A movie from a file is kept once it is in the project.</summary>
    private bool Savable => Unsaved || _movieRef == null && _moviePath != null;

    /// <summary>Whether the movie on screen is kept, and where.</summary>
    private void DrawSaved()
    {
        if (_movie == null) return;
        bool own = _movieRef == null && _project?.UiFile(_movieName) != null;
        string? key = Unsaved ? "GUI_UiEditor_StateUnsaved" : _moviePath != null ? own ? "GUI_UiEditor_StateOther" : "GUI_UiEditor_StateFile" : own ? "GUI_UiEditor_StateSaved" : null;
        if (key == null) return;
        ImGui.SameLine(0, 16);
        if (Savable) ImGui.TextColored(new Vector4(1, 0.8f, 0.35f, 1), LM.Get(key)); else ImGui.TextDisabled(LM.Get(key, _project!.Name));
        Tip("GUI_UiEditor_StateTip");
    }

    private Action? _discard;
    private bool _askDiscard;

    /// <summary>Does something that leaves this movie, asking first when it holds unsaved changes.</summary>
    private void Ask(Action then)
    {
        if (!Unsaved) { then(); return; }
        _discard = then;
        _askDiscard = true;
    }

    private void DrawDiscardPopup()
    {
        if (_askDiscard) { ImGui.OpenPopup("##ui_discard"); _askDiscard = false; }
        Pick.Centre();
        if (!ImGui.BeginPopupModal("##ui_discard", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar)) return;
        ImGui.TextUnformatted(LM.Get("GUI_UiEditor_Discard", _movieName));
        bool canSave = _project != null;
        ImGui.BeginDisabled(!canSave);
        if (ImGui.Button(LM.Get("GUI_UiEditor_SaveAndGo")) && Save()) { ImGui.CloseCurrentPopup(); _discard?.Invoke(); }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(LM.Get("GUI_UiEditor_DiscardGo"))) { ImGui.CloseCurrentPopup(); _discard?.Invoke(); }
        ImGui.SameLine();
        if (ImGui.Button(LM.Get("GUI_UiEditor_Cancel"))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawNewPopup()
    {
        if (!ImGui.BeginPopup("##ui_new_popup")) return;
        ImGui.SetNextItemWidth(200);
        ImGui.InputText(LM.Get("GUI_UiEditor_Name"), ref _newName, 64);
        ImGui.SetNextItemWidth(200);
        ImGui.InputInt(LM.Get("GUI_UiEditor_Width"), ref _newWidth);
        ImGui.SetNextItemWidth(200);
        ImGui.InputInt(LM.Get("GUI_UiEditor_Height"), ref _newHeight);
        string file = _newName.Trim() + ".swf";
        bool taken = _movies.Any(m => m.Name.Equals(file, StringComparison.OrdinalIgnoreCase)) || _project?.UiFiles().Contains(file, StringComparer.OrdinalIgnoreCase) == true;
        ImGui.BeginDisabled(_newName.Trim().Length == 0 || taken || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0);
        if (ImGui.Button(LM.Get("GUI_UiEditor_Create")))
        {
            ImGui.CloseCurrentPopup();
            Ask(() =>
            {
                Open(SwfEdit.NewMovie(Math.Clamp(_newWidth, 1, 4096), Math.Clamp(_newHeight, 1, 4096), 60), null, null, file);
                _dirty = true;
                Show(false);
            });
        }
        ImGui.EndDisabled();
        ImGui.EndPopup();
    }

    private void DrawExportPopup()
    {
        if (!ImGui.BeginPopup("##ui_export")) return;
        ImGui.TextUnformatted(LM.Get("GUI_UiEditor_ExportTitle"));
        ImGui.SetNextItemWidth(260);
        ImGui.InputTextWithHint(LM.Get("GUI_UiEditor_ModGuid"), "author.my_mod", ref _modGuid, 128);
        if (ImGui.IsItemDeactivatedAfterEdit()) SaveMod();
        ImGui.SetNextItemWidth(260);
        ImGui.InputText(LM.Get("GUI_UiEditor_ModFolder"), ref _modFolder, 512);
        if (ImGui.IsItemDeactivatedAfterEdit()) SaveMod();
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.FolderOpen, "ui_mod_folder") && Pick.Folder(_modFolder) is { } folder) { _modFolder = folder; SaveMod(); }
        ImGui.Separator();
        bool ready = _modGuid.Length > 0 && _modFolder.Length > 0;
        if (ImGui.Selectable(LM.Get("GUI_UiEditor_ExportProject"), false, Row(ready && _project != null))) ExportProject();
        Tip("GUI_UiEditor_ExportProjectTip");
        if (_movie != null && _movieRef != null)
        {
            if (ImGui.Selectable(LM.Get("GUI_UiEditor_ExportOverride"), false, Row(ready)))
            {
                var patch = Patch(out string path);
                patch.Overrides["/" + _movieRef.EntryPath.TrimStart('/')] = path;
                Export(patch);
            }
            Tip("GUI_UiEditor_ExportOverrideTip");
        }
        else if (_movie != null)
        {
            string screen = _screens.GetValueOrDefault(_movieName, "");
            if (ImGui.Selectable(LM.Get("GUI_UiEditor_ExportInject", screen), false, Row(ready && screen.Length > 0)))
            {
                var patch = Patch(out string path);
                patch.Injections.Add(new UiInjection(screen, path));
                Export(patch);
            }
            Tip("GUI_UiEditor_ExportInjectTip");
        }
        ImGui.Separator();
        if (ImGui.Selectable(LM.Get("GUI_UiEditor_ExportModsScreen"), false, Row(ready))) Export(UiMovies.ModsScreen(_modGuid));
        Tip("GUI_UiEditor_ExportModsScreenTip");
        if (_exportCache != null)
        {
            ImGui.Separator();
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 420);
            _exportCache.Draw();
            ImGui.PopTextWrapPos();
        }
        ImGui.EndPopup();
    }

    private static ImGuiSelectableFlags Row(bool enabled) => ImGuiSelectableFlags.NoAutoClosePopups | (enabled ? 0 : ImGuiSelectableFlags.Disabled);

    /// <summary>Everything the project holds for the UI, as one mod.</summary>
    private void ExportProject()
    {
        if (_project == null || Unsaved && !Save()) return;
        SaveMod();
        try { Export(UiPatch.FromProject(_project)); }
        catch (Exception e) when (e is IOException or InvalidDataException) { _status = e.Message; }
    }

    /// <summary>The screen a movie of the project's own is loaded over.</summary>
    private void ScreenField()
    {
        string screen = _screens.GetValueOrDefault(_movieName, "");
        if (ImGui.BeginCombo(LM.Get("GUI_UiEditor_Screen"), screen))
        {
            if (ImGui.Selectable("-", screen.Length == 0)) SetScreen("");
            foreach (var m in _movies)
            {
                string name = Path.GetFileNameWithoutExtension(m.Name);
                if (ImGui.Selectable($"{name}##{m.EntryPath}", name.Equals(screen, StringComparison.OrdinalIgnoreCase))) SetScreen(name);
            }
            ImGui.EndCombo();
        }
        Tip("GUI_UiEditor_ScreenTip");
    }

    private UiPatch Patch(out string path)
    {
        var patch = new UiPatch { Guid = _modGuid, Name = _project?.Name ?? _modGuid, Project = _project };
        path = "ui/" + _movieName;
        patch.Movies[path] = _movie!;
        foreach (var (file, bytes) in _added) patch.Files["ui/" + file] = bytes;
        return patch;
    }

    private void Export(UiPatch patch)
    {
        if (_movie != null && !ApplyDrafts()) return;
        try
        {
            var files = patch.Export(_modFolder);
            _status = LM.Get("GUI_UiEditor_Exported", files.Count, _modFolder);
            // The game's disk cache keeps a mod's old movie, whatever the date and size of the new one.
            string written = Path.Combine(_modFolder, "mod.json");
            _exportCache = GameCaches.Find(written).Count > 0 ? new GameCacheNotice(written) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or As2.AssembleException or As2Compiler.CompileException)
        {
            _status = e.Message;
        }
    }

    /// <summary>Saves the movie, and pictures added to it, into the open project: a game's movie as a change to its archive, a
    /// new one as a file of the project's own. With no project open, a new one is offered first.</summary>
    public bool Save()
    {
        if (_movie == null || !Savable) return true;
        if (ProjectSession.Current is not { } project)
        {
            _saveWhenOpen = true;
            if (!LunaWindow.Instance.IsAnyFrameOpened<NewProjectModal>()) LunaWindow.Instance.AddFrame(new NewProjectModal(saveAfter: false));
            return false;
        }
        if (!ApplyDrafts()) return false;
        if (_movieRef == null)
        {
            try
            {
                project.SetUiFiles(new Dictionary<string, byte[]>(_added) { [_movieName] = _movie.Write() });
                SaveMod();
                _moviePath = null;
                _dirty = false;
                _status = null;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status = e.Message; return false; }
        }
        string folder = _movieRef.EntryPath[..(_movieRef.EntryPath.LastIndexOf('/') + 1)];
        var replaced = new Dictionary<string, byte[]> { [_movieRef.EntryPath] = _movie.Write() };
        var additions = new Dictionary<string, byte[]>();
        foreach (var (file, bytes) in _added) (GameMovies.ReadBeside(_movieRef, file) != null ? replaced : additions)[folder + file] = bytes;
        var result = project.Sink.WriteArchive(_movieRef.ArchivePath, replaced, additions);
        _status = result.Summary;
        if (result.Succeeded) _dirty = false;
        return result.Succeeded;
    }

    /// <summary>Drops unsaved changes.</summary>
    public void Revert()
    {
        if (!Unsaved) return;
        if (_movieRef != null) { OpenGame(_movieRef); return; }
        if (_project?.UiFile(_movieName) != null) { OpenOwn(_movieName); return; }
        _movie = null;
        _dirty = false;
        _drafts.Clear();
        _open = null;
    }

    private void SaveFile()
    {
        if (_movie == null || Pick.Folder(_moviePath != null ? Path.GetDirectoryName(_moviePath)! : "") is not { } folder || !ApplyDrafts()) return;
        try
        {
            foreach (var (file, bytes) in _added.Append(new(_movieName, _movie.Write())))
            {
                string path = Path.Combine(folder, file);
                if (File.Exists(path)) Backups.Create(path);
                File.WriteAllBytes(path, bytes);
            }
            _status = Path.Combine(folder, _movieName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status = e.Message; }
    }
}

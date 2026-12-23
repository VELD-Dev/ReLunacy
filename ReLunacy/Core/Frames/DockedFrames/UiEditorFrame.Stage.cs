using ReLunacy.Core.Placement;
using ReLunacy.Engine.Games;
using System.Numerics;
using ReLunacy.Engine.Rendering.Resources;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>The stage: playing the movie, drawing it, and the tools that pick, move, scale, turn and line things up.</summary>
public sealed partial class UiEditorFrame
{
    // ---- Preview
    private bool _preview = true, _playing = true, _previewStale;
    private MoviePlayer? _player;
    private string? _startScript;
    private string _language = "us";
    private DisplayNode? _live;

    // ---- Edit
    private readonly List<int> _selection = [];
    private readonly HashSet<int> _hidden = [];
    private SortedDictionary<int, SwfDisplayObject>? _objects;
    /// <summary>The running copy of the symbol on the stage, which the menu is drawn around.</summary>
    private MovieClip? _clip;
    private bool _around = true;
    /// <summary>Characters edited since the menu started.</summary>
    private readonly HashSet<int> _changed = [];
    private bool _snapObjects = true, _snapStage = true, _snapGrid, _showGrid;
    private int _grid = 10;

    // ---- Picture
    private SwfGpuRenderer? _gpu;
    private ImTextureRef _image;
    private Vector2 _imageSize;
    private bool _redraw = true;
    private float _zoom = 1f;
    private Vector2 _pan;
    private bool _fit = true;
    /// <summary>The view was fitted and not moved since: it follows the pane's size.</summary>
    private bool _fitted;
    private Vector2 _fittedTo;
    private Matrix3x2 _view = Matrix3x2.Identity;
    private Vector2 _canvas;
    private List<SwfHit> _hits = [];

    private enum Tool { None, Pending, Move, Scale, Rotate, Marquee }
    private Tool _tool;
    private int _handle;
    private Vector2 _from;
    private readonly Dictionary<int, SwfMatrix> _startMatrices = [];
    private Matrix3x2 _startMatrix;
    private SwfHit? _startBox;
    private readonly List<(Vector2 A, Vector2 B)> _guides = [];

    private const float HandleSize = 4.5f, SnapDistance = 7f;
    private static readonly Vector4 Accent = new(0.3f, 0.8f, 1f, 1f), Guide = new(1f, 0.35f, 0.75f, 1f);

    private List<SwfTag> Timeline => _library!.Timeline(_timeline);
    private SortedDictionary<int, SwfDisplayObject> Objects => _objects ??= SwfLibrary.DisplayList(Timeline, _frame);
    private SwfDisplayObject? Selected => _selection.Count > 0 ? Objects.GetValueOrDefault(_selection[^1]) : null;

    private void Release()
    {
        if (_gpu?.Output is { } output) LunaWindow.Instance.imGuiController.ReleaseImGuiBinding(output);
        _gpu?.Dispose();
        _gpu = null;
        ReleaseSample();
    }

    // ---- Playing ------------------------------------------------------------------------------------------------

    /// <summary>Starts the movie over.</summary>
    private void StartPreview()
    {
        _live = null;
        _clip = null;
        _moving = null;
        _expected = null;
        _redraw = true;
        _hits = [];
        _presses.Clear();
        _next = null;
        _player = MakePlayer();
        _changed.Clear();
        _playing = _preview;
    }

    private MoviePlayer MakePlayer()
    {
        _previewStale = false;
        _trailer = false;
        _host!.Restart();
        _model.Restart();
        string name = _overRef?.Name ?? _movieName;
        if (_over != null && UiModInfo.Read(_modFolder) is { } mod) _host.ModText = mod.Texts(_modFolder, _language);
        var player = new MoviePlayer(_over?.Movie ?? _movie!, _host.ForPlayer(GameCommand), _host.Fonts, _over ?? _library);
        try
        {
            player.Start();
            if (_over != null) player.LoadOver(_library!, "luna_" + System.Text.RegularExpressions.Regex.Replace(_modGuid.Length > 0 ? _modGuid : "mod", "[^A-Za-z0-9_]", "_"));
            // The game sets a movie's variables, then calls its Init.
            _startScript ??= player.Vm.GetMember(player.Root, "Init") is not AsFunction ? ""
                : Game == GameId.ACrackInTime ? CrackInTimeUi.StartScript(name, player.Vm.GetMember(player.Root, "Debug") is AsFunction, _host.Localize)
                : "widescreen = true;\nInit();";
            // The game poses Ratchet for the profile itself.
            if (Game == GameId.ACrackInTime && name.Equals("profile.swf", StringComparison.OrdinalIgnoreCase)) _model.ShowProfile();
            if (_startScript.Length > 0) player.Execute(_startScript);
        }
        catch (Exception e) when (e is As2Compiler.CompileException or As2.AssembleException or InvalidDataException) { player.Vm.Trace(e.Message); }
        return player;
    }

    // A changed movie starts over out of sight and is given the same presses, then takes the place of the one on screen:
    // an edit leaves the menu on the page it was on.

    /// <summary>How long a menu gets to build itself, and the longest wait replayed between two presses.</summary>
    private const double Settle = 4;
    private readonly List<(double Time, int Code)> _presses = [];
    private MoviePlayer? _next;
    private Queue<(double Time, int Code)> _replay = [];
    private double _until;
    private long _changedAt;

    private void Reload()
    {
        double at = 0, last = 0;
        _replay = [];
        foreach (var (time, code) in _presses)
        {
            at += Math.Min(time - last, Settle);
            last = time;
            _replay.Enqueue((at, code));
        }
        _until = at + (_player == null ? Settle : Math.Clamp(_player.Time - last, _preview && _expected == null ? 0 : Settle, Settle));
        var presses = _replay.ToList();
        _next = MakePlayer();
        _presses.Clear();
        _presses.AddRange(presses);
    }

    /// <summary>Runs a menu that has yet to reach where it should be, a little each frame.</summary>
    private void CatchUp()
    {
        if (!_preview && _previewStale && _tool == Tool.None && Environment.TickCount64 - _changedAt > 700) Reload();
        var player = _next ?? (!_preview && _player is { Time: < Settle } ? _player : null);
        if (player == null) return;
        double frame = 1 / Math.Max(1f, _movie!.Fps), until = _next != null ? _until : Settle;
        long start = Environment.TickCount64;
        while (player.Time < until && Environment.TickCount64 - start < 25)
        {
            while (_next != null && _replay.TryPeek(out var press) && press.Time <= player.Time) player.Press(_replay.Dequeue().Code);
            player.Frame(frame);
        }
        if (player.Time < until) return;
        _redraw = true;
        if (_next == null) return;
        while (_replay.TryDequeue(out var press)) player.Press(press.Code);
        string? live = _live?.Path, clip = _clip?.Path;
        _player = _next;
        _next = null;
        CheckMove();
        if (_playDue is { } due && _player.Find(due.Path) is { } comes) { _player.Play(comes, due.Entrance); _playing = true; }
        _playDue = null;
        _changed.Clear();
        _player.RefreshImage(GameMovieHost.ModelImage);
        _live = live != null ? _player.Find(live) : null;
        _clip = clip != null && _player.Find(clip) is MovieClip c && c.CharacterId == _timeline ? c : _player.Instance(_timeline);
    }

    private readonly UiModelRenderer _model = new();

    private bool _trailer;

    /// <summary>FSCommands the game answers.</summary>
    private bool GameCommand(string name, string args)
    {
        if (Game != GameId.ACrackInTime) return false;
        // Left alone, the title fades out for a trailer, and is started again after it.
        if (name.Equals("playMovie", StringComparison.OrdinalIgnoreCase) && args == "MOL_TEASE_FMV") return _trailer = true;
        if (!name.Equals("setDynamicImage", StringComparison.OrdinalIgnoreCase)) return _model.Command(name, args);
        if (!int.TryParse(args, out int record)) return false;
        _host!.SetDynamicImage(record);
        _player?.RefreshImage("dynamicImage");
        _next?.RefreshImage("dynamicImage");
        return true;
    }

    private void UpdateModel(double deltaTime)
    {
        if (_player is not { } player || !player.Shows(GameMovieHost.ModelImage) || _model.Update(deltaTime) is not { } image) return;
        _host!.SetModel(image);
        player.RefreshImage(GameMovieHost.ModelImage);
        _redraw = true;
    }

    private void Show(bool preview)
    {
        if (_preview == preview) return;
        var stage = StageView;
        _preview = preview;
        _redraw = true;
        _tool = Tool.None;
        _live = null;
        _rolling = false;
        _playing = preview;
        if (_player == null) StartPreview();
        else if (preview && _previewStale) Reload();
        if (!preview) _clip = _clip is { Removed: false } c && c.CharacterId == _timeline ? c : _player!.Instance(_timeline);
        KeepView(stage);
    }

    /// <summary>The running copy the menu is drawn around, when there is one to show.</summary>
    private MovieClip? OnStage() => !_preview && _around && _clip is { Removed: false } c && Matrix3x2.Invert(c.GlobalMatrix(), out _) ? c : null;

    /// <summary>From the movie's stage to the canvas. In Edit the canvas shows the symbol's own space.</summary>
    private Matrix3x2 StageView => OnStage() is { } c && Matrix3x2.Invert(c.GlobalMatrix(), out var back) ? back * _view : _view;

    /// <summary>Moves the view so the stage stays where it was on the canvas.</summary>
    private void KeepView(Matrix3x2 stage)
    {
        var to = OnStage() is { } c ? c.GlobalMatrix() * stage : stage;
        float scale = MathF.Sqrt(Math.Abs(to.GetDeterminant()));
        if (_fit || !_preview && OnStage() == null || !float.IsFinite(scale) || scale <= 0) { _fit = true; return; }
        _zoom = Math.Clamp(scale * 20, 0.05f, 40f);
        _pan = new Vector2(to.M31, to.M32);
        _view = Matrix3x2.CreateScale(_zoom / 20f) * Matrix3x2.CreateTranslation(_pan);
        // The whole stage at its own scale still follows the pane.
        _fitted &= _preview || _timeline == 0;
    }

    private void SetTimeline(int id, bool remember = true, MovieClip? clip = null)
    {
        _picked = null;
        var stage = StageView;
        if (remember && id != _timeline) _back.Add(_timeline);
        if (_player == null) StartPreview();
        // The copy inside or around the last one, before any other.
        var last = _clip;
        _clip = clip;
        for (var up = last; _clip == null && up != null; up = up.Parent) if (!up.Removed && up.CharacterId == id && ReferenceEquals(up.Library, _player!.Edited)) _clip = up;
        _clip ??= _player!.Instance(id);
        _timeline = id;
        _rolling = false;
        _frame = Math.Clamp(_clip?.CurrentFrame ?? 0, 0, Math.Max(0, SwfLibrary.FrameCount(Timeline) - 1));
        _selection.Clear();
        _hidden.Clear();
        _live = null;
        _objects = null;
        _tool = Tool.None;
        _redraw = true;
        _preview = false;
        _playing = false;
        KeepView(stage);
    }

    /// <summary>Edits the symbol that holds an object on the running menu, with the object selected.</summary>
    private void Enter(DisplayNode node)
    {
        var clip = node as MovieClip;
        if (clip == null || SymbolOf(clip) == null) clip = node.Parent;
        while (clip != null && SymbolOf(clip) == null) clip = clip.Parent;
        if (clip == null) { if (_overRef != null) _status = LM.Get("GUI_UiEditor_PartOf", _overRef.Name); return; }
        SetTimeline(SymbolOf(clip)!.Value, clip: clip);
        if (!ReferenceEquals(clip, node) && Objects.Values.FirstOrDefault(o => ReferenceEquals(clip.Running(o), node)) is { } placed) { Select(placed.Depth, false); _revealTree = true; }
    }

    /// <summary>What an object covers in its own space: with what scripts put in it, when it runs.</summary>
    private SwfRect? BoundsOf(SwfDisplayObject o) =>
        (OnStage() is { } c && !_changed.Contains(o.CharacterId) ? c.Running(o)?.LocalBounds() : null) ?? _library!.Bounds(o.CharacterId);

    private void PickNode(DisplayNode? node)
    {
        _live = node;
        if (node != null) _selection.Clear();
        _redraw = true;
    }

    private void SetFrame(int frame)
    {
        _frame = frame;
        _objects = null;
        _selection.RemoveAll(d => !Objects.ContainsKey(d));
        _redraw = true;
    }

    // ---- Bars ----------------------------------------------------------------------------------------------------

    private void DrawStage(double deltaTime)
    {
        if (ImGui.RadioButton(LM.Get("GUI_UiEditor_Preview"), _preview)) Show(true);
        Tip("GUI_UiEditor_PreviewTip");
        ImGui.SameLine();
        if (ImGui.RadioButton(LM.Get("GUI_UiEditor_Edit"), !_preview)) Show(false);
        Tip("GUI_UiEditor_EditTip");
        ImGui.SameLine(0, 16);
        if (_preview) PreviewBar(); else EditBar();
        DrawCanvas(deltaTime);
    }

    private void PlayControls()
    {
        if (ImGuiPlus.IconButton(_playing ? Icons.Pause : Icons.Play, "ui_play")) _playing = !_playing;
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.StepForward, "ui_step")) { _playing = false; _player?.Frame(1 / Math.Max(1f, _movie!.Fps)); _redraw = true; }
        Tip("GUI_UiEditor_Step");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Refresh, "ui_restart"))
        {
            StartPreview();
            if (!_preview) _clip = _player!.Instance(_timeline);
        }
        Tip("GUI_UiEditor_Restart");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Gamepad, "ui_pad")) ImGui.OpenPopup("##ui_pad_popup");
        Tip("GUI_UiEditor_Pad");
        if (ImGui.BeginPopup("##ui_pad_popup"))
        {
            // The key codes the game sends its movies for a pad's buttons.
            (string Label, int Code)[] keys =
            [
                ("Start", 36), ("Select", 35), ("Cross", 13), ("Circle", 8), ("Square", 83), ("Triangle", 84),
                ("Up", 38), ("Down", 40), ("Left", 37), ("Right", 39), ("L1", 76), ("R1", 82), ("L2", 77), ("R2", 81),
            ];
            for (int i = 0; i < keys.Length; i++)
            {
                if (i % 2 == 1) ImGui.SameLine();
                if (ImGui.Button(keys[i].Label, new Vector2(80, 0))) Press(keys[i].Code);
            }
            ImGui.EndPopup();
        }
    }

    private void PreviewBar()
    {
        PlayControls();
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Code, "ui_start")) ImGui.OpenPopup("##ui_start_popup");
        Tip("GUI_UiEditor_StartScript");
        if (ImGui.BeginPopup("##ui_start_popup"))
        {
            string script = _startScript ?? "";
            ImGui.TextDisabled(LM.Get("GUI_UiEditor_StartScript"));
            if (ImGui.InputTextMultiline("##ui_start_text", ref script, 4096, new Vector2(360, 110), ImGuiInputTextFlags.AllowTabInput)) _startScript = script;
            if (ImGui.Button(LM.Get("GUI_UiEditor_Restart"))) StartPreview();
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(60);
        if (ImGui.BeginCombo("##ui_language", _language))
        {
            foreach (string code in new[] { "us", "gb", "fr", "de", "es", "it", "nl" })
                if (ImGui.Selectable(code, code == _language)) { _language = code; _host!.Language = code; Reload(); }
            ImGui.EndCombo();
        }
        Tip("GUI_UiEditor_Language");
        if (_host is { ShowsLevel: true })
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(150);
            if (ImGui.BeginCombo("##ui_level", CrackInTimeUi.Levels[_level - 1].Level))
            {
                for (int i = 0; i < CrackInTimeUi.Levels.Count; i++)
                    if (ImGui.Selectable(CrackInTimeUi.Levels[i].Level, i == _level - 1)) SetLevel(i + 1);
                ImGui.EndCombo();
            }
            Tip("GUI_UiEditor_Level");
        }
        var log = _player?.Vm.Log;
        if (log is not { Count: > 0 }) return;
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Terminal, "ui_log")) ImGui.OpenPopup("##ui_log_popup");
        Tip("GUI_UiEditor_Log");
        ImGui.SetNextWindowSizeConstraints(new Vector2(300, 60), new Vector2(700, 400));
        if (!ImGui.BeginPopup("##ui_log_popup")) return;
        foreach (string line in log.TakeLast(200)) ImGui.TextUnformatted(line);
        ImGui.EndPopup();
    }

    private int _level = 2;

    /// <summary>The level the menus take their pictures from.</summary>
    private void SetLevel(int level)
    {
        _level = level;
        _host!.Level = level;
        foreach (string name in new[] { "overviewbg", "inventorybg", "levelPreview", "dynamicImage" }) _player?.RefreshImage(name);
        _redraw = true;
    }

    private void Press(int code)
    {
        if (_player == null || _next != null) return;
        _presses.Add((_player.Time, code));
        _player.Press(code);
        // In Edit the menu stands still: let it get to where the press takes it.
        if (!_preview) _playing = true;
        _redraw = true;
    }

    private void EditBar()
    {
        ImGui.BeginDisabled(_back.Count == 0);
        if (ImGuiPlus.IconButton(Icons.ArrowLeft, "ui_back"))
        {
            int to = _back[^1];
            _back.RemoveAt(_back.Count - 1);
            SetTimeline(to, false);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextUnformatted(_timeline == 0 ? "_root" : _library!.Describe(_timeline));
        ImGui.SameLine(0, 16);
        var stage = StageView;
        if (Toggle(Icons.Eye, "ui_around", ref _around)) KeepView(stage);
        Tip("GUI_UiEditor_Around");
        ImGui.SameLine();
        if (_around)
        {
            PlayControls();
            ImGui.SameLine(0, 16);
        }
        if (ImGuiPlus.IconButton(Icons.Magnet, "ui_snap")) ImGui.OpenPopup("##ui_snap_popup");
        Tip("GUI_UiEditor_Snap");
        if (ImGui.BeginPopup("##ui_snap_popup"))
        {
            ImGui.Checkbox(LM.Get("GUI_UiEditor_SnapObjects"), ref _snapObjects);
            ImGui.Checkbox(LM.Get("GUI_UiEditor_SnapStage"), ref _snapStage);
            ImGui.Checkbox(LM.Get("GUI_UiEditor_SnapGrid"), ref _snapGrid);
            ImGui.Checkbox(LM.Get("GUI_UiEditor_ShowGrid"), ref _showGrid);
            ImGui.SetNextItemWidth(100);
            if (ImGui.InputInt(LM.Get("GUI_UiEditor_GridSize"), ref _grid)) _grid = Math.Clamp(_grid, 1, 500);
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(_selection.Count == 0);
        if (ImGuiPlus.IconButton(Icons.Copy, "ui_duplicate")) Duplicate();
        Tip("GUI_UiEditor_Duplicate");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.ArrowUp, "ui_forward")) Order(1);
        Tip("GUI_UiEditor_Forward");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.ArrowDown, "ui_backward")) Order(-1);
        Tip("GUI_UiEditor_Backward");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Trash, "ui_delete")) RemoveSelected();
        Tip("GUI_UiEditor_Remove");
        ImGui.EndDisabled();

        ImGui.SameLine(0, 16);
        bool shown = TimelineShown;
        if (Toggle(Icons.Film, "ui_timeline_toggle", ref shown)) _showTimeline = shown;
        Tip("GUI_UiEditor_Timeline");

        var timeline = Timeline;
        int frames = SwfLibrary.FrameCount(timeline);
        if (frames < 2 || shown) return;
        var labels = SwfLibrary.Labels(timeline);
        ImGui.SetNextItemWidth(labels.Count > 0 ? ImGui.GetContentRegionAvail().X - 180 : -1);
        int frame = _frame + 1;
        if (ImGui.SliderInt("##ui_frame", ref frame, 1, frames, LM.Get("GUI_UiEditor_Frame", "%d", frames))) SetFrame(frame - 1);
        if (labels.Count == 0) return;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##ui_labels", labels.LastOrDefault(l => l.Frame <= _frame).Label ?? LM.Get("GUI_UiEditor_Labels"))) return;
        foreach (var (f, label) in labels) if (ImGui.Selectable($"{label}  ({f + 1})##lbl{f}{label}")) SetFrame(f);
        ImGui.EndCombo();
    }

    // ---- Canvas --------------------------------------------------------------------------------------------------

    private void DrawCanvas(double deltaTime)
    {
        var size = ImGui.GetContentRegionAvail();
        if (size.X < 16 || size.Y < 16) return;
        var io = ImGui.GetIO();
        _canvas = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##ui_canvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        bool hovered = ImGui.IsItemHovered();
        // The arrow keys are the menu's under the mouse, not for going from button to button.
        if (hovered && Focused && !_code.HasFocus && !io.WantTextInput && !ImGui.IsAnyItemActive() && !ImGui.IsWindowFocused()) ImGui.SetWindowFocus();
        if (ImGui.IsItemClicked(ImGuiMouseButton.Left) || ImGui.IsItemClicked(ImGuiMouseButton.Right)) ImGui.SetWindowFocus();
        HandleDrop();

        SwfRect area = _preview || _timeline == 0 ? _movie!.Stage : _library!.Bounds(_timeline) ?? default;
        if (area.Width <= 0 || area.Height <= 0) area = new SwfRect(-4000, 4000, -4000, 4000);
        if (_fitted && _fittedTo != size) _fit = true;
        if (_fit)
        {
            _fitted = true;
            _fittedTo = size;
            _zoom = Math.Min(size.X / (area.Width / 20f), size.Y / (area.Height / 20f)) * 0.95f;
            _pan = size / 2 - new Vector2(area.XMin + area.Width / 2f, area.YMin + area.Height / 2f) / 20f * _zoom;
            _fit = false;
            _redraw = true;
        }
        var mouse = io.MousePos - _canvas;
        if (hovered && io.MouseWheel != 0)
        {
            float zoom = Math.Clamp(_zoom * (io.MouseWheel > 0 ? 1.15f : 1 / 1.15f), 0.05f, 40f);
            _pan = mouse - (mouse - _pan) * (zoom / _zoom);
            _zoom = zoom;
            _fitted = false;
            _redraw = true;
        }
        if (hovered && ImGui.IsMouseDragging(ImGuiMouseButton.Middle)) { _pan += io.MouseDelta; _fitted = false; _redraw = true; }
        _view = Matrix3x2.CreateScale(_zoom / 20f) * Matrix3x2.CreateTranslation(_pan);

        CommitMove();
        CatchUp();
        // Its timelines are out of step with the movie once objects came or went.
        if (_playing && _next == null && (_preview || !_previewStale) && _player != null && _player.Advance(deltaTime)) _redraw = true;
        if (_trailer)
        {
            StartPreview();
            if (!_preview) _clip = _player!.Instance(_timeline);
        }
        if (_preview || OnStage() != null) UpdateModel(_playing ? deltaTime : 0);
        SizeImage(Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y));

        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(_canvas, _canvas + size, true);
        dl.AddRectFilled(_canvas, _canvas + size, ImGui.GetColorU32(new Vector4(Backdrop, 1f)));
        if (_gpu?.Output is { } output) dl.AddImage(_image, _canvas, _canvas + _imageSize, Vector2.Zero, _imageSize / new Vector2(output.Width, output.Height));
        if (!_preview && _showGrid) DrawGrid(dl, size);
        var stage = _movie!.Stage;
        if (_preview || _timeline == 0 || OnStage() != null)
            dl.AddRect(_canvas + Vector2.Transform(new Vector2(stage.XMin, stage.YMin), StageView), _canvas + Vector2.Transform(new Vector2(stage.XMax, stage.YMax), StageView), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.3f)));
        if (!_preview && _timeline != 0)
        {
            // A symbol's origin: what its instances' positions count from.
            var o = _canvas + Vector2.Transform(Vector2.Zero, _view);
            uint c = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.45f));
            dl.AddLine(o - new Vector2(8, 0), o + new Vector2(8, 0), c);
            dl.AddLine(o - new Vector2(0, 8), o + new Vector2(0, 8), c);
        }

        if (_player != null && (_preview || OnStage() != null)) NameMissing(dl, _player.Root, 0);
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _rolling = false;
        HandleTools(dl, mouse, hovered);
        dl.PopClipRect();
        // Last, so that the picture shows what the tools just did.
        DrawImage();
        if (hovered && ImGui.IsKeyPressed(ImGuiKey.F) && !io.WantTextInput && !io.KeyCtrl) _fit = true;
        Keys(hovered);
    }

    /// <summary>Writes the names of pictures only the game has where it would draw them.</summary>
    private void NameMissing(ImDrawListPtr dl, MovieClip clip, int row)
    {
        foreach (var child in clip.Children.Values.OfType<MovieClip>())
        {
            if (!child.Visible) continue;
            if (child.MissingImage is { } name) dl.AddText(_canvas + Vector2.Transform(Vector2.Zero, child.GlobalMatrix() * StageView) + new Vector2(6, 6 + 16 * row++), ImGui.GetColorU32(ImGuiCol.TextDisabled), $"{Icons.Image}  {(name == GameMovieHost.ModelImage && _model.NeedsLevel ? LM.Get("GUI_UiEditor_ModelNeedsLevel") : name)}");
            else NameMissing(dl, child, row);
        }
    }

    private void Keys(bool hovered)
    {
        var io = ImGui.GetIO();
        if (!hovered || !Focused || _code.HasFocus || io.WantTextInput || io.KeyCtrl) return;
        (ImGuiKey Key, int Code, Vector2 Move)[] keys =
        [
            (ImGuiKey.UpArrow, 38, -Vector2.UnitY), (ImGuiKey.DownArrow, 40, Vector2.UnitY), (ImGuiKey.LeftArrow, 37, -Vector2.UnitX),
            (ImGuiKey.RightArrow, 39, Vector2.UnitX), (ImGuiKey.Enter, 13, default), (ImGuiKey.Backspace, 8, default), (ImGuiKey.Home, 36, default),
        ];
        foreach (var (key, code, move) in keys)
        {
            if (!ImGui.IsKeyPressed(key)) continue;
            if (_preview) Press(code);
            else if (move != default && _live != null && Target() is { } t && Matrix3x2.Invert(t.Parent with { M31 = 0, M32 = 0 }, out var back))
            {
                BeforeTool(LM.Get("GUI_UiEditor_UndoMove"));
                Apply(_live.Matrix * Matrix3x2.CreateTranslation(Vector2.Transform(move * (io.KeyShift ? 10 : 1) * _zoom, back)));
                _moveDue = Environment.TickCount64 + 600;
            }
            else if (move != default && _selection.Count > 0) MoveBy(move * (io.KeyShift ? 10 : 1) * 20);
        }
    }

    private void DrawGrid(ImDrawListPtr dl, Vector2 size)
    {
        float step = _grid * _zoom;
        if (step < 5) return;
        uint colour = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.07f));
        for (float x = _pan.X % step; x < size.X; x += step) dl.AddLine(_canvas + new Vector2(x, 0), _canvas + new Vector2(x, size.Y), colour);
        for (float y = _pan.Y % step; y < size.Y; y += step) dl.AddLine(_canvas + new Vector2(0, y), _canvas + new Vector2(size.X, y), colour);
    }

    private static readonly Vector3 Backdrop = new(0.08f, 0.08f, 0.1f);

    private void SizeImage(int w, int h)
    {
        if (_imageSize != new Vector2(w, h)) _redraw = true;
        _imageSize = new Vector2(w, h);
        var window = LunaWindow.Instance;
        _gpu ??= new SwfGpuRenderer(window.GraphicsDevice);
        if (_gpu.Fits(w, h)) return;
        if (_gpu.Output is { } old) window.imGuiController.ReleaseImGuiBinding(old);
        _gpu.Resize(w, h);
        _image = window.imGuiController.GetOrCreateImGuiBinding(window.GraphicsDevice.ResourceFactory, _gpu.Output!);
        _redraw = true;
    }

    /// <summary>Draws the picture this frame shows, when something changed.</summary>
    private void DrawImage()
    {
        if (!_redraw || _gpu == null) return;
        _redraw = false;
        var scene = new SwfScene();
        if (_preview) _player?.Draw(scene, _view);
        else if (OnStage() is { } clip)
        {
            var edit = new MovieEdit { Clip = clip, Placed = Objects, Hidden = _hidden, Selected = _selection.ToHashSet(), Changed = _changed };
            _player!.Draw(scene, StageView, edit);
            _hits = edit.Hits;
        }
        else
        {
            var renderer = new SwfRenderer(_library!, id => _host!.Bitmap(_library!, id), _host!.Fonts, scene);
            renderer.Timeline(_timeline, _frame, _view, _hidden);
            _hits = [.. renderer.Hits];
        }
        _gpu.Render(scene, (int)_imageSize.X, (int)_imageSize.Y, Backdrop);
    }

    // ---- Picking ---------------------------------------------------------------------------------------------------

    private void Select(int depth, bool add)
    {
        _live = null;
        _redraw = true;
        if (!add) _selection.Clear();
        else if (_selection.Remove(depth)) return;
        _selection.Add(depth);
    }

    /// <summary>The front object under a point that draws there: a named clip or text field, not its bare shapes.</summary>
    private DisplayNode? PickLive(MovieClip clip, Matrix3x2 view, Vector2 at)
    {
        var hit = PickDeep(clip, view, at);
        // The list a mod adds is moved as one: what the game's own code lays out in it stays put.
        for (DisplayNode? up = hit; up != null; up = up.Parent) if (_player!.Places(up)) return up;
        return hit;
    }

    private DisplayNode? PickDeep(MovieClip clip, Matrix3x2 view, Vector2 at)
    {
        foreach (var node in clip.Children.Values.Reverse())
        {
            if (!node.Visible || node.Color.MulA <= 0 || node.LocalBounds() is not { } bounds) continue;
            var m = node.Matrix * view;
            if (!SwfHit.Of(node, bounds, m).Contains(at)) continue;
            if (node is not MovieClip inner) return node is CharacterNode && clip.Parent != null && !ReferenceEquals(clip, _player!.Own) ? clip : node;
            if (PickDeep(inner, m, at) is { } deeper) return deeper;
            if (inner.Image != null || inner.Drawing != null) return inner;
        }
        return null;
    }

    /// <summary>The front object under a point among what scripts attached to the edited clip.</summary>
    private DisplayNode? PickAttached(Vector2 at)
    {
        if (OnStage() is not { } clip) return null;
        foreach (var node in clip.Children.Values.Reverse())
        {
            if (node.Source != null || !node.Visible || node.Color.MulA <= 0 || node.LocalBounds() is not { } b) continue;
            var m = node.Matrix * _view;
            if (!SwfHit.Of(node, b, m).Contains(at)) continue;
            if (node is not MovieClip inner) return node;
            if (PickLive(inner, m, at) is { } deeper) return deeper;
            if (inner.Image != null || inner.Drawing != null) return inner;
        }
        return null;
    }

    private DisplayNode? PickOver(Vector2 at) =>
        OnStage() != null && _player!.IsOver && PickLive(_player.Root, _player.Root.Matrix * StageView, at) is { } node && _player.Places(node) ? node : null;

    private void EnterPlaced(SwfDisplayObject o) => SetTimeline(o.CharacterId, clip: _clip?.Running(o) as MovieClip);

    private SwfHit? LiveBox(DisplayNode node) => node.Removed ? null : SwfHit.Of(node, node.LocalBounds() ?? default, node.GlobalMatrix() * StageView);

    // ---- Tools -----------------------------------------------------------------------------------------------------

    /// <summary>The tools work on an object of the running menu, not on the edited timeline's.</summary>
    private bool OnLive => _preview || _live != null;

    /// <summary>The one object the handles are on: its box on the canvas, its matrix, and its parent's space.</summary>
    private (SwfHit Box, SwfRect Bounds, Matrix3x2 Matrix, Matrix3x2 Parent)? Target()
    {
        if (OnLive)
        {
            if (_live is not { Removed: false } node || node.Parent == null || node.LocalBounds() is not { } b) return null;
            if (Restarting || !_player!.Places(node)) return null;
            var parent = node.Parent.GlobalMatrix() * StageView;
            return (SwfHit.Of(node, b, node.Matrix * parent), b, node.Matrix, parent);
        }
        if (_selection.Count != 1 || Selected is not { } o || BoundsOf(o) is not { } bounds) return null;
        var m = o.Matrix.ToMatrix3x2();
        return (SwfHit.Of(o, bounds, m * _view), bounds, m, _view);
    }

    private void Apply(Matrix3x2 m)
    {
        if (OnLive)
        {
            if (_live == null) return;
            if (!Defer(_live) && _live.Source is { } tag)
            {
                var p = SwfPlace.Parse(tag);
                p.Matrix = SwfMatrix.FromMatrix3x2(m);
                p.WriteInto(tag);
                _dirty = true;
                _objects = null;
                _layers.Clear();
            }
            _live.Matrix = m;
            _redraw = true;
        }
        else if (Selected is { } o) SetMatrix(o, SwfMatrix.FromMatrix3x2(m));
    }

    // ---- What scripts placed or a timeline animates: a change goes into the script line or the keyframe, once it is let go of

    private (DisplayNode Node, Matrix3x2 From, int Alpha, (int Symbol, int Depth, int Frame)? Key)? _moving;
    private long _moveDue;
    private (string Path, Matrix3x2 Matrix, int? Frame)? _expected;
    /// <summary>Changes go to every object the same line places.</summary>
    private bool _alike;

    /// <summary>The movie changed and the menu shown is still the one before: its objects take no edits.</summary>
    private bool Restarting => _next != null || _previewStale || !ReferenceEquals(_player?.Edited, _library);

    /// <summary>Where a timeline animates an object of the running menu; null when it only places it.</summary>
    private (int Symbol, int Depth, int Frame)? Animated(DisplayNode node)
    {
        if (node.Source is not { } tag || As2Placement.IsScripted(node) || node.Parent is not { } clip || SymbolOf(clip) is not { } symbol) return null;
        int depth = SwfPlace.Parse(tag).Depth;
        return LayersOf(symbol).At(depth, clip.CurrentFrame) is { Keys.Count: > 1 } ? (symbol, depth, clip.CurrentFrame) : null;
    }

    /// <summary>Whether a change to an object waits until it is let go of. Notes where it was the first time.</summary>
    private bool Defer(DisplayNode node)
    {
        if (_moving is { } moving) return ReferenceEquals(moving.Node, node);
        var key = Animated(node);
        if (key == null && !As2Placement.IsScripted(node)) return false;
        // Its own animation would take it back.
        if (key != null) _playing = false;
        _moving = (node, node.Matrix, node.Color.MulA, key);
        return true;
    }

    private void CommitMove()
    {
        if (_moving is not { } moving || _tool != Tool.None || ImGui.IsAnyItemActive() || Environment.TickCount64 < _moveDue) return;
        _moving = null;
        var (node, from, alpha, key) = moving;
        if (node.Removed || Restarting) return;
        var to = node.Matrix;
        float fade = alpha > 0 ? node.Color.MulA / (float)alpha : 1;
        if (to == from && fade == 1) return;
        void Back(string status) { node.Matrix = from; node.Color = node.Color with { MulA = alpha }; _redraw = true; _status = status; }
        Dictionary<SwfTag, byte[]> edits = [];
        if (key == null) try { edits = As2Placement.Move(_player!, node, from, to, fade, !_alike); }
        catch (Exception e) when (e is As2Compiler.CompileException or As2.AssembleException or InvalidOperationException or ArgumentException or FormatException or OverflowException) { Back(e.Message); return; }
        if (edits.Count == 0 && node.Source == null) { Back(LM.Get("GUI_UiEditor_NoLine")); return; }
        if (_scripts.Find(x => edits.ContainsKey(x.Tag) && (_drafts.ContainsKey(DraftKey(x, true)) || _drafts.ContainsKey(DraftKey(x, false)))) is { } draft) { Back(LM.Get("GUI_UiEditor_DraftFirst", draft.Title)); return; }
        Before(LM.Get("GUI_UiEditor_UndoMove"));
        foreach (var (tag, body) in edits) tag.Body = body;
        if (key is { } animated)
        {
            var (layers, colour) = (LayersOf(animated.Symbol), node.Color);
            if (layers.At(animated.Depth, animated.Frame) is { } span)
                layers.SetPose(span, animated.Frame, p => p with { Matrix = SwfMatrix.FromMatrix3x2(to), Color = colour }, Centre(node.LocalBounds()));
        }
        else if (edits.Count == 0)
        {
            var place = SwfPlace.Parse(node.Source!);
            place.Matrix = SwfMatrix.FromMatrix3x2(to);
            place.ColorTransform = node.Color;
            place.WriteInto(node.Source!);
        }
        _status = null;
        ListScripts(false);
        Changed();
        _expected = (node.Path, to, key?.Frame);
        Reload();
    }

    /// <summary>After the restart: whether the object stayed where it was put.</summary>
    private void CheckMove()
    {
        if (_expected is not { } expected) return;
        _expected = null;
        if (_player!.Find(expected.Path) is not { } node) return;
        // Back on the frame it was changed on.
        if (expected.Frame is { } frame) { node.Parent?.Hold(frame); if (node.Removed) return; }
        var (a, b) = (node.Matrix, expected.Matrix);
        bool there = Vector2.Distance(new(a.M31, a.M32), new(b.M31, b.M32)) < 25 && Vector2.Distance(new(a.M11, a.M12), new(b.M11, b.M12)) < 0.02f && Vector2.Distance(new(a.M21, a.M22), new(b.M21, b.M22)) < 0.02f;
        if (!there) _status = LM.Get("GUI_UiEditor_MovedBack", node.Name);
    }

    private void SetMatrix(SwfDisplayObject o, SwfMatrix m)
    {
        SetPose(o, p => p with { Matrix = m });
    }

    private static readonly Vector2[] HandlePlaces = [new(0, 0), new(0.5f, 0), new(1, 0), new(1, 0.5f), new(1, 1), new(0.5f, 1), new(0, 1), new(0, 0.5f)];

    private static Vector2 OnBox(SwfHit box, Vector2 at) =>
        Vector2.Lerp(Vector2.Lerp(box.Corners[0], box.Corners[1], at.X), Vector2.Lerp(box.Corners[3], box.Corners[2], at.X), at.Y);

    private static Vector2 RotateHandle(SwfHit box)
    {
        Vector2 top = OnBox(box, new(0.5f, 0)), up = top - OnBox(box, new(0.5f, 1));
        return top + (up.LengthSquared() > 1 ? Vector2.Normalize(up) : -Vector2.UnitY) * 24;
    }

    private void HandleTools(ImDrawListPtr dl, Vector2 mouse, bool hovered)
    {
        var io = ImGui.GetIO();
        uint accent = ImGui.GetColorU32(Accent);
        _guides.Clear();
        var target = Target();

        // Which handle is under the mouse: 0-7 around the box, 8 turns.
        int over = -1;
        if (target is { } t && _tool == Tool.None && hovered)
        {
            // Inside a small object the handles give way, so there is somewhere left to drag it by.
            var side = t.Box.Max - t.Box.Min;
            float reach = t.Box.Contains(mouse) ? Math.Clamp(Math.Min(side.X, side.Y) / 5, 2, 8) : 8;
            for (int i = 0; i < 8 && over < 0; i++) if (Vector2.Distance(OnBox(t.Box, HandlePlaces[i]), mouse) < reach) over = i;
            if (Vector2.Distance(RotateHandle(t.Box), mouse) < 9) over = 8;
        }
        if (over >= 0) ImGui.SetMouseCursor(over == 8 ? ImGuiMouseCursor.Hand : ImGuiMouseCursor.ResizeAll);

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _from = mouse;
            if (over >= 0) Begin(over == 8 ? Tool.Rotate : Tool.Scale, over, target);
            else if (_preview)
            {
                _live = _player != null ? PickLive(_player.Root, _player.Root.Matrix * _view, mouse) : null;
                _revealTree = _live != null;
                if (_live != null) Begin(Tool.Pending, 0, Target());
            }
            // What is selected is dragged even from behind something.
            else if (_selection.Count > 0 && !io.KeyShift && _hits.Any(x => x.Contains(mouse) && x.Object is SwfDisplayObject o && _selection.Contains(o.Depth))) Begin(Tool.Pending, 0, Target());
            else if (PickAttached(mouse) is { } attached)
            {
                PickNode(attached);
                _revealTree = true;
                Begin(Target() != null ? Tool.Pending : Tool.None, 0, Target());
            }
            else
            {
                PickNode(null);
                var hit = _hits.LastOrDefault(x => x.Contains(mouse))?.Object as SwfDisplayObject;
                // What a mod's scripts put among the game's own.
                if (hit == null && PickOver(mouse) is { } added)
                {
                    PickNode(added);
                    _revealTree = true;
                    Begin(Target() != null ? Tool.Pending : Tool.None, 0, Target());
                }
                else if (hit == null) { if (!io.KeyShift) _selection.Clear(); Begin(Tool.Marquee, 0, null); }
                else
                {
                    if (io.KeyShift || !_selection.Contains(hit.Depth)) Select(hit.Depth, io.KeyShift);
                    _revealTree = true;
                    Begin(Tool.Pending, 0, Target());
                }
            }
        }
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            _tool = Tool.None;
            if (_preview) { if (_live != null) Enter(_live); }
            else if (_live != null) Enter(_live);
            else if (Selected is { } o) { if (_library!.Characters.TryGetValue(o.CharacterId, out var tag) && tag.Kind == SwfTagCode.DefineSprite) EnterPlaced(o); }
            // Outside the symbol: whatever else is there, or back out.
            else if (OnStage() != null && PickLive(_player!.Root, _player.Root.Matrix * StageView, mouse) is { } other) Enter(other);
            else if (_timeline != 0) SetTimeline(0);
        }
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && !_preview)
        {
            if (_hits.LastOrDefault(x => x.Contains(mouse))?.Object is SwfDisplayObject hit && !_selection.Contains(hit.Depth)) Select(hit.Depth, false);
            if (_selection.Count > 0) ImGui.OpenPopup("##ui_object_menu");
        }
        if (ImGui.BeginPopup("##ui_object_menu")) { ObjectMenu(); ImGui.EndPopup(); }

        if (_tool != Tool.None)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) Drag(mouse);
            else
            {
                if (_tool == Tool.Marquee) FinishMarquee(mouse);
                _tool = Tool.None;
            }
        }

        // Boxes
        if (_preview)
        {
            if (hovered && _tool == Tool.None && _player != null && PickLive(_player.Root, _player.Root.Matrix * _view, mouse) is { } under && !ReferenceEquals(under, _live) && LiveBox(under) is { } ub)
                Box(dl, ub, ImGui.GetColorU32(Accent with { W = 0.4f }), 1f);
        }
        else
        {
            if (_live is { } picked && LiveBox(picked) is { } pb) Box(dl, pb, accent, 1.5f);
            if (hovered && _tool == Tool.None && PickAttached(mouse) is { } near) { if (!ReferenceEquals(near, _live) && LiveBox(near) is { } nb) Box(dl, nb, ImGui.GetColorU32(Accent with { W = 0.4f }), 1f); }
            else if (hovered && _tool == Tool.None && _hits.LastOrDefault(x => x.Contains(mouse)) is { Object: SwfDisplayObject o } hit && !_selection.Contains(o.Depth))
                Box(dl, hit, ImGui.GetColorU32(Accent with { W = 0.4f }), 1f);
            foreach (int depth in _selection)
                if (Objects.TryGetValue(depth, out var sel) && BoundsOf(sel) is { } b) Box(dl, SwfHit.Of(sel, b, sel.Matrix.ToMatrix3x2() * _view), accent, 1.5f);
        }
        if (Target() is { } now)
        {
            Box(dl, now.Box, accent, 1.5f);
            var turn = _canvas + RotateHandle(now.Box);
            dl.AddLine(_canvas + OnBox(now.Box, new(0.5f, 0)), turn, accent);
            dl.AddCircleFilled(turn, HandleSize + 1, accent);
            foreach (var place in HandlePlaces)
            {
                var p = _canvas + OnBox(now.Box, place);
                dl.AddRectFilled(p - new Vector2(HandleSize), p + new Vector2(HandleSize), ImGui.GetColorU32(new Vector4(0.05f, 0.05f, 0.07f, 1)));
                dl.AddRect(p - new Vector2(HandleSize), p + new Vector2(HandleSize), accent);
            }
        }
        if (_tool == Tool.Marquee)
        {
            Vector2 a = _canvas + Vector2.Min(_from, mouse), b = _canvas + Vector2.Max(_from, mouse);
            dl.AddRectFilled(a, b, ImGui.GetColorU32(Accent with { W = 0.1f }));
            dl.AddRect(a, b, accent);
        }
        foreach (var (a, b) in _guides) dl.AddLine(_canvas + a, _canvas + b, ImGui.GetColorU32(Guide));
    }

    private void Box(ImDrawListPtr dl, SwfHit box, uint colour, float thickness)
    {
        for (int i = 0; i < 4; i++) dl.AddLine(_canvas + box.Corners[i], _canvas + box.Corners[(i + 1) % 4], colour, thickness);
    }

    private void Begin(Tool tool, int handle, (SwfHit Box, SwfRect Bounds, Matrix3x2 Matrix, Matrix3x2 Parent)? target)
    {
        _tool = tool;
        _handle = handle;
        _startMatrix = target?.Matrix ?? Matrix3x2.Identity;
        _startBox = target?.Box;
        _startMatrices.Clear();
        if (OnLive) return;
        foreach (int d in _selection) if (Objects.TryGetValue(d, out var o)) _startMatrices[d] = o.Matrix;
        if (_startBox == null && _selection.Count > 0) _startBox = Around(_selection);
    }

    private SwfHit? Around(IEnumerable<int> depths)
    {
        var boxes = depths.Select(d => Objects.TryGetValue(d, out var o) && BoundsOf(o) is { } b ? SwfHit.Of(o, b, o.Matrix.ToMatrix3x2() * _view) : null).OfType<SwfHit>().ToList();
        if (boxes.Count == 0) return null;
        Vector2 min = boxes.Select(b => b.Min).Aggregate(Vector2.Min), max = boxes.Select(b => b.Max).Aggregate(Vector2.Max);
        return new SwfHit(this, [min, new(max.X, min.Y), max, new(min.X, max.Y)]);
    }

    /// <summary>A change to what a script placed is saved when it is let go of.</summary>
    private void BeforeTool(string what)
    {
        if (!OnLive || _live is { Source: not null } node && !As2Placement.IsScripted(node) && Animated(node) == null) Before(what);
    }

    private void Drag(Vector2 mouse)
    {
        var io = ImGui.GetIO();
        var delta = mouse - _from;
        if (_tool == Tool.Pending)
        {
            if (delta.Length() < 3) return;
            _tool = Tool.Move;
        }
        if (_tool == Tool.Marquee) return;
        if (_tool == Tool.Move)
        {
            if (io.KeyShift) delta = Math.Abs(delta.X) > Math.Abs(delta.Y) ? delta with { Y = 0 } : delta with { X = 0 };
            if (!io.KeyCtrl && _startBox is { } box) delta += SnapBox(box.Min + delta, box.Max + delta);
            BeforeTool(LM.Get("GUI_UiEditor_UndoMove"));
            if (OnLive)
            {
                if (Target() is not { } t) return;
                var linear = t.Parent with { M31 = 0, M32 = 0 };
                if (!Matrix3x2.Invert(linear, out var back)) return;
                Apply(_startMatrix * Matrix3x2.CreateTranslation(Vector2.Transform(delta, back)));
                return;
            }
            var move = delta * 20f / _zoom;
            foreach (var (depth, start) in _startMatrices)
                if (Objects.TryGetValue(depth, out var o)) SetMatrix(o, start with { TranslateX = start.TranslateX + (int)MathF.Round(move.X), TranslateY = start.TranslateY + (int)MathF.Round(move.Y) });
            return;
        }
        if (Target() is not { } target) return;
        var b = target.Bounds;
        if (_tool == Tool.Rotate)
        {
            var pivotCanvas = OnBox(_startBox!, new(0.5f, 0.5f));
            float angle = MathF.Atan2(mouse.Y - pivotCanvas.Y, mouse.X - pivotCanvas.X) - MathF.Atan2(_from.Y - pivotCanvas.Y, _from.X - pivotCanvas.X);
            if (io.KeyShift)
            {
                float now = MathF.Atan2(_startMatrix.M12, _startMatrix.M11), step = MathF.PI / 12;
                angle = MathF.Round((now + angle) / step) * step - now;
            }
            var pivot = Vector2.Transform(new Vector2((b.XMin + b.XMax) / 2f, (b.YMin + b.YMax) / 2f), _startMatrix);
            BeforeTool(LM.Get("GUI_UiEditor_UndoRotate"));
            Apply(_startMatrix * Matrix3x2.CreateTranslation(-pivot) * Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(pivot));
            return;
        }
        // Scale: the side across from the handle stays; Alt keeps the centre instead.
        if (!io.KeyCtrl) mouse += SnapBox(mouse, mouse);
        if (!Matrix3x2.Invert(_startMatrix * target.Parent, out var inverse)) return;
        Vector2 place = HandlePlaces[_handle], local = Vector2.Transform(mouse, inverse), min = new(b.XMin, b.YMin), extent = new(b.Width, b.Height);
        Vector2 grabbed = min + extent * place, fixedAt = min + extent * (io.KeyAlt ? new Vector2(0.5f) : Vector2.One - place), span = grabbed - fixedAt, to = local - fixedAt;
        float sx = place.X == 0.5f || Math.Abs(span.X) < 1 ? 1 : to.X / span.X, sy = place.Y == 0.5f || Math.Abs(span.Y) < 1 ? 1 : to.Y / span.Y;
        if (io.KeyShift && place.X != 0.5f && place.Y != 0.5f) sx = sy = Math.Abs(sx) > Math.Abs(sy) ? sx : sy;
        if (Math.Abs(sx) < 0.01f) sx = 0.01f;
        if (Math.Abs(sy) < 0.01f) sy = 0.01f;
        BeforeTool(LM.Get("GUI_UiEditor_UndoScale"));
        Apply(Matrix3x2.CreateTranslation(-fixedAt) * Matrix3x2.CreateScale(sx, sy) * Matrix3x2.CreateTranslation(fixedAt) * _startMatrix);
    }

    private void FinishMarquee(Vector2 mouse)
    {
        Vector2 a = Vector2.Min(_from, mouse), b = Vector2.Max(_from, mouse);
        if (_preview || (b - a).Length() < 4) return;
        foreach (var hit in _hits)
            if (hit.Object is SwfDisplayObject o && hit.Min.X >= a.X && hit.Min.Y >= a.Y && hit.Max.X <= b.X && hit.Max.Y <= b.Y && !_selection.Contains(o.Depth)) _selection.Add(o.Depth);
    }

    /// <summary>How far to shift a box on the canvas so one of its edges or its middle meets a line worth meeting.</summary>
    private Vector2 SnapBox(Vector2 min, Vector2 max)
    {
        var xs = new List<(float At, float From, float To)>();
        var ys = new List<(float At, float From, float To)>();
        void Lines(Vector2 a, Vector2 b)
        {
            foreach (float x in new[] { a.X, (a.X + b.X) / 2, b.X }) xs.Add((x, a.Y, b.Y));
            foreach (float y in new[] { a.Y, (a.Y + b.Y) / 2, b.Y }) ys.Add((y, a.X, b.X));
        }
        var stage = _movie!.Stage;
        if (_snapStage && (_preview || _timeline == 0 || OnStage() != null)) Lines(Vector2.Transform(new(stage.XMin, stage.YMin), StageView), Vector2.Transform(new(stage.XMax, stage.YMax), StageView));
        else if (_snapStage) { var o = Vector2.Transform(Vector2.Zero, _view); xs.Add((o.X, o.Y - 20, o.Y + 20)); ys.Add((o.Y, o.X - 20, o.X + 20)); }
        if (_snapObjects)
        {
            if (OnLive)
            {
                foreach (var node in _live?.Parent?.Children.Values ?? Enumerable.Empty<DisplayNode>())
                    if (!ReferenceEquals(node, _live) && node.Visible && node.LocalBounds() != null && LiveBox(node) is { } box) Lines(box.Min, box.Max);
            }
            else foreach (var hit in _hits) if (hit.Object is SwfDisplayObject o && !_selection.Contains(o.Depth)) Lines(hit.Min, hit.Max);
        }
        var shift = Vector2.Zero;
        float[] ownX = min == max ? [min.X] : [min.X, (min.X + max.X) / 2, max.X], ownY = min == max ? [min.Y] : [min.Y, (min.Y + max.Y) / 2, max.Y];
        float best = SnapDistance;
        (float, float, float)? lineX = null, lineY = null;
        foreach (float own in ownX) foreach (var l in xs) if (Math.Abs(l.At - own) < best) { best = Math.Abs(l.At - own); shift.X = l.At - own; lineX = l; }
        best = SnapDistance;
        foreach (float own in ownY) foreach (var l in ys) if (Math.Abs(l.At - own) < best) { best = Math.Abs(l.At - own); shift.Y = l.At - own; lineY = l; }
        if (_snapGrid)
        {
            float step = _grid * _zoom;
            if (lineX == null) shift.X = MathF.Round((min.X - _pan.X) / step) * step + _pan.X - min.X;
            if (lineY == null) shift.Y = MathF.Round((min.Y - _pan.Y) / step) * step + _pan.Y - min.Y;
        }
        if (lineX is var (x, y0, y1) && lineX != null) _guides.Add((new(x, Math.Min(y0, min.Y)), new(x, Math.Max(y1, max.Y))));
        if (lineY is var (y, x0, x1) && lineY != null) _guides.Add((new(Math.Min(x0, min.X), y), new(Math.Max(x1, max.X), y)));
        return shift;
    }

    // ---- Edits -----------------------------------------------------------------------------------------------------

    private void MoveBy(Vector2 twips)
    {
        Before(LM.Get("GUI_UiEditor_UndoMove"));
        foreach (int depth in _selection.ToList())
            if (Objects.TryGetValue(depth, out var o)) SetMatrix(o, o.Matrix with { TranslateX = o.Matrix.TranslateX + (int)twips.X, TranslateY = o.Matrix.TranslateY + (int)twips.Y });
    }

    /// <summary>Lines the selection up on the stage, or several objects on the box around them. -1, 0, 1: start, middle, end.</summary>
    private void Align(int? x, int? y)
    {
        Vector2 min, max;
        if (_selection.Count > 1 && Around(_selection) is { } all) (min, max) = (all.Min, all.Max);
        else (min, max) = (Vector2.Transform(new(_movie!.Stage.XMin, _movie.Stage.YMin), _view), Vector2.Transform(new(_movie.Stage.XMax, _movie.Stage.YMax), _view));
        Before(LM.Get("GUI_UiEditor_UndoAlign"));
        foreach (int depth in _selection.ToList())
        {
            if (Around([depth]) is not { } box || !Objects.TryGetValue(depth, out var o)) continue;
            float Shift(int? how, float a, float b, float lo, float hi) => how switch { -1 => lo - a, 0 => (lo + hi - a - b) / 2, 1 => hi - b, _ => 0 };
            var by = new Vector2(Shift(x, box.Min.X, box.Max.X, min.X, max.X), Shift(y, box.Min.Y, box.Max.Y, min.Y, max.Y)) * 20f / _zoom;
            SetMatrix(o, o.Matrix with { TranslateX = o.Matrix.TranslateX + (int)MathF.Round(by.X), TranslateY = o.Matrix.TranslateY + (int)MathF.Round(by.Y) });
        }
    }

    private void Place(int characterId, Vector2? at = null)
    {
        Show(false);
        var stage = _movie!.Stage;
        var b = _library!.Bounds(characterId) ?? default;
        var to = at ?? (_timeline == 0 ? new Vector2(stage.XMin + stage.Width / 2f, stage.YMin + stage.Height / 2f) : Vector2.Zero) - new Vector2(b.XMin + b.Width / 2f, b.YMin + b.Height / 2f);
        var matrix = SwfMatrix.Identity with { TranslateX = (int)to.X, TranslateY = (int)to.Y };
        string? name = null;
        if (_library.Exports.TryGetValue(characterId, out var export))
        {
            var used = Objects.Values.Select(o => o.Name).ToHashSet();
            for (int n = 1; used.Contains(name ??= $"{export}{n}"); n++) name = $"{export}{n + 1}";
        }
        var tag = SwfEdit.AddInstance(_movie, _library, _timeline, _frame, characterId, matrix, name);
        if (tag == null) { _status = LM.Get("GUI_UiEditor_HoldsItself"); return; }
        int depth = SwfPlace.Parse(tag).Depth;
        Restructured();
        Select(depth, false);
        _revealTree = true;
    }

    private void HandleDrop()
    {
        if (!ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload("UI_SYMBOL");
        unsafe
        {
            if (!payload.IsNull && payload.Data != null)
            {
                int id = BitConverter.ToInt32(new ReadOnlySpan<byte>(payload.Data, 4));
                Vector2? at = !_preview && Matrix3x2.Invert(_view, out var back) ? Vector2.Transform(ImGui.GetMousePos() - _canvas, back) : null;
                Before(LM.Get("GUI_UiEditor_UndoAdd"));
                Place(id, at);
            }
        }
        ImGui.EndDragDropTarget();
    }

    private void Duplicate()
    {
        if (_preview || _selection.Count == 0) return;
        Before(LM.Get("GUI_UiEditor_UndoAdd"));
        var made = new List<int>();
        foreach (var o in _selection.Select(d => Objects.GetValueOrDefault(d)).OfType<SwfDisplayObject>().ToList())
        {
            var m = o.Matrix with { TranslateX = o.Matrix.TranslateX + 200, TranslateY = o.Matrix.TranslateY + 200 };
            if (SwfEdit.AddInstance(_movie!, _library!, _timeline, _frame, o.CharacterId, m, o.Name != null ? o.Name + "_copy" : null) is not { } tag) continue;
            var p = SwfPlace.Parse(tag);
            if (o.ColorTransform != SwfColorTransform.Identity) { p.ColorTransform = o.ColorTransform; p.WriteInto(tag); }
            made.Add(p.Depth);
        }
        Restructured();
        _selection.Clear();
        _selection.AddRange(made);
    }

    private void RemoveSelected()
    {
        if (_preview || _selection.Count == 0) return;
        Before(LM.Get("GUI_UiEditor_UndoRemove"));
        foreach (int depth in _selection) SwfEdit.Remove(Timeline, _frame, depth);
        _selection.Clear();
        Restructured();
    }

    /// <summary>Swaps the selection with the object in front of it or behind it.</summary>
    private void Order(int way)
    {
        if (_preview || Selected is not { } o) return;
        var other = way > 0 ? Objects.Keys.FirstOrDefault(d => d > o.Depth, -1) : Objects.Keys.LastOrDefault(d => d < o.Depth, -1);
        if (other < 0) return;
        Before(LM.Get("GUI_UiEditor_UndoOrder"));
        SwfEdit.SwapDepths(Timeline, o.Depth, other);
        if (_pins.TryGetValue(_timeline, out var pins)) (pins[o.Depth], pins[other]) = (pins.GetValueOrDefault(other, []), pins.GetValueOrDefault(o.Depth, []));
        Restructured();
        Select(other, false);
    }

    private void ObjectMenu()
    {
        if (Selected is not { } o) return;
        bool sprite = _library!.Characters.TryGetValue(o.CharacterId, out var tag) && tag.Kind == SwfTagCode.DefineSprite;
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_EditSymbol"), "", false, sprite)) EnterPlaced(o);
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_Duplicate"), "Ctrl+D")) Duplicate();
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_Forward"))) Order(1);
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_Backward"))) Order(-1);
        ImGui.Separator();
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_Remove"), "Del")) RemoveSelected();
    }
}

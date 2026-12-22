using System.Numerics;
using ReLunacy.Core.Frames.Modals;
using ReLunacy.Core.Project;
using ReLunacy.Engine.Packing;
using ReLunacy.Engine.Rendering.Resources;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>
/// View > UI Editor: the game's Scaleform menu movies (scaleform/*.swf in A Crack in Time, ui/screens/*.swf in All 4
/// One and Into the Nexus). Browses a movie's symbols (exported ones are what ActionScript instances with
/// attachMovie), draws a timeline frame, moves and edits instances and text fields, edits frame ActionScript, and
/// exports LunaSDK UI patches (mod.json "ui" block + movies + string files).
/// </summary>
public sealed class UiEditorFrame : DockedFrame, IDisposable
{
    protected override ImGuiCond DockingConditions { get; set; } = ImGuiCond.Appearing;
    protected override Vector2 DefaultPosition { get; set; } = ImGui.GetWorkCenter(ImGui.GetMainViewport());
    protected override ImGuiWindowFlags WindowFlags { get; set; } = ImGuiWindowFlags.None;

    private const float LibraryWidth = 260f, InspectorWidth = 340f;

    private string? _gameFolder;
    private List<GameMovieRef> _movies = [];
    private GameMovieRef? _movieRef;
    private string? _moviePath;
    private SwfMovie? _movie;
    private SwfLibrary? _library;
    private readonly Dictionary<int, SwfBitmap?> _bitmaps = [];
    private bool _dirty;
    private string? _status;

    private string _filter = "";
    private bool _exportedOnly = true;
    private int _timeline;
    private int _frame;
    private SwfDisplayObject? _selected;
    private int _selectedSymbol = -1;

    private GpuTexture? _gpu;
    private ImTextureRef _image;
    private bool _redraw = true;
    private Vector2 _stageSize;
    private float _zoom = 1f;
    private Vector2 _pan;
    private bool _fit = true;
    private List<SwfTextItem> _texts = [];
    private List<SwfHit> _hits = [];
    private Matrix3x2 _view;
    private Vector2? _dragFrom;
    private SwfMatrix _dragStart;

    private string _script = "";
    private int _scriptFor = -1;
    private string? _scriptError;
    private string _source = "";

    private string _modGuid = "luna.mods_screen";
    private string _modFolder = "";

    public UiEditorFrame()
    {
        FrameName = LM.Get("GUI_Frame_UiEditor");
    }

    public void Dispose() => Release();

    private void Release()
    {
        if (_gpu == null) return;
        LunaWindow.Instance.imGuiController.ReleaseImGuiBinding(_gpu.DeviceTexture);
        _gpu.Dispose();
        _gpu = null;
    }

    // ---- Loading ----------------------------------------------------------------------------------------------

    private void Scan()
    {
        string? folder = ProjectSession.GameFolder;
        if (folder == _gameFolder) return;
        _gameFolder = folder;
        _movies = folder != null ? GameMovies.List(folder) : [];
    }

    private void Open(SwfMovie movie, GameMovieRef? source, string? path)
    {
        _movie = movie;
        _library = new SwfLibrary(movie);
        _movieRef = source;
        _moviePath = path;
        _bitmaps.Clear();
        _timeline = 0;
        _frame = 0;
        _selected = null;
        _selectedSymbol = -1;
        _scriptFor = -1;
        _dirty = false;
        _fit = true;
        _redraw = true;
        _status = null;
    }

    private void OpenGame(GameMovieRef movie)
    {
        try { Open(SwfMovie.Parse(GameMovies.Read(movie)), movie, null); }
        catch (Exception e) when (e is IOException or InvalidDataException) { _status = e.Message; }
    }

    private void OpenFile(string path)
    {
        try { Open(SwfMovie.Parse(File.ReadAllBytes(path)), null, path); }
        catch (Exception e) when (e is IOException or InvalidDataException) { _status = e.Message; }
    }

    private SwfBitmap? Bitmap(int id)
    {
        if (_bitmaps.TryGetValue(id, out var b)) return b;
        b = null;
        if (_library!.ExternalImages.TryGetValue(id, out var image))
        {
            if (_movieRef != null) b = GameMovies.Decode(GameMovies.ReadBeside(_movieRef, image.FileName));
            else if (_moviePath != null && Path.Combine(Path.GetDirectoryName(_moviePath)!, image.FileName) is var f && File.Exists(f))
                b = GameMovies.Decode(File.ReadAllBytes(f));
        }
        return _bitmaps[id] = b;
    }

    private void Changed()
    {
        _dirty = true;
        _redraw = true;
    }

    // ---- Layout -----------------------------------------------------------------------------------------------

    protected override void Render(double deltaTime)
    {
        Scan();
        DrawToolbar();
        if (_movie == null)
        {
            ImGui.TextDisabled(_movies.Count == 0 ? LM.Get("GUI_UiEditor_NoMovies") : LM.Get("GUI_UiEditor_PickMovie"));
            if (_status != null) ImGui.TextWrapped(_status);
            return;
        }
        var avail = ImGui.GetContentRegionAvail();
        if (ImGui.BeginChild("##ui_library", new Vector2(LibraryWidth, avail.Y), ImGuiChildFlags.Borders | ImGuiChildFlags.ResizeX))
            DrawLibrary();
        ImGui.EndChild();
        ImGui.SameLine();
        float stageWidth = Math.Max(200f, ImGui.GetContentRegionAvail().X - InspectorWidth - ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.BeginChild("##ui_stage", new Vector2(stageWidth, avail.Y), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            DrawStage();
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##ui_inspector", new Vector2(0, avail.Y), ImGuiChildFlags.Borders))
            DrawInspector();
        ImGui.EndChild();
    }

    private void DrawToolbar()
    {
        ImGui.SetNextItemWidth(220);
        string current = _movieRef?.Name ?? (_moviePath != null ? Path.GetFileName(_moviePath) : LM.Get("GUI_UiEditor_Movie"));
        if (ImGui.BeginCombo("##ui_movie", (_dirty ? "* " : "") + current))
        {
            foreach (var m in _movies)
                if (ImGui.Selectable($"{m.Name}##{m.EntryPath}", ReferenceEquals(m, _movieRef))) OpenGame(m);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.FolderOpen, "ui_open") && Pick.File("swf,gfx") is { } path) OpenFile(path);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_UiEditor_OpenFile"));
        ImGui.SameLine();
        ImGui.BeginDisabled(_movie == null || _movieRef == null || ProjectSession.Current == null || !_dirty);
        if (ImGuiPlus.IconButton(Icons.Save, "ui_save")) SaveToProject();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get("GUI_UiEditor_SaveProject"));
        ImGui.SameLine();
        ImGui.BeginDisabled(_movie == null);
        if (ImGuiPlus.IconButton(Icons.Download, "ui_save_file")) SaveFile();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get("GUI_UiEditor_SaveFile"));
        ImGui.SameLine();
        if (ImGui.Button(ImGuiPlus.Label(Icons.Upload, LM.Get("GUI_UiEditor_Export")))) ImGui.OpenPopup("##ui_export");
        DrawExportPopup();
        if (_status != null)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(_status);
        }
    }

    private void DrawExportPopup()
    {
        if (!ImGui.BeginPopup("##ui_export")) return;
        ImGui.TextUnformatted(LM.Get("GUI_UiEditor_ExportTitle"));
        ImGui.SetNextItemWidth(260);
        ImGui.InputText(LM.Get("GUI_UiEditor_ModGuid"), ref _modGuid, 128);
        ImGui.SetNextItemWidth(260);
        ImGui.InputText(LM.Get("GUI_UiEditor_ModFolder"), ref _modFolder, 512);
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.FolderOpen, "ui_mod_folder") && Pick.Folder(_modFolder) is { } folder) _modFolder = folder;
        bool ready = _modGuid.Length > 0 && _modFolder.Length > 0;
        ImGui.BeginDisabled(!ready);
        if (ImGui.Selectable(LM.Get("GUI_UiEditor_ExportModsScreen"), false, ImGuiSelectableFlags.NoAutoClosePopups))
            Export(UiMovies.ModsScreen(_modGuid));
        ImGui.BeginDisabled(_movie == null || _movieRef == null);
        if (ImGui.Selectable(LM.Get("GUI_UiEditor_ExportOverride"), false, ImGuiSelectableFlags.NoAutoClosePopups) && _movieRef != null)
        {
            var patch = new UiPatch { Guid = _modGuid, Name = _modGuid };
            string path = "ui/" + _movieRef.Name;
            patch.Movies[path] = _movie!;
            patch.Overrides["/" + _movieRef.EntryPath.TrimStart('/')] = path;
            Export(patch);
        }
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        ImGui.EndPopup();
    }

    private void Export(UiPatch patch)
    {
        try
        {
            var files = patch.Export(_modFolder);
            _status = LM.Get("GUI_UiEditor_Exported", files.Count, _modFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or As2.AssembleException or As2Compiler.CompileException)
        {
            _status = e.Message;
        }
    }

    private void SaveToProject()
    {
        if (_movieRef == null || _movie == null || ProjectSession.Current is not { } project) return;
        var result = ArchiveEntryWriter.Replace(_movieRef.ArchivePath, new Dictionary<string, byte[]> { [_movieRef.EntryPath] = _movie.Write() }, project.Sink);
        _status = result.Summary;
        if (result.Succeeded) _dirty = false;
    }

    private void SaveFile()
    {
        if (_movie == null) return;
        string? folder = Pick.Folder(_moviePath != null ? Path.GetDirectoryName(_moviePath)! : "");
        if (folder == null) return;
        string name = _movieRef?.Name ?? Path.GetFileName(_moviePath) ?? "movie.swf";
        string path = Path.Combine(folder, name);
        if (File.Exists(path)) Backups.Create(path);
        File.WriteAllBytes(path, _movie.Write());
        _status = path;
    }

    // ---- Library ------------------------------------------------------------------------------------------------

    private void DrawLibrary()
    {
        var lib = _library!;
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##ui_filter", LM.Get("GUI_UiEditor_Filter"), ref _filter, 128);
        ImGui.Checkbox(LM.Get("GUI_UiEditor_ExportedOnly"), ref _exportedOnly);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_UiEditor_ExportedOnlyTip"));
        ImGui.Separator();
        if (ImGui.Selectable($"{Icons.Home}  _root", _timeline == 0)) SetTimeline(0);
        foreach (var (id, tag) in lib.Characters.OrderBy(kv => lib.Exports.TryGetValue(kv.Key, out var n) ? n : "~" + kv.Key.ToString("D5")))
        {
            bool exported = lib.Exports.TryGetValue(id, out var name);
            if (_exportedOnly && !exported) continue;
            string label = lib.Describe(id);
            if (_filter.Length > 0 && !label.Contains(_filter, StringComparison.OrdinalIgnoreCase)) continue;
            string icon = tag.Kind switch
            {
                SwfTagCode.DefineSprite => Icons.LayerGroup,
                SwfTagCode.DefineEditText or SwfTagCode.DefineText or SwfTagCode.DefineText2 => Icons.Font,
                SwfTagCode.GfxDefineExternalImage => Icons.Image,
                _ => Icons.Shapes,
            };
            if (ImGui.Selectable($"{icon}  {label}##sym{id}", _selectedSymbol == id || _timeline == id, ImGuiSelectableFlags.AllowDoubleClick))
            {
                _selectedSymbol = id;
                if (tag.Kind == SwfTagCode.DefineSprite) SetTimeline(id);
                else _redraw = true;
            }
            if (ImGui.BeginDragDropSource())
            {
                int payload = id;
                unsafe { ImGui.SetDragDropPayload("UI_SYMBOL", &payload, sizeof(int)); }
                ImGui.TextUnformatted(label);
                ImGui.EndDragDropSource();
            }
        }
    }

    private void SetTimeline(int id)
    {
        _timeline = id;
        _frame = 0;
        _selected = null;
        _scriptFor = -1;
        _fit = true;
        _redraw = true;
    }

    // ---- Stage ----------------------------------------------------------------------------------------------------

    private List<SwfTag> Timeline => _library!.Timeline(_timeline);

    private void DrawStage()
    {
        var timeline = Timeline;
        int frames = SwfLibrary.FrameCount(timeline);
        ImGui.SetNextItemWidth(Math.Max(120, ImGui.GetContentRegionAvail().X - 200));
        if (ImGui.SliderInt("##ui_frame", ref _frame, 0, frames - 1, LM.Get("GUI_UiEditor_Frame", "%d", frames))) { _selected = null; _scriptFor = -1; _redraw = true; }
        ImGui.SameLine();
        var labels = SwfLibrary.Labels(timeline);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##ui_labels", labels.LastOrDefault(l => l.Frame <= _frame).Label ?? LM.Get("GUI_UiEditor_Labels")))
        {
            foreach (var (frame, label) in labels)
                if (ImGui.Selectable($"{label}  ({frame})##lbl{frame}{label}")) { _frame = frame; _selected = null; _scriptFor = -1; _redraw = true; }
            ImGui.EndCombo();
        }

        var size = ImGui.GetContentRegionAvail();
        if (size.X < 16 || size.Y < 16) return;
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##ui_canvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        bool hovered = ImGui.IsItemHovered();
        HandleDrop();

        // What is shown: the stage of _root, or a symbol around its bounds.
        SwfRect area = _timeline == 0 ? _movie!.Stage : _library!.Bounds(_timeline) ?? new SwfRect(-2000, 2000, -2000, 2000);
        if (_timeline != 0 && (area.Width <= 0 || area.Height <= 0)) area = new SwfRect(-2000, 2000, -2000, 2000);
        if (_fit)
        {
            _zoom = Math.Min(size.X / (area.Width / 20f), size.Y / (area.Height / 20f)) * 0.95f;
            _pan = Vector2.Zero;
            _fit = false;
            _redraw = true;
        }
        if (hovered && ImGui.GetIO().MouseWheel != 0)
        {
            _zoom = Math.Clamp(_zoom * (ImGui.GetIO().MouseWheel > 0 ? 1.15f : 1 / 1.15f), 0.05f, 20f);
            _redraw = true;
        }
        if (hovered && ImGui.IsMouseDragging(ImGuiMouseButton.Middle))
        {
            _pan += ImGui.GetIO().MouseDelta;
            _redraw = true;
        }

        var stagePx = new Vector2(area.Width / 20f, area.Height / 20f) * _zoom;
        var topLeft = origin + (size - stagePx) / 2 + _pan;
        // Twips → canvas pixels (relative to the canvas origin).
        _view = Matrix3x2.CreateTranslation(-area.XMin, -area.YMin) * Matrix3x2.CreateScale(_zoom / 20f) * Matrix3x2.CreateTranslation(topLeft - origin);

        int w = Math.Max(1, (int)size.X), h = Math.Max(1, (int)size.Y);
        if (_redraw || _stageSize != new Vector2(w, h)) RenderImage(w, h);

        var dl = ImGui.GetWindowDrawList();
        dl.AddImage(_image, origin, origin + new Vector2(w, h), Vector2.UnitY, Vector2.UnitX);
        dl.AddRect(topLeft, topLeft + stagePx, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.25f)));
        dl.PushClipRect(origin, origin + size, true);
        foreach (var t in _texts) DrawText(dl, origin, t);
        foreach (var hit in _hits)
        {
            bool sel = ReferenceEquals(hit.Object.Source, _selected?.Source) && hit.Object.Depth == _selected?.Depth;
            if (sel) dl.AddRect(origin + hit.Min, origin + hit.Max, ImGui.GetColorU32(new Vector4(0.3f, 0.8f, 1f, 1f)), 0, ImDrawFlags.None, 2f);
        }
        dl.PopClipRect();

        var mouse = ImGui.GetMousePos() - origin;
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            var hit = _hits.LastOrDefault(x => mouse.X >= x.Min.X && mouse.Y >= x.Min.Y && mouse.X <= x.Max.X && mouse.Y <= x.Max.Y);
            Select(hit?.Object);
            if (_selected != null) { _dragFrom = mouse; _dragStart = _selected.Matrix; }
        }
        if (_dragFrom is { } from && _selected?.Source != null)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                var d = (mouse - from) * 20f / _zoom;
                if (d.LengthSquared() > 0.5f)
                {
                    var m = _dragStart with { TranslateX = _dragStart.TranslateX + (int)d.X, TranslateY = _dragStart.TranslateY + (int)d.Y };
                    if (m != _selected.Matrix) SetMatrix(_selected, m);
                }
            }
            else _dragFrom = null;
        }
        if (hovered && ImGui.IsKeyPressed(ImGuiKey.F)) _fit = true;
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && ImGui.IsKeyPressed(ImGuiKey.Delete) && _selected != null) RemoveSelected();
    }

    private static void DrawText(ImDrawListPtr dl, Vector2 origin, SwfTextItem t)
    {
        if (t.Text.Length == 0 || t.Size < 3) return;
        var font = ImGui.GetFont();
        float size = Math.Clamp(t.Size * 0.95f, 4f, 200f);
        var min = origin + t.Min;
        var max = origin + t.Max;
        var textSize = ImGui.CalcTextSize(t.Text) * (size / ImGui.GetFontSize());
        float x = t.Align switch { 1 => max.X - textSize.X, 2 => (min.X + max.X - textSize.X) / 2, _ => min.X };
        unsafe { dl.AddText(font, size, new Vector2(x, min.Y), ImGui.GetColorU32(t.Color), t.Text); }
    }

    private void RenderImage(int w, int h)
    {
        _redraw = false;
        _stageSize = new Vector2(w, h);
        var renderer = new SwfRenderer(_library!, Bitmap);
        var background = new Vector4(0.08f, 0.08f, 0.1f, 1f);
        byte[] pixels;
        if (_timeline == 0 || _library!.Characters.TryGetValue(_timeline, out var t) && t.Kind == SwfTagCode.DefineSprite)
            pixels = renderer.Render(_timeline, _frame, w, h, _view, background);
        else pixels = renderer.RenderCharacter(_timeline, w, h, _view, background);
        _texts = [.. renderer.Texts];
        _hits = [.. renderer.Hits];
        var window = LunaWindow.Instance;
        Release();
        _gpu = new GpuTexture(window.GraphicsDevice, (uint)w, (uint)h, pixels, mipmap: false);
        _image = window.imGuiController.GetOrCreateImGuiBinding(window.GraphicsDevice.ResourceFactory, _gpu.DeviceTexture);
    }

    private void Select(SwfDisplayObject? o)
    {
        _selected = o;
        _redraw = false;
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
                var mouse = ImGui.GetMousePos() - ImGui.GetItemRectMin();
                if (Matrix3x2.Invert(_view, out var inv))
                {
                    var at = Vector2.Transform(mouse, inv);
                    AddInstance(id, (int)at.X, (int)at.Y);
                }
            }
        }
        ImGui.EndDragDropTarget();
    }

    // ---- Edits ------------------------------------------------------------------------------------------------------

    private void SetMatrix(SwfDisplayObject o, SwfMatrix m)
    {
        if (o.Source == null) return;
        var p = SwfPlace.Parse(o.Source);
        p.Matrix = m;
        p.WriteInto(o.Source);
        o.Matrix = m;
        Changed();
    }

    private void AddInstance(int characterId, int x, int y)
    {
        var timeline = Timeline;
        var list = SwfLibrary.DisplayList(timeline, _frame);
        int depth = list.Count == 0 ? 1 : list.Keys.Max() + 1;
        var place = new SwfPlace { Depth = depth, CharacterId = characterId, Matrix = SwfMatrix.Identity with { TranslateX = x, TranslateY = y } };
        if (_library!.Exports.TryGetValue(characterId, out var name)) place.Name = $"{name}{depth}";
        var tag = place.ToTag();
        timeline.Insert(SwfLibrary.FrameEnd(timeline, _frame), tag);
        Changed();
        _selected = SwfLibrary.DisplayList(timeline, _frame).GetValueOrDefault(depth);
    }

    private void RemoveSelected()
    {
        if (_selected?.Source == null) return;
        var timeline = Timeline;
        int index = SwfLibrary.FrameEnd(timeline, _frame);
        timeline.Insert(index, new SwfTag { Code = (int)SwfTagCode.RemoveObject2, Body = [(byte)_selected.Depth, (byte)(_selected.Depth >> 8)] });
        _selected = null;
        Changed();
    }

    // ---- Inspector -----------------------------------------------------------------------------------------------------

    private void DrawInspector()
    {
        if (!ImGui.BeginTabBar("##ui_inspector_tabs")) return;
        if (ImGui.BeginTabItem(LM.Get("GUI_UiEditor_Properties")))
        {
            DrawProperties();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem(LM.Get("GUI_UiEditor_ActionScript")))
        {
            DrawActions();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawProperties()
    {
        var lib = _library!;
        ImGui.TextDisabled($"{_movie!.Signature} v{_movie.Version}  {_movie.Stage.Width / 20}×{_movie.Stage.Height / 20}  {_movie.Fps:0} fps");
        ImGui.TextDisabled(LM.Get("GUI_UiEditor_Counts", lib.Characters.Count, lib.Exports.Count));
        ImGui.Separator();

        if (_selected is not { } o)
        {
            ImGui.TextDisabled(LM.Get("GUI_UiEditor_NoSelection"));
            DrawInstanceList();
            return;
        }
        ImGui.TextUnformatted(lib.Describe(o.CharacterId));
        ImGui.TextDisabled(LM.Get("GUI_UiEditor_Depth", o.Depth));
        if (o.Source == null) return;
        var place = SwfPlace.Parse(o.Source);
        string name = place.Name ?? o.Name ?? "";
        if (ImGui.InputText(LM.Get("GUI_UiEditor_InstanceName"), ref name, 128, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            place.Name = name.Length > 0 ? name : null;
            place.WriteInto(o.Source);
            o.Name = place.Name;
            Changed();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_UiEditor_InstanceNameTip"));

        var m = o.Matrix;
        var pos = new Vector2(m.TranslateX / 20f, m.TranslateY / 20f);
        if (ImGui.DragFloat2(LM.Get("GUI_UiEditor_Position"), ref pos, 1f)) SetMatrix(o, m with { TranslateX = (int)(pos.X * 20), TranslateY = (int)(pos.Y * 20) });
        float sx = new Vector2(m.ScaleX, m.Skew0).Length(), sy = new Vector2(m.Skew1, m.ScaleY).Length();
        float rot = MathF.Atan2(m.Skew0, m.ScaleX) * 180f / MathF.PI;
        var scale = new Vector2(sx, sy) * 100f;
        bool changed = ImGui.DragFloat2(LM.Get("GUI_UiEditor_Scale"), ref scale, 0.5f);
        changed |= ImGui.DragFloat(LM.Get("GUI_UiEditor_Rotation"), ref rot, 0.5f);
        if (changed)
        {
            float r = rot * MathF.PI / 180f, c = MathF.Cos(r), s = MathF.Sin(r);
            SetMatrix(o, m with { ScaleX = c * scale.X / 100f, Skew0 = s * scale.X / 100f, Skew1 = -s * scale.Y / 100f, ScaleY = c * scale.Y / 100f });
        }
        var cx = o.ColorTransform;
        float alpha = cx.MulA / 2.56f;
        if (ImGui.SliderFloat(LM.Get("GUI_UiEditor_Alpha"), ref alpha, 0, 100, "%.0f%%"))
        {
            place.ColorTransform = cx with { MulA = (int)(alpha * 2.56f) };
            place.WriteInto(o.Source);
            o.ColorTransform = place.ColorTransform.Value;
            Changed();
        }
        if (ImGui.Button(ImGuiPlus.Label(Icons.Trash, LM.Get("GUI_UiEditor_Remove")))) RemoveSelected();

        if (lib.Characters.TryGetValue(o.CharacterId, out var tag) && tag.Kind == SwfTagCode.DefineEditText)
        {
            ImGui.SeparatorText(LM.Get("GUI_UiEditor_TextField"));
            DrawEditText(tag);
        }
        else if (lib.Characters.TryGetValue(o.CharacterId, out var sprite) && sprite.Kind == SwfTagCode.DefineSprite)
        {
            if (ImGui.Button(ImGuiPlus.Label(Icons.ArrowRight, LM.Get("GUI_UiEditor_OpenSymbol")))) SetTimeline(o.CharacterId);
        }
    }

    private void DrawInstanceList()
    {
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_Instances"));
        foreach (var o in SwfLibrary.DisplayList(Timeline, _frame).Values)
        {
            string label = $"{o.Depth}: {(o.Name != null ? o.Name + " - " : "")}{_library!.Describe(o.CharacterId)}";
            if (ImGui.Selectable(label + $"##inst{o.Depth}")) Select(o);
        }
    }

    private void DrawEditText(SwfTag tag)
    {
        var e = SwfEditText.Parse(tag.Body);
        bool edited = false;
        string variable = e.VariableName;
        if (ImGui.InputText(LM.Get("GUI_UiEditor_Variable"), ref variable, 128)) { e.VariableName = variable; edited = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_UiEditor_VariableTip"));
        string text = e.InitialText ?? "";
        if (ImGui.InputTextMultiline(LM.Get("GUI_UiEditor_Text"), ref text, 4096, new Vector2(-1, 60))) { e.InitialText = text.Length > 0 ? text : null; edited = true; }
        var colour = (e.Color ?? new SwfColor(255, 255, 255, 255)).ToVector();
        if (ImGui.ColorEdit4(LM.Get("GUI_UiEditor_Colour"), ref colour)) { e.Color = SwfColor.FromVector(colour); edited = true; }
        if (e.FontId != null || e.FontClass != null)
        {
            float height = e.FontHeight / 20f;
            if (ImGui.DragFloat(LM.Get("GUI_UiEditor_FontSize"), ref height, 0.25f, 1f, 200f)) { e.FontHeight = (int)(height * 20); edited = true; }
            ImGui.TextDisabled(e.FontId is { } font ? _library!.Describe(font) : e.FontClass);
        }
        bool html = e.Html;
        if (ImGui.Checkbox("HTML", ref html)) { e.Html = html; edited = true; }
        if (!edited) return;
        tag.Body = e.Write();
        Changed();
    }

    // ---- ActionScript ---------------------------------------------------------------------------------------------------

    /// <summary>The script shown: the selected symbol's #initclip (DoInitAction), else the frame's DoAction.</summary>
    private SwfTag? ScriptTag()
    {
        if (_timeline != 0)
        {
            var init = _movie!.Tags.FirstOrDefault(t => t.Kind == SwfTagCode.DoInitAction && t.CharacterId == _timeline);
            if (init != null && _frame == 0) return init;
        }
        return SwfLibrary.FrameActions(Timeline, _frame).FirstOrDefault();
    }

    private void DrawActions()
    {
        var tag = ScriptTag();
        int key = HashCode.Combine(tag, _timeline, _frame);
        if (key != _scriptFor)
        {
            _scriptFor = key;
            _scriptError = null;
            _script = tag == null ? "" : As2.Disassemble(tag.Body, tag.Kind == SwfTagCode.DoInitAction ? 2 : 0);
        }
        ImGui.TextDisabled(tag == null ? LM.Get("GUI_UiEditor_NoScript")
            : tag.Kind == SwfTagCode.DoInitAction ? LM.Get("GUI_UiEditor_InitScript") : LM.Get("GUI_UiEditor_FrameScript", _frame));
        if (tag != null)
        {
            ImGui.InputTextMultiline("##ui_pcode", ref _script, 1 << 20, new Vector2(-1, ImGui.GetContentRegionAvail().Y * 0.55f), ImGuiInputTextFlags.AllowTabInput);
            if (ImGui.Button(LM.Get("GUI_UiEditor_Assemble")))
            {
                try
                {
                    byte[] code = As2.Assemble(_script);
                    tag.Body = tag.Kind == SwfTagCode.DoInitAction ? [tag.Body[0], tag.Body[1], .. code] : code;
                    _scriptError = null;
                    _scriptFor = -1;
                    Changed();
                }
                catch (As2.AssembleException e) { _scriptError = e.Message; }
            }
        }
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_AddScript"));
        ImGui.InputTextMultiline("##ui_as2", ref _source, 1 << 20, new Vector2(-1, Math.Max(80, ImGui.GetContentRegionAvail().Y - 60)), ImGuiInputTextFlags.AllowTabInput);
        if (ImGui.Button(LM.Get("GUI_UiEditor_Compile")))
        {
            try
            {
                byte[] code = As2Compiler.Compile(_source);
                var timeline = Timeline;
                timeline.Insert(SwfLibrary.FrameEnd(timeline, _frame), new SwfTag { Code = (int)SwfTagCode.DoAction, Body = code });
                _scriptError = null;
                _scriptFor = -1;
                Changed();
            }
            catch (Exception e) when (e is As2Compiler.CompileException or As2.AssembleException) { _scriptError = e.Message; }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_UiEditor_CompileTip"));
        if (_scriptError != null) ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), _scriptError);
    }
}

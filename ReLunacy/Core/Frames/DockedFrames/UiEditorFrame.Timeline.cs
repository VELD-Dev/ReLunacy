using System.Numerics;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>The edited symbol's timeline: a row per depth, the front one first, with its keyframes.</summary>
public sealed partial class UiEditorFrame
{
    /// <summary>Null: shown for symbols of several frames.</summary>
    private bool? _showTimeline;
    private float _timelineHeight = 190f, _cell = 11f;
    /// <summary>Keyframes by symbol and depth, for those the motion alone doesn't show.</summary>
    private Dictionary<int, Dictionary<int, (int Frame, bool Tween)[]>> _pins = [];
    private readonly Dictionary<int, SwfTimeline> _layers = [];
    private bool _rolling, _follow;
    private double _rolled;

    private enum KeyTool { None, Scrub, Key, End }
    private KeyTool _keyTool;
    private int _keyDepth, _keyFrom, _keyTo;
    private string _frameLabel = "";
    private int _frameLabelOf = -1;

    private bool TimelineShown => !_preview && _library != null && (_showTimeline ?? SwfLibrary.FrameCount(Timeline) > 1);

    private SwfTimeline LayersOf(int symbol)
    {
        if (_layers.TryGetValue(symbol, out var known)) return known;
        if (!_pins.TryGetValue(symbol, out var pins)) _pins[symbol] = pins = [];
        return _layers[symbol] = new SwfTimeline(_library!.Timeline(symbol), pins);
    }

    private SwfTimeline Layers => LayersOf(_timeline);

    /// <summary>The one selected object, over the frames it is there.</summary>
    private SwfSpan? Span => _selection.Count == 1 ? Layers.At(_selection[0], _frame) : null;

    private static Vector2? Centre(SwfRect? b) => b is { } r ? new Vector2(r.XMin + r.Width / 2f, r.YMin + r.Height / 2f) : null;

    /// <summary>Changes a placed object as it is on the frame shown.</summary>
    private void SetPose(SwfDisplayObject o, Func<SwfPose, SwfPose> change)
    {
        var layers = Layers;
        if (layers.At(o.Depth, _frame) is not { } span) return;
        layers.SetPose(span, _frame, change, Centre(BoundsOf(o)));
        Changed();
        _layers[_timeline] = layers;
    }

    private void EditKeys(Action<SwfTimeline> edit)
    {
        Before(LM.Get("GUI_UiEditor_UndoKey"));
        var layers = Layers;
        edit(layers);
        Changed();
        _layers[_timeline] = layers;
    }

    private void EditFrames(Action<SwfTimeline> edit)
    {
        Before(LM.Get("GUI_UiEditor_UndoFrame"));
        var layers = Layers;
        edit(layers);
        if (_timeline == 0) _movie!.FrameCount = (ushort)layers.Frames;
        _frameLabelOf = -1;
        Restructured();
        SetFrame(Math.Clamp(_frame, 0, layers.Frames - 1));
    }

    private void InsertFrame() => EditFrames(t => t.InsertFrame(_frame));
    private void RemoveFrame() { if (Layers.Frames > 1) EditFrames(t => t.RemoveFrame(_frame)); }
    private void AddKey() { if (Span is { } s && !s.Keys.Any(k => k.Frame == _frame)) EditKeys(t => t.AddKey(s, _frame)); }
    private void RemoveKey() { if (Span is { } s && s.Keys.FindIndex(k => k.Frame == _frame) > 0) EditKeys(t => t.RemoveKey(s, _frame)); }

    /// <summary>Goes to the next keyframe either way, of the selected object or of any.</summary>
    private void NextKey(int way)
    {
        var keys = Layers.Spans.Where(s => _selection.Count == 0 || _selection.Contains(s.Depth)).SelectMany(s => s.Keys).Select(k => k.Frame).Where(f => way > 0 ? f > _frame : f < _frame).ToList();
        if (keys.Count > 0) GoTo(way > 0 ? keys.Min() : keys.Max());
    }

    private void GoTo(int frame)
    {
        _rolling = false;
        _follow = true;
        SetFrame(Math.Clamp(frame, 0, Layers.Frames - 1));
    }

    private void TimelineKeys()
    {
        bool shift = ImGui.GetIO().KeyShift;
        if (ImGui.IsKeyPressed(ImGuiKey.F5)) { if (shift) RemoveFrame(); else InsertFrame(); }
        else if (ImGui.IsKeyPressed(ImGuiKey.F6)) { if (shift) RemoveKey(); else AddKey(); }
        else if (ImGui.IsKeyPressed(ImGuiKey.Comma)) GoTo(_frame - 1);
        else if (ImGui.IsKeyPressed(ImGuiKey.Period)) GoTo(_frame + 1);
        else if (ImGui.IsKeyPressed(ImGuiKey.Space, false)) _rolling = !_rolling;
    }

    private void DrawTimeline(double deltaTime)
    {
        int frames = Layers.Frames;
        if (_rolling && frames > 1)
        {
            _rolled += deltaTime * Math.Max(1f, _movie!.Fps);
            if (_rolled >= 1)
            {
                var kept = _selection.ToList();
                SetFrame((int)((_frame + (long)_rolled) % frames));
                // An object that comes and goes stays selected.
                _selection.Clear();
                _selection.AddRange(kept);
                _rolled %= 1;
                _follow = true;
            }
        }
        TimelineBar(frames);
        if (ImGui.BeginChild("##ui_frames", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar)) DrawFrames(frames);
        ImGui.EndChild();
    }

    private void TimelineBar(int frames)
    {
        if (ImGuiPlus.IconButton(Icons.StepBackward, "tl_previous")) NextKey(-1);
        Tip("GUI_UiEditor_KeyPrevious");
        ImGui.SameLine();
        ImGui.BeginDisabled(frames < 2);
        if (ImGuiPlus.IconButton(_rolling ? Icons.Pause : Icons.Play, "tl_play")) _rolling = !_rolling;
        ImGui.EndDisabled();
        Tip("GUI_UiEditor_TimelinePlay");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.StepForward, "tl_next")) NextKey(1);
        Tip("GUI_UiEditor_KeyNext");
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{_frame + 1} / {frames}");
        ImGui.SameLine(0, 16);

        var span = Span;
        int at = span?.Keys.FindIndex(k => k.Frame == _frame) ?? -1;
        ImGui.BeginDisabled(span == null || at >= 0);
        if (ImGui.Button($"{Icons.Key} +##tl_key")) AddKey();
        ImGui.EndDisabled();
        TipKey("GUI_UiEditor_KeyAdd", "F6");
        ImGui.SameLine();
        ImGui.BeginDisabled(at < 1);
        if (ImGui.Button($"{Icons.Key} -##tl_unkey")) RemoveKey();
        ImGui.EndDisabled();
        TipKey("GUI_UiEditor_KeyRemove", "Shift+F6");
        ImGui.SameLine();
        // Edits rebuild the keyframes: these are looked up again.
        span = Span;
        var key = span?.KeyAt(_frame);
        bool leads = key != null && !ReferenceEquals(key, span!.Keys[^1]);
        ImGui.BeginDisabled(!leads);
        bool tween = leads && key!.Tween;
        var centre = Selected is { } o ? Centre(BoundsOf(o)) : null;
        if (ImGui.Checkbox(LM.Get("GUI_UiEditor_Tween"), ref tween)) EditKeys(t => t.SetTween(span!, key!, tween, key!.Ease, centre));
        ImGui.EndDisabled();
        Tip("GUI_UiEditor_TweenTip");
        ImGui.SameLine();
        ImGui.BeginDisabled(!tween);
        ImGui.SetNextItemWidth(110);
        int ease = tween ? (int)MathF.Round(key!.Ease * 100) : 0;
        if (ImGui.SliderInt("##tl_ease", ref ease, -100, 100, LM.Get("GUI_UiEditor_Ease")) && tween && Span is { } eased) EditKeys(t => t.SetTween(eased, eased.KeyAt(_frame), true, ease / 100f, centre));
        ImGui.EndDisabled();
        Tip("GUI_UiEditor_EaseTip");
        ImGui.SameLine(0, 16);

        if (ImGui.Button($"{Icons.Film} +##tl_insert")) InsertFrame();
        TipKey("GUI_UiEditor_FrameInsert", "F5");
        ImGui.SameLine();
        ImGui.BeginDisabled(frames < 2);
        if (ImGui.Button($"{Icons.Film} -##tl_remove")) RemoveFrame();
        ImGui.EndDisabled();
        TipKey("GUI_UiEditor_FrameRemove", "Shift+F5");
        ImGui.SameLine();
        if (_frameLabelOf != _frame) (_frameLabelOf, _frameLabel) = (_frame, Layers.Label(_frame) ?? "");
        ImGui.SetNextItemWidth(120);
        ImGui.InputTextWithHint("##tl_label", LM.Get("GUI_UiEditor_FrameLabel"), ref _frameLabel, 64);
        if (ImGui.IsItemDeactivatedAfterEdit()) EditFrames(t => t.SetLabel(_frame, _frameLabel));
        Tip("GUI_UiEditor_FrameLabelTip");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Code, "tl_script")) OpenFrameScript(_timeline, _frame);
        Tip("GUI_UiEditor_AddFrameScript");
    }

    private static void TipKey(string key, string shortcut)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip($"{LM.Get(key)} ({shortcut})");
    }

    private void DrawFrames(int frames)
    {
        const float names = 170f;
        var io = ImGui.GetIO();
        var dl = ImGui.GetWindowDrawList();
        var layers = Layers;
        float row = ImGui.GetTextLineHeight() + 5, head = row * 2;
        var rows = layers.Spans.GroupBy(s => s.Depth).OrderByDescending(g => g.Key).ToList();
        Vector2 window = ImGui.GetWindowPos(), size = ImGui.GetWindowSize();
        float right = window.X + size.X, bottom = window.Y + size.Y, width = size.X - names;

        if (_follow)
        {
            _follow = false;
            float x = _frame * _cell, scroll = ImGui.GetScrollX();
            if (x < scroll || x + _cell * 2 > scroll + width) ImGui.SetScrollX(Math.Max(0, x - width * 0.2f));
        }
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##tl_area", new Vector2(names + frames * _cell + 40, head + rows.Count * row + 4), ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        bool hovered = ImGui.IsItemHovered();
        var mouse = io.MousePos;
        float left = origin.X + names;
        float X(int frame) => left + frame * _cell;
        float Y(int r) => origin.Y + head + r * row;
        int under = Math.Clamp((int)MathF.Floor((mouse.X - left) / _cell), 0, frames - 1);
        bool onNames = mouse.X < window.X + names, onHead = mouse.Y < window.Y + head;
        int line = (int)MathF.Floor((mouse.Y - origin.Y - head) / row);
        int depth = !onHead && line >= 0 && line < rows.Count ? rows[line].Key : -1;

        if (hovered && io.KeyCtrl && io.MouseWheel != 0)
        {
            float cell = Math.Clamp(_cell * (io.MouseWheel > 0 ? 1.2f : 1 / 1.2f), 2f, 40f);
            float at = (mouse.X - left) / _cell;
            ImGui.SetScrollX(Math.Max(0, at * cell - (mouse.X - window.X - names)));
            _cell = cell;
        }

        // Mouse
        var span = depth >= 0 ? layers.At(depth, under) : null;
        var ending = depth >= 0 && !onNames ? layers.Spans.Find(s => s.Depth == depth && !s.EndTied && Math.Abs(X(s.End) - mouse.X) < Math.Min(4, _cell / 2)) : null;
        bool onKey = !onNames && span?.Keys.Any(k => k.Frame == under) == true;
        if (hovered && _keyTool == KeyTool.None && ending != null && !onKey) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
        bool leftClick = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left), rightClick = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right);
        if (leftClick || rightClick)
        {
            ImGui.SetWindowFocus();
            _rolling = false;
            _keyTool = KeyTool.None;
            if (onNames) { if (depth >= 0) SelectRow(depth, io.KeyShift); }
            else if (onHead || depth < 0) { SetFrame(under); _keyTool = leftClick ? KeyTool.Scrub : KeyTool.None; }
            else if (leftClick && ending != null && !onKey) (_keyTool, _keyDepth, _keyFrom, _keyTo) = (KeyTool.End, depth, ending.End, ending.End);
            else
            {
                SetFrame(under);
                if (span != null) { if (!_selection.Contains(depth) || io.KeyShift) Select(depth, io.KeyShift); _revealTree = true; }
                if (leftClick) (_keyTool, _keyDepth, _keyFrom, _keyTo) = (onKey ? KeyTool.Key : KeyTool.Scrub, depth, under, under);
            }
            if (rightClick && !onNames) ImGui.OpenPopup("##tl_menu");
        }
        if (_keyTool != KeyTool.None)
        {
            if (_keyTool == KeyTool.Scrub) { if (under != _frame) SetFrame(under); }
            else if (_keyTool == KeyTool.Key && layers.At(_keyDepth, _keyFrom) is { } held)
            {
                var (from, to) = layers.Room(held, _keyFrom);
                _keyTo = Math.Clamp(under, from, to);
            }
            else if (_keyTool == KeyTool.End && layers.At(_keyDepth, _keyFrom - 1) is { } stretched)
            {
                var (from, to) = layers.EndRoom(stretched);
                _keyTo = Math.Clamp((int)MathF.Round((mouse.X - left) / _cell), from, to);
            }
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                var (tool, from, to, on) = (_keyTool, _keyFrom, _keyTo, _keyDepth);
                _keyTool = KeyTool.None;
                if (tool == KeyTool.Key && to != from && layers.At(on, from) is { } moved) { EditKeys(t => t.MoveKey(moved, from, to)); SetFrame(to); }
                else if (tool == KeyTool.End && to != from && layers.At(on, from - 1) is { } ended) { EditKeys(t => t.SetEnd(ended, to)); SetFrame(_frame); }
                layers = Layers;
                rows = layers.Spans.GroupBy(s => s.Depth).OrderByDescending(g => g.Key).ToList();
            }
        }

        // Picture
        uint text = ImGui.GetColorU32(ImGuiCol.Text), dim = ImGui.GetColorU32(ImGuiCol.TextDisabled), accent = ImGui.GetColorU32(Accent);
        uint bar = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.09f)), tweened = ImGui.GetColorU32(Accent with { W = 0.28f }), grid = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.05f));
        int first = Math.Max(0, (int)((window.X + names - left) / _cell)), last = Math.Min(frames, (int)((right - left) / _cell) + 1);
        int step = _cell * 5 >= 32 ? 5 : _cell * 10 >= 32 ? 10 : _cell * 20 >= 32 ? 20 : 50;

        dl.PushClipRect(new Vector2(window.X + names, window.Y + head), new Vector2(right, bottom), true);
        for (int f = first - first % step; f < last; f += step) dl.AddRectFilled(new(X(f), window.Y + head), new(X(f) + _cell, bottom), grid);
        for (int r = 0; r < rows.Count; r++)
        {
            float y = Y(r), mid = y + row / 2;
            if (y > bottom || y + row < window.Y + head) continue;
            bool selected = _selection.Contains(rows[r].Key);
            if (selected) dl.AddRectFilled(new(window.X + names, y), new(right, y + row), ImGui.GetColorU32(Accent with { W = 0.08f }));
            foreach (var s in rows[r])
            {
                bool stretching = _keyTool == KeyTool.End && _keyDepth == s.Depth && _keyFrom == s.End;
                float end = X(stretching ? _keyTo : s.End);
                if (end < window.X + names || X(s.Start) > right) continue;
                dl.AddRectFilled(new(X(s.Start), y + 1), new(end - 1, y + row - 1), bar, 2);
                for (int k = 0; k + 1 < s.Keys.Count; k++)
                {
                    if (!s.Keys[k].Tween) continue;
                    float a = X(s.Keys[k].Frame), b = X(s.Keys[k + 1].Frame);
                    dl.AddRectFilled(new(a, y + 1), new(b, y + row - 1), tweened);
                    dl.AddLine(new(a + _cell / 2, mid), new(b + _cell / 2, mid), ImGui.GetColorU32(Accent with { W = 0.7f }));
                }
                float half = Math.Clamp(_cell * 0.45f, 2f, 5f);
                foreach (var k in s.Keys)
                {
                    bool dragged = _keyTool == KeyTool.Key && _keyDepth == s.Depth && _keyFrom == k.Frame;
                    float x = X(dragged ? _keyTo : k.Frame) + _cell / 2;
                    if (x < window.X + names - half || x > right + half) continue;
                    dl.AddQuadFilled(new(x - half, mid), new(x, mid - half - 1), new(x + half, mid), new(x, mid + half + 1), selected && k.Frame == _frame || dragged ? accent : text);
                }
            }
        }
        dl.PopClipRect();

        // Frame numbers, labels and scripts stay on top, names on the left.
        uint back = ImGui.GetColorU32(new Vector4(0.1f, 0.1f, 0.13f, 1));
        dl.AddRectFilled(window, new Vector2(right, window.Y + head), back);
        dl.PushClipRect(new Vector2(window.X + names, window.Y), new Vector2(right, bottom), true);
        for (int f = first - first % step; f < last; f += step)
        {
            dl.AddLine(new(X(f), window.Y + row - 5), new(X(f), window.Y + row), dim);
            dl.AddText(new Vector2(X(f) + 2, window.Y + 1), dim, $"{f + 1}");
        }
        foreach (var script in _scripts) if (script.Symbol == _timeline && !script.Class && script.Frame >= first && script.Frame < last) dl.AddCircleFilled(new(X(script.Frame) + _cell / 2, window.Y + row + 3), 2.5f, ImGui.GetColorU32(Guide));
        foreach (var (f, label) in SwfLibrary.Labels(layers.Tags))
        {
            dl.AddLine(new(X(f), window.Y + row), new(X(f), window.Y + head), accent);
            dl.AddText(new Vector2(X(f) + 3, window.Y + row + 3), text, label);
        }
        float play = X(_frame);
        dl.AddRectFilled(new(play, window.Y), new(play + Math.Max(2, _cell), window.Y + row), ImGui.GetColorU32(Accent with { W = 0.45f }));
        dl.AddLine(new(play + _cell / 2, window.Y + row), new(play + _cell / 2, bottom), accent);
        dl.PopClipRect();

        dl.AddRectFilled(new Vector2(window.X, window.Y + head), new Vector2(window.X + names - 2, bottom), back);
        dl.PushClipRect(new Vector2(window.X, window.Y + head), new Vector2(window.X + names - 4, bottom), true);
        for (int r = 0; r < rows.Count; r++)
        {
            float y = Y(r);
            if (y > bottom || y + row < window.Y + head) continue;
            if (_selection.Contains(rows[r].Key)) dl.AddRectFilled(new(window.X, y), new(window.X + names, y + row), ImGui.GetColorU32(Accent with { W = 0.25f }));
            var shown = rows[r].FirstOrDefault(s => s.Start <= _frame && _frame < s.End);
            var named = shown ?? rows[r].First();
            string name = named.Name ?? _library!.Describe(named.CharacterId);
            dl.AddText(new Vector2(window.X + 4, y + 2), shown != null ? text : dim, name);
            if (hovered && onNames && depth == rows[r].Key && ImGui.CalcTextSize(name).X > names - 10) ImGui.SetTooltip(name);
        }
        dl.PopClipRect();

        if (!ImGui.BeginPopup("##tl_menu")) return;
        var one = Span;
        int here = one?.Keys.FindIndex(k => k.Frame == _frame) ?? -1;
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_KeyAdd"), "F6", false, one != null && here < 0)) AddKey();
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_KeyRemove"), "Shift+F6", false, here > 0)) RemoveKey();
        ImGui.Separator();
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_FrameInsert"), "F5")) InsertFrame();
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_FrameRemove"), "Shift+F5", false, frames > 1)) RemoveFrame();
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_AddFrameScript"))) OpenFrameScript(_timeline, _frame);
        ImGui.EndPopup();
    }

    /// <summary>Selects a depth, going to where it has an object when it has none on this frame.</summary>
    private void SelectRow(int depth, bool add)
    {
        if (Layers.At(depth, _frame) == null && Layers.Spans.Where(s => s.Depth == depth).MinBy(s => Math.Abs(s.Start - _frame)) is { } nearest) SetFrame(nearest.Start);
        Select(depth, add);
        _revealTree = true;
    }
}

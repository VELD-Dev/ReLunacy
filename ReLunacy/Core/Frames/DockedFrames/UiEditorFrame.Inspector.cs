using System.Numerics;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>The right side: what is selected, or the movie's own settings.</summary>
public sealed partial class UiEditorFrame
{
    private void DrawInspector()
    {
        ImGui.PushItemWidth(Math.Max(90, ImGui.GetContentRegionAvail().X * 0.6f));
        if (_live is { Removed: false } node) DrawLive(node);
        else if (!_preview && _selection.Count > 0) DrawPlaced();
        else if (_picked != null && OverSymbols().Find(a => a.Name == _picked) is { } picked) DrawPicked(picked);
        else if (_selectedSymbol >= 0 && _library!.Characters.ContainsKey(_selectedSymbol)) DrawSymbol(_selectedSymbol);
        else if (!_preview && _timeline != 0) DrawSymbol(_timeline);
        else DrawMovie();
        ImGui.PopItemWidth();
    }

    private void DrawMovie()
    {
        ImGui.SeparatorText(_movieName);
        ImGui.TextDisabled(LM.Get("GUI_UiEditor_Counts", _library!.Characters.Count, _library.Exports.Count));
        var movie = _movie!;
        int[] size = [movie.Stage.Width / 20, movie.Stage.Height / 20];
        if (ImGui.InputInt(LM.Get("GUI_UiEditor_Width"), ref size[0]) | ImGui.InputInt(LM.Get("GUI_UiEditor_Height"), ref size[1]))
        {
            Before(LM.Get("GUI_UiEditor_UndoValue"));
            movie.Stage = new SwfRect(movie.Stage.XMin, movie.Stage.XMin + Math.Clamp(size[0], 1, 8192) * 20, movie.Stage.YMin, movie.Stage.YMin + Math.Clamp(size[1], 1, 8192) * 20);
            Changed();
        }
        float fps = movie.Fps;
        if (ImGui.DragFloat(LM.Get("GUI_UiEditor_Fps"), ref fps, 0.5f, 1, 120, "%.0f"))
        {
            Before(LM.Get("GUI_UiEditor_UndoValue"));
            movie.FrameRate = (ushort)(Math.Clamp(fps, 1, 120) * 256);
            Changed();
        }
        if (_movieRef == null) ScreenField();
        ScriptsOf(0);
        ImGui.Spacing();
        ImGui.TextDisabled(LM.Get("GUI_UiEditor_NoSelection"));
    }

    /// <summary>The scripts a symbol has, each opening where it is.</summary>
    private void ScriptsOf(int symbol)
    {
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_Scripts"));
        bool any = false;
        foreach (var s in _scripts)
        {
            if (s.Symbol != symbol) continue;
            any = true;
            if (ImGui.Selectable($"{Icons.Code}  {s.Title}##own{s.Key}", _open?.Key == s.Key)) OpenScript(s);
        }
        // A symbol's class is often under a name of its own: the script that registers it says so.
        if (!any) ImGui.TextDisabled(LM.Get("GUI_UiEditor_NoScript"));
        if (symbol != 0 && _library!.Exports.TryGetValue(symbol, out var name) && ImGui.SmallButton(LM.Get("GUI_UiEditor_FindInScripts"))) FindInScripts(name);
    }

    // ---- Transform ------------------------------------------------------------------------------------------------------

    /// <summary>Position, scale and turn of a matrix. Null when nothing changed.</summary>
    private static Matrix3x2? EditMatrix(Matrix3x2 m)
    {
        var position = new Vector2(m.M31, m.M32) / 20f;
        float sx = new Vector2(m.M11, m.M12).Length(), sy = new Vector2(m.M21, m.M22).Length() * (m.GetDeterminant() < 0 ? -1 : 1), turn = MathF.Atan2(m.M12, m.M11);
        // How far the y axis leans from square, kept as it is.
        float lean = sy == 0 ? 0 : MathF.Atan2(m.M22 * MathF.Sign(sy), m.M21 * MathF.Sign(sy)) - turn - MathF.PI / 2;
        var scale = new Vector2(sx, sy) * 100f;
        float degrees = turn * 180f / MathF.PI;
        bool moved = ImGui.DragFloat2(LM.Get("GUI_UiEditor_Position"), ref position, 1f, float.MinValue, float.MaxValue, "%.1f");
        bool shaped = ImGui.DragFloat2(LM.Get("GUI_UiEditor_Scale"), ref scale, 0.5f, float.MinValue, float.MaxValue, "%.1f");
        shaped |= ImGui.DragFloat(LM.Get("GUI_UiEditor_Rotation"), ref degrees, 0.5f, float.MinValue, float.MaxValue, "%.1f");
        if (!moved && !shaped) return null;
        if (shaped)
        {
            if (scale.X == 0) scale.X = 0.1f;
            if (scale.Y == 0) scale.Y = 0.1f;
            float r = degrees * MathF.PI / 180f, y = r + MathF.PI / 2 + lean;
            m.M11 = MathF.Cos(r) * scale.X / 100f;
            m.M12 = MathF.Sin(r) * scale.X / 100f;
            m.M21 = MathF.Cos(y) * scale.Y / 100f;
            m.M22 = MathF.Sin(y) * scale.Y / 100f;
        }
        if (moved) { m.M31 = position.X * 20; m.M32 = position.Y * 20; }
        return m;
    }

    // ---- Preview's objects --------------------------------------------------------------------------------------------------

    private (DisplayNode Node, bool Alike, As2Placement.Place? Place)? _place;

    /// <summary>The script line that put an object where it is, and whether its neighbours follow.</summary>
    private void DrawPlace(DisplayNode node)
    {
        if (_place is not { } known || !ReferenceEquals(known.Node, node) || known.Alike != _alike)
        {
            if (Restarting) { ImGui.TextDisabled(LM.Get("GUI_UiEditor_PlacedByScript")); return; }
            _place = known = (node, _alike, As2Placement.Find(_player!, node, !_alike));
        }
        ImGui.TextDisabled(LM.Get("GUI_UiEditor_PlacedByScript"));
        Tip("GUI_UiEditor_PlacedByScriptTip");
        if (known.Place is not { } place || _scripts.Find(x => ReferenceEquals(x.Tag, place.Script)) is not { } script) return;
        if (ImGui.SmallButton(ImGuiPlus.Label(Icons.Code, LM.Get("GUI_UiEditor_PlaceLine", script.Title, WrittenLine(script, place.Line))))) { _pcode = false; OpenScript(script, WrittenLine(script, place.Line)); }
        if (place.Others == 0) return;
        ImGui.BeginDisabled(!place.CanSingle);
        bool alike = _alike || !place.CanSingle;
        if (ImGui.Checkbox(LM.Get("GUI_UiEditor_Alike", place.Others), ref alike)) _alike = alike;
        ImGui.EndDisabled();
        Tip("GUI_UiEditor_AlikeTip");
    }

    private (DisplayNode Node, As2Placement.Opening? Opening)? _opening;
    private Entrance? _entrance;
    /// <summary>Played once the changed movie runs.</summary>
    private (string Path, Entrance Entrance)? _playDue;

    private static readonly (string Key, int X, int Y)[] Ways =
        [("GUI_UiEditor_FromPlace", 0, 0), ("GUI_UiEditor_FromLeft", -1, 0), ("GUI_UiEditor_FromRight", 1, 0), ("GUI_UiEditor_FromTop", 0, -1), ("GUI_UiEditor_FromBottom", 0, 1)];

    /// <summary>How an object a script makes comes in.</summary>
    private void DrawEntrance(DisplayNode node)
    {
        if (_opening is not { } known || !ReferenceEquals(known.Node, node))
        {
            if (Restarting) return;
            _opening = known = (node, As2Placement.FindEntrance(_player!, node));
            _entrance = known.Opening?.Entrance;
        }
        if (known.Opening is not { } opening) return;
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_Entrance"));
        if (opening.Animated)
        {
            ImGui.TextDisabled(LM.Get("GUI_UiEditor_EntranceScripted"));
            if (_scripts.Find(x => ReferenceEquals(x.Tag, opening.Script)) is { } script && ImGui.SmallButton(ImGuiPlus.Label(Icons.Code, $"{LM.Get("GUI_UiEditor_PlaceLine", script.Title, WrittenLine(script, opening.Line))}##entrance"))) { _pcode = false; OpenScript(script, WrittenLine(script, opening.Line)); }
            return;
        }
        var e = _entrance;
        int way = e == null ? -1 : Array.FindIndex(Ways, w => w.X == Math.Sign(e.X) && w.Y == Math.Sign(e.Y));
        bool done = false;
        if (ImGui.BeginCombo(LM.Get("GUI_UiEditor_EntranceFrom"), way >= 0 ? LM.Get(Ways[way].Key) : LM.Get(e == null ? "GUI_UiEditor_EntranceNone" : "GUI_UiEditor_EntranceOther")))
        {
            if (ImGui.Selectable(LM.Get("GUI_UiEditor_EntranceNone"), e == null)) (_entrance, done) = (null, true);
            for (int i = 0; i < Ways.Length; i++)
            {
                if (!ImGui.Selectable(LM.Get(Ways[i].Key), i == way)) continue;
                double far = e == null || e is { X: 0, Y: 0 } ? 200 : Math.Max(Math.Abs(e.X), Math.Abs(e.Y));
                (_entrance, done) = (new Entrance(Ways[i].X * far, Ways[i].Y * far, e?.Fade != false || Ways[i] is { X: 0, Y: 0 }, e?.Seconds ?? 0.4), true);
            }
            ImGui.EndCombo();
        }
        if (_entrance is { } now)
        {
            if (now.X != 0 || now.Y != 0)
            {
                float far = (float)Math.Max(Math.Abs(now.X), Math.Abs(now.Y));
                if (ImGui.DragFloat(LM.Get("GUI_UiEditor_EntranceDistance"), ref far, 2, 1, 2000, "%.0f")) _entrance = now = now with { X = Math.Sign(now.X) * Math.Round(Math.Max(1, far)), Y = Math.Sign(now.Y) * Math.Round(Math.Max(1, far)) };
                done |= ImGui.IsItemDeactivatedAfterEdit();
                bool fade = now.Fade;
                if (ImGui.Checkbox(LM.Get("GUI_UiEditor_EntranceFade"), ref fade)) (_entrance, done) = (now = now with { Fade = fade }, true);
            }
            float seconds = (float)now.Seconds;
            if (ImGui.DragFloat(LM.Get("GUI_UiEditor_EntranceSeconds"), ref seconds, 0.01f, 0.05f, 10, "%.2f")) _entrance = now = now with { Seconds = Math.Round(Math.Clamp(seconds, 0.05, 10), 2) };
            done |= ImGui.IsItemDeactivatedAfterEdit();
            if (ImGui.Button(ImGuiPlus.Label(Icons.Play, LM.Get("GUI_UiEditor_EntrancePlay")))) { _player!.Play(node, now); _playing = true; }
        }
        if (opening.Others > 0) ImGui.TextDisabled(LM.Get("GUI_UiEditor_EntranceAlike", opening.Others));
        if (done && _entrance != opening.Entrance) SetEntrance(node, opening);
    }

    private void SetEntrance(DisplayNode node, As2Placement.Opening opening)
    {
        var wanted = _entrance;
        _opening = null;
        if (_scripts.Find(x => ReferenceEquals(x.Tag, opening.Script) && (_drafts.ContainsKey(DraftKey(x, true)) || _drafts.ContainsKey(DraftKey(x, false)))) is { } draft) { _status = LM.Get("GUI_UiEditor_DraftFirst", draft.Title); return; }
        (SwfTag Script, byte[] Body)? change;
        try { change = As2Placement.SetEntrance(_player!, node, wanted); }
        catch (Exception e) when (e is As2Compiler.CompileException or As2.AssembleException or InvalidOperationException or ArgumentException or FormatException or OverflowException) { _status = e.Message; return; }
        if (change is not { } edit) { _status = LM.Get("GUI_UiEditor_NoLine"); return; }
        Before(LM.Get("GUI_UiEditor_UndoEntrance"));
        edit.Script.Body = edit.Body;
        _status = null;
        ListScripts(false);
        Changed();
        _playDue = wanted == null ? null : (node.Path, wanted);
        Reload();
    }

    private void DrawLive(DisplayNode node)
    {
        ImGui.SeparatorText(node.Name.Length > 0 ? node.Name : node is CharacterNode c ? c.Library.Describe(c.CharacterId) : "_root");
        ImGui.TextDisabled(node.Path);
        if (node.Parent != null)
        {
            // Whether an edit here stays.
            bool scripted = As2Placement.IsScripted(node);
            bool ours = _player!.Places(node);
            if (!ours) ImGui.TextDisabled(LM.Get("GUI_UiEditor_PartOf", _overRef?.Name ?? ""));
            else if (!scripted) { ImGui.TextDisabled(LM.Get("GUI_UiEditor_PlacedByMovie")); Tip("GUI_UiEditor_PlacedByMovieTip"); }
            else DrawPlace(node);
            ImGui.BeginDisabled(Restarting || !ours);
            if (EditMatrix(node.Matrix) is { } m) { BeforeTool(LM.Get("GUI_UiEditor_UndoValue")); Apply(m); }
            float alpha = node.Color.MulA / 2.56f;
            if (ImGui.SliderFloat(LM.Get("GUI_UiEditor_Alpha"), ref alpha, 0, 100, "%.0f%%"))
            {
                BeforeTool(LM.Get("GUI_UiEditor_UndoValue"));
                bool later = Defer(node);
                node.Color = node.Color with { MulA = (int)(alpha * 2.56f) };
                if (!later && node.Source is { } tag)
                {
                    var p = SwfPlace.Parse(tag);
                    p.ColorTransform = node.Color;
                    p.WriteInto(tag);
                    _dirty = true;
                }
                _redraw = true;
            }
            ImGui.Checkbox(LM.Get("GUI_UiEditor_Visible"), ref node.Visible);
            Tip("GUI_UiEditor_LiveTextTip");
            if (ImGui.IsItemEdited()) _redraw = true;
            if (ours && scripted) DrawEntrance(node);
            ImGui.EndDisabled();
        }
        if (node is TextField text)
        {
            string value = text.Text;
            if (ImGui.InputTextMultiline("##live_text", ref value, 4096, new Vector2(-1, 60))) { text.Text = value; _redraw = true; }
            ImGui.TextDisabled(LM.Get("GUI_UiEditor_LiveTextTip"));
        }
        if (node is MovieClip { MissingImage: { } missing }) ImGui.TextWrapped(LM.Get("GUI_UiEditor_MissingImage", missing));
        if (node.Name.Length > 0 && ImGui.Button(ImGuiPlus.Label(Icons.Search, LM.Get("GUI_UiEditor_FindInScripts")))) FindInScripts(node.Name);
        if (OwnSymbol(node) is { } symbol)
        {
            if (ImGui.Button(ImGuiPlus.Label(Icons.Pen, LM.Get("GUI_UiEditor_EditSymbol")))) { Enter(node); return; }
            ScriptsOf(symbol);
        }
        if (!ImGui.CollapsingHeader(LM.Get("GUI_UiEditor_Variables"))) return;
        if (!ImGui.BeginTable("##live_vars", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable)) return;
        foreach (var (name, slot) in node.Slots.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Take(300).ToList())
        {
            if (slot.Hidden || slot.Value is AsFunction) continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(slot.Value switch
            {
                null => "null", string s => $"\"{Short(s)}\"", AsArray a => $"[{a.Items.Count}]", AsObject o => o.Describe(_player!.Vm), _ => Convert.ToString(slot.Value, System.Globalization.CultureInfo.InvariantCulture),
            });
        }
        ImGui.EndTable();
    }

    // ---- Placed objects ---------------------------------------------------------------------------------------------------------

    private void DrawPlaced()
    {
        if (_selection.Count > 1) ImGui.SeparatorText(LM.Get("GUI_UiEditor_Selected", _selection.Count));
        else if (Selected is { } o) DrawInstance(o);
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_Align"));
        (string Key, int? X, int? Y)[] ways =
        [
            ("GUI_UiEditor_AlignLeft", -1, null), ("GUI_UiEditor_AlignCentre", 0, null), ("GUI_UiEditor_AlignRight", 1, null),
            ("GUI_UiEditor_AlignTop", null, -1), ("GUI_UiEditor_AlignMiddle", null, 0), ("GUI_UiEditor_AlignBottom", null, 1),
        ];
        float width = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X * 2) / 3;
        for (int i = 0; i < ways.Length; i++)
        {
            if (i % 3 != 0) ImGui.SameLine();
            if (ImGui.Button(LM.Get(ways[i].Key), new Vector2(width, 0))) Align(ways[i].X, ways[i].Y);
        }
        if (_selection.Count == 1 && Selected is { } one) DrawDefinition(one.CharacterId);
    }

    private void DrawInstance(SwfDisplayObject o)
    {
        ImGui.SeparatorText(o.Name ?? _library!.Describe(o.CharacterId));
        ImGui.TextDisabled($"{_library!.Describe(o.CharacterId)}, {LM.Get("GUI_UiEditor_Depth", o.Depth)}");
        if (o.Source == null) return;
        string name = o.Name ?? "";
        if (ImGui.InputText(LM.Get("GUI_UiEditor_InstanceName"), ref name, 128, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            Before(LM.Get("GUI_UiEditor_UndoValue"));
            var placement = Layers.At(o.Depth, _frame)?.Placement ?? o.Source;
            var place = SwfPlace.Parse(placement);
            place.Name = name.Length > 0 ? name : null;
            place.WriteInto(placement);
            Changed();
        }
        Tip("GUI_UiEditor_InstanceNameTip");
        if (EditMatrix(o.Matrix.ToMatrix3x2()) is { } m)
        {
            Before(LM.Get("GUI_UiEditor_UndoValue"));
            SetMatrix(o, SwfMatrix.FromMatrix3x2(m));
            return;
        }
        var cx = o.ColorTransform;
        float alpha = cx.MulA / 2.56f;
        var tint = new Vector3(cx.MulR, cx.MulG, cx.MulB) / 256f;
        bool changed = ImGui.SliderFloat(LM.Get("GUI_UiEditor_Alpha"), ref alpha, 0, 100, "%.0f%%");
        changed |= ImGui.ColorEdit3(LM.Get("GUI_UiEditor_Tint"), ref tint);
        if (!changed) return;
        Before(LM.Get("GUI_UiEditor_UndoValue"));
        SetPose(o, p => p with { Color = cx with { MulA = (int)(alpha * 2.56f), MulR = (int)(tint.X * 256), MulG = (int)(tint.Y * 256), MulB = (int)(tint.Z * 256) } });
    }

    // ---- Symbols -------------------------------------------------------------------------------------------------------------------

    private void DrawSymbol(int id)
    {
        ImGui.SeparatorText(_library!.Describe(id));
        if (ImGui.Button(ImGuiPlus.Label(Icons.Plus, LM.Get("GUI_UiEditor_PlaceSymbol")))) { Before(LM.Get("GUI_UiEditor_UndoAdd")); Place(id); return; }
        DrawDefinition(id);
        if (OwnSymbols.Find(a => a.Id == id) is not { } own) return;
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_AttachOwn"));
        DrawAttach(own, _library, false);
    }

    /// <summary>What every instance of a symbol shares.</summary>
    private void DrawDefinition(int id)
    {
        if (!_library!.Characters.TryGetValue(id, out var tag)) return;
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_Symbol"));
        string export = _library.Exports.GetValueOrDefault(id) ?? "";
        if (ImGui.InputText(LM.Get("GUI_UiEditor_Linkage"), ref export, 128, ImGuiInputTextFlags.EnterReturnsTrue) && (export.Length == 0 || _library.ByExport(export) is null))
        {
            Before(LM.Get("GUI_UiEditor_UndoValue"));
            SwfEdit.SetExport(_movie!, id, export);
            Restructured();
            return;
        }
        Tip("GUI_UiEditor_LinkageTip");
        if (tag.Kind == SwfTagCode.DefineEditText) DrawEditText(tag);
        else if (tag.Kind == SwfTagCode.DefineSprite)
        {
            if (id != _timeline || _preview) if (ImGui.Button(ImGuiPlus.Label(Icons.Pen, LM.Get("GUI_UiEditor_EditSymbol")))) { SetTimeline(id); return; }
            ScriptsOf(id);
        }
        else if (SwfEdit.SolidRectangle(tag) is { } rectangle) DrawRectangle(id, tag, rectangle.Width, rectangle.Height, rectangle.Colour);
    }

    private void DrawRectangle(int id, SwfTag tag, int width, int height, SwfColor fill)
    {
        var colour = fill.ToVector();
        var size = new Vector2(width, height) / 20f;
        bool changed = ImGui.DragFloat2(LM.Get("GUI_UiEditor_Size"), ref size, 1, 1, 4096, "%.0f");
        changed |= ImGui.ColorEdit4(LM.Get("GUI_UiEditor_Colour"), ref colour);
        if (!changed) return;
        Before(LM.Get("GUI_UiEditor_UndoValue"));
        tag.Body = SwfEdit.Rectangle(id, (int)(Math.Max(1, size.X) * 20), (int)(Math.Max(1, size.Y) * 20), SwfColor.FromVector(colour)).Body;
        _library!.InvalidateShape(id);
        _changed.Add(id);
        Changed();
    }

    private void DrawEditText(SwfTag tag)
    {
        var e = SwfEditText.Parse(tag.Body);
        bool edited = false;
        string text = e.InitialText ?? "";
        if (ImGui.InputTextMultiline(LM.Get("GUI_UiEditor_Text"), ref text, 4096, new Vector2(0, 60))) { e.InitialText = text.Length > 0 ? text : null; edited = true; }
        string variable = e.VariableName;
        if (ImGui.InputText(LM.Get("GUI_UiEditor_Variable"), ref variable, 128)) { e.VariableName = variable; edited = true; }
        Tip("GUI_UiEditor_VariableTip");
        var size = new Vector2(e.Bounds.Width, e.Bounds.Height) / 20f;
        if (ImGui.DragFloat2(LM.Get("GUI_UiEditor_Size"), ref size, 1, 1, 4096, "%.0f"))
        {
            e.Bounds = e.Bounds with { XMax = e.Bounds.XMin + (int)(Math.Max(1, size.X) * 20), YMax = e.Bounds.YMin + (int)(Math.Max(1, size.Y) * 20) };
            edited = true;
        }
        var colour = (e.Color ?? new SwfColor(255, 255, 255, 255)).ToVector();
        if (ImGui.ColorEdit4(LM.Get("GUI_UiEditor_Colour"), ref colour)) { e.Color = SwfColor.FromVector(colour); edited = true; }
        if (e.FontId != null || e.FontClass != null)
        {
            float height = e.FontHeight / 20f;
            if (ImGui.DragFloat(LM.Get("GUI_UiEditor_FontSize"), ref height, 0.25f, 1f, 200f, "%.1f")) { e.FontHeight = (int)(Math.Clamp(height, 1, 200) * 20); edited = true; }
        }
        // Flash's order: left, right, centre, justify.
        string[] aligns = [LM.Get("GUI_UiEditor_AlignLeft"), LM.Get("GUI_UiEditor_AlignRight"), LM.Get("GUI_UiEditor_AlignCentre"), LM.Get("GUI_UiEditor_Justify")];
        int align = Math.Clamp(e.Align, 0, 3);
        if (ImGui.Combo(LM.Get("GUI_UiEditor_TextAlign"), ref align, aligns, aligns.Length)) { e.Align = align; e.HasLayout = true; edited = true; }
        bool lines = e.Multiline, wrap = e.WordWrap, html = e.Html;
        if (ImGui.Checkbox(LM.Get("GUI_UiEditor_Multiline"), ref lines)) { e.Multiline = lines; edited = true; }
        ImGui.SameLine();
        if (ImGui.Checkbox(LM.Get("GUI_UiEditor_WordWrap"), ref wrap)) { e.WordWrap = wrap; edited = true; }
        ImGui.SameLine();
        if (ImGui.Checkbox("HTML", ref html)) { e.Html = html; edited = true; }
        if (!edited) return;
        Before(LM.Get("GUI_UiEditor_UndoValue"));
        tag.Body = e.Write();
        _changed.Add(e.Id);
        Changed();
    }
}

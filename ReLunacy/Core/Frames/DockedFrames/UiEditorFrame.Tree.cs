using System.Numerics;
using ReLunacy.Core.Frames.Modals;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>The left side: the tree of what is on the stage, the movie's symbols, its scripts; and the Add menu.</summary>
public sealed partial class UiEditorFrame
{
    private bool _revealTree;
    private string _filter = "";
    private bool _exportedOnly = true;
    private int _selectedSymbol = -1;
    private string _controlName = "MyControl";
    private bool _controlShown = true;

    private void DrawLeft()
    {
        if (!ImGui.BeginTabBar("##ui_left_tabs")) return;
        if (ImGui.BeginTabItem(LM.Get("GUI_UiEditor_Tree")))
        {
            if (ImGui.BeginChild("##ui_tree")) DrawTree();
            ImGui.EndChild();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem(LM.Get("GUI_UiEditor_Symbols"))) { DrawSymbols(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem(LM.Get("GUI_UiEditor_Scripts"), _showScripts ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            _showScripts = false;
            DrawScripts();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    // ---- Tree ------------------------------------------------------------------------------------------------------

    private void DrawTree()
    {
        if (_preview)
        {
            if (_player == null) return;
            if (_player.IsOver)
            {
                DrawAdded();
                ImGui.SeparatorText(_overRef?.Name ?? "");
            }
            bool open = ImGui.TreeNodeEx($"{Icons.Home}  _root##live_root", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.OpenOnArrow | (ReferenceEquals(_live, _player.Root) ? ImGuiTreeNodeFlags.Selected : 0));
            if (ImGui.IsItemClicked()) _live = _player.Root;
            if (!open) return;
            foreach (var node in _player.Root.Children.Values.Reverse().ToList()) LiveNode(node);
            ImGui.TreePop();
        }
        else
        {
            // In front of the timeline's own.
            var attached = OnStage()?.Children.Values.Where(c => c.Source == null).Reverse().ToList() ?? [];
            foreach (var node in attached) LiveNode(node);
            foreach (var o in Objects.Values.Reverse().ToList()) PlacedNode(o, true, 0);
            if (_timeline == 0 && OnStage() != null && _player!.IsOver) DrawAdded(Objects.Count + attached.Count > 0);
            else if (Objects.Count == 0 && attached.Count == 0) ImGui.TextDisabled(LM.Get("GUI_UiEditor_EmptyFrame"));
        }
        _revealTree = false;
    }

    /// <summary>What a mod's movie shows: its own clip's objects in Preview, and what its scripts put among the game's.</summary>
    private void DrawAdded(bool others = false)
    {
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_AddedBy", _movieName));
        var added = _player!.Added();
        if (_preview) added.InsertRange(0, _player.Own.Children.Values.Reverse());
        foreach (var node in added) LiveNode(node);
        if (added.Count == 0 && !others) ImGui.TextWrapped(LM.Get(_preview ? "GUI_UiEditor_AddedNone" : "GUI_UiEditor_AddedNoneEdit"));
    }

    private bool Holds(DisplayNode node)
    {
        for (var n = _live?.Parent; n != null; n = n.Parent) if (ReferenceEquals(n, node)) return true;
        return false;
    }

    private void LiveNode(DisplayNode node)
    {
        var clip = node as MovieClip;
        string kind = node switch
        {
            TextField t => $"\"{Short(t.Text)}\"",
            CharacterNode c => c.Library.Describe(c.CharacterId),
            MovieClip { MissingImage: { } missing } => $"img://{missing}",
            MovieClip { CharacterId: > 0 } m => m.Library.Exports.GetValueOrDefault(m.CharacterId) ?? "",
            _ => "",
        };
        string name = node.Name.Length > 0 ? node.Name : kind;
        string label = kind.Length > 0 && kind != name ? $"{name}  -  {kind}" : name;
        bool leaf = clip == null || clip.Children.Count == 0;
        bool selected = ReferenceEquals(node, _live);
        if (_revealTree && Holds(node)) ImGui.SetNextItemOpen(true);
        bool dim = !node.Visible || node.Color.MulA <= 0;
        if (dim) ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
        ImGui.PushID(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node));
        bool open = ImGui.TreeNodeEx($"{Icon(node)}  {label}", ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAvailWidth
            | (leaf ? ImGuiTreeNodeFlags.Leaf : 0) | (selected ? ImGuiTreeNodeFlags.Selected : 0));
        if (dim) ImGui.PopStyleColor();
        if (selected && _revealTree) ImGui.SetScrollHereY();
        if (ImGui.IsItemClicked()) PickNode(node);
        if (ImGui.BeginPopupContextItem("##live_menu"))
        {
            PickNode(node);
            LiveMenu(node);
            ImGui.EndPopup();
        }
        if (open)
        {
            if (clip != null) foreach (var child in clip.Children.Values.Reverse().ToList()) LiveNode(child);
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    private void LiveMenu(DisplayNode node)
    {
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_EditSymbol"), "", false, OwnSymbol(node) != null)) Enter(node);
        if (ImGui.MenuItem(LM.Get("GUI_UiEditor_FindInScripts"), "", false, node.Name.Length > 0)) FindInScripts(node.Name);
        if (ImGui.MenuItem(LM.Get(node.Visible ? "GUI_UiEditor_Hide" : "GUI_UiEditor_Show"))) { node.Visible = !node.Visible; _redraw = true; }
    }

    private int? OwnSymbol(DisplayNode node) => node is MovieClip { CharacterId: > 0 } c && ReferenceEquals(c.Library, _player?.Edited) && _library!.Characters.ContainsKey(c.CharacterId) ? c.CharacterId : null;

    /// <summary>The timeline of the edited movie a clip runs, 0 for the movie's own; null for the game's.</summary>
    private int? SymbolOf(MovieClip clip) => ReferenceEquals(clip, _player?.Own) ? 0 : OwnSymbol(clip);

    private static string Icon(DisplayNode node) => node switch
    {
        TextField => Icons.Font, CharacterNode => Icons.Shapes, MovieClip { Image: not null } or MovieClip { MissingImage: not null } => Icons.Image, _ => Icons.LayerGroup,
    };

    private static string Icon(SwfTagCode? kind) => kind switch
    {
        SwfTagCode.DefineSprite => Icons.LayerGroup, SwfTagCode.DefineEditText or SwfTagCode.DefineText or SwfTagCode.DefineText2 => Icons.Font,
        SwfTagCode.GfxDefineExternalImage or SwfTagCode.GfxDefineExternalImage2 => Icons.Image, _ => Icons.Shapes,
    };

    private static string Short(string s)
    {
        s = s.Replace('\n', ' ');
        return s.Length > 32 ? s[..32] + "..." : s;
    }

    private void PlacedNode(SwfDisplayObject o, bool own, int level)
    {
        var tag = _library!.Characters.GetValueOrDefault(o.CharacterId);
        bool sprite = tag?.Kind == SwfTagCode.DefineSprite;
        string kind = _library.Exports.GetValueOrDefault(o.CharacterId) ?? (tag?.Kind == SwfTagCode.DefineEditText ? $"\"{Short(SwfEditText.Parse(tag.Body).PlainText)}\"" : _library.Describe(o.CharacterId));
        string label = o.Name != null ? $"{o.Name}  -  {kind}" : kind;
        bool selected = own && _selection.Contains(o.Depth);
        ImGui.PushID(o.Depth);
        if (own)
        {
            bool hidden = _hidden.Contains(o.Depth);
            if (ImGui.SmallButton(hidden ? Icons.EyeSlash : Icons.Eye)) { if (!_hidden.Remove(o.Depth)) _hidden.Add(o.Depth); _redraw = true; }
            ImGui.SameLine();
        }
        bool open = ImGui.TreeNodeEx($"{Icon(tag?.Kind)}  {label}##placed", ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth
            | (sprite && level < 12 ? 0 : ImGuiTreeNodeFlags.Leaf) | (selected ? ImGuiTreeNodeFlags.Selected : 0));
        if (selected && _revealTree) ImGui.SetScrollHereY();
        if (own && ImGui.IsItemClicked()) Select(o.Depth, ImGui.GetIO().KeyShift || ImGui.GetIO().KeyCtrl);
        if (sprite && ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) { if (own) EnterPlaced(o); else SetTimeline(o.CharacterId); }
        if (own && ImGui.BeginPopupContextItem("##placed_menu"))
        {
            if (!_selection.Contains(o.Depth)) Select(o.Depth, false);
            ObjectMenu();
            ImGui.EndPopup();
        }
        if (open)
        {
            if (sprite && level < 12) foreach (var child in SwfLibrary.DisplayList(_library.Timeline(o.CharacterId), 0).Values.Reverse().ToList()) PlacedNode(child, false, level + 1);
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    // ---- Symbols -----------------------------------------------------------------------------------------------------

    private void DrawSymbols()
    {
        var lib = _library!;
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##ui_filter", LM.Get("GUI_UiEditor_Filter"), ref _filter, 128);
        if (!ImGui.BeginChild("##ui_symbols")) { ImGui.EndChild(); return; }
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_SymbolsOf", _movieName));
        ImGui.Checkbox(LM.Get("GUI_UiEditor_ExportedOnly"), ref _exportedOnly);
        Tip("GUI_UiEditor_ExportedOnlyTip");
        if (ImGui.Selectable($"{Icons.Home}  _root", !_preview && _timeline == 0)) SetTimeline(0);
        foreach (var (id, tag) in lib.Characters.OrderBy(kv => lib.Exports.TryGetValue(kv.Key, out var n) ? n : "~" + kv.Key.ToString("D5")).ToList())
        {
            if (_exportedOnly && !lib.Exports.ContainsKey(id)) continue;
            // Only hold a class: Scripts lists those.
            if (lib.Exports.TryGetValue(id, out var export) && export.StartsWith("__Packages", StringComparison.Ordinal)) continue;
            string label = lib.Describe(id);
            if (_filter.Length > 0 && !label.Contains(_filter, StringComparison.OrdinalIgnoreCase)) continue;
            bool sprite = tag.Kind == SwfTagCode.DefineSprite;
            if (ImGui.Selectable($"{Icon(tag.Kind)}  {label}##sym{id}", _selectedSymbol == id, ImGuiSelectableFlags.AllowDoubleClick))
            {
                _selectedSymbol = id;
                _picked = null;
                _selection.Clear();
                _live = null;
                if (sprite && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) SetTimeline(id);
            }
            bool menu = ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right);
            if (ImGui.BeginDragDropSource())
            {
                int payload = id;
                unsafe { ImGui.SetDragDropPayload("UI_SYMBOL", &payload, sizeof(int)); }
                ImGui.TextUnformatted(label);
                ImGui.EndDragDropSource();
            }
            if (sprite && export != null) ClassBeside(OwnSymbols.Find(a => a.Id == id));
            if (menu) ImGui.OpenPopup($"##symmenu{id}");
            if (!ImGui.BeginPopup($"##symmenu{id}")) continue;
            _selectedSymbol = id;
            _picked = null;
            if (ImGui.MenuItem(LM.Get("GUI_UiEditor_EditSymbol"), "", false, sprite)) SetTimeline(id);
            if (ImGui.MenuItem(LM.Get("GUI_UiEditor_PlaceSymbol"))) { Before(LM.Get("GUI_UiEditor_UndoAdd")); Place(id); }
            ImGui.EndPopup();
        }
        if (_over != null) DrawOverSymbols();
        ImGui.EndChild();
    }

    // ---- Add ------------------------------------------------------------------------------------------------------------

    private void DrawAddPopup()
    {
        if (!ImGui.BeginPopup("##ui_add")) return;
        ImGui.TextDisabled(LM.Get("GUI_UiEditor_AddTo", _timeline == 0 ? "_root" : _library!.Describe(_timeline)));
        // Flash puts what scripts attach above everything a timeline places.
        if (_timeline == 0 && _over == null && _player?.Root.Children.Values.Any(c => c.Source == null && c is MovieClip { Name: not "__OnEnterFrameBeacon" }) == true)
            ImGui.TextColored(new Vector4(1, 0.8f, 0.35f, 1), LM.Get("GUI_UiEditor_AddBehind"));
        ImGui.Separator();
        if (ImGui.MenuItem(ImGuiPlus.Label(Icons.Font, LM.Get("GUI_UiEditor_TextField")))) AddNew(() => SwfEdit.NewTextField(_movie!, _library!, "TEXT", 300, 40, 24));
        if (ImGui.MenuItem(ImGuiPlus.Label(Icons.VectorSquare, LM.Get("GUI_UiEditor_Rectangle")))) AddNew(() => SwfEdit.NewRectangle(_movie!, 200, 100, new SwfColor(40, 120, 200, 255)));
        if (ImGui.MenuItem(ImGuiPlus.Label(Icons.Image, LM.Get("GUI_UiEditor_Image")))) AddImage();
        if (ImGui.BeginMenu(ImGuiPlus.Label(Icons.LayerGroup, LM.Get("GUI_UiEditor_Instance"))))
        {
            foreach (var (id, name) in _library!.Exports.OrderBy(e => e.Value, StringComparer.OrdinalIgnoreCase).ToList())
                if (_library.Characters.ContainsKey(id) && !name.StartsWith("__Packages", StringComparison.Ordinal) && ImGui.MenuItem($"{name}##add{id}")) { Before(LM.Get("GUI_UiEditor_UndoAdd")); Place(id); }
            ImGui.EndMenu();
        }
        if (ImGui.MenuItem(ImGuiPlus.Label(Icons.Code, LM.Get("GUI_UiEditor_AddFrameScript")))) OpenFrameScript(_timeline, _preview ? 0 : _frame);
        ImGui.Separator();
        ImGui.TextDisabled(LM.Get("GUI_UiEditor_NewControl"));
        Tip("GUI_UiEditor_NewControlTip");
        ImGui.SetNextItemWidth(180);
        ImGui.InputText("##ui_control_name", ref _controlName, 64);
        ImGui.Checkbox(LM.Get("GUI_UiEditor_ControlShown"), ref _controlShown);
        Tip("GUI_UiEditor_ControlShownTip");
        bool valid = _controlName.Length > 0 && (char.IsLetter(_controlName[0]) || _controlName[0] == '_') && _controlName.All(c => char.IsLetterOrDigit(c) || c == '_') && _library!.ByExport(_controlName) == null;
        ImGui.BeginDisabled(!valid);
        if (ImGui.Button(LM.Get("GUI_UiEditor_Create"))) { ImGui.CloseCurrentPopup(); NewControl(_controlName, _controlShown); }
        ImGui.EndDisabled();
        ImGui.EndPopup();
    }

    private void AddNew(Func<int> make)
    {
        Before(LM.Get("GUI_UiEditor_UndoAdd"));
        int id = make();
        _library!.Refresh();
        Place(id);
    }

    private void AddImage()
    {
        if (Pick.File("png,jpg,jpeg,tga,bmp") is not { } path) return;
        SwfBitmap? bitmap = null;
        try { bitmap = GameMovies.Decode(File.ReadAllBytes(path)); }
        catch (IOException e) { _status = e.Message; }
        if (bitmap == null) { _status ??= LM.Get("GUI_UiEditor_BadImage"); return; }
        string clean = new(Path.GetFileNameWithoutExtension(path).Select(c => char.IsLetterOrDigit(c) && c < 128 ? char.ToLowerInvariant(c) : '_').ToArray());
        string file = $"{Path.GetFileNameWithoutExtension(_movieName)}_{clean}.tga";
        _added[file] = SwfEdit.Tga(bitmap);
        _host!.Provide(file, _added[file]);
        AddNew(() => SwfEdit.NewImage(_movie!, file, bitmap.Width, bitmap.Height));
    }

    /// <summary>A symbol scripts can make instances of, with its class script; optionally put over the running menu.</summary>
    private void NewControl(string name, bool shown)
    {
        Before(LM.Get("GUI_UiEditor_UndoAdd"));
        int id = SwfEdit.NewSprite(_movie!, name);
        SwfEdit.AddClass(_movie!, id, $"class {name} extends MovieClip {{\n    function {name}() {{\n        super();\n    }}\n}}\nObject.registerClass(\"{name}\", {name});\n");
        if (shown)
        {
            var tag = SwfEdit.FrameScript(_movie!.Tags, 0);
            var original = As2Decompiler.Decompile(tag.Body);
            var stage = _movie.Stage;
            // Above the depths the menus use, which their scripts fill as they build.
            string text = $"{original.Text.TrimEnd()}\nthis.attachMovie(\"{name}\", \"{char.ToLowerInvariant(name[0])}{name[1..]}\", {20000 + id}, {{_x: {stage.Width / 40}, _y: {stage.Height / 40}}});\n";
            tag.Body = As2Compiler.Compile(text, original);
        }
        Restructured();
        SetTimeline(id);
        _status = LM.Get("GUI_UiEditor_ControlMade", name);
        if (_scripts.Find(x => x.Class && x.Symbol == id) is { } script) OpenScript(script);
    }
}

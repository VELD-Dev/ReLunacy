using System.Numerics;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.CodeEditor;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>Help while a script is written: suggestions, the parameters of the call around the caret, what a word is.</summary>
public sealed partial class UiEditorFrame
{
    private const int ShownItems = 12;

    private As2Knowledge? _ownKnown, _overKnown;
    private SwfLibrary? _overKnownFrom;
    /// <summary>What the game's own scripts mention, for one of its movies: they aren't to be checked.</summary>
    private HashSet<string>? _mentioned;

    private As2Assist? _assist;
    private (int Version, string? Script, MoviePlayer? Player, As2Knowledge? Own) _assistFor;
    private List<As2Item> _items = [];
    private int _item, _itemFrom, _acceptedVersion = -1;
    private As2Call? _call;
    private bool _callClosed;
    private (int Version, TextPosition Caret) _callFor = (-1, default);
    private As2Item? _word;
    private (int Version, TextPosition At) _wordFor = (-1, default);

    private As2Knowledge OwnKnown => _ownKnown ??= As2Knowledge.Read(_library!, _movieName, OwnSymbols);

    private As2Knowledge? OverKnown()
    {
        if (_over == null) return null;
        if (_overKnown == null || !ReferenceEquals(_overKnownFrom, _over)) (_overKnown, _overKnownFrom) = (As2Knowledge.Read(_over, _overRef?.Name ?? "", OverSymbols()), _over);
        return _overKnown;
    }

    private As2Assist Assist()
    {
        var now = (_code.Document.Version, _open?.Key, _player, OwnKnown);
        if (_assist != null && _assistFor == now) return _assist;
        _assistFor = now;
        var self = _open is { Class: false } script ? _player?.Instance(script.Symbol) : null;
        return _assist = new As2Assist(_code.Document.GetText(), OwnKnown, OverKnown(), _player != null ? new As2Live(_player, self) : null);
    }

    /// <summary>What the check leaves alone beside what the scripts define: taken here, as it runs beside the menu.</summary>
    private HashSet<string> Trusted()
    {
        var names = new HashSet<string>(_mentioned ?? []);
        if (_player == null) return names;
        names.UnionWith(_player.Vm.Global.Slots.Keys);
        names.UnionWith(_player.Root.Slots.Keys);
        if (_player.Own is { } own) names.UnionWith(own.Slots.Keys);
        return names;
    }

    private void Suggest(bool asked)
    {
        _items = [];
        _item = 0;
        if (_pcode || _code.Selection != null || !asked && _code.Document.Version == _acceptedVersion) return;
        var caret = _code.Caret;
        _items = Assist().Complete(caret.Line, caret.Column, out _itemFrom, asked);
        // Nothing left to write.
        if (!asked && _items.Count > 0 && caret.Column - _itemFrom == _items[0].Name.Length && _code.Document[caret.Line][_itemFrom..caret.Column] == _items[0].Name) _items = [];
    }

    private bool AssistKey(ImGuiKey key)
    {
        if (_items.Count == 0)
        {
            if (key != ImGuiKey.Escape || _call == null || _callClosed) return false;
            return _callClosed = true;
        }
        switch (key)
        {
            case ImGuiKey.UpArrow: _item = (_item - 1 + _items.Count) % _items.Count; return true;
            case ImGuiKey.DownArrow: _item = (_item + 1) % _items.Count; return true;
            case ImGuiKey.Escape: _items = []; return true;
            case ImGuiKey.Enter or ImGuiKey.KeypadEnter or ImGuiKey.Tab: Accept(); return true;
            default: return false;
        }
    }

    private void Accept()
    {
        var caret = _code.Caret;
        var item = _items[_item];
        // The rest of a word the caret is inside goes too.
        string line = _code.Document[caret.Line];
        int to = caret.Column;
        while (to < line.Length && (char.IsLetterOrDigit(line[to]) || line[to] is '_' or '$')) to++;
        _code.ReplaceWith(new TextRange(caret with { Column = _itemFrom }, caret with { Column = to }), item.Insert ?? item.Name);
        _acceptedVersion = _code.Document.Version;
        _items = [];
        KeepDraft();
    }

    /// <summary>Call after the code editor is drawn.</summary>
    private void DrawAssist()
    {
        DrawRename();
        var io = ImGui.GetIO();
        if (_pcode || !_code.HasFocus) { _items = []; HoverWord(); return; }
        bool asked = io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Space, false);
        if (_code.TextChanged || asked) Suggest(asked);
        else if (_items.Count > 0 && (_code.Document[_code.Caret.Line].Length < _itemFrom || _code.Caret.Column < _itemFrom)) _items = [];
        if (ImGui.IsKeyPressed(ImGuiKey.F12, false) || io.KeyCtrl && _code.Hover is not null && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) GoToDefinition();

        if (_callFor != (_code.Document.Version, _code.Caret))
        {
            _callFor = (_code.Document.Version, _code.Caret);
            var call = Assist().CallAt(_code.Caret.Line, _code.Caret.Column);
            if (call?.Name != _call?.Name) _callClosed = false;
            _call = call;
        }
        if (_call != null && !_callClosed && !ImGui.IsPopupOpen("##ui_rename")) DrawCall(_call);
        if (_items.Count > 0) DrawItems(); else HoverWord();
    }

    private const ImGuiWindowFlags Floating = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.AlwaysAutoResize
        | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNavInputs | ImGuiWindowFlags.NoDocking;

    private void DrawItems()
    {
        float row = ImGui.GetTextLineHeightWithSpacing();
        var at = _code.CaretScreenPosition;
        // Above the line where there is no room under it.
        bool up = at.Y + row * (ShownItems + 4) > ImGui.GetMainViewport().WorkPos.Y + ImGui.GetMainViewport().WorkSize.Y;
        ImGui.SetNextWindowPos(up ? at - new Vector2(0, ImGui.GetTextLineHeight() + 2) : at + new Vector2(0, 2), ImGuiCond.Always, new Vector2(0, up ? 1 : 0));
        ImGui.SetNextWindowSizeConstraints(new Vector2(280, 0), new Vector2(640, 500));
        ImGui.SetNextWindowBgAlpha(1);
        if (ImGui.Begin("##ui_suggestions", Floating))
        {
            int first = Math.Max(0, Math.Min(_item - ShownItems / 2, _items.Count - ShownItems)), last = Math.Min(_items.Count, first + ShownItems);
            for (int i = first; i < last; i++)
            {
                var item = _items[i];
                ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(ColourOf(item.Kind)), Glyph(item.Kind));
                ImGui.SameLine();
                if (ImGui.Selectable($"{item.Name}##{i}", i == _item)) { _item = i; Accept(); break; }
                if (item.Detail.Length == 0) continue;
                ImGui.SameLine(0, item.Detail[0] is '(' or ':' ? 0 : 10);
                ImGui.TextDisabled(item.Detail.Length > 60 ? item.Detail[..60] + "..." : item.Detail);
            }
            if (_items.Count > ShownItems) ImGui.TextDisabled($"{_item + 1} / {_items.Count}");
            if (_item < _items.Count && _items[_item].Note is { Length: > 0 } note) { ImGui.Separator(); ImGui.TextUnformatted(note); }
        }
        ImGui.End();
    }

    private void DrawCall(As2Call call)
    {
        // Over the line, so that the suggestions have the room under it.
        ImGui.SetNextWindowPos(_code.CaretScreenPosition - new Vector2(0, ImGui.GetTextLineHeight() + 4), ImGuiCond.Always, new Vector2(0, 1));
        if (_items.Count > 0 && _code.CaretScreenPosition.Y + ImGui.GetTextLineHeightWithSpacing() * (ShownItems + 4) > ImGui.GetMainViewport().WorkPos.Y + ImGui.GetMainViewport().WorkSize.Y) return;
        ImGui.SetNextWindowBgAlpha(1);
        if (ImGui.Begin("##ui_call", Floating))
        {
            ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(_code.Theme.ColourFor(LuaEditorThemeRole.Function)), call.Name);
            ImGui.SameLine(0, 0);
            ImGui.TextUnformatted("(");
            for (int i = 0; i < call.Params.Length; i++)
            {
                ImGui.SameLine(0, 0);
                if (i == call.Index) ImGui.TextColored(new Vector4(1, 0.8f, 0.35f, 1), call.Params[i]); else ImGui.TextDisabled(call.Params[i]);
                if (i == call.Params.Length - 1) break;
                ImGui.SameLine(0, 0);
                ImGui.TextDisabled(", ");
            }
            ImGui.SameLine(0, 0);
            ImGui.TextUnformatted(")");
            if (call.Note is { Length: > 0 } note) ImGui.TextDisabled(note);
        }
        ImGui.End();
    }

    private void HoverWord()
    {
        if (_pcode || _code.Hover is not { Seconds: > 0.4 } hover) return;
        var said = _messages.Where(m => m.Line - 1 == hover.Position.Line && (m.Length == 0 || hover.Position.Column >= m.Column && hover.Position.Column <= m.Column + m.Length)).ToList();
        if (_wordFor != (_code.Document.Version, hover.Position)) { _wordFor = (_code.Document.Version, hover.Position); _word = Assist().Hover(hover.Position.Line, hover.Position.Column); }
        if (_word == null && said.Count == 0) return;
        ImGui.BeginTooltip();
        foreach (var m in said) ImGui.TextColored(m.Error ? ErrorText : WarningText, m.Text);
        if (_word is { } word)
        {
            ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(ColourOf(word.Kind)), word.Name);
            if (word.Detail.Length > 0) { ImGui.SameLine(0, word.Detail[0] is '(' or ':' ? 0 : 8); ImGui.TextUnformatted(word.Detail); }
            if (word.Note is { Length: > 0 } note) ImGui.TextDisabled(note);
        }
        ImGui.EndTooltip();
    }

    private void GoToDefinition()
    {
        if (Assist().Definition(_code.Caret.Line, _code.Caret.Column) is { } at) { _code.MoveCaretTo(new TextPosition(at.Line, at.Column)); return; }
        string word = _code.WordTextAt(_code.Caret);
        // In another script of the movie, or a class of the game screen.
        if (word.Length == 0) return;
        foreach (var s in _scripts)
        {
            string[] lines = (_drafts.GetValueOrDefault(s.Key) ?? Read(s).Text).Split('\n');
            int n = Array.FindIndex(lines, l => l.Contains($"function {word}(", StringComparison.Ordinal) || l.Contains($"class {word} ", StringComparison.Ordinal));
            if (n < 0) continue;
            OpenScript(s, n + 1, word);
            return;
        }
        if (OverSymbols().Find(a => a.Class == word && a.Script != null) is { } shown) ShowClass(shown);
    }

    // ---- Renaming a local -------------------------------------------------------------------------------------------

    private List<(int Line, int Start, int End)> _renaming = [];
    private int _renameVersion;
    private string _renameTo = "";
    private bool _renameAsk;

    private void AskRename(TextPosition at, string word)
    {
        if (_pcode || _code.ReadOnly) return;
        _renaming = Assist().Uses(at.Line, at.Column);
        if (_renaming.Count == 0) { _status = LM.Get("GUI_UiEditor_RenameLocalOnly"); return; }
        (_renameTo, _renameVersion, _renameAsk) = (word, _code.Document.Version, true);
    }

    private void DrawRename()
    {
        bool first = _renameAsk;
        if (first) { ImGui.OpenPopup("##ui_rename"); ImGui.SetNextWindowPos(_code.CaretScreenPosition); _renameAsk = false; }
        if (!ImGui.BeginPopup("##ui_rename")) return;
        ImGui.TextDisabled(LM.Get("GUI_UiEditor_RenameLocal"));
        if (first) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(200);
        if (ImGui.InputText("##name", ref _renameTo, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll) && _code.Document.Version == _renameVersion)
        {
            string name = _renameTo.Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z_$][A-Za-z0-9_$]*$") && !As2Assist.IsKeyword(name) && !OtherIn(name))
            {
                // One change, so that one undo takes it back.
                var (from, to) = (_renaming[0], _renaming[^1]);
                var lines = Enumerable.Range(from.Line, to.Line - from.Line + 1).Select(i => _code.Document[i]).ToArray();
                int end = lines[^1].Length;
                foreach (var use in _renaming.AsEnumerable().Reverse()) lines[use.Line - from.Line] = lines[use.Line - from.Line][..use.Start] + name + lines[use.Line - from.Line][use.End..];
                _code.ReplaceWith(new TextRange(new TextPosition(from.Line, 0), new TextPosition(to.Line, end)), string.Join('\n', lines));
                _code.MoveCaretTo(new TextPosition(from.Line, from.Start));
                KeepDraft();
                ImGui.CloseCurrentPopup();
            }
            else _status = LM.Get("GUI_UiEditor_RenameTaken", name);
        }
        ImGui.EndPopup();

        // Written between the first use and the last already.
        bool OtherIn(string name) => name != _code.Document[_renaming[0].Line][_renaming[0].Start.._renaming[0].End]
            && Enumerable.Range(_renaming[0].Line, _renaming[^1].Line - _renaming[0].Line + 1).Any(i => System.Text.RegularExpressions.Regex.IsMatch(_code.Document[i], $@"(?<![\w$.]){System.Text.RegularExpressions.Regex.Escape(name)}(?![\w$])"));
    }

    private static readonly Vector4 ErrorText = new(1, 0.45f, 0.45f, 1), WarningText = new(1, 0.8f, 0.35f, 1);

    /// <summary>What is said of a line, written after it.</summary>
    private (string Text, uint Colour)? LineNote(int line) => _messages.Find(m => m.Line - 1 == line) is { } m
        ? (m.Text, ImGui.GetColorU32((m.Error ? ErrorText : WarningText) with { W = 0.75f })) : null;

    private uint ColourOf(As2Kind kind) => _code.Theme.ColourFor(kind switch
    {
        As2Kind.Function => LuaEditorThemeRole.Function, As2Kind.Method => LuaEditorThemeRole.Method, As2Kind.Class => LuaEditorThemeRole.Class, As2Kind.Keyword => LuaEditorThemeRole.Keyword,
        As2Kind.Parameter => LuaEditorThemeRole.Parameter, As2Kind.Local => LuaEditorThemeRole.Local, As2Kind.Text => LuaEditorThemeRole.String, _ => LuaEditorThemeRole.Field,
    });

    private static string Glyph(As2Kind kind) => kind switch
    {
        As2Kind.Function or As2Kind.Method => "f", As2Kind.Class => "C", As2Kind.Keyword => "k", As2Kind.Parameter => "a", As2Kind.Local => "v", As2Kind.Object => "o", As2Kind.Text => "\"", As2Kind.Setting => "s", _ => "p",
    };
}

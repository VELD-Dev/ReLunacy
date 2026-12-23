using System.Diagnostics;
using System.Numerics;
using ReLunacy.Core.Frames.DockedFrames.LuaEnvironment;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.CodeEditor;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>
/// The movie's scripts, edited where they are: a script opens as source, and Apply compiles it back into the tag it
/// came from and restarts the preview. Functions left alone keep the game's own code. What isn't applied yet stays as
/// a draft per script, applied by a save.
/// </summary>
public sealed partial class UiEditorFrame
{
    /// <param name="Key">Names the same script after an undo reads the movie again.</param>
    /// <param name="Symbol">The symbol it belongs to; 0 is the movie itself.</param>
    private sealed record Script(string Key, string Title, SwfTag Tag, int Symbol, int Frame, bool Class)
    {
        public int Start => Class ? 2 : 0;
    }

    /// <summary>A script's source as last read or applied, for the code it stands for.</summary>
    private sealed record Source(byte[] Body, string Text, As2Source? Original);

    private readonly CodeEditorControl _code = new();
    private As2SyntaxHighlighter _highlighter = null!;
    private readonly LuaSearchBar _codeSearch = new();
    private List<Script> _scripts = [];
    private readonly Dictionary<string, Source> _sources = [];
    private readonly Dictionary<string, string> _drafts = [];
    private Script? _open;
    private bool _pcode, _codeOnly, _showScripts;
    private string _scriptFilter = "", _find = "";
    private List<(Script Script, int Line, string Text)>? _found;

    private List<As2Message> _messages = [];
    private Task<List<As2Message>>? _checking;
    private int _checkedVersion = -1, _checkingVersion;
    private long _typedAt;

    private readonly Dictionary<string, (string Path, DateTime Written)> _outside = [];
    private long _polledAt;

    private void SetUpCode()
    {
        _highlighter = new As2SyntaxHighlighter(_code.Document);
        _code.Highlighter = (line, _) => _highlighter.ForLine(line, _code.Theme);
        _code.OpensScope = caret => _code.Document[caret.Line][..caret.Column].TrimEnd().EndsWith('{');
        _code.InterceptKey = key => _codeSearch.HandleKey(key, _code);
        _code.Backgrounds = () =>
        {
            uint error = ImGui.GetColorU32(new Vector4(1f, 0.2f, 0.2f, 0.25f)), warning = ImGui.GetColorU32(new Vector4(1f, 0.75f, 0.1f, 0.18f));
            var list = _messages.Where(m => m.Line >= 1 && m.Line <= _code.Document.LineCount)
                .Select(m => new TextHighlight(m.Line - 1, 0, Math.Max(1, _code.Document[m.Line - 1].Length), m.Error ? error : warning)).ToList();
            list.AddRange(_codeSearch.Highlights(_code.Theme));
            return list;
        };
    }

    // ---- Which scripts there are ------------------------------------------------------------------------------------

    private void ListScripts(bool fresh)
    {
        _ownSymbols = null;
        if (fresh)
        {
            _open = null;
            _sources.Clear();
            _drafts.Clear();
            _outside.Clear();
            _found = null;
            _messages = [];
        }
        var list = new List<Script>();
        void Frames(int symbol, List<SwfTag> timeline, string owner)
        {
            var labels = SwfLibrary.Labels(timeline).GroupBy(l => l.Frame).ToDictionary(g => g.Key, g => g.First().Label);
            int frame = 0, n = 0;
            foreach (var t in timeline)
            {
                if (t.Kind == SwfTagCode.ShowFrame) { frame++; n = 0; continue; }
                if (t.Kind != SwfTagCode.DoAction) continue;
                string at = LM.Get("GUI_UiEditor_ScriptFrame", owner, frame + 1) + (labels.TryGetValue(frame, out var label) ? $" ({label})" : "") + (n > 0 ? $" #{n + 1}" : "");
                list.Add(new Script($"f:{symbol}:{frame}:{n++}", at, t, symbol, frame, false));
            }
        }
        Frames(0, _movie!.Tags, "_root");
        var per = new Dictionary<int, int>();
        foreach (var t in _movie.Tags)
        {
            if (t.Kind != SwfTagCode.DoInitAction || t.CharacterId is not { } id) continue;
            int n = per[id] = per.GetValueOrDefault(id) + 1;
            string name = _library!.Exports.GetValueOrDefault(id) ?? _library.Describe(id);
            bool package = name.StartsWith("__Packages.", StringComparison.Ordinal);
            // A symbol's own #initclip, most often Object.registerClass, next to the classes themselves.
            string title = package ? LM.Get("GUI_UiEditor_ScriptClass", name[11..]) : LM.Get("GUI_UiEditor_ScriptInit", name);
            list.Add(new Script($"i:{id}:{n}", title + (n > 1 ? $" #{n}" : ""), t, id, 0, true));
        }
        foreach (var (id, tag) in _library!.Characters.OrderBy(c => c.Key))
            if (tag.Kind == SwfTagCode.DefineSprite) Frames(id, tag.Children!, _library.Exports.GetValueOrDefault(id) ?? $"#{id}");
        _scripts = list;

        if (_open == null) return;
        var before = _open;
        _open = _scripts.Find(s => s.Key == before.Key);
        if (_open != null && !_drafts.ContainsKey(DraftKey(_open)) && Current(_open) is var now && now != _code.Document.GetText()) ShowText(now);
        else if (_open != null) _open = _scripts.Find(s => s.Key == before.Key);
    }

    private string DraftKey(Script s, bool? pcode = null) => (pcode ?? _pcode) ? s.Key + "|p" : s.Key;

    /// <summary>The script as source; null source when the decompiler can't read it.</summary>
    private Source Read(Script s)
    {
        if (_sources.TryGetValue(s.Key, out var has) && has.Body.AsSpan().SequenceEqual(s.Tag.Body)) return has;
        Source read;
        try
        {
            var original = As2Decompiler.Decompile(s.Tag.Body, s.Start);
            read = new Source(s.Tag.Body, original.Text.ReplaceLineEndings("\n"), original);
        }
        catch (Exception e) when (e is As2Decompiler.DecompileException or InvalidDataException or IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            read = new Source(s.Tag.Body, $"// {e.Message}\n", null);
        }
        return _sources[s.Key] = read;
    }

    /// <summary>The text the open view shows of a script with no draft.</summary>
    private string Current(Script s) => _pcode ? As2.Disassemble(s.Tag.Body, s.Start).ReplaceLineEndings("\n") : Read(s).Text;

    private void ShowText(string text)
    {
        _code.SetText(text);
        _messages = [];
        _checkedVersion = -1;
        _typedAt = 0;
    }

    private void OpenScript(Script s, int line = 0, string? find = null)
    {
        if (_open?.Key != s.Key)
        {
            _open = s;
            if (Read(s).Original == null) _pcode = true;
            ShowText(_drafts.GetValueOrDefault(DraftKey(s)) ?? Current(s));
        }
        if (line <= 0) return;
        int at = Math.Min(line, _code.Document.LineCount) - 1;
        int from = find is { Length: > 0 } ? _code.Document[at].IndexOf(find, StringComparison.OrdinalIgnoreCase) : -1;
        if (from < 0) _code.MoveCaretTo(new TextPosition(at, 0));
        else _code.Reveal(new TextRange(new TextPosition(at, from), new TextPosition(at, from + find!.Length)));
    }

    /// <summary>Opens a frame's script, making an empty one when it has none.</summary>
    private void OpenFrameScript(int symbol, int frame)
    {
        if (_scripts.Find(s => s.Symbol == symbol && s.Frame == frame && !s.Class) is not { } script)
        {
            Before(LM.Get("GUI_UiEditor_UndoAdd"));
            SwfEdit.FrameScript(_library!.Timeline(symbol), frame);
            Restructured();
            script = _scripts.Find(s => s.Symbol == symbol && s.Frame == frame && !s.Class)!;
        }
        _showScripts = true;
        OpenScript(script);
    }

    // ---- Applying ---------------------------------------------------------------------------------------------------

    /// <summary>Compiles a draft into its script. False, with the reason in the messages, when it doesn't compile.</summary>
    private bool Apply(Script s, bool pcode)
    {
        if (!_drafts.TryGetValue(DraftKey(s, pcode), out var text)) return true;
        try
        {
            var source = pcode ? null : Read(s);
            byte[] code = pcode ? As2.Assemble(text) : As2Compiler.Compile(text, source!.Original);
            Before(LM.Get("GUI_UiEditor_UndoScript"));
            s.Tag.Body = s.Class ? [s.Tag.Body[0], s.Tag.Body[1], .. code] : code;
            _ownSymbols = null;
            _drafts.Remove(DraftKey(s, true));
            _drafts.Remove(DraftKey(s, false));
            if (pcode) _sources.Remove(s.Key);
            // The text as written, comments included, for as long as the editor stays open.
            else _sources[s.Key] = new Source(s.Tag.Body, text, source!.Original);
            _dirty = true;
            _found = null;
            return true;
        }
        catch (Exception e) when (e is As2Compiler.CompileException or As2.AssembleException or FormatException or OverflowException or IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            _pcode = pcode;
            _open = null;
            OpenScript(s);
            _pcode = pcode;
            _messages = [e switch
            {
                As2Compiler.CompileException c => new As2Message(c.Line, c.Reason, true),
                As2.AssembleException a when pcode => new As2Message(a.Line, a.Message, true),
                _ => new As2Message(1, e.Message, true),
            }];
            _status = LM.Get("GUI_UiEditor_ScriptBroken", s.Title);
            return false;
        }
    }

    private void ApplyOpen()
    {
        if (_open == null || !Apply(_open, _pcode)) return;
        _status = LM.Get("GUI_UiEditor_ScriptApplied", _open.Title);
        Changed();
        if (_preview) Reload(); else { _previewStale = true; _changedAt = Environment.TickCount64; }
    }

    /// <summary>Compiles every draft, ahead of a save.</summary>
    private bool ApplyDrafts()
    {
        if (_drafts.Count == 0) return true;
        foreach (string key in _drafts.Keys.ToList())
        {
            bool pcode = key.EndsWith("|p", StringComparison.Ordinal);
            if (_scripts.Find(s => s.Key == (pcode ? key[..^2] : key)) is { } script && !Apply(script, pcode)) return false;
        }
        _drafts.Clear();
        Changed();
        if (_preview) Reload(); else { _previewStale = true; _changedAt = Environment.TickCount64; }
        return true;
    }

    // ---- Checking and outside editors --------------------------------------------------------------------------------

    private void PollScripts()
    {
        if (_checking is { IsCompleted: true } done)
        {
            _checking = null;
            if (done.IsCompletedSuccessfully && _checkingVersion == _code.Document.Version) { _messages = done.Result; _checkedVersion = _checkingVersion; }
        }
        long now = Environment.TickCount64;
        if (_open != null && !_pcode && _checking == null && _checkedVersion != _code.Document.Version && now - _typedAt > 250)
        {
            string text = _code.Document.GetText();
            var original = Read(_open).Original;
            _checkingVersion = _code.Document.Version;
            _checking = Task.Run(() => As2Lint.Check(text, original));
        }
        if (now - _polledAt < 500 || _outside.Count == 0) return;
        _polledAt = now;
        foreach (var (key, file) in _outside.ToList())
        {
            try
            {
                if (!File.Exists(file.Path) || File.GetLastWriteTimeUtc(file.Path) is var written && written == file.Written) continue;
                string text = File.ReadAllText(file.Path).ReplaceLineEndings("\n");
                // Caught between emptying the file and filling it.
                if (text.Length == 0) continue;
                _outside[key] = (file.Path, File.GetLastWriteTimeUtc(file.Path));
                bool pcode = key.EndsWith("|p", StringComparison.Ordinal);
                if (_scripts.Find(s => s.Key == (pcode ? key[..^2] : key)) is not { } script) continue;
                _drafts[key] = text;
                if (_open?.Key == script.Key && _pcode == pcode) ShowText(text);
                if (!Apply(script, pcode)) continue;
                _status = LM.Get("GUI_UiEditor_ScriptApplied", script.Title);
                Changed();
                if (_preview) Reload(); else { _previewStale = true; _changedAt = Environment.TickCount64; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status = e.Message; }
        }
    }

    /// <summary>Writes the script to a file and opens it in another editor; each save there comes back in.</summary>
    private void OpenOutside(string command)
    {
        if (_open == null) return;
        try
        {
            string folder = Path.Combine(Path.GetTempPath(), "ReLunacy", "scripts", Path.GetFileNameWithoutExtension(_movieName));
            Directory.CreateDirectory(folder);
            string name = new(_open.Title.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());
            string path = Path.Combine(folder, $"{name}{(_pcode ? ".txt" : ".as")}");
            File.WriteAllText(path, _code.Document.GetText().ReplaceLineEndings("\n"));
            _outside[DraftKey(_open)] = (path, File.GetLastWriteTimeUtc(path));
            var start = command.Length > 0 ? new ProcessStartInfo(command) { UseShellExecute = false } : new ProcessStartInfo(path) { UseShellExecute = true };
            if (command.Length > 0) start.ArgumentList.Add(path);
            Process.Start(start);
            _status = path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { _status = e.Message; }
    }

    // ---- The list ------------------------------------------------------------------------------------------------------

    private void DrawScripts()
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##ui_script_filter", LM.Get("GUI_UiEditor_FilterScripts"), ref _scriptFilter, 128);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##ui_script_find", LM.Get("GUI_UiEditor_FindText"), ref _find, 256, ImGuiInputTextFlags.EnterReturnsTrue)) FindInScripts(_find);
        if (_found != null)
        {
            ImGui.TextDisabled(LM.Get("GUI_UiEditor_FoundCount", _found.Count));
            ImGui.SameLine();
            if (ImGui.SmallButton(Icons.Close)) _found = null;
        }
        if (ImGui.BeginChild("##ui_scripts"))
        {
            if (_found is { } found)
            {
                for (int i = 0; i < found.Count; i++)
                {
                    if (i == 0 || !ReferenceEquals(found[i - 1].Script, found[i].Script)) ImGui.SeparatorText(found[i].Script.Title);
                    if (!ImGui.Selectable($"{found[i].Line}: {found[i].Text}##found{i}")) continue;
                    _pcode = false;
                    if (_scripts.Find(s => s.Key == found[i].Script.Key) is { } script) OpenScript(script, found[i].Line, _find);
                }
            }
            else
            {
                int group = -1;
                foreach (var s in _scripts)
                {
                    if (_scriptFilter.Length > 0 && !s.Title.Contains(_scriptFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    int now = s.Class ? 1 : s.Symbol == 0 ? 0 : 2;
                    if (now != group) { group = now; ImGui.SeparatorText(LM.Get(now switch { 0 => "GUI_UiEditor_ScriptsMovie", 1 => "GUI_UiEditor_ScriptsClasses", _ => "GUI_UiEditor_ScriptsSymbols" })); }
                    bool draft = _drafts.ContainsKey(s.Key) || _drafts.ContainsKey(s.Key + "|p");
                    if (ImGui.Selectable($"{(draft ? "* " : "")}{s.Title}##{s.Key}", _open?.Key == s.Key)) OpenScript(s);
                }
            }
        }
        ImGui.EndChild();
    }

    private void FindInScripts(string text)
    {
        _find = text;
        _found = [];
        _showScripts = true;
        if (text.Length == 0) { _found = null; return; }
        foreach (var s in _scripts)
        {
            string[] lines = (_drafts.GetValueOrDefault(s.Key) ?? Read(s).Text).Split('\n');
            for (int i = 0; i < lines.Length && _found.Count < 1000; i++)
                if (lines[i].Contains(text, StringComparison.OrdinalIgnoreCase)) _found.Add((s, i + 1, lines[i].Trim()));
        }
    }

    // ---- The editor ------------------------------------------------------------------------------------------------------

    private void DrawCode(double deltaTime)
    {
        if (_open is not { } script) return;
        string key = DraftKey(script);
        bool draft = _drafts.ContainsKey(key);
        ImGui.BeginDisabled(!draft);
        if (ImGui.Button(ImGuiPlus.Label(Icons.Check, LM.Get("GUI_UiEditor_Apply")))) ApplyOpen();
        ImGui.EndDisabled();
        Tip("GUI_UiEditor_ApplyTip");
        ImGui.SameLine();
        ImGui.BeginDisabled(!draft);
        if (ImGuiPlus.IconButton(Icons.Undo, "ui_script_revert")) { _drafts.Remove(key); ShowText(Current(script)); }
        ImGui.EndDisabled();
        Tip("GUI_UiEditor_RevertScript");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Search, "ui_script_search")) _codeSearch.Open(_code);
        Tip("GUI_UiEditor_FindHere");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.External, "ui_script_outside")) ImGui.OpenPopup("##ui_outside");
        Tip("GUI_UiEditor_OpenOutside");
        if (ImGui.BeginPopup("##ui_outside"))
        {
            string command = Program.Settings.ExternalCodeEditor;
            ImGui.SetNextItemWidth(260);
            if (ImGui.InputTextWithHint(LM.Get("GUI_UiEditor_OutsideCommand"), LM.Get("GUI_UiEditor_OutsideDefault"), ref command, 512)) Program.Settings.ExternalCodeEditor = command;
            if (ImGui.Button(LM.Get("GUI_UiEditor_OutsideOpen"))) { ImGui.CloseCurrentPopup(); OpenOutside(command.Trim()); }
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        bool pcode = _pcode;
        if (ImGui.Checkbox(LM.Get("GUI_UiEditor_PCode"), ref pcode))
        {
            _pcode = pcode;
            key = DraftKey(script);
            ShowText(_drafts.GetValueOrDefault(key) ?? Current(script));
        }
        Tip("GUI_UiEditor_PCodeTip");
        ImGui.SameLine(0, 16);
        ImGui.TextUnformatted((draft ? "* " : "") + script.Title);
        float buttons = ImGui.GetFrameHeight() * 2 + 20;
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - buttons));
        Toggle(Icons.WindowMaximize, "ui_code_only", ref _codeOnly);
        Tip("GUI_UiEditor_CodeOnly");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Close, "ui_code_close")) { _open = null; _codeOnly = false; return; }

        var io = ImGui.GetIO();
        if (_code.HasFocus && io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F, false)) _codeSearch.Open(_code);
        if (_code.HasFocus && io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Enter, false) && draft) ApplyOpen();
        _codeSearch.Render(_code);

        _code.Theme = LuaEditorThemeStore.Current;
        _code.ReadOnly = !_pcode && Read(script).Original == null;
        float messages = _messages.Count == 0 ? 0 : Math.Min(4, _messages.Count) * ImGui.GetTextLineHeightWithSpacing() + 8;
        _code.Draw("##ui_code_text", new Vector2(-1, Math.Max(40, ImGui.GetContentRegionAvail().Y - messages)), deltaTime);
        if (_code.TextChanged)
        {
            _typedAt = Environment.TickCount64;
            string text = _code.Document.GetText().ReplaceLineEndings("\n");
            if (text == Current(script)) _drafts.Remove(key); else _drafts[key] = text;
        }
        if (messages == 0 || !ImGui.BeginChild("##ui_messages")) { if (messages > 0) ImGui.EndChild(); return; }
        foreach (var m in _messages)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, m.Error ? new Vector4(1, 0.45f, 0.45f, 1) : new Vector4(1, 0.8f, 0.35f, 1));
            if (ImGui.Selectable($"{Icons.Warning}  {m.Line}: {m.Text}##msg{m.Line}{m.Text}") && m.Line <= _code.Document.LineCount)
                _code.MoveCaretTo(new TextPosition(m.Line - 1, 0));
            ImGui.PopStyleColor();
        }
        ImGui.EndChild();
    }
}

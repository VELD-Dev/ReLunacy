using System.Numerics;
using System.Text.RegularExpressions;
using ReLunacy.Core.Frames.DockedFrames.LuaEnvironment;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.CodeEditor;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>What scripts can make with attachMovie, out of the movie and of the game screen it loads on.</summary>
public sealed partial class UiEditorFrame
{
    private List<Attachable>? _ownSymbols, _overSymbols;
    private SwfLibrary? _overRead;
    /// <summary>The game screen's symbol shown on the right.</summary>
    private string? _picked;

    private List<Attachable> OwnSymbols => _ownSymbols ??= As2Catalog.Read(_library!, false);

    private List<Attachable> OverSymbols()
    {
        if (_over == null) return [];
        if (_overSymbols == null || !ReferenceEquals(_overRead, _over)) (_overSymbols, _overRead) = (As2Catalog.Read(_over, true), _over);
        return _overSymbols;
    }

    private void DrawOverSymbols()
    {
        ImGui.SeparatorText(LM.Get("GUI_UiEditor_SymbolsOf", _overRef?.Name ?? ""));
        Tip("GUI_UiEditor_SymbolsOfTip");
        foreach (bool control in (bool[])[true, false])
        {
            var list = OverSymbols().Where(a => a.Class != null == control && (_filter.Length == 0 || a.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)
                || a.Class?.Contains(_filter, StringComparison.OrdinalIgnoreCase) == true)).ToList();
            if (list.Count == 0) continue;
            ImGui.SetNextItemOpen(true, _filter.Length > 0 ? ImGuiCond.Always : ImGuiCond.Once);
            if (!ImGui.TreeNodeEx($"{LM.Get(control ? "GUI_UiEditor_Controls" : "GUI_UiEditor_Graphics")} ({list.Count})##over{control}", ImGuiTreeNodeFlags.SpanAvailWidth)) continue;
            foreach (var a in list)
            {
                if (ImGui.Selectable($"{(control ? Icons.LayerGroup : Icons.VectorSquare)}  {a.Name}##over_{a.Name}", _picked == a.Name))
                {
                    _picked = a.Name;
                    _selectedSymbol = -1;
                    _selection.Clear();
                    _live = null;
                }
                ClassBeside(a);
            }
            ImGui.TreePop();
        }
    }

    /// <summary>The class of a listed symbol, when it isn't called the same.</summary>
    private static void ClassBeside(Attachable? a)
    {
        if (a?.Class == null || a.Class.Equals(a.Name, StringComparison.OrdinalIgnoreCase)) return;
        ImGui.SameLine();
        ImGui.TextDisabled(a.Class);
    }

    private void DrawPicked(Attachable a)
    {
        ImGui.SeparatorText(a.Name);
        DrawAttach(a, _over!, true);
    }

    /// <summary>How a script makes one of a symbol.</summary>
    private void DrawAttach(Attachable a, SwfLibrary from, bool over)
    {
        if (over) DrawSample(a, from);
        ImGui.TextUnformatted(a.Class != null ? LM.Get("GUI_UiEditor_AttachClass", a.Class) : LM.Get("GUI_UiEditor_AttachGraphic"));
        if (a.Script != null)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton(LM.Get("GUI_UiEditor_AttachSource")))
            {
                if (over) ShowClass(a);
                else if (_scripts.Find(s => ReferenceEquals(s.Tag, a.Script)) is { } script) { _showScripts = true; OpenScript(script); }
            }
        }
        if (ImGui.Button(ImGuiPlus.Label(Icons.Plus, LM.Get("GUI_UiEditor_AttachInsert")))) Attach(a, over);
        Tip("GUI_UiEditor_AttachInsertTip");
        ImGui.SameLine();
        if (ImGui.Button(ImGuiPlus.Label(Icons.Copy, LM.Get("GUI_UiEditor_AttachCopy")))) ImGui.SetClipboardText(a.Line);
        Tip("GUI_UiEditor_AttachCopyTip");
        ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
        ImGui.TextWrapped(a.Line);
        ImGui.PopStyleColor();

        if (a.Options.Count > 0 && ImGui.CollapsingHeader(LM.Get("GUI_UiEditor_AttachOptions", a.Options.Count), ImGuiTreeNodeFlags.DefaultOpen))
        {
            Tip("GUI_UiEditor_AttachOptionsTip");
            if (ImGui.BeginTable("##ui_attach_options", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn(LM.Get("GUI_UiEditor_AttachOption"));
                ImGui.TableSetupColumn(LM.Get("GUI_UiEditor_AttachValue"));
                ImGui.TableHeadersRow();
                foreach (var o in a.Options)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (o.Used) ImGui.TextUnformatted(o.Name); else ImGui.TextDisabled(o.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextDisabled(o.Value);
                    if (o.Value.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(o.Value);
                }
                ImGui.EndTable();
            }
        }
        if (a.Methods.Count > 0 && ImGui.CollapsingHeader(LM.Get("GUI_UiEditor_AttachMethods", a.Methods.Count)))
            foreach (string m in a.Methods)
                if (ImGui.Selectable(m)) ImGui.SetClipboardText(m);
        DrawClassSource();
    }

    /// <summary>Puts the line that makes a symbol at the end of the movie's first script.</summary>
    private void Attach(Attachable a, bool over)
    {
        _pcode = false;
        OpenFrameScript(0, 0);
        if (_open is not { } script || Read(script).Original == null) { _status = LM.Get("GUI_UiEditor_AttachNoScript"); return; }
        string text = _drafts.GetValueOrDefault(script.Key) ?? Current(script), line = a.Line;
        // Names and depths are one object's each.
        if (Regex.Match(line, "attachMovie\\(\"[^\"]*\", \"([^\"]*)\", (\\d+)") is { Success: true } m)
        {
            string name = m.Groups[1].Value, free = name;
            int depth = int.Parse(m.Groups[2].Value);
            for (int n = 2; text.Contains($"\"{free}\""); n++) free = name + n;
            while (text.Contains($", {depth}")) depth++;
            line = line[..m.Groups[1].Index] + free + "\", " + depth + line[(m.Index + m.Length)..];
            // The game's screen sets its text styles up after a mod's movie came in.
            if (over && a.Class != null)
                line = $"this.createEmptyMovieClip(\"make_{free}\", {depth}).onEnterFrame = function() {{\n    {line}\n    this.removeMovieClip();\n}};";
        }
        text = text.TrimEnd() is { Length: > 0 } has ? $"{has}\n{line}\n" : line + "\n";
        _drafts[script.Key] = text;
        ShowText(text);
        _code.MoveCaretTo(new TextPosition(text.Count(c => c == '\n') - 1, 0));
        ApplyOpen();
    }

    // ---- The game's own class, to read

    private readonly CodeEditorControl _classCode = new() { ReadOnly = true };
    private As2SyntaxHighlighter? _classColours;
    private string _className = "";
    private bool _classDue;

    private void ShowClass(Attachable a)
    {
        try { _classCode.SetText(As2Decompiler.Decompile(a.Script!.Body, 2).Text.ReplaceLineEndings("\n")); }
        catch (Exception e) when (e is As2Decompiler.DecompileException or InvalidDataException) { _status = e.Message; return; }
        _className = a.Class!;
        _classDue = true;
    }

    private void DrawClassSource()
    {
        if (_classDue) ImGui.OpenPopup("##ui_class_source");
        _classDue = false;
        if (!ImGui.IsPopupOpen("##ui_class_source")) return;
        var view = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(view.WorkPos + view.WorkSize / 2, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(view.WorkSize * 0.6f, ImGuiCond.Appearing);
        if (!ImGui.BeginPopup("##ui_class_source")) return;
        ImGui.TextUnformatted($"{_className}  ({_overRef?.Name})");
        if (_classColours == null)
        {
            _classColours = new As2SyntaxHighlighter(_classCode.Document);
            _classCode.Highlighter = (line, _) => _classColours.ForLine(line, _classCode.Theme);
        }
        _classCode.Theme = LuaEditorThemeStore.Current;
        _classCode.Draw("##ui_class_text", new Vector2(-1, -1), ImGui.GetIO().DeltaTime);
        ImGui.EndPopup();
    }

    // ---- A picture of it, made by a copy of the menu out of sight

    private const double SampleTime = 1;
    private SwfGpuRenderer? _sampleGpu;
    private ImTextureRef _sampleImage;
    private MoviePlayer? _sample;
    private string? _sampleOf;
    private SwfLibrary? _sampleFrom;
    private bool _sampleShows;

    private void DrawSample(Attachable a, SwfLibrary from)
    {
        var size = new Vector2(Math.Max(64, MathF.Floor(ImGui.GetContentRegionAvail().X)), 120);
        if (_sampleOf != a.Name || !ReferenceEquals(_sampleFrom, from))
        {
            (_sampleOf, _sampleFrom, _sampleShows) = (a.Name, from, false);
            _sample = new MoviePlayer(from.Movie, _host!.ForPlayer(), _host.Fonts, from);
            try
            {
                _sample.Start();
                if (Game == Engine.Games.GameId.ACrackInTime && _overRef != null && _sample.Vm.GetMember(_sample.Root, "Init") is AsFunction)
                    _sample.Execute(CrackInTimeUi.StartScript(_overRef.Name, _sample.Vm.GetMember(_sample.Root, "Debug") is AsFunction, _host.Localize));
                _sample.Execute(a.Line);
            }
            catch (Exception e) when (e is As2Compiler.CompileException or As2.AssembleException or InvalidDataException) { _sample = null; }
        }
        if (_sample is { } player)
        {
            long start = Environment.TickCount64;
            while (player.Time < SampleTime && Environment.TickCount64 - start < 12) player.Frame(1 / Math.Max(1f, from.Movie.Fps));
            if (player.Time >= SampleTime)
            {
                _sample = null;
                var window = LunaWindow.Instance;
                _sampleGpu ??= new SwfGpuRenderer(window.GraphicsDevice);
                if (!_sampleGpu.Fits((int)size.X, (int)size.Y))
                {
                    if (_sampleGpu.Output is { } old) window.imGuiController.ReleaseImGuiBinding(old);
                    _sampleGpu.Resize((int)size.X, (int)size.Y);
                    _sampleImage = window.imGuiController.GetOrCreateImGuiBinding(window.GraphicsDevice.ResourceFactory, _sampleGpu.Output!);
                }
                var scene = new SwfScene();
                _sampleSize = size;
                string name = Regex.Match(a.Line, "attachMovie\\(\"[^\"]*\", \"([^\"]*)\"").Groups[1].Value;
                if (player.Root.Children.Values.FirstOrDefault(c => c.Name == name) is { } made && player.Draw(scene, made, size))
                {
                    _sampleGpu.Render(scene, (int)size.X, (int)size.Y, new Vector3(0.22f, 0.24f, 0.3f));
                    _sampleShows = true;
                }
            }
        }
        if (_sampleShows && _sampleGpu?.Output is { } output) ImGui.Image(_sampleImage, _sampleSize, Vector2.Zero, _sampleSize / new Vector2(output.Width, output.Height));
        else ImGui.TextDisabled(LM.Get(_sample != null ? "GUI_UiEditor_SampleWait" : "GUI_UiEditor_SampleEmpty"));
        // The pane was resized: drawn again once it is let go.
        if (_sample == null && _sampleShows && _sampleSize.X != size.X && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) _sampleOf = null;
    }

    private Vector2 _sampleSize;

    private void ReleaseSample()
    {
        if (_sampleGpu?.Output is { } output) LunaWindow.Instance.imGuiController.ReleaseImGuiBinding(output);
        _sampleGpu?.Dispose();
        _sampleGpu = null;
        _sampleOf = null;
        _sampleShows = false;
    }
}

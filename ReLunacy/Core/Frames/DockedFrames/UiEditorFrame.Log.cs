using System.Numerics;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>What the scripts write with trace() and get wrong while the menu runs.</summary>
public sealed partial class UiEditorFrame
{
    private const int ShownEntries = 400;

    private bool _showLog, _logGame, _logCommands, _logMessages = true, _logWarnings = true;
    private float _logHeight = 170f;
    private string _logFilter = "", _logRun = "";
    private int _logCount;

    /// <summary>From the movie being edited, not from the game's screen under it.</summary>
    private bool IsOwn(As2LogEntry e) => e.Script == null ? e.Kind is As2LogKind.Message or As2LogKind.Error : _scripts.Exists(s => ReferenceEquals(s.Tag, e.Script));

    /// <summary>A script line as it is in the source, given where it is in the script read back from its code.</summary>
    private int WrittenLine(Script s, int line) => Read(s) is { Original: { } original } source ? As2Keep.LineIn(source.Text, original.Text.ReplaceLineEndings("\n"), line) : line;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<As2LogEntry, LogPlace> _logPlaces = [];
    private sealed record LogPlace(Script? Script, int Line, string Text);

    /// <summary>Where an entry comes from in the source as written, and its text with the names used there.</summary>
    private LogPlace PlaceOf(As2LogEntry e) => _logPlaces.GetValue(e, _ =>
    {
        if (e.Script == null || _scripts.Find(s => ReferenceEquals(s.Tag, e.Script)) is not { } script || e.Line <= 0) return new LogPlace(null, 0, e.Text);
        if (Read(script) is not { Original: { } original } source) return new LogPlace(script, e.Line, e.Text);
        var names = new Dictionary<string, string>();
        int line = As2Keep.LineIn(source.Text, original.Text.ReplaceLineEndings("\n"), e.Line, names);
        string text = e.Kind == As2LogKind.Warning ? System.Text.RegularExpressions.Regex.Replace(e.Text, @"\bloc\d+\b", m => names.GetValueOrDefault(m.Value, m.Value)) : e.Text;
        return new LogPlace(script, line, text);
    });

    private void DrawLogButton()
    {
        int wrong = _player?.Vm.Log.Count(e => e.Kind >= As2LogKind.Warning && IsOwn(e)) ?? 0;
        ImGui.SameLine();
        if (wrong > 0) ImGui.PushStyleColor(ImGuiCol.Text, WarningText);
        Toggle(Icons.Terminal, "ui_log", ref _showLog);
        if (wrong > 0) ImGui.PopStyleColor();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(wrong > 0 ? LM.Get("GUI_UiEditor_LogWarnings", wrong) : LM.Get("GUI_UiEditor_Log"));
    }

    private void DrawLog()
    {
        if (_player == null) return;
        var log = _player.Vm.Log;
        ImGui.Checkbox(LM.Get("GUI_UiEditor_LogMessages"), ref _logMessages);
        Tip("GUI_UiEditor_LogMessagesTip");
        ImGui.SameLine();
        ImGui.Checkbox(LM.Get("GUI_UiEditor_LogProblems"), ref _logWarnings);
        ImGui.SameLine();
        ImGui.Checkbox(LM.Get("GUI_UiEditor_LogCommands"), ref _logCommands);
        Tip("GUI_UiEditor_LogCommandsTip");
        if (_over != null)
        {
            ImGui.SameLine();
            ImGui.Checkbox(LM.Get("GUI_UiEditor_LogGame"), ref _logGame);
            Tip("GUI_UiEditor_LogGameTip");
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160);
        ImGui.InputTextWithHint("##ui_log_filter", LM.Get("GUI_UiEditor_LogFilter"), ref _logFilter, 128);

        bool Shown(As2LogEntry e) => (e.Kind switch { As2LogKind.Message => _logMessages, As2LogKind.Command => _logCommands, _ => _logWarnings })
            && (_logGame || _over == null || IsOwn(e)) && (_logFilter.Length == 0 || e.Text.Contains(_logFilter, StringComparison.OrdinalIgnoreCase));
        // The latest ones.
        var entries = new List<As2LogEntry>();
        for (int i = log.Count - 1; i >= 0 && entries.Count < ShownEntries; i--) if (Shown(log[i])) entries.Add(log[i]);
        entries.Reverse();

        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Copy, "ui_log_copy")) ImGui.SetClipboardText(string.Join('\n', entries.Select(e => $"{e.Time:0.00}  {PlaceOf(e).Text}{(e.Count > 1 ? $"  x{e.Count}" : "")}{(PlaceOf(e) is { Script: { } s } w ? $"  ({s.Title}, {w.Line})" : "")}")));
        Tip("GUI_UiEditor_LogCopy");
        ImGui.SameLine();
        if (ImGuiPlus.IconButton(Icons.Trash, "ui_log_clear")) { _player.Vm.ClearLog(); entries.Clear(); }
        Tip("GUI_UiEditor_LogClear");

        if (ImGui.BeginChild("##ui_log_lines", new Vector2(0, -ImGui.GetFrameHeightWithSpacing())))
        {
            bool bottom = ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 2;
            if (entries.Count == 0) ImGui.TextDisabled(LM.Get("GUI_UiEditor_LogEmpty"));
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                // Reading a script's lines back takes a while: only for what is in view.
                if (!ImGui.IsRectVisible(new Vector2(1, ImGui.GetTextLineHeightWithSpacing()))) { ImGui.Dummy(new Vector2(1, ImGui.GetTextLineHeight())); continue; }
                ImGui.TextDisabled($"{e.Time,7:0.00}");
                ImGui.SameLine();
                var colour = e.Kind switch { As2LogKind.Error => ErrorText, As2LogKind.Warning => WarningText, As2LogKind.Command => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], _ => ImGui.GetStyle().Colors[(int)ImGuiCol.Text] };
                var at = PlaceOf(e);
                string text = at.Text.ReplaceLineEndings(" ");
                float x = ImGui.GetCursorPosX();
                ImGui.PushID(i);
                bool open = ImGui.Selectable("##line", false, ImGuiSelectableFlags.AllowDoubleClick);
                bool over = ImGui.IsItemHovered();
                ImGui.PopID();
                ImGui.SameLine(x);
                ImGui.TextColored(colour, text);
                if (e.Count > 1) { ImGui.SameLine(); ImGui.TextDisabled($"x{e.Count}"); }
                if (at.Script is { } from)
                {
                    ImGui.SameLine(0, 16);
                    ImGui.TextDisabled(LM.Get("GUI_UiEditor_PlaceLine", from.Title, at.Line));
                    if (open) { _pcode = false; _showScripts = true; OpenScript(from, at.Line); }
                }
                if (over && ImGui.CalcTextSize(text).X > ImGui.GetWindowWidth() - x) { ImGui.BeginTooltip(); ImGui.PushTextWrapPos(ImGui.GetFontSize() * 40); ImGui.TextUnformatted(at.Text); ImGui.PopTextWrapPos(); ImGui.EndTooltip(); }
            }
            if (bottom && log.Count != _logCount) ImGui.SetScrollHereY(1);
            _logCount = log.Count;
        }
        ImGui.EndChild();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##ui_log_run", LM.Get("GUI_UiEditor_LogRun"), ref _logRun, 1024, ImGuiInputTextFlags.EnterReturnsTrue) && _logRun.Trim() is { Length: > 0 } run)
        {
            RunLine(run.TrimEnd(';'));
            _logRun = "";
            ImGui.SetKeyboardFocusHere(-1);
        }
    }

    /// <summary>Runs a line in the menu, where the mod's own variables are, and shows what it gives.</summary>
    private void RunLine(string line)
    {
        var on = _player!.Own ?? _player.Root;
        try
        {
            try { _player.Execute($"trace({line});", on); }
            catch (As2Compiler.CompileException) { _player.Execute(line + ";", on); }
        }
        catch (Exception e) when (e is As2Compiler.CompileException or As2.AssembleException) { _player.Vm.Trace(e.Message); }
        _logMessages = true;
        _redraw = true;
    }
}

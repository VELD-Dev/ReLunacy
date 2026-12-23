using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>
/// Scripts open in another editor. The file and the script follow each other: a save there comes in, a change here is
/// written out. Files left from before are taken up again when their movie opens.
/// </summary>
public sealed partial class UiEditorFrame
{
    /// <param name="Text">What both sides last held; null when they differ and the user hasn't chosen.</param>
    private sealed record Outside(string Path, DateTime Written, string? Text);

    /// <summary>By draft key: P-code has its own file.</summary>
    private readonly Dictionary<string, Outside> _outside = [];
    private long _polledAt;

    private string OutsidePath(Script s, bool pcode)
    {
        string name = new(s.Title.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());
        return Path.Combine(Path.GetTempPath(), "ReLunacy", "scripts", Path.GetFileNameWithoutExtension(_movieName), name + (pcode ? ".txt" : ".as"));
    }

    // Beside each file, what it last held for both sides: tells a file edited since from one that only fell behind.
    private static string MarkOf(string path) => Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + ".synced");
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private void WriteOutside(string key, string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        Agree(key, path, text);
    }

    private void Agree(string key, string path, string text)
    {
        File.WriteAllText(MarkOf(path), Hash(text));
        _outside[key] = new Outside(path, File.GetLastWriteTimeUtc(path), text);
    }

    /// <summary>Takes up the files another editor may still have open for this movie.</summary>
    private void FindOutside()
    {
        _outside.Clear();
        foreach (var s in _scripts)
            foreach (bool pcode in (bool[])[false, true])
            {
                string path = OutsidePath(s, pcode), key = DraftKey(s, pcode);
                try
                {
                    if (!File.Exists(path) || _outside.Values.Any(o => o.Path == path)) continue;
                    string text = File.ReadAllText(path).ReplaceLineEndings("\n"), own = pcode ? As2.Disassemble(s.Tag.Body, s.Start).ReplaceLineEndings("\n") : Read(s).Text;
                    if (text != own && !pcode && Read(s).Original is { } original && Means(text, original) is { } code && code == own)
                    {
                        // The same script, with the comments and layout the movie doesn't keep.
                        _sources[s.Key] = new Source(s.Tag.Body, text, original);
                        own = text;
                    }
                    if (text == own) Agree(key, path, text);
                    else if (File.Exists(MarkOf(path)) && File.ReadAllText(MarkOf(path)) == Hash(text)) WriteOutside(key, path, own);
                    else _outside[key] = new Outside(path, File.GetLastWriteTimeUtc(path), null);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status = e.Message; }
            }
    }

    /// <summary>A source as it reads once compiled; null when it doesn't compile.</summary>
    private static string? Means(string text, As2Source original)
    {
        try { return As2Decompiler.Decompile(As2Compiler.Compile(text, original)).Text.ReplaceLineEndings("\n"); }
        catch (Exception e) when (e is As2Compiler.CompileException or As2.AssembleException or As2Decompiler.DecompileException or FormatException or OverflowException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or InvalidDataException) { return null; }
    }

    private void PollOutside()
    {
        long now = Environment.TickCount64;
        if (_outside.Count == 0 || now - _polledAt < 400) return;
        _polledAt = now;
        foreach (var (key, file) in _outside.ToList())
        {
            try
            {
                bool pcode = key.EndsWith("|p", StringComparison.Ordinal);
                if (!File.Exists(file.Path)) { _outside.Remove(key); continue; }
                if (_scripts.Find(s => s.Key == (pcode ? key[..^2] : key)) is not { } script) continue;
                var written = File.GetLastWriteTimeUtc(file.Path);
                if (written != file.Written)
                {
                    // Typed here too, and not applied: ask. A draft that is the file's last text is only one that didn't compile.
                    if (_drafts.TryGetValue(key, out string? draft) && draft != file.Text && File.ReadAllText(file.Path).ReplaceLineEndings("\n") != draft) _outside[key] = new Outside(file.Path, written, null);
                    else TakeIn(key, script, pcode);
                }
                // Not while it is being written here: only what was applied goes out.
                else if (file.Text != null && !_drafts.ContainsKey(key) && (pcode ? As2.Disassemble(script.Tag.Body, script.Start).ReplaceLineEndings("\n") : Read(script).Text) is var text && text != file.Text)
                    WriteOutside(key, file.Path, text);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status = e.Message; }
        }
    }

    /// <summary>Brings a file's text in as the script.</summary>
    private void TakeIn(string key, Script script, bool pcode)
    {
        var file = _outside[key];
        var written = File.GetLastWriteTimeUtc(file.Path);
        string text = File.ReadAllText(file.Path).ReplaceLineEndings("\n");
        // Caught between emptying the file and filling it.
        if (text.Length == 0) return;
        File.WriteAllText(MarkOf(file.Path), Hash(text));
        _outside[key] = new Outside(file.Path, written, text);
        if (!_drafts.ContainsKey(key) && text == (pcode ? As2.Disassemble(script.Tag.Body, script.Start).ReplaceLineEndings("\n") : Read(script).Text)) return;
        _drafts[key] = text;
        if (_open?.Key == script.Key && _pcode == pcode) ShowText(text);
        if (!Apply(script, pcode)) { _showScripts = true; return; }
        _status = LM.Get("GUI_UiEditor_OutsideTaken", script.Title, Path.GetFileName(file.Path));
        Changed();
        if (_preview) Reload(); else { _previewStale = true; _changedAt = Environment.TickCount64; }
    }

    /// <summary>Asks which to keep where a file from before isn't what the movie has.</summary>
    private void DrawOutside()
    {
        foreach (var (key, file) in _outside.Where(o => o.Value.Text == null).ToList())
        {
            bool pcode = key.EndsWith("|p", StringComparison.Ordinal);
            if (_scripts.Find(s => s.Key == (pcode ? key[..^2] : key)) is not { } script) continue;
            ImGui.PushID(key);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(WarningText, $"{Icons.Warning}  {LM.Get("GUI_UiEditor_OutsideDiffers", script.Title, file.Written.ToLocalTime().ToString("g"))}");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(file.Path);
            ImGui.SameLine();
            try
            {
                if (ImGui.SmallButton(LM.Get("GUI_UiEditor_OutsideUse"))) TakeIn(key, script, pcode);
                ImGui.SameLine();
                if (ImGui.SmallButton(LM.Get("GUI_UiEditor_OutsideKeep")))
                {
                    File.Copy(file.Path, $"{file.Path}.{DateTime.Now:yyyyMMdd-HHmmss}.bak", true);
                    WriteOutside(key, file.Path, pcode ? As2.Disassemble(script.Tag.Body, script.Start).ReplaceLineEndings("\n") : Read(script).Text);
                }
                Tip("GUI_UiEditor_OutsideKeepTip");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status = e.Message; }
            ImGui.PopID();
        }
    }

    /// <summary>Opens the script in another editor.</summary>
    private void OpenOutside(string command)
    {
        if (_open == null) return;
        try
        {
            string path = OutsidePath(_open, _pcode);
            WriteOutside(DraftKey(_open), path, _code.Document.GetText().ReplaceLineEndings("\n"));
            var start = command.Length > 0 ? new ProcessStartInfo(command) { UseShellExecute = false } : new ProcessStartInfo(path) { UseShellExecute = true };
            if (command.Length > 0) start.ArgumentList.Add(path);
            Process.Start(start);
            _status = path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { _status = e.Message; }
    }
}

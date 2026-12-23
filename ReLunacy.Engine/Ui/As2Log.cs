namespace ReLunacy.Engine.Ui;

public enum As2LogKind { Message, Command, Warning, Error }

/// <summary>Something a script wrote, asked for or got wrong while the menu ran.</summary>
public sealed class As2LogEntry
{
    private readonly ScriptSite _site;
    private readonly Func<string, string> _text;
    private string? _said;
    private int _line = -1;

    internal As2LogEntry(double time, As2LogKind kind, ScriptSite site, Func<string, string> text) => (Time, Kind, _site, _text) = (time, kind, site, text);

    public double Time { get; }
    public As2LogKind Kind { get; }
    public int Count { get; internal set; } = 1;
    /// <summary>The script it comes from; null for what the game or the editor runs.</summary>
    public SwfTag? Script => _site.Script;
    /// <summary>Read from the script only when shown: naming the object means reading the code back.</summary>
    public string Text => _said ??= _text(As2Placement.OwnerAt(_site) ?? "the object");
    /// <summary>The line in the script as read back from its code; 0 when unknown.</summary>
    public int Line => _line >= 0 ? _line : _line = As2Placement.LineAt(_site);
    public override string ToString() => Text;
}

public sealed partial class As2Vm
{
    public readonly List<As2LogEntry> Log = [];
    private readonly Dictionary<(byte[]? Body, int At, string What), As2LogEntry> _warned = [];

    public void ClearLog()
    {
        Log.Clear();
        _warned.Clear();
    }

    public void Trace(string s) => Write(As2LogKind.Message, s);

    internal void Write(As2LogKind kind, string text)
    {
        var site = Here();
        if (Log.Count > 0 && Log[^1] is var last && last.Kind == kind && ReferenceEquals(last.Script, site.Script) && last.Text == text) { last.Count++; return; }
        Add(new As2LogEntry(Player.Time, kind, site, _ => text));
    }

    /// <summary>Flash lets these pass without a word. Said once for each line, and counted.</summary>
    /// <param name="text">Given the object the line is about, as written.</param>
    internal void Warn(string what, Func<string, string> text)
    {
        var site = Here();
        var key = (site.Body, site.Offset, what);
        if (_warned.TryGetValue(key, out var has)) { has.Count++; return; }
        Add(_warned[key] = new As2LogEntry(Player.Time, As2LogKind.Warning, site, text));
    }

    /// <summary>For an exception filter: runs while the failing script is still on the stack.</summary>
    private bool Failed(Exception e)
    {
        Write(As2LogKind.Error, e.Message);
        return true;
    }

    private void Add(As2LogEntry entry)
    {
        if (Log.Count > 2000) { Log.RemoveRange(0, 500); _warned.Clear(); }
        Log.Add(entry);
    }

    private ScriptSite Here() => _calls.Count == 0 ? default : new ScriptSite(_calls[^1].Script, _calls[^1].Body, _calls[^1].At);

    private static bool Placing(string name) => name is "_x" or "_y" or "_width" or "_height" or "_xscale" or "_yscale" or "_alpha" or "_rotation";

    private void SetChecked(object? owner, string name, object? value)
    {
        if (owner is not AsObject o)
        {
            if (owner is null or AsUndefined) Warn(name, at => $"{name} isn't set: {at} doesn't exist");
            return;
        }
        if (o is DisplayNode && Placing(name) && double.IsNaN(Number(value))) Warn(name, at => $"{at}.{name} is given {Show(value)}, not a number");
        o.Set(this, name, value);
    }

    private object? CallChecked(object? o, string name, object?[] args)
    {
        if (o is AsSuper) return CallMethod(o, name, args);
        if (GetMember(o, name) is AsFunction f) return f.Call(this, o, args, (o as AsObject)?.Holder(name));
        // Removing what isn't there is how scripts tidy up.
        if (name is "removeMovieClip" or "unloadMovie" or "removeTextField") return AsUndefined.Value;
        if (o is null or AsUndefined) Warn(name, at => $"{name}() isn't called: {at} doesn't exist");
        else Warn(name, at => $"{at} has no function {name}()");
        return AsUndefined.Value;
    }

    /// <summary>A depth given to what makes an object; says when it isn't one, or when another object is there.</summary>
    private int DepthOf(MovieClip clip, string call, string name, object?[] args, int index)
    {
        object? given = index < args.Length ? args[index] : AsUndefined.Value;
        if (double.IsNaN(Number(given)))
        {
            string place = index == 2 && call == "attachMovie" ? "third" : "second";
            Warn(call, _ => index >= args.Length ? $"{call} \"{name}\": no depth is given, a number in {place} place" : $"{call} \"{name}\": the {place} value is its depth, a number, not {Show(given)}");
        }
        int depth = Int(given);
        if (clip.Children.TryGetValue(depth, out var there) && there.Name != name && there.Name.Length > 0)
        {
            string gone = there.Name;
            Warn(call + name, _ => $"\"{name}\" replaces \"{gone}\": both have depth {depth}");
        }
        return depth;
    }

    /// <summary>A value as the log shows it: what lists and objects hold too.</summary>
    public string Show(object? v, int deep = 0)
    {
        switch (v)
        {
            case string s: return deep == 0 ? s : $"\"{s}\"";
            case DisplayNode n: return n.Path;
            case AsFunction: return "function";
            case AsArray a: return deep > 2 ? "[...]" : Short("[" + string.Join(", ", a.Items.Take(40).Select(x => Show(x, deep + 1))) + (a.Items.Count > 40 ? ", ..." : "") + "]");
            case AsObject o when o.Keys().Any(): return deep > 2 ? "{...}" : Short("{" + string.Join(", ", o.Keys().Take(40).Select(k => $"{k}: {Show(o.Get(this, k), deep + 1)}")) + "}");
            case null: return "null";
            default: return String(v);
        }
        static string Short(string s) => s.Length > 1000 ? s[..1000] + "..." : s;
    }
}

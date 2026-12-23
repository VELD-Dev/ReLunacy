using System.Globalization;

namespace ReLunacy.Engine.Ui;

public enum As2Kind { Keyword, Class, Function, Method, Field, Object, Local, Parameter, Text, Setting }

/// <summary>Something that can be written at the caret.</summary>
/// <param name="Detail">Its parameters, type or value now.</param>
public sealed record As2Item(string Name, As2Kind Kind, string Detail = "", string? Note = null, string? Insert = null);

/// <summary>The call the caret is in, and which of its parameters.</summary>
public sealed record As2Call(string Name, string[] Params, int Index, string? Note);

/// <summary>The game's menu as it runs now, and what in it a script calls "this".</summary>
public sealed record As2Live(MoviePlayer Player, MovieClip? Self);

/// <summary>
/// Reads a script being written, broken or not, and says what can come next. What an expression is comes from the script,
/// from what the movies' other scripts define, and from the objects of the running menu.
/// </summary>
public sealed class As2Assist
{
    private enum K { Word, Text, Number, Sign, Comment }
    /// <param name="End">One past its last column. A string or comment that goes on to the next line ends with its line.</param>
    private readonly record struct Tok(K Kind, string Text, int Line, int Start, int End);

    /// <summary>What an expression is: an object of a class, the class itself, or an object of the running menu.</summary>
    private sealed record Type(string? Class, bool Static = false, AsObject? Live = null, bool Root = false);

    private sealed record Declared(string Name, As2Kind Kind, int At, int From, int To, int ValueFrom, int ValueTo, string? Params, string? Word);
    private sealed record Around(int From, int To, string? Class, int Owner);

    private readonly List<Tok> _all = [], _toks = [];
    private readonly List<Declared> _declared = [];
    private readonly List<Around> _functions = [];
    private readonly Dictionary<string, As2Knowledge.ClassInfo> _classes = [];
    private readonly Dictionary<string, string> _made = [];
    private readonly HashSet<string> _set = [];
    private readonly int[] _match;
    private readonly As2Knowledge[] _known;
    private readonly As2Knowledge? _own, _over;
    private readonly As2Live? _live;

    /// <param name="own">The edited movie's scripts.</param>
    /// <param name="over">The game screen it is loaded on.</param>
    public As2Assist(string text, As2Knowledge? own, As2Knowledge? over = null, As2Live? live = null)
    {
        _own = own;
        _over = over;
        _live = live;
        _known = new[] { own, over }.OfType<As2Knowledge>().ToArray();
        Lex(text);
        _toks.AddRange(_all.Where(t => t.Kind != K.Comment));
        _match = new int[_toks.Count];
        Array.Fill(_match, -1);
        var open = new Stack<int>();
        for (int i = 0; i < _toks.Count; i++)
        {
            if (Is(i, "(") || Is(i, "[") || Is(i, "{")) open.Push(i);
            else if (Is(i, ")") || Is(i, "]") || Is(i, "}"))
            {
                string other = _toks[i].Text switch { ")" => "(", "]" => "[", _ => "{" };
                // A bracket left open inside is passed over.
                if (!open.Any(o => _toks[o].Text == other)) continue;
                while (_toks[open.Peek()].Text != other) open.Pop();
                int at = open.Pop();
                _match[at] = i;
                _match[i] = at;
            }
        }
        Declarations();
    }

    // ---- Reading ------------------------------------------------------------------------------------------------------

    private void Lex(string text)
    {
        int line = 0;
        bool comment = false;
        foreach (string s in text.ReplaceLineEndings("\n").Split('\n'))
        {
            int i = 0;
            while (i < s.Length)
            {
                int from = i;
                char c = s[i];
                if (comment || c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    int close = s.IndexOf("*/", comment ? i : i + 2, StringComparison.Ordinal);
                    comment = close < 0;
                    i = close < 0 ? s.Length : close + 2;
                    _all.Add(new Tok(K.Comment, "", line, from, comment ? int.MaxValue : i));
                    continue;
                }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { _all.Add(new Tok(K.Comment, "", line, from, int.MaxValue)); break; }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c is '"' or '\'')
                {
                    for (i++; i < s.Length && s[i] != c; i++) if (s[i] == '\\') i++;
                    bool closed = i < s.Length;
                    i = Math.Min(s.Length, i);
                    _all.Add(new Tok(K.Text, s[(from + 1)..i], line, from, closed ? ++i : int.MaxValue));
                    continue;
                }
                if (char.IsDigit(c)) { while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.')) i++; _all.Add(new Tok(K.Number, s[from..i], line, from, i)); continue; }
                if (Letter(c)) { while (i < s.Length && (Letter(s[i]) || char.IsDigit(s[i]))) i++; _all.Add(new Tok(K.Word, s[from..i], line, from, i)); continue; }
                i++;
                // Kept whole so that == isn't taken for an assignment.
                while (i < s.Length && "=<>!&|+-".Contains(c) && "=&|+-<>".Contains(s[i]) && (s[i] == '=' || s[i] == c) && i - from < 3) i++;
                _all.Add(new Tok(K.Sign, s[from..i], line, from, i));
            }
            line++;
        }
    }

    private static bool Letter(char c) => char.IsLetter(c) || c is '_' or '$';
    private bool Is(int i, string sign) => i >= 0 && i < _toks.Count && _toks[i].Kind == K.Sign && _toks[i].Text == sign;
    private bool Word(int i, string word) => i >= 0 && i < _toks.Count && _toks[i].Kind == K.Word && _toks[i].Text == word;
    private bool Word(int i) => i >= 0 && i < _toks.Count && _toks[i].Kind == K.Word;
    private bool Name(int i) => Word(i) && !As2Builtins.Keywords.Contains(_toks[i].Text);

    /// <summary>The index of a statement's value end: before the ; or , or the bracket around it, or where the line stops going on.</summary>
    private int ValueEnd(int from)
    {
        int i = from;
        for (; i < _toks.Count; i++)
        {
            if (Is(i, ";") || Is(i, ",") || Is(i, ")") || Is(i, "]") || Is(i, "}")) break;
            if (i > from && _toks[i].Line > _toks[i - 1].Line && Word(i) && (Word(i - 1) || _toks[i - 1].Kind != K.Sign || Is(i - 1, ")") || Is(i - 1, "]") || Is(i - 1, "}"))) break;
            if (_match[i] > i) i = _match[i];
        }
        return i - 1;
    }

    private void Declarations()
    {
        // Classes and functions first: what they are around decides who sees what is declared in them.
        for (int i = 0; i < _toks.Count; i++)
        {
            if (!Word(i, "function")) continue;
            int open = Name(i + 1) || Word(i + 1) ? i + 2 : i + 1;
            if (!Is(open, "(") || _match[open] < 0) continue;
            int body = _match[open] + 1;
            if (Is(body, ":")) body += 2;
            if (!Is(body, "{")) continue;
            // thing.onEnterFrame = function() { }: "this" in it is thing.
            int owner = Is(i - 1, "=") && Word(i - 2) && Is(i - 3, ".") ? i - 4 : -1;
            _functions.Add(new Around(i, _match[body] < 0 ? _toks.Count : _match[body], null, owner));
        }
        for (int i = 0; i < _toks.Count; i++)
        {
            if (!Word(i, "class") || !Name(i + 1)) continue;
            int at = i + 2;
            string name = _toks[i + 1].Text;
            while (Is(at, ".") && Word(at + 1)) { name += "." + _toks[at + 1].Text; at += 2; }
            string? parent = null;
            if (Word(at, "extends")) { parent = _toks.ElementAtOrDefault(at + 1).Text; at += 2; while (Is(at, ".") && Word(at + 1)) { parent += "." + _toks[at + 1].Text; at += 2; } }
            if (!Is(at, "{")) continue;
            int end = _match[at] < 0 ? _toks.Count : _match[at];
            var info = new As2Knowledge.ClassInfo(name, parent, [], []);
            _classes[name] = info;
            for (int f = 0; f < _functions.Count; f++) if (_functions[f].From > at && _functions[f].To < end && _functions[f].Owner < 0 && _functions[f].Class == null) _functions[f] = _functions[f] with { Class = name };
            for (int j = at + 1; j < end; j++)
            {
                bool fixedOn = Word(j - 1, "static") || Word(j - 2, "static");
                if (Word(j, "function") && Word(j + 1) && Is(j + 2, "(") && _match[j + 2] > 0)
                {
                    if (_toks[j + 1].Text != name) (fixedOn ? info.Statics : info.Members).Add(new(_toks[j + 1].Text, Params(j + 2), null));
                    int body = _match[j + 2] + 1;
                    if (Is(body, ":")) body += 2;
                    if (Is(body, "{") && _match[body] > 0) j = _match[body];
                }
                else if (Word(j, "var") && Name(j + 1)) (fixedOn ? info.Statics : info.Members).Add(new(_toks[j + 1].Text, null, null));
            }
            for (int j = at + 1; j < end; j++)
                if (Word(j, "this") && Is(j + 1, ".") && Name(j + 2) && Is(j + 3, "=") && !_toks[j + 2].Text.StartsWith('_') && !info.Members.Exists(m => m.Name == _toks[j + 2].Text))
                    info.Members.Add(new(_toks[j + 2].Text, null, null));
        }

        for (int i = 0; i < _toks.Count; i++)
        {
            if (Word(i, "function"))
            {
                int open = Word(i + 1) ? i + 2 : i + 1;
                if (!Is(open, "(")) continue;
                if (Name(i + 1)) Add(_toks[i + 1].Text, As2Kind.Function, i, -1, -1, _match[open] > 0 ? Params(open) : "", null);
                if (_match[open] < 0) continue;
                for (int p = open + 1; p < _match[open]; p++)
                    if (Name(p) && !Is(p - 1, ":") && !Is(p - 1, ".")) Add(_toks[p].Text, As2Kind.Parameter, p, -1, -1, null, Is(p + 1, ":") && Word(p + 2) ? _toks[p + 2].Text : null, i);
            }
            else if (Word(i, "var"))
            {
                for (int v = i + 1; Name(v);)
                {
                    int at = v;
                    string? word = null;
                    if (Is(at + 1, ":") && Word(at + 2)) { word = _toks[at + 2].Text; at += 2; }
                    int to = at;
                    bool given = Is(at + 1, "=");
                    if (given) to = ValueEnd(at + 2);
                    bool function = given && Word(at + 2, "function");
                    int open = function ? (Is(at + 3, "(") ? at + 3 : at + 4) : -1;
                    Add(_toks[v].Text, function ? As2Kind.Function : As2Kind.Local, v, given ? at + 2 : -1, given ? to : -1, function && Is(open, "(") && _match[open] > 0 ? Params(open) : null, word);
                    if (Word(v + 1, "in")) break;
                    if (!Is(to + 1, ",")) break;
                    v = to + 2;
                }
            }
            else if (Name(i) && Is(i + 1, "=") && !Is(i - 1, "."))
            {
                _set.Add(_toks[i].Text);
                if (!_declared.Exists(d => d.Name == _toks[i].Text) && !Word(i - 1, "var")) _declared.Add(new Declared(_toks[i].Text, As2Kind.Local, i, 0, _toks.Count, i + 2, ValueEnd(i + 2), null, null));
            }
            else if (Name(i) && Is(i - 1, ".") && Is(i + 1, "=")) _set.Add(_toks[i].Text);
            else if (Name(i) && Is(i + 1, ":")) _set.Add(_toks[i].Text);
            else if (Is(i, "(") && Word(i - 1) && _toks[i - 1].Text is "attachMovie" or "createEmptyMovieClip" or "createTextField")
            {
                bool attach = _toks[i - 1].Text == "attachMovie";
                int name = i + 1;
                string? type = attach ? _toks.ElementAtOrDefault(name).Kind == K.Text ? ClassOf(_toks[name].Text) : null : _toks[i - 1].Text == "createTextField" ? "TextField" : "MovieClip";
                if (attach) name = ValueEnd(name) + 2;
                if (type == null || name >= _toks.Count || _toks[name].Kind != K.Text) continue;
                string key = Is(name + 1, "+") ? _toks[name].Text + "*" : _toks[name].Text;
                _made[key] = type;
                _set.Add(key);
            }
        }
        foreach (var c in _classes.Values) foreach (var m in c.Members.Concat(c.Statics)) _set.Add(m.Name);

        void Add(string name, As2Kind kind, int at, int from, int to, string? list, string? word, int function = -1)
        {
            // A function's own parameters, or the innermost function around.
            var around = function >= 0 ? _functions.Find(f => f.From == function) : Innermost(at, kind == As2Kind.Function && from < 0);
            _declared.Add(new Declared(name, kind, at, around?.From ?? 0, around?.To ?? _toks.Count, from, to, list, word));
        }
    }

    private Around? Innermost(int at, bool outside = false) => _functions.Where(f => f.From < at + (outside ? 0 : 1) && at <= f.To).OrderBy(f => f.To - f.From).FirstOrDefault();

    private string Params(int open)
    {
        var list = new List<string>();
        for (int p = open + 1; p < _match[open]; p++) if (Word(p) && !Is(p - 1, ":") && !Is(p - 1, ".")) list.Add(_toks[p].Text);
        return string.Join(", ", list);
    }

    private string ClassOf(string symbol) => _known.SelectMany(k => k.Symbols).FirstOrDefault(s => s.Name == symbol) is { Class: { } type } ? type : "MovieClip";

    // ---- What an expression is ------------------------------------------------------------------------------------------

    private const int Deep = 24;

    /// <summary>The expression that ends at a token.</summary>
    private Type? TypeAt(int i, int deep = 0)
    {
        if (i < 0 || i >= _toks.Count || deep > Deep) return null;
        var t = _toks[i];
        switch (t.Kind)
        {
            case K.Text: return new Type("String");
            case K.Number: return new Type("Number");
            // After a line left at its dot.
            case K.Word when t.Text is "_root" or "_global" or "this": return Named(t.Text, i, deep);
            case K.Word when Is(i - 1, "."): return TypeAt(i - 2, deep + 1) is { } owner ? Member(owner, t.Text) : MadeType(t.Text);
            case K.Word when Word(i - 1, "new"): return new Type(t.Text);
            case K.Word: return Named(t.Text, i, deep);
        }
        if (_match[i] is var j && j >= 0 && j < i)
        {
            if (t.Text == ")")
            {
                if (!Word(j - 1)) return Is(j - 1, "]") ? null : TypeAt(i - 1, deep + 1);
                string called = _toks[j - 1].Text;
                if (Is(j - 2, ".")) return Returned(TypeAt(j - 3, deep + 1), called, j);
                return Word(j - 2, "new") ? new Type(called) : As2Builtins.Keywords.Contains(called) ? null : Returned(null, called, j);
            }
            if (t.Text == "]")
            {
                bool index = Word(j - 1) && !As2Builtins.Keywords.Except(["this"]).Contains(_toks[j - 1].Text) || Is(j - 1, ")") || Is(j - 1, "]");
                if (!index) return new Type("Array");
                if (_toks[j + 1].Kind == K.Text)
                {
                    string key = _toks[j + 1].Text + (i == j + 2 ? "" : "*");
                    return TypeAt(j - 1, deep + 1) is { } of ? Member(of, key) : MadeType(key);
                }
                return TypeAt(j - 1, deep + 1) is { Live: AsArray { Items: [var first, ..] } } ? OfValue(first) : null;
            }
            if (t.Text == "}") return Word(j - 1, "function") || Is(j - 1, ")") ? new Type("Function") : new Type("Object");
        }
        return null;
    }

    private Type? Returned(Type? owner, string called, int open)
    {
        if (called == "attachMovie" && _toks.ElementAtOrDefault(open + 1) is { Kind: K.Text } symbol) return new Type(ClassOf(symbol.Text));
        var list = owner?.Class != null && (owner.Static ? As2Builtins.Statics : As2Builtins.Members).TryGetValue(owner.Class, out var own) ? own : null;
        var entry = (list ?? (owner == null ? As2Builtins.Functions : []))?.Find(e => e.Name == called)
            ?? (called is "attachMovie" or "createEmptyMovieClip" or "createTextField" or "toUpperCase" or "toLowerCase" or "split" or "substr" or "substring"
                ? As2Builtins.Members.Values.SelectMany(m => m).First(e => e.Name == called) : null);
        return entry?.Type is { } type and not "Object" ? new Type(type) : null;
    }

    private Type? Named(string name, int at, int deep)
    {
        if (name == "this") return This(at, deep);
        if (name is "_root" or "_level0") return new Type("MovieClip", Live: _live?.Player.Root, Root: true);
        if (name == "_global") return new Type("_global", true, _live?.Player.Vm.Global);
        if (name is "true" or "false") return new Type("Boolean");
        if (name == "_parent") return This(at, deep) is { } self ? Member(self, name) : new Type("MovieClip");
        if (Seen(name, at) is { } declared)
        {
            if (declared.Word != null) return new Type(declared.Word);
            if (declared.Kind == As2Kind.Function) return new Type("Function");
            if (declared.ValueFrom >= 0 && declared.ValueTo >= declared.ValueFrom && declared.ValueTo < at && Whole(declared.ValueFrom, declared.ValueTo) && TypeAt(declared.ValueTo, deep + 1) is { } value) return value;
            // Set once the menu runs.
            return _live?.Self is { } clip && declared.From == 0 ? Member(new Type("MovieClip", Live: clip), name) : null;
        }
        if (ClassInfo(name) != null || As2Builtins.Statics.ContainsKey(name) || As2Builtins.Members.ContainsKey(name)) return new Type(name, true);
        return This(at, deep) is { } me ? Member(me, name) : null;
    }

    /// <summary>One value, not a sum or a comparison; of a choice, the last.</summary>
    private bool Whole(int from, int to)
    {
        for (int i = from; i <= to; i++)
        {
            if (_match[i] > i) { i = _match[i]; continue; }
            if (_toks[i].Kind == K.Sign && _toks[i].Text is not ("." or "?" or ":" or ")" or "]" or "}") && !(_toks[i].Text == "+" && _toks[to].Kind == K.Text)
                && !(_toks[i].Text is "==" or "!=" or "===" or "!==" or "&&" or "||" or "<" or ">" or "<=" or ">=" && _toks.GetRange(i, to - i + 1).Exists(t => t is { Kind: K.Sign, Text: "?" }))) return false;
        }
        return true;
    }

    public static bool IsKeyword(string name) => As2Builtins.Keywords.Contains(name);

    /// <summary>Every place a function's local or parameter is written, for renaming it; empty for anything else.</summary>
    public List<(int Line, int Start, int End)> Uses(int line, int column)
    {
        int at = _toks.FindIndex(t => t.Kind == K.Word && t.Line == line && t.Start <= column && column <= t.End);
        if (at < 0 || Is(at - 1, ".") || Seen(_toks[at].Text, at) is not { Kind: As2Kind.Local or As2Kind.Parameter } owner || owner.From == 0) return [];
        var found = new List<(int, int, int)>();
        for (int i = owner.From; i <= Math.Min(owner.To, _toks.Count - 1); i++)
            if (Word(i, owner.Name) && !Is(i - 1, ".") && !(Is(i + 1, ":") && (Is(i - 1, "{") || Is(i - 1, ","))) && Seen(owner.Name, i) is { } same && same.From == owner.From) found.Add((_toks[i].Line, _toks[i].Start, _toks[i].End));
        return found;
    }

    private Declared? Seen(string name, int at) => _declared.Where(d => d.Name == name && d.From <= at && at <= d.To).OrderBy(d => d.To - d.From).ThenBy(d => d.At > at).ThenByDescending(d => d.At).FirstOrDefault();

    private Type? This(int at, int deep)
    {
        for (var f = Innermost(at); f != null; f = _functions.Where(o => o.From < f.From && o.To > f.To).OrderBy(o => o.To - o.From).FirstOrDefault())
        {
            if (f.Owner >= 0) return TypeAt(f.Owner, deep + 1);
            if (f.Class != null) return new Type(f.Class);
        }
        return new Type("MovieClip", Live: _live?.Self);
    }

    private As2Knowledge.ClassInfo? ClassInfo(string? name) =>
        name == null ? null : _classes.GetValueOrDefault(name) ?? _known.Select(k => k.Classes.GetValueOrDefault(name) ?? k.Classes.Values.FirstOrDefault(c => c.Name.EndsWith("." + name, StringComparison.Ordinal))).FirstOrDefault(c => c != null);

    /// <summary>A class and those it extends; the language's own name of the last.</summary>
    private (List<As2Knowledge.ClassInfo> Chain, string? Base) Chain(string? name)
    {
        var chain = new List<As2Knowledge.ClassInfo>();
        while (ClassInfo(name) is { } info && !chain.Contains(info)) { chain.Add(info); name = info.Base ?? "Object"; }
        return (chain, name);
    }

    private Type? Member(Type of, string name)
    {
        string plain = name.TrimEnd('*');
        if (of.Live is { } live)
        {
            if (name == "_parent" && live is DisplayNode { Parent: { } parent }) return OfValue(parent);
            if (live is MovieClip clip && (clip.Children.Values.FirstOrDefault(c => c.Name == name) ?? (plain != name ? clip.Children.Values.FirstOrDefault(c => c.Name.StartsWith(plain, StringComparison.Ordinal)) : null)) is { } child) return OfValue(child);
            if (live.Holder(name)?.Slots.GetValueOrDefault(name) is { Getter: null, Value: { } value and not AsUndefined }) return OfValue(value);
            if (live is AsArray && plain.Length == 0) return null;
        }
        var (chain, builtin) = Chain(of.Class);
        foreach (var c in chain)
            if ((of.Static ? c.Statics : c.Members).Find(m => m.Name == name) is { } member) { if (member.Params != null) return new Type("Function"); if (member.Type != null) return new Type(member.Type); break; }
        if (builtin != null && (of.Static ? As2Builtins.Statics : As2Builtins.Members).GetValueOrDefault(builtin)?.Find(e => e.Name == name) is { } entry)
            return entry.Params != null ? new Type("Function") : entry.Type is { } type and not "Object" ? new Type(type) : null;
        if (MadeType(name) is { } made) return made;
        if (of.Root || of.Live == null) foreach (var k in _known) if (k.Root.TryGetValue(name, out var root) && root.Type != null) return new Type(root.Type);
        return null;
    }

    /// <summary>By the name it is made with somewhere: "option_3" is one of "option_*".</summary>
    private Type? MadeType(string name)
    {
        foreach (var made in _known.Select(k => k.Made).Prepend(_made))
        {
            if (made.TryGetValue(name, out var type)) return new Type(type);
            string stem = name.TrimEnd('*', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            if (stem.Length > 0 && stem != name && made.TryGetValue(stem + "*", out type)) return new Type(type);
        }
        return null;
    }

    private Type? OfValue(object? value) => value switch
    {
        MovieClip c => new Type(ScriptClass(c) ?? "MovieClip", Live: c),
        TextField t => new Type("TextField", Live: t),
        AsArray a => new Type("Array", Live: a),
        AsFunction f => ClassInfo(_known.SelectMany(k => k.Classes.Keys).FirstOrDefault(n => ReferenceEquals(_live?.Player.Vm.Global.Slots.GetValueOrDefault(n)?.Value, f))) is { } c ? new Type(c.Name, true, f) : new Type("Function", Live: f),
        AsObject o => new Type(As2Builtins.Members.ContainsKey(o.ClassName) ? o.ClassName : "Object", Live: o),
        string => new Type("String"), double => new Type("Number"), bool => new Type("Boolean"), _ => null,
    };

    private string? ScriptClass(MovieClip c) => c.CharacterId > 0 && c.Library.Exports.TryGetValue(c.CharacterId, out var symbol) && ClassOf(symbol) is var type && type != "MovieClip" ? type : null;

    // ---- Members --------------------------------------------------------------------------------------------------------

    private List<As2Item> Members(Type of)
    {
        var items = new List<As2Item>();
        var seen = new HashSet<string>();
        void Add(As2Item item) { if (seen.Add(item.Name)) items.Add(item); }
        if (of.Live is MovieClip clip)
            foreach (var child in clip.Children.Values.Reverse())
                if (Plain(child.Name)) Add(new As2Item(child.Name, As2Kind.Object, child is TextField t ? "TextField" : child is MovieClip c ? ScriptClass(c) ?? (c.CharacterId > 0 ? c.Library.Exports.GetValueOrDefault(c.CharacterId) : null) ?? "MovieClip" : "Shape", child is TextField { Text.Length: > 0 } field ? $"\"{Short(field.Text)}\"" : null));
        var (chain, builtin) = Chain(of.Class);
        foreach (var c in chain)
        {
            foreach (var m in of.Static ? c.Statics : c.Members) if (Plain(m.Name)) Add(Item(m.Name, m.Params, m.Type, c.Name, true));
            if (of.Static) break;
        }
        if (of.Live is { } live && live is not AsArray)
        {
            int hops = 0;
            for (AsObject? p = live; p != null && hops++ < 16; p = p.Proto)
            {
                if (ReferenceEquals(p, _live!.Player.Vm.ClipProto) || ReferenceEquals(p, _live.Player.Vm.ObjectProto) || ReferenceEquals(p, _live.Player.Vm.FunctionProto) || ReferenceEquals(p, _live.Player.Vm.TextFieldProto)) break;
                foreach (var (name, slot) in p.Slots)
                {
                    if (!Plain(name) || name is "constructor" or "prototype" || of.Class == "_global" && slot.Hidden && As2Builtins.Functions.Exists(f => f.Name == name)) continue;
                    Add(slot.Value is AsScript f ? new As2Item(name, As2Kind.Function, $"({Parameters(name, f)})") : slot.Value is AsFunction ? new As2Item(name, As2Kind.Function, "()") : new As2Item(name, As2Kind.Field, Show(slot)));
                }
            }
        }
        if (of.Root)
            foreach (var k in _known.Where(k => _over == null || k == _over)) foreach (var info in k.Root.Values) if (Plain(info.Name)) Add(Item(info.Name, info.Params, info.Type, k.Movie, false));
        if (builtin != null)
        {
            foreach (var e in (of.Static ? As2Builtins.Statics : As2Builtins.Members).GetValueOrDefault(builtin) ?? []) Add(Item(e, true));
            if (!of.Static && builtin is not ("Object" or "String" or "Number" or "Boolean" or "MovieClip" or "TextField")) foreach (var e in As2Builtins.Members["Object"].Where(e => e.Params != null).Take(2)) Add(Item(e, true));
        }
        return items;
    }

    private string Parameters(string name, AsScript f)
    {
        // Compiled functions forget the names of the parameters they leave alone.
        if (!f.Code.Params.Any(p => p.Length == 0) && !f.Code.Params.All(p => p.StartsWith("loc", StringComparison.Ordinal))) return string.Join(", ", f.Code.Params);
        return _known.Select(k => k.Functions.GetValueOrDefault(name)?.Params).FirstOrDefault(p => p != null) ?? string.Join(", ", f.Code.Params);
    }

    private static As2Item Item(As2Builtins.Entry e, bool member) => new(e.Name, e.Params != null ? member ? As2Kind.Method : As2Kind.Function : As2Kind.Field, (e.Params != null ? $"({e.Params})" : "") + (e.Type != null ? $": {e.Type}" : ""), e.Note);
    private static As2Item Item(string name, string? list, string? type, string from, bool member) => new(name, list != null ? member ? As2Kind.Method : As2Kind.Function : As2Kind.Field, (list != null ? $"({list})" : "") + (type != null ? $": {type}" : ""), from);

    private static bool Plain(string name) => name.Length > 0 && Letter(name[0]) && name.All(c => Letter(c) || char.IsDigit(c)) && name != "__OnEnterFrameBeacon";
    private static string Short(string s) => (s.Length > 40 ? s[..40] + "..." : s).ReplaceLineEndings(" ");

    private static string Show(AsObject.Slot slot) => slot.Getter != null ? "" : slot.Value switch
    {
        string s => $"= \"{Short(s)}\"", double d => "= " + d.ToString("0.###", CultureInfo.InvariantCulture), bool b => b ? "= true" : "= false", null => "= null", AsUndefined => "= undefined",
        AsArray a => $": Array, {a.Items.Count} inside", MovieClip c => $": MovieClip {c.Name}", TextField => ": TextField", AsObject o => $": {o.ClassName}", _ => "",
    };

    // ---- At the caret ----------------------------------------------------------------------------------------------------

    /// <summary>The first token that starts at or after a place.</summary>
    private int After(int line, int column) => _toks.FindIndex(t => t.Line > line || t.Line == line && t.Start >= column) is var i && i < 0 ? _toks.Count : i;

    /// <summary>What can be written at a place, the best first.</summary>
    /// <param name="from">The column what is there already starts at: it is replaced.</param>
    /// <param name="asked">Asked for by name: also with nothing written yet.</param>
    public List<As2Item> Complete(int line, int column, out int from, bool asked = false)
    {
        from = column;
        if (_all.Exists(t => t.Kind == K.Comment && t.Line == line && t.Start < column && (t.End > column || t.End == int.MaxValue))) return [];
        if (_toks.FindIndex(t => t.Kind == K.Text && t.Line == line && t.Start < column && column < t.End) is var text && text >= 0)
        {
            from = _toks[text].Start + 1;
            return Rank(Texts(text), Before(_toks[text].Text, column - from));
        }
        int at = After(line, column) - 1;
        string prefix = "";
        if (at >= 0 && _toks[at] is { Kind: K.Word } word && word.Line == line && word.End >= column) { from = word.Start; prefix = Before(word.Text, column - from); at--; }
        else if (at >= 0 && _toks[at] is { Kind: K.Number } number && number.Line == line && number.End >= column) return [];
        if (Is(at, "."))
        {
            if (TypeAt(at - 1) is { } type && Members(type) is { Count: > 0 } members) return Rank(members, prefix);
            return Rank(_toks.Where((t, i) => t.Kind == K.Word && Is(i - 1, ".") && i != at + 1).Select(t => t.Text).Distinct().Select(n => new As2Item(n, As2Kind.Field)).ToList(), prefix);
        }
        if (Word(at, "new")) return Rank(Classes(), prefix);
        if (Word(at, "var") || Word(at, "function") || Word(at, "class")) return [];
        // Between the braces of what attachMovie gives.
        if (Open(at, "{") is var brace && brace >= 0 && (Is(at, "{") && at == brace || Is(at, ",") && Open(at, null) == brace) && Settings(brace) is { Count: > 0 } settings)
        {
            var given = Keys(brace);
            return Rank([.. settings.Where(s => !given.Contains(s.Name) || s.Name == prefix && prefix.Length > 0).Select(s => new As2Item(s.Name, As2Kind.Setting, s.Value.Length > 0 ? s.Value : "", null, Is(at + 2, ":") || Is(at + 1, ":") ? null : s.Name + ": "))], prefix);
        }
        if (prefix.Length == 0 && !asked) return [];
        return Rank(Everything(at + 1), prefix);
    }

    private static string Before(string s, int n) => s[..Math.Clamp(n, 0, s.Length)];

    private List<As2Item> Classes() =>
        [.. _classes.Values.Concat(_known.SelectMany(k => k.Classes.Values)).Select(c => new As2Item(c.Name, As2Kind.Class)).Concat(As2Builtins.Members.Keys.Select(n => new As2Item(n, As2Kind.Class))).DistinctBy(i => i.Name)];

    private List<As2Item> Everything(int at)
    {
        var items = new List<As2Item>();
        foreach (var d in _declared.Where(d => d.From <= at && at <= d.To && d.At != at).OrderBy(d => d.To - d.From).ThenByDescending(d => d.At))
            items.Add(new As2Item(d.Name, d.Kind, d.Params != null ? $"({d.Params})" : Named(d.Name, at, 4)?.Class is { } type ? ": " + type : ""));
        if (_functions.Exists(f => f.From < at && at <= f.To && f.Class != null)) items.Add(new As2Item("this", As2Kind.Keyword));
        items.AddRange(As2Builtins.Keywords.Select(k => new As2Item(k, As2Kind.Keyword)));
        items.Add(new As2Item("_root", As2Kind.Object, _over != null ? _over.Movie : "", "The game's screen"));
        items.Add(new As2Item("_global", As2Kind.Object));
        if (_live?.Self is { } self) items.AddRange(Members(new Type("MovieClip", Live: self)));
        else { if (_own != null) items.AddRange(_own.Root.Values.Where(i => Plain(i.Name)).Select(i => Item(i.Name, i.Params, i.Type, _own.Movie, false))); items.AddRange(As2Builtins.Members["MovieClip"].Select(e => Item(e, true))); }
        items.AddRange(As2Builtins.Functions.Select(e => Item(e, false)));
        items.AddRange(Classes());
        items.AddRange(As2Builtins.Statics.Keys.Where(n => n != "_global").Select(n => new As2Item(n, As2Kind.Class)));
        return items;
    }

    /// <summary>The innermost bracket around a token, that one counted.</summary>
    private int Open(int at, string? sign)
    {
        for (int i = at; i >= 0; i--)
        {
            if (Is(i, ")") || Is(i, "]") || Is(i, "}")) { if (_match[i] < 0) return -1; i = _match[i]; continue; }
            if (Is(i, "(") || Is(i, "[") || Is(i, "{")) return sign == null || Is(i, sign) ? i : -1;
        }
        return -1;
    }

    private HashSet<string> Keys(int brace)
    {
        var keys = new HashSet<string>();
        int end = _match[brace] > 0 ? _match[brace] : _toks.Count;
        for (int i = brace + 1; i < end; i++)
        {
            if (Word(i) && Is(i + 1, ":")) keys.Add(_toks[i].Text);
            if (_match[i] > i) i = _match[i];
        }
        return keys;
    }

    /// <summary>What the object written at a brace can hold: the settings of the symbol it is given to, or that it looks to be for.</summary>
    private List<AttachOption> Settings(int brace)
    {
        var symbols = _known.SelectMany(k => k.Symbols).ToList();
        if (Open(brace - 1, "(") is var call && call > 0 && Word(call - 1, "attachMovie"))
        {
            var found = symbols.Find(s => _toks[call + 1].Kind == K.Text && s.Name == _toks[call + 1].Text);
            return [.. found?.Options ?? [], .. new[] { "_x", "_y", "_alpha", "_xscale", "_yscale", "_visible", "_rotation" }.Where(n => found?.Options.Exists(o => o.Name == n) != true).Select(n => new AttachOption(n, "", false))];
        }
        // Built apart, as in a function that returns the settings.
        if (!Is(brace - 1, "=") && !Word(brace - 1, "return")) return [];
        var keys = Keys(brace);
        return keys.Count < 2 ? [] : symbols.Where(s => s.Options.Count(o => keys.Contains(o.Name)) >= Math.Max(2, keys.Count * 2 / 3)).MaxBy(s => s.Options.Count(o => keys.Contains(o.Name)))?.Options ?? [];
    }

    /// <summary>The movies whose symbols a call to attachMovie can make: a clip only has those of its own movie.</summary>
    private As2Knowledge[] Reach(int call)
    {
        if (_own == null || _over == null) return _known;
        if (!Is(call - 2, ".")) return [_own];
        return FromRoot(call - 3, 0) switch { true => [_over], false => [_own], _ => _known };
    }

    /// <summary>Whether an object is the game screen's (true) or the edited movie's (false).</summary>
    private bool? FromRoot(int i, int deep)
    {
        while (i > 0)
        {
            if (_match[i] >= 0 && _match[i] < i) i = _match[i] - 1;
            else if (Word(i) && Is(i - 1, ".")) i -= 2;
            else break;
        }
        if (!Word(i) || deep > 8) return null;
        string name = _toks[i].Text;
        if (name is "_root" or "_level0") return true;
        if (name == "this") return Innermost(i) is { Owner: >= 0 } f ? FromRoot(f.Owner, deep + 1) : false;
        return Seen(name, i) is { ValueFrom: >= 0 } d && d.ValueTo < i ? FromRoot(d.ValueTo, deep + 1) : null;
    }

    /// <summary>What can go in a string, from where it is.</summary>
    private List<As2Item> Texts(int at)
    {
        if (Open(at - 1, "(") is var call && call > 0 && Word(call - 1) && at == call + 1)
        {
            string called = _toks[call - 1].Text;
            if (called == "attachMovie")
                return [.. Reach(call).SelectMany(k => k.Symbols.Select(s => new As2Item(s.Name, s.Class != null ? As2Kind.Class : As2Kind.Object, s.Class ?? "Graphic", k.Movie)))];
            if (called == "fscommand")
                return [.. As2Builtins.Commands.Select(c => new As2Item(c.Key, As2Kind.Text, "", c.Value)).Concat(_known.SelectMany(k => k.Commands).Order().Select(c => new As2Item(c, As2Kind.Text))).DistinctBy(i => i.Name)];
        }
        // selectedTextFormat: "titleGreyTextFormat", and autoSize = "left".
        if ((Is(at - 1, ":") || Is(at - 1, "=")) && Word(at - 2))
        {
            string key = _toks[at - 2].Text;
            if (key.EndsWith("TextFormat", StringComparison.Ordinal)) return [.. _known.SelectMany(k => k.Root.Values).Where(r => r.Type == "TextFormat").Select(r => new As2Item(r.Name, As2Kind.Text)).DistinctBy(i => i.Name)];
            if (key is "autoSize" or "align") return [.. new[] { "left", "right", "center", key == "align" ? "justify" : "none" }.Select(n => new As2Item(n, As2Kind.Text))];
        }
        return [];
    }

    private static List<As2Item> Rank(List<As2Item> items, string prefix)
    {
        int Score(string name)
        {
            if (prefix.Length == 0) return 0;
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return name.Length == prefix.Length ? 0 : 1;
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return 2;
            if (prefix.Length > 1 && name.Contains(prefix, StringComparison.OrdinalIgnoreCase)) return 3;
            if (prefix.Length < 2 || char.ToUpperInvariant(name[0]) != char.ToUpperInvariant(prefix[0])) return -1;
            int p = 0;
            foreach (char c in name) if (p < prefix.Length && char.ToUpperInvariant(c) == char.ToUpperInvariant(prefix[p])) p++;
            return p == prefix.Length ? 4 : -1;
        }
        return [.. items.DistinctBy(i => i.Name).Select((i, n) => (Item: i, Score: Score(i.Name), Order: n)).Where(x => x.Score >= 0).OrderBy(x => x.Score).ThenBy(x => x.Order).Select(x => x.Item)];
    }

    /// <summary>The call a place is in the brackets of.</summary>
    public As2Call? CallAt(int line, int column)
    {
        int at = After(line, column) - 1;
        // The bracket right before the caret counts, one after it doesn't.
        int open = at;
        while ((open = Open(open, null)) >= 0 && !(Is(open, "(") && Word(open - 1)))
        {
            if (Is(open, "{") && (Is(open - 1, ")") || Word(open - 1, "else") || Word(open - 1, "do"))) return null;
            open--;
        }
        if (open < 0 || As2Builtins.Keywords.Contains(_toks[open - 1].Text) || Word(open - 2, "function")) return null;
        int index = 0;
        for (int i = open + 1; i <= at; i++) { if (Is(i, ",")) index++; if (_match[i] > i) { if (_match[i] > at) break; i = _match[i]; } }
        if (Describe(open - 1) is not { } item || !item.Detail.StartsWith('(')) return null;
        string list = item.Detail[1..item.Detail.LastIndexOf(')')];
        return new As2Call(item.Name, list.Length == 0 ? [] : list.Split(", "), index, item.Note);
    }

    /// <summary>What the word at a place is.</summary>
    public As2Item? Hover(int line, int column) => _toks.FindIndex(t => t.Kind == K.Word && t.Line == line && t.Start <= column && column < t.End) is var i && i >= 0 ? Describe(i) : null;

    private As2Item? Describe(int i)
    {
        string name = _toks[i].Text;
        if (Is(i - 1, "."))
        {
            var owner = TypeAt(i - 2);
            if (owner != null && Members(owner).Find(m => m.Name == name) is { } member) return member;
            if (TypeAt(i) is { Class: { } made and not "Function" }) return new As2Item(name, As2Kind.Object, ": " + made);
            return owner?.Class is null or "MovieClip" or "Object" && _known.Select(k => k.Functions.GetValueOrDefault(name)).FirstOrDefault(f => f != null) is { } known ? Item(name, known.Params, null, "", true) : null;
        }
        if (Word(i - 1, "new") && ClassInfo(name) == null) return null;
        if (Is(i + 1, ":") && Open(i - 1, "{") is var brace && brace >= 0 && Settings(brace).Find(s => s.Name == name) is { } setting) return new As2Item(name, As2Kind.Setting, setting.Value.Length > 0 ? setting.Value : "");
        if (name == "this") return This(i, 0) is { } self ? new As2Item(name, As2Kind.Object, ": " + self.Class, (self.Live as DisplayNode)?.Path) : null;
        return As2Builtins.Keywords.Contains(name) ? null : Everything(i).Find(x => x.Name == name);
    }

    /// <summary>Where the name at a place is declared in this script: line, column.</summary>
    public (int Line, int Column)? Definition(int line, int column)
    {
        int i = _toks.FindIndex(t => t.Kind == K.Word && t.Line == line && t.Start <= column && column <= t.End);
        if (i < 0) return null;
        string name = _toks[i].Text;
        int at = Is(i - 1, ".") ? _declared.FindIndex(d => d.Name == name && d.Kind == As2Kind.Function) is var f && f >= 0 && FromRoot(i - 2, 0) != true ? _declared[f].At : -1 : Seen(name, i)?.At ?? -1;
        if (at < 0) at = Enumerable.Range(0, _toks.Count).FirstOrDefault(k => Word(k, name) && (Word(k - 1, "class") || Word(k - 1, "function") || Is(k - 1, ".") && Is(k + 1, "=") && Word(k + 2, "function")), -1);
        if (at < 0) return null;
        if (Word(at, "function")) at++;
        return (_toks[at].Line, _toks[at].Start);
    }

    // ---- Checking ---------------------------------------------------------------------------------------------------------

    /// <summary>Names nothing defines, and symbols the movies don't have.</summary>
    /// <param name="trusted">More names to leave alone.</param>
    public List<As2Message> Check(IEnumerable<string>? trusted = null)
    {
        var found = new List<As2Message>();
        if (_own == null) return found;
        var functions = new HashSet<string>(As2Builtins.Functions.Select(f => f.Name));
        foreach (var list in As2Builtins.Members.Values.Concat(As2Builtins.Statics.Values)) functions.UnionWith(list.Select(e => e.Name));
        var names = new HashSet<string>(functions);
        names.UnionWith(As2Builtins.Keywords);
        names.UnionWith(As2Builtins.Others);
        names.UnionWith(As2Builtins.Members.Keys);
        names.UnionWith(As2Builtins.Statics.Keys);
        names.UnionWith(_set);
        names.UnionWith(_classes.Keys);
        names.UnionWith(_declared.Select(d => d.Name));
        foreach (var k in _known) names.UnionWith(k.Names);
        if (trusted != null) names.UnionWith(trusted);

        for (int i = 0; i < _toks.Count; i++)
        {
            var t = _toks[i];
            void Say(string text) => found.Add(new As2Message(t.Line + 1, text, false) { Column = t.Start, Length = t.End == int.MaxValue ? t.Text.Length + 1 : t.End - t.Start });
            if (t.Kind == K.Text && Is(i - 1, "(") && Word(i - 2, "attachMovie") && !Is(i + 1, "+") && t.Text.Length > 0)
            {
                bool Has(As2Knowledge k) => k.Symbols.Exists(s => s.Name == t.Text);
                if (!_known.Any(Has)) { if (!names.Contains(t.Text)) Say($"no symbol is called \"{t.Text}\"{Near(t.Text, _known.SelectMany(k => k.Symbols.Select(s => s.Name)))}"); }
                else if (!Reach(i - 1).Any(Has)) Say(Has(_own) ? $"{t.Text} is in {_own.Movie}: use this.attachMovie" : $"{t.Text} is in {_over!.Movie}: use _root.attachMovie");
            }
            if (t.Kind == K.Word && t.Text is "attachMovie" or "createEmptyMovieClip" && Is(i - 1, ".") && Is(i + 1, "(") && _match[i + 1] > i + 1)
            {
                // Where each value starts.
                var starts = new List<int> { i + 2 };
                for (int j = i + 2; j < _match[i + 1]; j++) if (_match[j] > j) j = _match[j]; else if (Is(j, ",")) starts.Add(j + 1);
                int depth = t.Text == "attachMovie" ? 2 : 1;
                if (starts.Count <= depth) Say(t.Text == "attachMovie" ? "needs a depth: attachMovie(symbol, name, depth, settings)" : "needs a depth: createEmptyMovieClip(name, depth)");
                else if (Is(starts[depth], "{") || Word(starts[depth]) && Is(starts[depth] + 1, "(") && GivesSettings(_toks[starts[depth]].Text)) Say($"the {(depth == 2 ? "third" : "second")} value is the depth, a number: these are settings");
            }
            if (t.Kind != K.Word || names.Contains(t.Text) || char.IsAsciiDigit(t.Text[^1]) && names.Contains(t.Text.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') + "*") || Is(i + 1, ":") && !Is(i - 1, "?")) continue;
            bool member = Is(i - 1, "."), called = Is(i + 1, "(");
            if (Word(i - 1, "function") || Is(i - 1, ":")) continue;
            if (member)
            {
                // Clips take any name: only a call, or what is nearly a name that exists, is worth a word.
                string near = Near(t.Text, names);
                if (called || near.Length > 0) Say(called ? $"no function is called {t.Text}{near}" : $"nothing sets {t.Text}{near}");
            }
            else Say(called ? $"no function is called {t.Text}{Near(t.Text, names)}" : $"nothing defines {t.Text}{Near(t.Text, names)}");
        }
        return found;
    }

    /// <summary>A function of the script that gives an object made of settings.</summary>
    private bool GivesSettings(string function)
    {
        int at = _toks.FindIndex(t => t.Kind == K.Word && t.Text == function);
        while (at >= 0 && !(Word(at - 1, "function") && Is(at + 1, "("))) at = _toks.FindIndex(at + 1, t => t.Kind == K.Word && t.Text == function);
        if (at < 0 || _match[at + 1] <= at) return false;
        int body = _match[at + 1] + 1;
        return Is(body, "{") && Word(body + 1, "return") && Is(body + 2, "{");
    }

    private static string Near(string name, IEnumerable<string> names)
    {
        if (name.Length < 4) return "";
        var best = names.Where(n => Math.Abs(n.Length - name.Length) < 3 && n.Length > 2).Select(n => (Name: n, Away: Away(n, name))).OrderBy(x => x.Away).FirstOrDefault();
        return best.Name != null && best.Away <= (name.Length > 6 ? 2 : 1) ? $": {best.Name}?" : "";
    }

    /// <summary>How many letters are to be added, dropped, changed or swapped; a wrong capital is less than one.</summary>
    private static int Away(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return 0;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }
}

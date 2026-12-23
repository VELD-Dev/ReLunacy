using static ReLunacy.Engine.Ui.As2Syntax;

namespace ReLunacy.Engine.Ui;

/// <summary>What a symbol takes when a script makes one.</summary>
/// <param name="Value">What the movie's own scripts give it, or what the class falls back on.</param>
/// <param name="Used">The movie's own scripts give it.</param>
public sealed record AttachOption(string Name, string Value, bool Used);

/// <summary>A symbol attachMovie can make: the class behind it, what it takes, and a line that makes one.</summary>
/// <param name="Class">Null for a symbol that is only a picture or an animation.</param>
/// <param name="Methods">The class's functions, each with its parameters.</param>
/// <param name="Script">The class's script.</param>
/// <param name="Uses">How many lines of the movie make one.</param>
public sealed record Attachable(int Id, string Name, string? Class, List<string> Methods, List<AttachOption> Options, SwfTag? Script, int Uses, string Line);

/// <summary>Reads out of a movie's scripts how its symbols are meant to be made.</summary>
public static class As2Catalog
{
    private sealed record Use(string Name, List<(string Key, Node Value)> Props, bool OnRoot, HashSet<string> Locals);

    /// <param name="over">The line is for a movie loaded over this one: it makes the symbol on _root.</param>
    public static List<Attachable> Read(SwfLibrary library, bool over)
    {
        var classes = new Dictionary<string, (Class Class, SwfTag Script)>();
        var behind = new Dictionary<string, string>();
        var uses = new List<Use>();
        foreach (var (tag, _) in library.Movie.AllTags())
        {
            if (tag.Kind is not (SwfTagCode.DoAction or SwfTagCode.DoInitAction)) continue;
            List<Node> tree;
            try { tree = As2Decompiler.Tree(tag.Body, tag.Kind == SwfTagCode.DoInitAction ? 2 : 0, new As2Source()); }
            catch (Exception e) when (e is As2Decompiler.DecompileException or InvalidDataException or IndexOutOfRangeException or ArgumentException or InvalidOperationException) { continue; }
            bool root = tag.Kind == SwfTagCode.DoAction && library.Movie.Tags.Contains(tag);
            Rewriter walk = null!;
            walk = new Rewriter((old, _) =>
            {
                if (old is Class c) classes.TryAdd(c.Name, (c, tag));
                if (old is Call { Callee: Member { Key: Str called } } call)
                {
                    if (called.Value == "registerClass" && call.Args is [Str symbol, var type]) behind[symbol.Value] = As2Printer.Print(type);
                    if (called.Value == "attachMovie" && call.Args is [Str made, ..]) Used(made.Value, call);
                }
                else if (old is Call { Callee: Id { Name: "attachMovie" }, Args: [Str own, ..] } bare) Used(own.Value, bare);
                return old;
            });
            walk.List(tree);

            void Used(string name, Call call)
            {
                var locals = new HashSet<string>();
                foreach (var f in walk.Functions)
                {
                    locals.UnionWith(f.Params);
                    new Rewriter((n, _) => { if (n is VarDecl v) locals.UnionWith(v.Vars.Select(x => x.Name)); return n; }).List(f.Body);
                }
                uses.Add(new Use(name, call.Args.ElementAtOrDefault(3) is ObjectLit o ? o.Props : [], root, locals));
            }
        }

        var all = new List<Attachable>();
        foreach (var (id, name) in library.Exports)
        {
            if (name.StartsWith("__Packages", StringComparison.Ordinal) || library.Characters.GetValueOrDefault(id)?.Kind != SwfTagCode.DefineSprite) continue;
            string? type = behind.GetValueOrDefault(name);
            var chain = new List<Class>();
            for (string? at = type; at != null && classes.TryGetValue(at, out var found) && !chain.Contains(found.Class); at = found.Class.Base) chain.Add(found.Class);
            var mine = uses.FindAll(u => u.Name == name);
            var options = new List<AttachOption>();
            foreach (var u in mine)
                foreach (var (key, value) in u.Props)
                    if (!options.Exists(o => o.Name == key)) options.Add(new AttachOption(key, As2Printer.Print(value), true));
            foreach (var (key, value) in Options(chain)) if (!options.Exists(o => o.Name == key)) options.Add(new AttachOption(key, value, false));
            var methods = chain.SelectMany(c => c.Members).Where(m => m is { Static: false, Value: Func }).DistinctBy(m => m.Name)
                .Select(m => $"{m.Name}({string.Join(", ", ((Func)m.Value!).Params)})").ToList();
            all.Add(new Attachable(id, name, type, methods, options, type != null && classes.TryGetValue(type, out var script) ? script.Script : null, mine.Count, LineFor(name, mine, over)));
        }
        return [.. all.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>What a class reads of itself without having set it, and what it only sets when nothing was given.</summary>
    private static List<(string Name, string Value)> Options(List<Class> chain)
    {
        var read = new List<string>();
        var set = new HashSet<string>();
        var fallback = new Dictionary<string, string>();
        foreach (var c in chain)
            foreach (var body in c.Members.Select(m => m.Value).Append(c.Constructor))
            {
                if (body is not Func f) continue;
                new Rewriter((old, _) =>
                {
                    switch (old)
                    {
                        case Assign { Target: Member { Obj: Id { Name: "this" }, Key: Str key } }: set.Add(key.Value); break;
                        // if (this.speed == undefined) { this.speed = 3; }
                        case If { Else: null, Then: Block { Body: [ExprStmt { Expr: Assign { Op: "=", Target: Member { Obj: Id { Name: "this" }, Key: Str key } target } given }] } } test when Asks(test.Test, target):
                            fallback.TryAdd(key.Value, As2Printer.Print(given.Value));
                            break;
                        case Member { Obj: Id { Name: "this" }, Key: Str key }: if (!read.Contains(key.Value)) read.Add(key.Value); break;
                        // What it makes in itself is not given to it.
                        case Call { Callee: Member { Key: Str { Value: "attachMovie" }, Obj: Id { Name: "this" } }, Args: [_, Str made, ..] }: set.Add(made.Value); break;
                        case Call { Callee: Member { Key: Str { Value: "createEmptyMovieClip" or "createTextField" }, Obj: Id { Name: "this" } }, Args: [Str made, ..] }: set.Add(made.Value); break;
                    }
                    return old;
                }).Visit(f);
            }
        var members = chain.SelectMany(c => c.Members).DistinctBy(m => m.Name).ToDictionary(m => m.Name, m => m.Value);
        var options = new List<(string, string)>();
        foreach (string name in read)
        {
            if (name.StartsWith('_') || BuiltIn.Contains(name)) continue;
            if (members.TryGetValue(name, out var member)) { if (member is not (null or Func)) options.Add((name, As2Printer.Print(member))); }
            else if (fallback.TryGetValue(name, out var value)) options.Add((name, value));
            else if (!set.Contains(name)) options.Add((name, ""));
        }
        return options;
    }

    private static bool Asks(Node test, Node target) => test switch
    {
        Unary { Op: "!" } not => As2Decompiler.Same(not.Arg, target),
        Binary { Op: "==" or "===" } b => As2Decompiler.Same(b.A, target) || As2Decompiler.Same(b.B, target),
        _ => false,
    };

    private static readonly HashSet<string> BuiltIn =
    [
        "attachMovie", "createEmptyMovieClip", "createTextField", "removeMovieClip", "gotoAndStop", "gotoAndPlay", "play", "stop", "nextFrame", "prevFrame", "swapDepths", "getDepth",
        "getNextHighestDepth", "getInstanceAtDepth", "loadMovie", "unloadMovie", "hitTest", "getBounds", "localToGlobal", "globalToLocal", "setMask", "duplicateMovieClip", "beginFill",
        "endFill", "moveTo", "lineTo", "curveTo", "lineStyle", "clear", "onEnterFrame", "onUnload", "onLoad", "blendMode", "filters", "transform", "scale9Grid", "cacheAsBitmap",
    ];

    /// <summary>A line that makes one, given what the movie gives its own where that means the same elsewhere.</summary>
    private static string LineFor(string name, List<Use> uses, bool over)
    {
        var best = new List<(string Key, Node Value)>();
        foreach (var u in uses)
        {
            var props = new List<(string, Node)>();
            foreach (var (key, value) in u.Props)
            {
                // Made clear to be faded in.
                if (key == "_alpha") continue;
                bool same = true;
                var there = new Rewriter((old, now) =>
                {
                    // Names of members are not looked up; the object they are of is.
                    if (now is Id { Name: "undefined" or "_root" or "_global" }) return now;
                    if (now is not Id at) { if (now is Func or Call) same = false; return now; }
                    if (!u.OnRoot || u.Locals.Contains(at.Name)) { same = false; return now; }
                    if (!over) return now;
                    return at.Name == "this" ? new Id(0, "_root") : new Member(0, new Id(0, "_root"), new Str(0, at.Name));
                }).Visit(value);
                // The game stretches its squares over the whole screen.
                if (key is "_width" or "_height") there = new Num(0, key == "_width" ? 300 : 150, true);
                if (same) props.Add((key, there));
            }
            if (props.Count > best.Count) best = props;
        }
        // Rows of its own: the game's array fills its own list, and changes with it.
        int rows = best.FindIndex(p => p.Key == "listArray");
        if (rows >= 0 && best.Exists(p => p is { Key: "textBoxArrayIndex", Value: Num { Value: 1 } }))
            best[rows] = ("listArray", new ArrayLit(0, [.. new[] { "ONE", "TWO", "THREE" }.Select(t => new ArrayLit(0, [new Str(0, t.ToLowerInvariant()), new Str(0, t)]))]));
        if (!best.Exists(p => p.Key == "_y")) best.Insert(0, ("_y", new Num(0, 200, true)));
        if (!best.Exists(p => p.Key == "_x")) best.Insert(0, ("_x", new Num(0, 400, true)));
        string own = "my" + char.ToUpperInvariant(name[0]) + new string(name[1..].Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
        var call = new Call(0, new Member(0, new Id(0, over ? "_root" : "this"), new Str(0, "attachMovie")), [new Str(0, name), new Str(0, own), new Num(0, 20000, true), new ObjectLit(0, best)]);
        return As2Printer.Print([new ExprStmt(0, call)]).Trim();
    }
}

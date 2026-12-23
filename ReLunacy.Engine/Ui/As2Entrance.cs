using static ReLunacy.Engine.Ui.As2Syntax;

namespace ReLunacy.Engine.Ui;

/// <summary>How an object a script makes comes in: from how far off, faded in or not, in how long.</summary>
public sealed record Entrance(double X, double Y, bool Fade, double Seconds);

public static partial class As2Placement
{
    /// <param name="Script">The script that makes the object, or the one that already animates it.</param>
    /// <param name="Others">Other objects on the stage the same line makes.</param>
    /// <param name="Animated">Another script line animates it as it comes in.</param>
    public sealed record Opening(SwfTag Script, int Line, int Others, Entrance? Entrance, bool Animated);

    /// <summary>The line that makes an object, the statements it is among, and the entrance written after it.</summary>
    private sealed record Making(ScriptSite Site, Tree Tree, Call Call, Node Object, List<Node> List, int Last, List<Node> Entrance);

    /// <summary>The object's entrance; null when no line that can be followed by one makes it.</summary>
    public static Opening? FindEntrance(MoviePlayer player, DisplayNode node)
    {
        if (MakingOf(player, node) is not { } making) return null;
        foreach (string property in (string[])["_x", "_y", "_alpha"])
            foreach (var write in node.Writes.GetValueOrDefault(property, []))
            {
                if (!write.Tween) continue;
                foreach (var site in write.Stack)
                {
                    if (site.Script == null || !player.Owns(site.Script) || Read(site) is not { } tree || !tree.Actions.TryGetValue(site.Offset, out var at)) continue;
                    if (!making.Entrance.Any(s => Has(s, at.Node))) return new Opening(site.Script, As2Printer.LineOf(tree.Statements, at.Node), 0, null, true);
                    break;
                }
            }
        double x = 0, y = 0, seconds = 0.4;
        bool fade = false;
        foreach (var statement in making.Entrance)
        {
            var args = ((Call)((ExprStmt)statement).Expr).Args;
            if (args[6] is Num time) seconds = time.Value;
            double off = args[4] switch { Binary { Op: "+", B: Num n } => n.Value, Binary { Op: "-", B: Num n } => -n.Value, _ => 0 };
            switch (((Str)args[1]).Value) { case "_x": x = off; break; case "_y": y = off; break; default: fade = true; break; }
        }
        int others = player.Nodes().Count(n => !ReferenceEquals(n, node) && n.Made?.Stack is [var first, ..] && first == making.Site);
        return new Opening(making.Site.Script!, As2Printer.LineOf(making.Tree.Statements, making.Call), others, making.Entrance.Count > 0 ? new Entrance(x, y, fade, seconds) : null, false);
    }

    /// <summary>The making script's code with another entrance for the object, or none; null when it can't take one.</summary>
    public static (SwfTag Script, byte[] Body)? SetEntrance(MoviePlayer player, DisplayNode node, Entrance? entrance)
    {
        if (MakingOf(player, node) is not { } making) return null;
        var lines = new List<Node>();
        void Line(string property, Func<Node, Node> from)
        {
            var value = new Member(0, making.Object, new Str(0, property));
            Node Mode(string name) => new Member(0, new Id(0, "FSTween"), new Str(0, name));
            lines.Add(new ExprStmt(0, new Call(0, Mode("createTween"), [making.Object, new Str(0, property), Mode("easeOut"), Mode("expo"), from(value), value, Number(entrance!.Seconds)])));
        }
        if (entrance is { X: not 0 }) Line("_x", v => Plus(v, entrance.X, null));
        if (entrance is { Y: not 0 }) Line("_y", v => Plus(v, entrance.Y, null));
        if (entrance is { Fade: true }) Line("_alpha", _ => Number(0));

        int first = making.List.FindIndex(s => making.Entrance.Exists(e => ReferenceEquals(e, s)));
        var after = making.List[first > 0 ? first - 1 : making.Last];
        Rewriter rewriter = null!;
        rewriter = new Rewriter((old, now) =>
        {
            if (ReferenceEquals(old, after))
                rewriter.After.Add((list, i) =>
                {
                    list.RemoveAll(s => making.Entrance.Exists(e => ReferenceEquals(e, s)));
                    list.InsertRange(i, lines);
                });
            return now;
        });
        byte[] code = As2Compiler.Compile(As2Printer.Print(rewriter.List(making.Tree.Statements)), making.Tree.Source);
        var script = making.Site.Script!;
        return (script, script.Kind == SwfTagCode.DoInitAction ? [script.Body[0], script.Body[1], .. code] : code);
    }

    private static Making? MakingOf(MoviePlayer player, DisplayNode node)
    {
        if (node.Made?.Stack is not [var site, ..] || !player.Owns(site.Script) || Read(site) is not { } tree || !tree.Actions.TryGetValue(site.Offset, out var at) || at.Node is not Call call) return null;
        if (NameArgument(call) is not { } name || Owner(call) is not { } owner || !As2Compiler.Pure(name) || !As2Compiler.Pure(owner)) return null;
        // Inner lists are met before those around them.
        var lists = new List<List<Node>>();
        new Rewriter((old, _) =>
        {
            switch (old)
            {
                case Block b: lists.Add(b.Body); break;
                case Func f: lists.Add(f.Body); break;
                case Switch s: lists.AddRange(s.Cases.Select(c => c.Body)); break;
                case Class c: lists.Add(c.Constructor.Body); break;
            }
            return old;
        }).List(tree.Statements);
        lists.Add(tree.Statements);
        if (lists.Find(l => l.Exists(s => Has(s, call))) is not { } list) return null;
        var made = new Member(0, owner, name);
        var entrance = list.FindAll(s => IsEntrance(s, made));
        // After the lines that put it in its place.
        int last = list.FindIndex(s => Has(s, call));
        foreach (string property in (string[])["_x", "_y", "_alpha"])
            foreach (var write in node.Writes.GetValueOrDefault(property, []))
                foreach (var by in write.Stack)
                    if (ReferenceEquals(by.Script, site.Script) && tree.Actions.TryGetValue(by.Offset, out var line) && list.FindIndex(s => Has(s, line.Node)) is >= 0 and var i && !entrance.Contains(list[i])) last = Math.Max(last, i);
        return new Making(site, tree, call, made, list, last, entrance);
    }

    private static bool IsEntrance(Node statement, Node made) =>
        statement is ExprStmt { Expr: Call { Callee: Member { Obj: Id { Name: "FSTween" }, Key: Str { Value: "createTween" } }, Args: [var of, Str { Value: "_x" or "_y" or "_alpha" } property, _, _, _, Member { Key: Str to } end, Num] } }
        && As2Decompiler.Same(of, made) && As2Decompiler.Same(end.Obj, made) && to.Value == property.Value;

    private static bool Has(Node around, Node node)
    {
        bool found = false;
        new Rewriter((old, _) => { found |= ReferenceEquals(old, node); return old; }).Visit(around);
        return found;
    }
}

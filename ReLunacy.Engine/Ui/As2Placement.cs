using System.Numerics;
using static ReLunacy.Engine.Ui.As2Syntax;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// Moves, sizes and turns what a script puts on the stage, by changing the script line that did: a value set
/// (x._x = 40), a start value (attachMovie's last argument), a text field's place, where a tween ends. A value that came
/// in as a function's parameter is changed where the function is called. With nothing setting it, a line goes in after
/// the one that made the object.
/// </summary>
public static partial class As2Placement
{
    /// <param name="Script">The script, and the action in it the change is made at.</param>
    /// <param name="Others">Other objects on the stage the same line places.</param>
    /// <param name="CanSingle">The line can tell this object from the others.</param>
    public sealed record Place(SwfTag Script, int Line, int Others, bool CanSingle);

    private enum Kind { Value, Argument, Start, After }

    private sealed record Spot(ScriptSite Site, Tree Tree, Node Node, Kind Kind, int Argument, string Property)
    {
        public int Others;
        /// <summary>The line serves objects elsewhere too: a helper's, or a class used in several places.</summary>
        public bool Shared;
        /// <summary>Tests for this object.</summary>
        public Node? Single;
        /// <summary>Tests for the property, on a line that sets several in turn.</summary>
        public Node? Named;
        public Node? Made;
    }

    private sealed record Tree(List<Node> Statements, As2Source Source, Dictionary<int, (Node Node, Func? Function)> Actions);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Tree> Trees = [];

    private static Tree? Read(ScriptSite site)
    {
        if (site.Script == null || site.Body == null || !ReferenceEquals(site.Script.Body, site.Body)) return null;
        if (Trees.TryGetValue(site.Body, out var has)) return has;
        try
        {
            var source = new As2Source();
            var statements = As2Decompiler.Tree(site.Body, site.Script.Kind == SwfTagCode.DoInitAction ? 2 : 0, source);
            var actions = new Dictionary<int, (Node, Func?)>();
            Rewriter walk = null!;
            walk = new Rewriter((old, now) =>
            {
                if (old is Assign or Call or Update && old.Line > 0) actions.TryAdd(old.Line, (old, walk.Functions.LastOrDefault()));
                return old;
            });
            walk.List(statements);
            var tree = new Tree(statements, source, actions);
            Trees.Add(site.Body, tree);
            return tree;
        }
        catch (Exception e) when (e is As2Decompiler.DecompileException or InvalidDataException or IndexOutOfRangeException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>The line an action is written on; 0 when unknown.</summary>
    internal static int LineAt(ScriptSite site) => ActionAt(site) is { } at ? As2Printer.LineOf(at.Tree.Statements, at.Node) : 0;

    /// <summary>The object whose function a line calls or whose value it sets, as written.</summary>
    internal static string? OwnerAt(ScriptSite site)
    {
        var owner = ActionAt(site)?.Node switch { Call { Callee: Member m } => m.Obj, Assign { Target: Member m } => m.Obj, _ => null };
        return owner == null ? null : As2Printer.Print(owner);
    }

    private static (Tree Tree, Node Node)? ActionAt(ScriptSite site)
    {
        if (Read(site) is not { Actions.Count: > 0 } tree) return null;
        if (tree.Actions.TryGetValue(site.Offset, out var exact)) return (tree, exact.Node);
        // Part of a line: its own action comes last.
        int next = tree.Actions.Keys.Where(k => k > site.Offset).DefaultIfEmpty(-1).Min();
        return next < 0 ? null : (tree, tree.Actions[next].Node);
    }

    // ---- Finding the line --------------------------------------------------------------------------------------------

    /// <summary>Whether scripts put the object where it is.</summary>
    public static bool IsScripted(DisplayNode node) => node.Made != null || node.Source == null || node.Writes.ContainsKey("_x") || node.Writes.ContainsKey("_y");

    /// <summary>The line that sets where an object is; null when none that can be changed was found.</summary>
    public static Place? Find(MoviePlayer player, DisplayNode node, bool single) =>
        (Locate(player, node, ["_x"], single) ?? Locate(player, node, ["_y"], single)) is not { } s ? null
        : new Place(s.Site.Script!, As2Printer.LineOf(s.Tree.Statements, s.Node), s.Others, s.Single != null || Locate(player, node, ["_x"], true)?.Single != null);

    private static Spot? Locate(MoviePlayer player, DisplayNode node, string[] properties, bool single)
    {
        var writes = properties.SelectMany(p => node.Writes.GetValueOrDefault(p, []).Select(w => (Property: p, Write: w))).OrderByDescending(w => w.Write.Order);
        foreach (var (property, write) in writes)
            if (Follow(player, node, property, write, single) is { } spot) return spot;
        return node.Made is { } made ? Creation(player, node, properties[0], made) : null;
    }

    private static Spot? Follow(MoviePlayer player, DisplayNode node, string property, ScriptWrite write, bool single)
    {
        int level = write.Tween ? 1 : 0;
        if (level >= write.Stack.Length || Read(write.Stack[level]) is not { } tree || !tree.Actions.TryGetValue(write.Stack[level].Offset, out var at)) return null;
        Node value;
        Node? target, key = null;
        var kind = Kind.Argument;
        int argument;
        if (at.Node is Assign { Op: "=" } a) (value, target, key, kind, argument) = (a.Value, (a.Target as Member)?.Obj, (a.Target as Member)?.Key, Kind.Value, -1);
        else if (at.Node is Call c && Name(c) is { } called)
        {
            if (write.Tween && called == "createTween") (argument, target, key) = (5, c.Args.ElementAtOrDefault(0), c.Args.ElementAtOrDefault(1));
            else if (called == "createTextField") (argument, target) = (property == "_x" ? 2 : 3, null);
            else if (called == "attachMovie" && c.Args.ElementAtOrDefault(3) is ObjectLit start && start.Props.FindLast(p => p.Key == property) is { Value: { } first })
                return Relative(first, null, property) ? null : Make(write.Stack[level], tree, c, Kind.Start, 3, null);
            else return null;
            if (argument >= c.Args.Count) return null;
            value = c.Args[argument];
        }
        else return null;
        if (Relative(value, target, property)) return null;
        var own = Make(write.Stack[level], tree, at.Node, kind, argument, target);
        if (key is not (null or Str))
        {
            if (!As2Compiler.Pure(key)) return null;
            own.Named = new Binary(0, "==", key, new Str(0, property));
        }
        bool Mine(Spot spot) => player.Owns(spot.Site.Script);
        if (single && !own.Shared && Mine(own)) return own;

        // A helper's parameter: what its caller gives.
        var found = own;
        while (value is Id parameter && at.Function is { } function && function.Params.IndexOf(parameter.Name) is >= 0 and var index && level + 1 < write.Stack.Length)
        {
            var above = write.Stack[level + 1];
            if (Read(above) is not { } outer || !outer.Actions.TryGetValue(above.Offset, out var from) || from.Node is not Call call || Name(call) is "attachMovie" or "call" or "apply" or null || index >= call.Args.Count) break;
            int t = target is Id named ? function.Params.IndexOf(named.Name) : -1;
            target = t >= 0 ? call.Args.ElementAtOrDefault(t) : target is Id { Name: "this" } && call.Callee is Member called ? called.Obj : null;
            value = call.Args[index];
            if (Relative(value, target, property)) break;
            level++;
            at = from;
            found = Make(above, outer, call, Kind.Argument, index, target);
            if (single && !found.Shared && Mine(found)) return found;
        }
        if (single && own.Single != null && Mine(own)) return own;
        return Mine(found) ? found : Mine(own) ? own : null;

        Spot Make(ScriptSite site, Tree inside, Node line, Kind how, int which, Node? of)
        {
            var spot = new Spot(site, inside, line, how, which, property)
            {
                Others = player.Nodes().Count(n => !ReferenceEquals(n, node) && n.Writes.GetValueOrDefault(property, []).Any(w => w.Stack.Contains(site))),
                Single = of != null ? As2Compiler.Pure(of) && PathOf(node) is { } path ? new Binary(0, "==", of, path) : null : line is Call made ? ByParent(node, made) : null,
            };
            spot.Shared = spot.Others > 0 || !(of != null ? Fixed(of, node) : line is Call call && Owner(call) is { } owner && Fixed(owner, node.Parent));
            return spot;
        }
    }

    /// <summary>An expression can only be this object: it counts from the root, or from a page of the menu itself.</summary>
    private static bool Fixed(Node of, DisplayNode? node)
    {
        while (of is Member m) { of = m.Obj; node = node?.Parent; }
        return of is Id { Name: "_root" } || of is Id { Name: "this" } && node?.Parent is null or { Parent: null };
    }

    private static Spot? Creation(MoviePlayer player, DisplayNode node, string property, ScriptWrite made)
    {
        if (made.Stack.Length == 0 || !player.Owns(made.Stack[0].Script)) return null;
        if (Read(made.Stack[0]) is not { } tree || !tree.Actions.TryGetValue(made.Stack[0].Offset, out var at) || at.Node is not Call call) return null;
        bool start = Name(call) == "attachMovie" && call.Args.Count is 3 or 4 && (call.Args.Count == 3 || call.Args[3] is ObjectLit);
        var spot = new Spot(made.Stack[0], tree, call, start ? Kind.Start : Kind.After, 3, property)
        {
            Others = player.Nodes().Count(n => !ReferenceEquals(n, node) && n.Made?.Stack[0] == made.Stack[0]),
            Single = ByParent(node, call),
        };
        spot.Shared = spot.Others > 0 || Owner(call) is not { } by || !Fixed(by, node.Parent);
        if (start) return spot;
        if (NameArgument(call) is not { } name || !As2Compiler.Pure(name) || Owner(call) is not { } owner || !As2Compiler.Pure(owner)) return null;
        spot.Made = new Member(0, owner, name);
        return spot;
    }

    private static string? Name(Call c) => c.Callee switch { Member { Key: Str k } => k.Value, Id i => i.Name, _ => null };
    private static Node? Owner(Call c) => c.Callee switch { Member m => m.Obj, Id => new Id(0, "this"), _ => null };
    private static Node? NameArgument(Call c) => Name(c) switch { "attachMovie" => c.Args.ElementAtOrDefault(1), "createTextField" or "createEmptyMovieClip" => c.Args.ElementAtOrDefault(0), _ => null };

    /// <summary>Picks one object out of those a line makes: by what it is made on, and its name when that varies.</summary>
    private static Node? ByParent(DisplayNode node, Call made)
    {
        if (node.Parent == null || NameArgument(made) is not { } name || Owner(made) is not { } owner || !As2Compiler.Pure(name) || !As2Compiler.Pure(owner) || PathOf(node.Parent) is not { } path) return null;
        if (As2Decompiler.Same(owner, path)) return name is Str ? null : new Binary(0, "==", name, new Str(0, node.Name));
        Node test = new Binary(0, "==", owner, path);
        return name is Str ? test : new Binary(0, "&&", test, new Binary(0, "==", name, new Str(0, node.Name)));
    }

    /// <summary>_root.menu.button: the object itself, wherever the script runs. Null through objects Flash names as it goes.</summary>
    private static Node? PathOf(DisplayNode node)
    {
        if (node.Parent == null) return new Id(0, "_root");
        if (node.Name.Length == 0 || node.Name.StartsWith("instance", StringComparison.Ordinal) && node.Name[8..].All(char.IsDigit)) return null;
        return PathOf(node.Parent) is { } parent ? new Member(0, parent, new Str(0, node.Name)) : null;
    }

    /// <summary>The value counts from where the object already is, so a change to it would add up.</summary>
    private static bool Relative(Node value, Node? target, string property)
    {
        bool found = false;
        new Rewriter((old, _) =>
        {
            if (old is Member { Key: Str k } m && k.Value == property && (target == null ? m.Obj is Id { Name: "this" } : As2Decompiler.Same(m.Obj, target))) found = true;
            return old;
        }).Visit(value);
        return found;
    }

    // ---- Changing it ---------------------------------------------------------------------------------------------------

    /// <summary>Changes the scripts so an object goes from one matrix and opacity to another. Returns the new code of each
    /// script changed; empty when a line that sets a changed value can't be found.</summary>
    public static Dictionary<SwfTag, byte[]> Move(MoviePlayer player, DisplayNode node, Matrix3x2 from, Matrix3x2 to, float fade, bool single)
    {
        var changes = new List<(Spot Spot, double Value, bool Times)>();
        bool Change(string[] properties, double value, bool times)
        {
            if (Locate(player, node, properties, single) is not { } spot) return false;
            changes.Add((spot, value, times));
            return true;
        }
        static (double X, double Y, double Turn) Parts(Matrix3x2 m) =>
            (Math.Sqrt((double)m.M11 * m.M11 + (double)m.M12 * m.M12), Math.Sqrt((double)m.M21 * m.M21 + (double)m.M22 * m.M22), Math.Atan2(m.M12, m.M11) * 180 / Math.PI);
        double dx = Math.Round((to.M31 - from.M31) / 20.0, 1), dy = Math.Round((to.M32 - from.M32) / 20.0, 1);
        var (a, b) = (Parts(from), Parts(to));
        double turn = Math.Round(Math.IEEERemainder(b.Turn - a.Turn, 360), 1);
        bool ok = true;
        if (dx != 0) ok &= Change(["_x"], dx, false);
        if (dy != 0) ok &= Change(["_y"], dy, false);
        if (a.X > 0 && Math.Abs(b.X / a.X - 1) > 0.001) ok &= Change(["_xscale", "_width"], b.X / a.X, true);
        if (a.Y > 0 && Math.Abs(b.Y / a.Y - 1) > 0.001) ok &= Change(["_yscale", "_height"], b.Y / a.Y, true);
        if (turn != 0) ok &= Change(["_rotation"], turn, false);
        if (Math.Abs(fade - 1) > 0.001) ok &= Change(["_alpha"], fade, true);
        if (!ok) return [];

        var result = new Dictionary<SwfTag, byte[]>();
        foreach (var script in changes.GroupBy(c => c.Spot.Site.Script!))
        {
            var tree = script.First().Spot.Tree;
            var at = script.ToLookup(c => c.Spot.Node, ReferenceEqualityComparer.Instance);
            Rewriter rewriter = null!;
            rewriter = new Rewriter((old, now) =>
            {
                foreach (var (spot, value, times) in at[old]) now = Edit(rewriter, now, spot, value, times, single);
                return now;
            });
            string text = As2Printer.Print(rewriter.List(tree.Statements));
            byte[] code = As2Compiler.Compile(text, tree.Source);
            result[script.Key] = script.Key.Kind == SwfTagCode.DoInitAction ? [script.Key.Body[0], script.Key.Body[1], .. code] : code;
        }
        return result;
    }

    private static Node Edit(Rewriter rewriter, Node now, Spot spot, double value, bool times, bool single)
    {
        var only = single && spot.Shared ? spot.Single : null;
        if (spot.Named != null) only = only == null ? spot.Named : new Binary(0, "&&", only, spot.Named);
        Node Changed(Node n) => times ? Times(n, value, only) : Plus(n, value, only);
        switch (spot.Kind)
        {
            case Kind.Value:
                return ((Assign)now) with { Value = Changed(((Assign)now).Value) };
            case Kind.Argument:
            {
                var args = ((Call)now).Args.ToList();
                args[spot.Argument] = Changed(args[spot.Argument]);
                return ((Call)now) with { Args = args };
            }
            case Kind.Start:
            {
                var args = ((Call)now).Args.ToList();
                var props = args.Count > 3 ? ((ObjectLit)args[3]).Props.ToList() : [];
                int i = props.FindLastIndex(p => p.Key == spot.Property);
                var changed = Changed(i >= 0 ? props[i].Value : Number(times ? 100 : 0));
                if (i >= 0) props[i] = (spot.Property, changed);
                // First, so what the call already gives still has its say.
                else props.Insert(0, (spot.Property, changed));
                if (args.Count > 3) args[3] = new ObjectLit(0, props); else args.Add(new ObjectLit(0, props));
                return ((Call)now) with { Args = args };
            }
            default:
            {
                var place = new Member(0, spot.Made!, new Str(0, spot.Property));
                string op = times ? "*=" : "+=";
                Node Line(double v) { var set = new ExprStmt(0, new Assign(0, op, place, Number(v))); return only == null ? set : new If(0, only, new Block(0, [set]), null); }
                rewriter.After.Add((list, i) =>
                {
                    // A line from an earlier change takes this one in.
                    for (int k = i; k < list.Count && k < i + 6; k++)
                    {
                        var set = only == null ? list[k] : list[k] is If { Else: null, Then: Block { Body: [var one] } } test && As2Decompiler.Same(test.Test, only) ? one : null;
                        if (set is not ExprStmt { Expr: Assign { Value: Num had } a } || a.Op != op || !As2Decompiler.Same(a.Target, place)) continue;
                        list[k] = Line(times ? had.Value * value : had.Value + value);
                        return;
                    }
                    list.Insert(i, Line(value));
                });
                return now;
            }
        }
    }

    private static Num Number(double v) { v = Math.Round(v, 3); return new Num(0, v, v == Math.Floor(v) && Math.Abs(v) < int.MaxValue); }

    /// <summary>Takes a change into one made earlier for the same object, among those added at the end of a value.</summary>
    private static Node? Merge(Node n, string op, Node only, Func<double, double> change)
    {
        if (n is not Binary { B: Cond { A: Num had, B: Num } c } b || b.Op != op) return null;
        if (As2Decompiler.Same(c.Test, only)) return b with { B = c with { A = Number(change(had.Value)) } };
        return Merge(b.A, op, only, change) is { } inner ? b with { A = inner } : null;
    }

    private static Node Plus(Node n, double v, Node? only)
    {
        if (only != null)
        {
            if (Merge(n, "+", only, had => had + v) is { } merged) return merged;
            return new Binary(0, "+", n, new Cond(0, only, Number(v), Number(0)));
        }
        return n switch
        {
            Num x => Number(x.Value + v),
            Unary { Op: "-", Arg: Num x } => Number(v - x.Value),
            Binary { Op: "+", B: Num x } b => Sum(b.A, x.Value + v),
            Binary { Op: "-", B: Num x } b => Sum(b.A, v - x.Value),
            _ => Sum(n, v),
        };
        static Node Sum(Node a, double by) => by == 0 ? a : new Binary(0, by < 0 ? "-" : "+", a, Number(Math.Abs(by)));
    }

    private static Node Times(Node n, double v, Node? only)
    {
        if (only != null)
        {
            if (Merge(n, "*", only, had => had * v) is { } merged) return merged;
            return new Binary(0, "*", n, new Cond(0, only, Number(v), Number(1)));
        }
        return n switch
        {
            Num x => Number(x.Value * v),
            Binary { Op: "*", B: Num x } b => new Binary(0, "*", b.A, Number(x.Value * v)),
            _ => new Binary(0, "*", n, Number(v)),
        };
    }
}

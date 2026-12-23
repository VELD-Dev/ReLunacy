using static ReLunacy.Engine.Ui.As2Syntax;

namespace ReLunacy.Engine.Ui;

/// <summary>What a movie's scripts define, for suggestions in another script: classes, functions, variables, the
/// names objects are given, the commands sent to the game.</summary>
public sealed class As2Knowledge
{
    internal sealed record Info(string Name, string? Params, string? Type);
    internal sealed record ClassInfo(string Name, string? Base, List<Info> Members, List<Info> Statics);

    internal readonly Dictionary<string, ClassInfo> Classes = [];
    /// <summary>What the movie's own timeline has: its functions and variables.</summary>
    internal readonly Dictionary<string, Info> Root = [];
    /// <summary>The class of an object by the name it is made with; "option_*" when a number follows.</summary>
    internal readonly Dictionary<string, string> Made = [];
    internal readonly HashSet<string> Commands = [];
    /// <summary>Every name some script sets, defines or takes.</summary>
    internal readonly HashSet<string> Names = [];
    /// <summary>Every name the timelines and scripts call something.</summary>
    internal readonly Dictionary<string, Info> Functions = [];
    public readonly List<Attachable> Symbols;
    public readonly string Movie;

    private As2Knowledge(string movie, List<Attachable> symbols) { Movie = movie; Symbols = symbols; }

    /// <param name="symbols">What <see cref="As2Catalog.Read"/> found in the same movie.</param>
    public static As2Knowledge Read(SwfLibrary library, string movie, List<Attachable> symbols)
    {
        var known = new As2Knowledge(movie, symbols);
        var classOf = symbols.Where(s => s.Class != null).ToDictionary(s => s.Name, s => s.Class!);
        known.Names.UnionWith(library.Exports.Values);
        foreach (var (tag, _) in library.Movie.AllTags())
        {
            if (SwfPlace.IsPlace(tag) && SwfPlace.Parse(tag).Name is { Length: > 0 } placed) known.Names.Add(placed);
            if (tag.Kind is not (SwfTagCode.DoAction or SwfTagCode.DoInitAction)) continue;
            List<Node> tree;
            try { tree = As2Decompiler.Tree(tag.Body, tag.Kind == SwfTagCode.DoInitAction ? 2 : 0, new As2Source()); }
            catch (Exception e) when (e is As2Decompiler.DecompileException or InvalidDataException or IndexOutOfRangeException or ArgumentException or InvalidOperationException) { continue; }
            known.Learn(tree, tag.Kind == SwfTagCode.DoAction && library.Movie.Tags.Contains(tag), classOf);
        }
        foreach (var (_, tag) in library.Characters)
            if (tag.Kind == SwfTagCode.DefineEditText && SwfEditText.Parse(tag.Body).VariableName is { Length: > 0 } variable) known.Names.Add(variable[(variable.LastIndexOf('.') + 1)..]);
        return known;
    }

    /// <summary>Every name a movie's scripts so much as mention: the game's own refer to things it no longer has.</summary>
    public static HashSet<string> Mentioned(SwfLibrary library)
    {
        var names = new HashSet<string>();
        foreach (var (tag, _) in library.Movie.AllTags())
        {
            if (tag.Kind is not (SwfTagCode.DoAction or SwfTagCode.DoInitAction)) continue;
            try
            {
                new Rewriter((n, _) => { if (n is Id i) names.Add(i.Name); else if (n is Member { Key: Str k }) names.Add(k.Value); else if (n is Str s && s.Value.Length < 40) names.Add(s.Value); return n; })
                    .List(As2Decompiler.Tree(tag.Body, tag.Kind == SwfTagCode.DoInitAction ? 2 : 0, new As2Source()));
            }
            catch (Exception e) when (e is As2Decompiler.DecompileException or InvalidDataException or IndexOutOfRangeException or ArgumentException or InvalidOperationException) { }
        }
        foreach (string dotted in names.Where(n => n.Contains('.')).ToList()) names.UnionWith(dotted.Split('.'));
        return names;
    }

    private static Info Of(string name, Node? value) => value is Func f ? new Info(name, string.Join(", ", f.Params), null) : new Info(name, null, TypeOf(value));

    private static string? TypeOf(Node? value) => value switch
    {
        ArrayLit => "Array", Str => "String", Num => "Number", Lit { Word: "true" or "false" } => "Boolean", ObjectLit => "Object",
        New { Callee: Id c } => c.Name, Call { Callee: Member { Key: Str { Value: "attachMovie" or "createEmptyMovieClip" } } } => "MovieClip", _ => null,
    };

    private void Learn(List<Node> tree, bool root, Dictionary<string, string> classOf)
    {
        if (root)
            foreach (var n in tree)
                switch (n)
                {
                    case ExprStmt { Expr: Func { Name.Length: > 0 } f }: Root.TryAdd(f.Name, Of(f.Name, f)); break;
                    case Func { Name.Length: > 0 } f: Root.TryAdd(f.Name, Of(f.Name, f)); break;
                    case VarDecl v: foreach (var (name, init) in v.Vars) Root.TryAdd(name, Of(name, init)); break;
                    case ExprStmt { Expr: Assign { Target: Id t } a }: Root.TryAdd(t.Name, Of(t.Name, a.Value)); break;
                    case ExprStmt { Expr: Assign { Target: Member { Obj: Id { Name: "this" or "_root" }, Key: Str k } } a }: Root.TryAdd(k.Value, Of(k.Value, a.Value)); break;
                }
        Rewriter walk = null!;
        walk = new Rewriter((old, _) =>
        {
            switch (old)
            {
                case Class c:
                    Names.Add(c.Name);
                    Names.Add(c.Name.Split('.')[0]);
                    foreach (var m in c.Members) { Names.Add(m.Name); if (m.Value is Func mf) Functions.TryAdd(m.Name, Of(m.Name, mf)); }
                    break;
                case Func f:
                    if (f.Name.Length > 0) { Names.Add(f.Name); Functions.TryAdd(f.Name, Of(f.Name, f)); }
                    Names.UnionWith(f.Params);
                    break;
                case VarDecl v:
                    foreach (var (name, init) in v.Vars) { Names.Add(name); if (init is Func vf) Functions.TryAdd(name, Of(name, vf)); }
                    break;
                case ForIn f: Names.Add(f.Name); break;
                case Assign { Target: Id t } a: Names.Add(t.Name); if (a.Value is Func af) Functions.TryAdd(t.Name, Of(t.Name, af)); break;
                case Assign { Target: Member { Key: Str k } } a: Names.Add(k.Value); if (a.Value is Func kf) Functions.TryAdd(k.Value, Of(k.Value, kf)); break;
                case ObjectLit o: Names.UnionWith(o.Props.Select(p => p.Key)); break;
                case Call { Callee: Id { Name: "fscommand" }, Args: [Str command, ..] }: Commands.Add(command.Value); break;
                case Call { Callee: Member { Key: Str called }, Args: var args }: Making(called.Value, args); break;
                case Call { Callee: Id called, Args: var args }: Making(called.Name, args); break;
            }
            return old;
        });
        walk.List(tree);

        void Making(string called, List<Node> args)
        {
            string? type = called switch
            {
                "attachMovie" when args is [Str symbol, _, ..] => classOf.GetValueOrDefault(symbol.Value) ?? "MovieClip",
                "createEmptyMovieClip" => "MovieClip", "createTextField" => "TextField", _ => null,
            };
            if (type == null || args.ElementAtOrDefault(called == "attachMovie" ? 1 : 0) is not { } name) return;
            string? key = name switch { Str s => s.Value, Binary { Op: "+", A: Str s } => s.Value + "*", _ => null };
            if (key == null) return;
            Names.Add(key);
            if (!Made.TryAdd(key, type) && Made[key] != type) Made[key] = "MovieClip";
        }

        foreach (var c in tree.OfType<Class>())
        {
            var members = c.Members.Where(m => !m.Static).Select(m => Of(m.Name, m.Value)).ToList();
            new Rewriter((old, _) =>
            {
                if (old is Assign { Target: Member { Obj: Id { Name: "this" }, Key: Str key } } a && !key.Value.StartsWith('_') && !members.Exists(m => m.Name == key.Value)) members.Add(Of(key.Value, a.Value));
                return old;
            }).Visit(c);
            Classes.TryAdd(c.Name, new ClassInfo(c.Name, c.Base, members, c.Members.Where(m => m.Static).Select(m => Of(m.Name, m.Value)).ToList()));
        }
    }
}

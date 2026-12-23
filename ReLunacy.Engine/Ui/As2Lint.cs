using static ReLunacy.Engine.Ui.As2Syntax;

namespace ReLunacy.Engine.Ui;

/// <summary>Something to say about a line of a script, counted from 1.</summary>
public sealed record As2Message(int Line, string Text, bool Error)
{
    /// <summary>Where in the line, from 0; the whole line when the length is 0.</summary>
    public int Column { get; init; }
    public int Length { get; init; }
}

/// <summary>Checks a script as it is written: what stops it compiling, and what compiles but looks wrong.</summary>
public static class As2Lint
{
    public static List<As2Message> Check(string source, As2Source? original = null)
    {
        var found = new List<As2Message>();
        try
        {
            As2Compiler.Compile(source, original);
            var parser = new Parser(Lexer.Lex(source));
            var body = new List<Node>();
            while (!parser.AtEnd) body.Add(parser.Statement());
            Block(body, found);
        }
        catch (As2Compiler.CompileException e) { found.Add(new As2Message(e.Line, e.Reason, true)); }
        // Line numbers of the assembler's text, not the source's.
        catch (As2.AssembleException e) { found.Add(new As2Message(1, e.Message, true)); }
        catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            found.Add(new As2Message(1, e.Message, true));
        }
        return found.Distinct().OrderBy(m => m.Line).ToList();
    }

    private static void Block(List<Node> body, List<As2Message> found)
    {
        for (int i = 0; i < body.Count; i++)
        {
            Walk(body[i], found);
            if (body[i] is Return or Jump && i + 1 < body.Count && body[i + 1] is not Jump) found.Add(new As2Message(body[i + 1].Line, "never runs", false));
        }
    }

    private static void Test(Node? test, List<As2Message> found)
    {
        if (test is Assign { Op: "=" } a) found.Add(new As2Message(a.Line, "= assigns; == compares", false));
        Walk(test, found);
    }

    private static void Walk(Node? n, List<As2Message> found)
    {
        void All(IEnumerable<Node> list) { foreach (var x in list) Walk(x, found); }
        switch (n)
        {
            case Member m: Walk(m.Obj, found); Walk(m.Key, found); return;
            case Call c: Walk(c.Callee, found); All(c.Args); return;
            case New c: Walk(c.Callee, found); All(c.Args); return;
            case Unary u: Walk(u.Arg, found); return;
            case Update u: Walk(u.Target, found); return;
            case Binary b: Walk(b.A, found); Walk(b.B, found); return;
            case Assign a: Walk(a.Target, found); Walk(a.Value, found); return;
            case Cond c: Test(c.Test, found); Walk(c.A, found); Walk(c.B, found); return;
            case ArrayLit a: All(a.Items); return;
            case ObjectLit o: All(o.Props.Select(p => p.Value)); return;
            case Func f: Block(f.Body, found); return;
            case VarDecl v: foreach (var (_, init) in v.Vars) Walk(init, found); return;
            case ExprStmt e:
                if (e.Expr is Binary { Op: "==" or "===" }) found.Add(new As2Message(e.Line, "== compares; = assigns", false));
                Walk(e.Expr, found);
                return;
            case If i: Test(i.Test, found); Walk(i.Then, found); Walk(i.Else, found); return;
            case While w: Test(w.Test, found); Walk(w.Body, found); return;
            case For f: Walk(f.Init, found); Test(f.Test, found); Walk(f.Step, found); Walk(f.Body, found); return;
            case ForIn f: Walk(f.Obj, found); Walk(f.Body, found); return;
            case Switch s: Walk(s.Value, found); foreach (var (t, b) in s.Cases) { Walk(t, found); Block(b, found); } return;
            case With w: Walk(w.Obj, found); Walk(w.Body, found); return;
            case As2Syntax.Block b: Block(b.Body, found); return;
            case Return r: Walk(r.Value, found); return;
            case Class c:
                foreach (var twice in c.Members.GroupBy(m => (m.Static, m.Name)).Where(g => g.Count() > 1))
                    found.Add(new As2Message(twice.Last().Line, $"{twice.Key.Name} is defined twice", false));
                Walk(c.Constructor, found);
                All(c.Members.Select(m => m.Value).OfType<Node>());
                return;
        }
    }
}

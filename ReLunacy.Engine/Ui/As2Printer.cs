using System.Globalization;
using System.Text;
using static ReLunacy.Engine.Ui.As2Syntax;

namespace ReLunacy.Engine.Ui;

/// <summary>Prints an ActionScript 2 syntax tree as source. The same tree always prints the same text, which is how
/// <see cref="As2Compiler"/> recognises functions an edit left alone.</summary>
internal sealed class As2Printer
{
    private readonly StringBuilder _sb = new();
    private int _indent;

    public static string Print(IEnumerable<Node> statements)
    {
        var p = new As2Printer();
        p.Statements(statements);
        return p._sb.ToString();
    }

    private Node? _mark;
    private int _marked;

    /// <summary>The line a node of the tree is printed on, from 1; 0 when it isn't in it.</summary>
    public static int LineOf(IEnumerable<Node> statements, Node node)
    {
        var p = new As2Printer { _mark = node };
        p.Statements(statements);
        return p._marked;
    }

    public static string Print(Node node)
    {
        var p = new As2Printer();
        if (node is Func f) p.Function(f, f.Name); else p.Expr(node, 0);
        return p._sb.ToString();
    }

    private void Line(string s) => _sb.Append(' ', _indent * 4).Append(s).Append('\n');
    private void Begin() => _sb.Append(' ', _indent * 4);

    private void Statements(IEnumerable<Node> list)
    {
        Node? previous = null;
        foreach (var s in list)
        {
            // Room around functions and classes, as a person would leave.
            if (previous != null && (IsLong(s) || IsLong(previous))) _sb.Append('\n');
            Statement(s);
            previous = s;
        }
    }

    private static bool IsLong(Node n) => n is Func or Class || n is ExprStmt { Expr: Assign { Value: Func { Body.Count: > 0 } } };

    private void Body(Node body)
    {
        _sb.Append("{\n");
        _indent++;
        if (body is Block b) Statements(b.Body); else Statement(body);
        _indent--;
        Begin();
        _sb.Append('}');
    }

    private void Statement(Node n)
    {
        switch (n)
        {
            case Empty: Line(";"); return;
            case Block b: Begin(); Body(b); _sb.Append('\n'); return;
            case VarDecl v: Begin(); Vars(v); _sb.Append(";\n"); return;
            case Func f: Begin(); Function(f, f.Name); _sb.Append('\n'); return;
            case ExprStmt e:
                Begin();
                bool wrap = StartsWithBrace(e.Expr);
                if (wrap) _sb.Append('(');
                Expr(e.Expr, 0);
                if (wrap) _sb.Append(')');
                _sb.Append(";\n");
                return;
            case If i:
                Begin();
                while (true)
                {
                    _sb.Append("if (");
                    Expr(i.Test, 0);
                    _sb.Append(") ");
                    Body(i.Then);
                    if (i.Else == null) break;
                    _sb.Append(" else ");
                    if (i.Else is If chained || i.Else is Block { Body: [If only] } && (chained = only) != null) { i = chained; continue; }
                    Body(i.Else);
                    break;
                }
                _sb.Append('\n');
                return;
            case While { Do: true } w:
                Begin(); _sb.Append("do "); Body(w.Body); _sb.Append(" while ("); Expr(w.Test, 0); _sb.Append(");\n");
                return;
            case While w:
                Begin(); _sb.Append("while ("); Expr(w.Test, 0); _sb.Append(") "); Body(w.Body); _sb.Append('\n');
                return;
            case For f:
                Begin();
                _sb.Append("for (");
                if (f.Init is VarDecl d) Vars(d); else if (f.Init is ExprStmt ie) Expr(ie.Expr, 0);
                _sb.Append("; ");
                if (f.Test != null) Expr(f.Test, 0);
                _sb.Append("; ");
                if (f.Step != null) Expr(f.Step, 0);
                _sb.Append(") ");
                Body(f.Body);
                _sb.Append('\n');
                return;
            case ForIn f:
                Begin();
                _sb.Append("for (").Append(f.Declare ? "var " : "").Append(f.Name).Append(" in ");
                Expr(f.Obj, 0);
                _sb.Append(") ");
                Body(f.Body);
                _sb.Append('\n');
                return;
            case Switch s:
                Begin(); _sb.Append("switch ("); Expr(s.Value, 0); _sb.Append(") {\n");
                _indent++;
                foreach (var (test, body) in s.Cases)
                {
                    Begin();
                    if (test == null) _sb.Append("default:\n");
                    else { _sb.Append("case "); Expr(test, 0); _sb.Append(":\n"); }
                    _indent++;
                    Statements(body);
                    _indent--;
                }
                _indent--;
                Line("}");
                return;
            case With w:
                Begin(); _sb.Append("with ("); Expr(w.Obj, 0); _sb.Append(") "); Body(w.Body); _sb.Append('\n');
                return;
            case Return r:
                Begin(); _sb.Append("return");
                if (r.Value != null) { _sb.Append(' '); Expr(r.Value, 0); }
                _sb.Append(";\n");
                return;
            case Jump j: Line(j.IsBreak ? "break;" : "continue;"); return;
            case Class c: ClassText(c); return;
            default: throw new InvalidOperationException(n.GetType().Name);
        }
    }

    private void Vars(VarDecl v)
    {
        _sb.Append("var ");
        for (int i = 0; i < v.Vars.Count; i++)
        {
            if (i > 0) _sb.Append(", ");
            _sb.Append(v.Vars[i].Name);
            if (v.Vars[i].Init is { } init) { _sb.Append(" = "); Expr(init, 1); }
        }
    }

    private void ClassText(Class c)
    {
        Line($"class {c.Name}{(c.Base != null ? " extends " + c.Base : "")} {{");
        _indent++;
        bool gap = false;
        if (c.Constructor.Body.Count > 0 || c.Constructor.Params.Count > 0)
        {
            Begin(); Function(c.Constructor, c.Name[(c.Name.LastIndexOf('.') + 1)..]); _sb.Append('\n');
            gap = true;
        }
        foreach (var m in c.Members)
        {
            if (m.Value is Func || gap) _sb.Append('\n');
            Begin();
            if (m.Static) _sb.Append("static ");
            if (m.Value is Func f)
            {
                string name = m.Name.StartsWith("__get__") ? "get " + m.Name[7..] : m.Name.StartsWith("__set__") ? "set " + m.Name[7..] : m.Name;
                Function(f, name);
                _sb.Append('\n');
                gap = true;
                continue;
            }
            _sb.Append("var ").Append(m.Name);
            if (m.Value != null) { _sb.Append(" = "); Expr(m.Value, 1); }
            _sb.Append(";\n");
            gap = false;
        }
        _indent--;
        Line("}");
    }

    private void Function(Func f, string name)
    {
        _sb.Append("function");
        if (name.Length > 0) _sb.Append(' ').Append(name);
        _sb.Append('(').Append(string.Join(", ", f.Params)).Append(") ");
        if (f.Body.Count == 0) { _sb.Append("{}"); return; }
        Body(new Block(f.Line, f.Body));
    }

    private static bool StartsWithBrace(Node n) => n switch
    {
        ObjectLit or Func => true,
        Member m => StartsWithBrace(m.Obj),
        Call c => StartsWithBrace(c.Callee),
        Binary b => StartsWithBrace(b.A),
        Assign a => StartsWithBrace(a.Target),
        Cond c => StartsWithBrace(c.Test),
        Update { Prefix: false } u => StartsWithBrace(u.Target),
        _ => false,
    };

    // ---- Expressions: precedence 0 comma, 1 assignment, 2 conditional, 3.. binary levels, 13 unary, 14 postfix, 15 primary

    private static int Level(string op) => op switch
    {
        "," => 0, "||" or "or" => 3, "&&" or "and" => 4, "|" => 5, "^" => 6, "&" => 7, "==" or "!=" or "===" or "!==" => 8,
        "<" or ">" or "<=" or ">=" or "instanceof" => 9, "<<" or ">>" or ">>>" => 10, "+" or "-" or "add" => 11, _ => 12,
    };

    private static int Level(Node n) => n switch
    {
        Binary b => Level(b.Op), Assign => 1, Cond => 2, Unary => 13, Update { Prefix: true } => 13, Update => 14,
        Num { Value: < 0 } => 13, Func => 1, _ => 15,
    };

    private void Expr(Node n, int min)
    {
        if (_mark != null && ReferenceEquals(n, _mark)) _marked = 1 + _sb.ToString().Count(c => c == '\n');
        bool paren = Level(n) < min;
        if (paren) _sb.Append('(');
        switch (n)
        {
            case Num v: _sb.Append(Number(v.Value)); break;
            case Str s: _sb.Append(As2.Quote(s.Value)); break;
            case Lit l: _sb.Append(l.Word); break;
            case Id i: _sb.Append(i.Name); break;
            case Member m:
                Expr(m.Obj, m.Obj is Num ? 99 : 14);
                if (m.Key is Str k && IsName(k.Value)) _sb.Append('.').Append(k.Value);
                else { _sb.Append('['); Expr(m.Key, 0); _sb.Append(']'); }
                break;
            case Call c: Expr(c.Callee, c.Callee is New ? 99 : 14); Args(c.Args); break;
            case New nw: _sb.Append("new "); Expr(nw.Callee, nw.Callee is Call ? 99 : 14); Args(nw.Args); break;
            case Unary u:
                _sb.Append(u.Op);
                if (char.IsLetter(u.Op[0]) || u.Arg is Unary { Op: "-" or "+" } or Num { Value: < 0 } or Update { Prefix: true }) _sb.Append(' ');
                Expr(u.Arg, 13);
                break;
            case Update { Prefix: true } u: _sb.Append(u.Op); Expr(u.Target, 14); break;
            case Update u: Expr(u.Target, 14); _sb.Append(u.Op); break;
            case Binary b:
                int level = Level(b.Op);
                Expr(b.A, level);
                _sb.Append(b.Op == "," ? ", " : $" {b.Op} ");
                Expr(b.B, level + 1);
                break;
            case Assign a: Expr(a.Target, 14); _sb.Append($" {a.Op} "); Expr(a.Value, 1); break;
            case Cond c: Expr(c.Test, 3); _sb.Append(" ? "); Expr(c.A, 1); _sb.Append(" : "); Expr(c.B, 1); break;
            case ArrayLit a:
                _sb.Append('[');
                for (int i = 0; i < a.Items.Count; i++) { if (i > 0) _sb.Append(", "); Expr(a.Items[i], 1); }
                _sb.Append(']');
                break;
            case ObjectLit o:
                _sb.Append('{');
                for (int i = 0; i < o.Props.Count; i++)
                {
                    if (i > 0) _sb.Append(", ");
                    _sb.Append(IsName(o.Props[i].Key) ? o.Props[i].Key : As2.Quote(o.Props[i].Key)).Append(": ");
                    Expr(o.Props[i].Value, 1);
                }
                _sb.Append('}');
                break;
            case Func f: Function(f, ""); break;
            default: throw new InvalidOperationException(n.GetType().Name);
        }
        if (paren) _sb.Append(')');
    }

    private void Args(List<Node> args)
    {
        _sb.Append('(');
        for (int i = 0; i < args.Count; i++) { if (i > 0) _sb.Append(", "); Expr(args[i], 1); }
        _sb.Append(')');
    }

    public static string Number(double v) =>
        double.IsNaN(v) ? "NaN" : double.IsPositiveInfinity(v) ? "Infinity" : double.IsNegativeInfinity(v) ? "-Infinity"
        : v == 0 && double.IsNegative(v) ? "-0" : v == Math.Floor(v) && Math.Abs(v) < 1e15 ? v.ToString("0", CultureInfo.InvariantCulture)
        : v.ToString("R", CultureInfo.InvariantCulture);

    public static bool IsName(string s) =>
        s.Length > 0 && (char.IsLetter(s[0]) || s[0] is '_' or '$') && s.All(c => char.IsLetterOrDigit(c) || c is '_' or '$');
}

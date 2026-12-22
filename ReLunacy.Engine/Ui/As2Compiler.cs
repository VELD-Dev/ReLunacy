using System.Globalization;
using System.Text;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// Compiles a subset of ActionScript 2 to action byte code (through <see cref="As2"/>'s assembler text): var,
/// function (statement and expression), if/else, while, do/while, for, for-in, break/continue, return, the usual
/// operators, array/object literals, new, typeof, delete, trace(), fscommand(), getURL(). Locals use DefineLocal;
/// functions are DefineFunction (v1), so this/arguments/_root/_parent/_global resolve as in Flash.
/// Not supported: classes, with, switch, try, labels.
/// </summary>
public static class As2Compiler
{
    public sealed class CompileException(int line, string message) : Exception($"line {line}: {message}")
    {
        public int Line = line;
    }

    public static byte[] Compile(string source) => As2.Assemble(ToAssembly(source));

    public static string ToAssembly(string source)
    {
        var p = new Parser(Lexer.Lex(source));
        var c = new Codegen();
        while (!p.AtEnd) c.Statement(p.Statement());
        return c.Text;
    }

    // ---- Lexer ---------------------------------------------------------------------------------------------

    private enum T { Ident, Number, String, Punct, End }

    private readonly record struct Token(T Kind, string Text, int Line, double Number = 0);

    private static class Lexer
    {
        private static readonly string[] Puncts =
        [
            ">>>=", "===", "!==", ">>>", "<<=", ">>=", "==", "!=", "<=", ">=", "&&", "||", "++", "--", "+=", "-=", "*=", "/=", "%=",
            "&=", "|=", "^=", "<<", ">>", "{", "}", "(", ")", "[", "]", ";", ",", ".", "<", ">", "+", "-", "*", "/", "%", "&", "|",
            "^", "!", "~", "?", ":", "=",
        ];

        public static List<Token> Lex(string s)
        {
            var list = new List<Token>();
            int i = 0, line = 1;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\n') { line++; i++; continue; }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < s.Length && !(s[i] == '*' && s[i + 1] == '/')) { if (s[i] == '\n') line++; i++; }
                    i += 2;
                    continue;
                }
                if (char.IsLetter(c) || c is '_' or '$')
                {
                    int st = i;
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$')) i++;
                    list.Add(new Token(T.Ident, s[st..i], line));
                    continue;
                }
                if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
                {
                    int st = i;
                    double v;
                    if (c == '0' && i + 1 < s.Length && s[i + 1] is 'x' or 'X')
                    {
                        i += 2;
                        while (i < s.Length && Uri.IsHexDigit(s[i])) i++;
                        v = long.Parse(s[(st + 2)..i], NumberStyles.HexNumber);
                    }
                    else
                    {
                        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                        if (i < s.Length && s[i] is 'e' or 'E')
                        {
                            i++;
                            if (i < s.Length && s[i] is '+' or '-') i++;
                            while (i < s.Length && char.IsDigit(s[i])) i++;
                        }
                        v = double.Parse(s[st..i], CultureInfo.InvariantCulture);
                    }
                    list.Add(new Token(T.Number, s[st..i], line, v));
                    continue;
                }
                if (c is '"' or '\'')
                {
                    char q = c;
                    i++;
                    var sb = new StringBuilder();
                    while (i < s.Length && s[i] != q)
                    {
                        if (s[i] == '\n') throw new CompileException(line, "unterminated string");
                        if (s[i] == '\\' && i + 1 < s.Length)
                        {
                            i++;
                            char e = s[i++];
                            switch (e)
                            {
                                case 'n': sb.Append('\n'); break;
                                case 'r': sb.Append('\r'); break;
                                case 't': sb.Append('\t'); break;
                                case 'u': sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; break;
                                case 'x': sb.Append((char)Convert.ToInt32(s.Substring(i, 2), 16)); i += 2; break;
                                default: sb.Append(e); break;
                            }
                            continue;
                        }
                        sb.Append(s[i++]);
                    }
                    if (i >= s.Length) throw new CompileException(line, "unterminated string");
                    i++;
                    list.Add(new Token(T.String, sb.ToString(), line));
                    continue;
                }
                string? p = Puncts.FirstOrDefault(x => string.CompareOrdinal(s, i, x, 0, x.Length) == 0);
                if (p == null) throw new CompileException(line, $"unexpected '{c}'");
                list.Add(new Token(T.Punct, p, line));
                i += p.Length;
            }
            list.Add(new Token(T.End, "", line));
            return list;
        }
    }

    // ---- AST -----------------------------------------------------------------------------------------------

    private abstract record Node(int Line);
    private sealed record Num(int Line, double Value, bool IsInt) : Node(Line);
    private sealed record Str(int Line, string Value) : Node(Line);
    private sealed record Lit(int Line, string Word) : Node(Line); // true false null undefined
    private sealed record Id(int Line, string Name) : Node(Line);
    private sealed record Member(int Line, Node Obj, Node Key) : Node(Line); // Key: Str for .name
    private sealed record Call(int Line, Node Callee, List<Node> Args) : Node(Line);
    private sealed record New(int Line, Node Callee, List<Node> Args) : Node(Line);
    private sealed record Unary(int Line, string Op, Node Arg) : Node(Line);
    private sealed record Update(int Line, string Op, bool Prefix, Node Target) : Node(Line);
    private sealed record Binary(int Line, string Op, Node A, Node B) : Node(Line);
    private sealed record Assign(int Line, string Op, Node Target, Node Value) : Node(Line);
    private sealed record Cond(int Line, Node Test, Node A, Node B) : Node(Line);
    private sealed record ArrayLit(int Line, List<Node> Items) : Node(Line);
    private sealed record ObjectLit(int Line, List<(string Key, Node Value)> Props) : Node(Line);
    private sealed record Func(int Line, string Name, List<string> Params, List<Node> Body) : Node(Line);

    private sealed record VarDecl(int Line, List<(string Name, Node? Init)> Vars) : Node(Line);
    private sealed record ExprStmt(int Line, Node Expr) : Node(Line);
    private sealed record If(int Line, Node Test, Node Then, Node? Else) : Node(Line);
    private sealed record While(int Line, Node Test, Node Body, bool Do) : Node(Line);
    private sealed record For(int Line, Node? Init, Node? Test, Node? Step, Node Body) : Node(Line);
    private sealed record ForIn(int Line, string Name, bool Declare, Node Obj, Node Body) : Node(Line);
    private sealed record Block(int Line, List<Node> Body) : Node(Line);
    private sealed record Return(int Line, Node? Value) : Node(Line);
    private sealed record Jump(int Line, bool IsBreak) : Node(Line);
    private sealed record Empty(int Line) : Node(Line);

    // ---- Parser --------------------------------------------------------------------------------------------

    private sealed class Parser(List<Token> tokens)
    {
        private int _p;
        private Token Cur => tokens[_p];
        public bool AtEnd => Cur.Kind == T.End;

        private bool Is(string punct) => Cur.Kind == T.Punct && Cur.Text == punct;
        private bool IsWord(string w) => Cur.Kind == T.Ident && Cur.Text == w;
        private Token Next() => tokens[_p++];
        private CompileException Error(string m) => new(Cur.Line, m);

        private void Expect(string punct)
        {
            if (!Is(punct)) throw Error($"expected '{punct}', found '{Cur.Text}'");
            _p++;
        }

        private bool Take(string punct)
        {
            if (!Is(punct)) return false;
            _p++;
            return true;
        }

        private string Ident()
        {
            if (Cur.Kind != T.Ident) throw Error($"expected a name, found '{Cur.Text}'");
            return Next().Text;
        }

        private void Semi() => Take(";");

        public Node Statement()
        {
            int line = Cur.Line;
            if (Take(";")) return new Empty(line);
            if (Take("{"))
            {
                var body = new List<Node>();
                while (!Take("}")) { if (AtEnd) throw Error("missing '}'"); body.Add(Statement()); }
                return new Block(line, body);
            }
            if (Cur.Kind == T.Ident)
            {
                switch (Cur.Text)
                {
                    case "var":
                    {
                        _p++;
                        var vars = new List<(string, Node?)>();
                        do
                        {
                            string name = Ident();
                            if (Take(":")) Ident(); // type annotation
                            vars.Add((name, Take("=") ? Assignment() : null));
                        } while (Take(","));
                        Semi();
                        return new VarDecl(line, vars);
                    }
                    case "function" when tokens[_p + 1].Kind == T.Ident:
                        _p++;
                        return Function(Ident(), line);
                    case "if":
                    {
                        _p++;
                        Expect("(");
                        var test = Expression();
                        Expect(")");
                        var then = Statement();
                        Node? els = null;
                        if (IsWord("else")) { _p++; els = Statement(); }
                        return new If(line, test, then, els);
                    }
                    case "while":
                    {
                        _p++;
                        Expect("(");
                        var test = Expression();
                        Expect(")");
                        return new While(line, test, Statement(), false);
                    }
                    case "do":
                    {
                        _p++;
                        var body = Statement();
                        if (!IsWord("while")) throw Error("expected 'while'");
                        _p++;
                        Expect("(");
                        var test = Expression();
                        Expect(")");
                        Semi();
                        return new While(line, test, body, true);
                    }
                    case "for":
                    {
                        _p++;
                        Expect("(");
                        int save = _p;
                        bool declare = IsWord("var");
                        if (declare) _p++;
                        if (Cur.Kind == T.Ident && tokens[_p + 1].Kind == T.Ident && tokens[_p + 1].Text == "in")
                        {
                            string name = Ident();
                            _p++;
                            var obj = Expression();
                            Expect(")");
                            return new ForIn(line, name, declare, obj, Statement());
                        }
                        _p = save;
                        Node? init = null, test = null, step = null;
                        if (!Is(";")) init = IsWord("var") ? Statement() : new ExprStmt(line, Expression());
                        else _p++;
                        if (init is ExprStmt) Expect(";");
                        if (!Is(";")) test = Expression();
                        Expect(";");
                        if (!Is(")")) step = Expression();
                        Expect(")");
                        return new For(line, init, test, step, Statement());
                    }
                    case "return":
                    {
                        _p++;
                        Node? value = Is(";") || Is("}") ? null : Expression();
                        Semi();
                        return new Return(line, value);
                    }
                    case "break" or "continue":
                    {
                        bool isBreak = Next().Text == "break";
                        Semi();
                        return new Jump(line, isBreak);
                    }
                    case "class" or "with" or "switch" or "try" or "throw" or "import" or "interface":
                        throw Error($"'{Cur.Text}' isn't supported");
                }
            }
            var e = Expression();
            Semi();
            return new ExprStmt(line, e);
        }

        private Func Function(string name, int line)
        {
            Expect("(");
            var ps = new List<string>();
            while (!Take(")"))
            {
                ps.Add(Ident());
                if (Take(":")) Ident();
                Take(",");
            }
            if (Take(":")) Ident(); // return type
            Expect("{");
            var body = new List<Node>();
            while (!Take("}")) { if (AtEnd) throw Error("missing '}'"); body.Add(Statement()); }
            return new Func(line, name, ps, body);
        }

        public Node Expression()
        {
            var e = Assignment();
            while (Is(","))
            {
                // Comma: evaluate both, keep the last. Rare; do it as a binary op.
                int line = Next().Line;
                e = new Binary(line, ",", e, Assignment());
            }
            return e;
        }

        private static readonly HashSet<string> AssignOps = ["=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", ">>>="];

        private Node Assignment()
        {
            var left = Conditional();
            if (Cur.Kind == T.Punct && AssignOps.Contains(Cur.Text))
            {
                var op = Next();
                if (left is not (Id or Member)) throw new CompileException(op.Line, "can't assign to that");
                return new Assign(op.Line, op.Text, left, Assignment());
            }
            return left;
        }

        private Node Conditional()
        {
            var test = BinaryOp(0);
            if (!Is("?")) return test;
            int line = Next().Line;
            var a = Assignment();
            Expect(":");
            return new Cond(line, test, a, Assignment());
        }

        private static readonly string[][] Levels =
        [
            ["||"], ["&&"], ["|"], ["^"], ["&"], ["==", "!=", "===", "!=="], ["<", ">", "<=", ">=", "instanceof"],
            ["<<", ">>", ">>>"], ["+", "-"], ["*", "/", "%"],
        ];

        private Node BinaryOp(int level)
        {
            if (level == Levels.Length) return UnaryOp();
            var left = BinaryOp(level + 1);
            while ((Cur.Kind == T.Punct || (Cur.Kind == T.Ident && Cur.Text == "instanceof")) && Levels[level].Contains(Cur.Text))
            {
                var op = Next();
                left = new Binary(op.Line, op.Text, left, BinaryOp(level + 1));
            }
            return left;
        }

        private Node UnaryOp()
        {
            int line = Cur.Line;
            if (Cur.Kind == T.Punct && Cur.Text is "!" or "-" or "+" or "~")
                return new Unary(line, Next().Text, UnaryOp());
            if (Cur.Kind == T.Punct && Cur.Text is "++" or "--")
            {
                string op = Next().Text;
                var target = UnaryOp();
                if (target is not (Id or Member)) throw Error("can't increment that");
                return new Update(line, op, true, target);
            }
            if (IsWord("typeof") || IsWord("delete") || IsWord("void"))
                return new Unary(line, Next().Text, UnaryOp());
            return Postfix();
        }

        private Node Postfix()
        {
            var e = CallChain();
            if (Cur.Kind == T.Punct && Cur.Text is "++" or "--")
            {
                if (e is not (Id or Member)) throw Error("can't increment that");
                return new Update(Cur.Line, Next().Text, false, e);
            }
            return e;
        }

        private Node CallChain()
        {
            Node e;
            int line = Cur.Line;
            if (IsWord("new"))
            {
                _p++;
                Node callee = Primary();
                while (Is(".") || Is("["))
                    callee = Is(".") ? DotMember(callee) : IndexMember(callee);
                var args = Is("(") ? Args() : [];
                e = new New(line, callee, args);
            }
            else e = Primary();
            while (true)
            {
                if (Is(".")) e = DotMember(e);
                else if (Is("[")) e = IndexMember(e);
                else if (Is("(")) e = new Call(Cur.Line, e, Args());
                else return e;
            }
        }

        private Node DotMember(Node obj)
        {
            int line = Next().Line;
            return new Member(line, obj, new Str(line, Ident()));
        }

        private Node IndexMember(Node obj)
        {
            int line = Next().Line;
            var key = Expression();
            Expect("]");
            return new Member(line, obj, key);
        }

        private List<Node> Args()
        {
            Expect("(");
            var list = new List<Node>();
            while (!Take(")"))
            {
                list.Add(Assignment());
                if (!Is(")")) Expect(",");
            }
            return list;
        }

        private Node Primary()
        {
            var t = Cur;
            switch (t.Kind)
            {
                case T.Number:
                    _p++;
                    bool isInt = t.Number == Math.Floor(t.Number) && t.Number is >= int.MinValue and <= int.MaxValue && !t.Text.Contains('.') && !t.Text.Contains('e') && !t.Text.Contains('E');
                    return new Num(t.Line, t.Number, isInt);
                case T.String:
                    _p++;
                    return new Str(t.Line, t.Text);
                case T.Ident:
                    switch (t.Text)
                    {
                        case "true" or "false" or "null" or "undefined": _p++; return new Lit(t.Line, t.Text);
                        case "function":
                            _p++;
                            return Function(Cur.Kind == T.Ident ? Ident() : "", t.Line) with { Name = "" };
                    }
                    _p++;
                    return new Id(t.Line, t.Text);
            }
            if (Take("("))
            {
                var e = Expression();
                Expect(")");
                return e;
            }
            if (Take("["))
            {
                var items = new List<Node>();
                while (!Take("]"))
                {
                    items.Add(Assignment());
                    if (!Is("]")) Expect(",");
                }
                return new ArrayLit(t.Line, items);
            }
            if (Take("{"))
            {
                var props = new List<(string, Node)>();
                while (!Take("}"))
                {
                    var k = Next();
                    if (k.Kind is not (T.Ident or T.String or T.Number)) throw new CompileException(k.Line, "expected a property name");
                    Expect(":");
                    props.Add((k.Text, Assignment()));
                    if (!Is("}")) Expect(",");
                }
                return new ObjectLit(t.Line, props);
            }
            throw Error($"unexpected '{t.Text}'");
        }
    }

    // ---- Code generation -------------------------------------------------------------------------------------

    private sealed class Codegen
    {
        private readonly StringBuilder _sb = new();
        private int _labels;
        private readonly Stack<(string Break, string Continue, bool ForIn)> _loops = new();
        private int _indent;
        private int _line;

        public string Text => _sb.ToString();

        private string Label() => $"L{++_labels}";
        private void Op(string s) => _sb.Append(' ', _indent * 2).Append(s).Append('\n');
        private void Mark(string label) => _sb.Append(label).Append(":\n");
        private CompileException Error(string m) => new(_line, m);

        private static string Number(double v, bool isInt) =>
            isInt ? ((int)v).ToString(CultureInfo.InvariantCulture)
            : v.ToString("R", CultureInfo.InvariantCulture) is var s && (s.Contains('.') || s.Contains('E')) ? s : s + ".0";

        private void PushStr(string s) => Op("Push " + As2.Quote(s));

        public void Statement(Node n)
        {
            _line = n.Line;
            switch (n)
            {
                case Empty: break;
                case Block b: foreach (var s in b.Body) Statement(s); break;
                case VarDecl v:
                    foreach (var (name, init) in v.Vars)
                    {
                        PushStr(name);
                        if (init != null) { Expr(init); Op("DefineLocal"); }
                        else Op("DefineLocal2");
                    }
                    break;
                case Func f:
                    Function(f, f.Name);
                    break;
                case ExprStmt e:
                    Expr(e.Expr, discard: true);
                    break;
                case If i:
                {
                    string els = Label(), end = Label();
                    Expr(i.Test);
                    Op("Not");
                    Op($"If {els}");
                    Statement(i.Then);
                    if (i.Else != null) Op($"Jump {end}");
                    Mark(els);
                    if (i.Else != null) { Statement(i.Else); Mark(end); }
                    break;
                }
                case While w:
                {
                    string top = Label(), cont = Label(), end = Label();
                    _loops.Push((end, cont, false));
                    if (w.Do)
                    {
                        Mark(top);
                        Statement(w.Body);
                        Mark(cont);
                        Expr(w.Test);
                        Op($"If {top}");
                    }
                    else
                    {
                        Mark(top);
                        Mark(cont);
                        Expr(w.Test);
                        Op("Not");
                        Op($"If {end}");
                        Statement(w.Body);
                        Op($"Jump {top}");
                    }
                    Mark(end);
                    _loops.Pop();
                    break;
                }
                case For f:
                {
                    string top = Label(), cont = Label(), end = Label();
                    if (f.Init != null) Statement(f.Init);
                    _loops.Push((end, cont, false));
                    Mark(top);
                    if (f.Test != null)
                    {
                        Expr(f.Test);
                        Op("Not");
                        Op($"If {end}");
                    }
                    Statement(f.Body);
                    Mark(cont);
                    if (f.Step != null) Expr(f.Step, discard: true);
                    Op($"Jump {top}");
                    Mark(end);
                    _loops.Pop();
                    break;
                }
                case ForIn f:
                {
                    string top = Label(), end = Label(), brk = Label();
                    Expr(f.Obj);
                    Op("Enumerate2");
                    _loops.Push((brk, top, true));
                    Mark(top);
                    Op("StoreRegister 0");
                    Op("Push null");
                    Op("Equals2");
                    Op($"If {end}");
                    PushStr(f.Name);
                    Op("Push r0");
                    Op(f.Declare ? "DefineLocal" : "SetVariable");
                    Statement(f.Body);
                    Op($"Jump {top}");
                    // break: drain what the enumeration left on the stack, down to its null.
                    Mark(brk);
                    Op("Push null");
                    Op("StrictEquals");
                    Op("Not");
                    Op($"If {brk}");
                    Mark(end);
                    _loops.Pop();
                    break;
                }
                case Return r:
                    if (r.Value != null) Expr(r.Value); else Op("Push undefined");
                    Op("Return");
                    break;
                case Jump j:
                {
                    if (_loops.Count == 0) throw Error(j.IsBreak ? "break outside a loop" : "continue outside a loop");
                    var loop = _loops.Peek();
                    Op($"Jump {(j.IsBreak ? loop.Break : loop.Continue)}");
                    break;
                }
                default:
                    throw Error("unsupported statement");
            }
        }

        private void Function(Func f, string name)
        {
            Op($"DefineFunction {As2.Quote(name)} ({string.Join(", ", f.Params.Select(As2.Quote))}) {{");
            _indent++;
            var saved = new Stack<(string, string, bool)>(_loops.Reverse());
            _loops.Clear();
            foreach (var s in f.Body) Statement(s);
            foreach (var l in saved.Reverse()) _loops.Push(l);
            _indent--;
            Op("}");
        }

        /// <summary>Pushes the value, or nothing when <paramref name="discard"/>.</summary>
        private void Expr(Node n, bool discard = false)
        {
            _line = n.Line;
            switch (n)
            {
                case Assign a: AssignTo(a, discard); return;
                case Update u: UpdateTarget(u, discard); return;
                case Call c when c.Callee is Id { Name: "trace" } && c.Args.Count == 1:
                    Expr(c.Args[0]);
                    Op("Trace");
                    if (!discard) Op("Push undefined");
                    return;
                case Call c when c.Callee is Id { Name: "fscommand" } && c.Args.Count is 1 or 2:
                    if (c.Args[0] is Str cmd) PushStr("FSCommand:" + cmd.Value);
                    else { PushStr("FSCommand:"); Expr(c.Args[0]); Op("Add2"); }
                    if (c.Args.Count == 2) Expr(c.Args[1]); else PushStr("");
                    Op("GetURL2 0");
                    if (!discard) Op("Push undefined");
                    return;
                case Call c when c.Callee is Id { Name: "getURL" } && c.Args.Count is 1 or 2:
                    Expr(c.Args[0]);
                    if (c.Args.Count == 2) Expr(c.Args[1]); else PushStr("");
                    Op("GetURL2 0");
                    if (!discard) Op("Push undefined");
                    return;
            }
            Value(n);
            if (discard) Op("Pop");
        }

        private void Value(Node n)
        {
            _line = n.Line;
            switch (n)
            {
                case Num num: Op("Push " + Number(num.Value, num.IsInt)); break;
                case Str s: PushStr(s.Value); break;
                case Lit l: Op("Push " + l.Word); break;
                case Id id: PushStr(id.Name); Op("GetVariable"); break;
                case Member m: Value(m.Obj); Key(m.Key); Op("GetMember"); break;
                case Call c when c.Callee is Id bid && Builtins.TryGetValue((bid.Name, c.Args.Count), out var action):
                    foreach (var arg in c.Args) Value(arg);
                    Op(action);
                    break;
                case Call c:
                    for (int i = c.Args.Count - 1; i >= 0; i--) Value(c.Args[i]);
                    Op("Push " + c.Args.Count);
                    switch (c.Callee)
                    {
                        case Id id: PushStr(id.Name); Op("CallFunction"); break;
                        case Member m: Value(m.Obj); Key(m.Key); Op("CallMethod"); break;
                        default: Value(c.Callee); Op("Push undefined"); Op("CallMethod"); break;
                    }
                    break;
                case New nw:
                    for (int i = nw.Args.Count - 1; i >= 0; i--) Value(nw.Args[i]);
                    Op("Push " + nw.Args.Count);
                    switch (nw.Callee)
                    {
                        case Id id: PushStr(id.Name); Op("NewObject"); break;
                        case Member m: Value(m.Obj); Key(m.Key); Op("NewMethod"); break;
                        default: throw Error("can't construct that");
                    }
                    break;
                case ArrayLit a:
                    for (int i = a.Items.Count - 1; i >= 0; i--) Value(a.Items[i]);
                    Op("Push " + a.Items.Count);
                    Op("InitArray");
                    break;
                case ObjectLit o:
                    foreach (var (k, v) in o.Props) { PushStr(k); Value(v); }
                    Op("Push " + o.Props.Count);
                    Op("InitObject");
                    break;
                case Func f:
                    Function(f, "");
                    break;
                case Cond c:
                {
                    string els = Label(), end = Label();
                    Value(c.Test);
                    Op("Not");
                    Op($"If {els}");
                    Value(c.A);
                    Op($"Jump {end}");
                    Mark(els);
                    Value(c.B);
                    Mark(end);
                    break;
                }
                case Unary u:
                    switch (u.Op)
                    {
                        case "!": Value(u.Arg); Op("Not"); break;
                        case "-": Op("Push 0"); Value(u.Arg); Op("Subtract"); break;
                        case "+": Value(u.Arg); Op("ToNumber"); break;
                        case "~": Value(u.Arg); Op("Push -1"); Op("BitXor"); break;
                        case "typeof": Value(u.Arg); Op("TypeOf"); break;
                        case "void": Value(u.Arg); Op("Pop"); Op("Push undefined"); break;
                        case "delete":
                            if (u.Arg is Member m) { Value(m.Obj); Key(m.Key); Op("Delete"); }
                            else if (u.Arg is Id id) { PushStr(id.Name); Op("Delete2"); }
                            else throw Error("can't delete that");
                            break;
                    }
                    break;
                case Binary b:
                    BinaryValue(b);
                    break;
                case Assign or Update:
                    Expr(n);
                    break;
                default:
                    throw Error("unsupported expression");
            }
        }

        /// <summary>Flash's global functions that are actions rather than function objects.</summary>
        private static readonly Dictionary<(string, int), string> Builtins = new()
        {
            [("getTimer", 0)] = "GetTime", [("random", 1)] = "RandomNumber", [("int", 1)] = "ToInteger",
            [("eval", 1)] = "GetVariable", [("targetPath", 1)] = "TargetPath", [("chr", 1)] = "AsciiToChar",
            [("ord", 1)] = "CharToAscii", [("length", 1)] = "StringLength",
        };

        private void BinaryValue(Binary b)
        {
            switch (b.Op)
            {
                case "&&":
                {
                    string end = Label();
                    Value(b.A);
                    Op("PushDuplicate");
                    Op("Not");
                    Op($"If {end}");
                    Op("Pop");
                    Value(b.B);
                    Mark(end);
                    return;
                }
                case "||":
                {
                    string end = Label();
                    Value(b.A);
                    Op("PushDuplicate");
                    Op($"If {end}");
                    Op("Pop");
                    Value(b.B);
                    Mark(end);
                    return;
                }
                case ",":
                    Expr(b.A, discard: true);
                    Value(b.B);
                    return;
            }
            Value(b.A);
            Value(b.B);
            Op(b.Op switch
            {
                "+" => "Add2", "-" => "Subtract", "*" => "Multiply", "/" => "Divide", "%" => "Modulo",
                "==" => "Equals2", "!=" => "Equals2\nNot", "===" => "StrictEquals", "!==" => "StrictEquals\nNot",
                "<" => "Less2", ">" => "Greater", "<=" => "Greater\nNot", ">=" => "Less2\nNot",
                "&" => "BitAnd", "|" => "BitOr", "^" => "BitXor", "<<" => "BitLShift", ">>" => "BitRShift", ">>>" => "BitURShift",
                "instanceof" => "InstanceOf",
                _ => throw Error($"unsupported operator {b.Op}"),
            });
        }

        private void Key(Node key)
        {
            if (key is Str s) PushStr(s.Value);
            else Value(key);
        }

        private static bool Pure(Node n) => n switch
        {
            Id or Str or Num or Lit => true,
            Member m => Pure(m.Obj) && Pure(m.Key),
            _ => false,
        };

        private static string? OpFor(string assignOp) => assignOp switch
        {
            "+=" => "Add2", "-=" => "Subtract", "*=" => "Multiply", "/=" => "Divide", "%=" => "Modulo", "&=" => "BitAnd",
            "|=" => "BitOr", "^=" => "BitXor", "<<=" => "BitLShift", ">>=" => "BitRShift", ">>>=" => "BitURShift", _ => null,
        };

        private void AssignTo(Assign a, bool discard)
        {
            string? op = OpFor(a.Op);
            switch (a.Target)
            {
                case Id id:
                    PushStr(id.Name);
                    if (op != null) { Value(id); Value(a.Value); Op(op); } else Value(a.Value);
                    if (!discard) Op("StoreRegister 0");
                    Op("SetVariable");
                    break;
                case Member m:
                    if (op != null && !Pure(m)) throw Error("compound assignment needs a plain target (a.b or a[\"b\"])");
                    Value(m.Obj);
                    Key(m.Key);
                    if (op != null) { Value(m); Value(a.Value); Op(op); } else Value(a.Value);
                    if (!discard) Op("StoreRegister 0");
                    Op("SetMember");
                    break;
            }
            if (!discard) Op("Push r0");
        }

        private void UpdateTarget(Update u, bool discard)
        {
            if (u.Target is Member m && !Pure(m)) throw Error("++/-- needs a plain target");
            string step = u.Op == "++" ? "Increment" : "Decrement";
            if (!discard && !u.Prefix) Value(u.Target);
            switch (u.Target)
            {
                case Id id:
                    PushStr(id.Name);
                    Value(id);
                    Op(step);
                    if (!discard && u.Prefix) Op("StoreRegister 0");
                    Op("SetVariable");
                    break;
                case Member mm:
                    Value(mm.Obj);
                    Key(mm.Key);
                    Value(mm);
                    Op(step);
                    if (!discard && u.Prefix) Op("StoreRegister 0");
                    Op("SetMember");
                    break;
            }
            if (!discard && u.Prefix) Op("Push r0");
        }
    }
}

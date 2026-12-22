using System.Globalization;
using System.Text;

namespace ReLunacy.Engine.Ui;

/// <summary>ActionScript 2 source: tokens, syntax tree and parser, shared by <see cref="As2Compiler"/> and
/// <see cref="As2Decompiler"/>.</summary>
internal static class As2Syntax
{
    // ---- Lexer ---------------------------------------------------------------------------------------------

    internal enum T { Ident, Number, String, Punct, End }

    internal readonly record struct Token(T Kind, string Text, int Line, double Number = 0);

    internal static class Lexer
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
                        if (s[i] == '\n') throw new As2Compiler.CompileException(line, "unterminated string");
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
                    if (i >= s.Length) throw new As2Compiler.CompileException(line, "unterminated string");
                    i++;
                    list.Add(new Token(T.String, sb.ToString(), line));
                    continue;
                }
                string? p = Puncts.FirstOrDefault(x => string.CompareOrdinal(s, i, x, 0, x.Length) == 0);
                if (p == null) throw new As2Compiler.CompileException(line, $"unexpected '{c}'");
                list.Add(new Token(T.Punct, p, line));
                i += p.Length;
            }
            list.Add(new Token(T.End, "", line));
            return list;
        }
    }

    // ---- Tree ----------------------------------------------------------------------------------------------

    internal abstract record Node(int Line);
    internal sealed record Num(int Line, double Value, bool IsInt) : Node(Line);
    internal sealed record Str(int Line, string Value) : Node(Line);
    internal sealed record Lit(int Line, string Word) : Node(Line); // true false null undefined
    internal sealed record Id(int Line, string Name) : Node(Line);
    internal sealed record Member(int Line, Node Obj, Node Key) : Node(Line); // Key: Str for .name
    internal sealed record Call(int Line, Node Callee, List<Node> Args) : Node(Line);
    internal sealed record New(int Line, Node Callee, List<Node> Args) : Node(Line);
    internal sealed record Unary(int Line, string Op, Node Arg) : Node(Line);
    internal sealed record Update(int Line, string Op, bool Prefix, Node Target) : Node(Line);
    internal sealed record Binary(int Line, string Op, Node A, Node B) : Node(Line);
    internal sealed record Assign(int Line, string Op, Node Target, Node Value) : Node(Line);
    internal sealed record Cond(int Line, Node Test, Node A, Node B) : Node(Line);
    internal sealed record ArrayLit(int Line, List<Node> Items) : Node(Line);
    internal sealed record ObjectLit(int Line, List<(string Key, Node Value)> Props) : Node(Line);
    internal sealed record Func(int Line, string Name, List<string> Params, List<Node> Body) : Node(Line);

    internal sealed record VarDecl(int Line, List<(string Name, Node? Init)> Vars) : Node(Line);
    internal sealed record ExprStmt(int Line, Node Expr) : Node(Line);
    internal sealed record If(int Line, Node Test, Node Then, Node? Else) : Node(Line);
    internal sealed record While(int Line, Node Test, Node Body, bool Do) : Node(Line);
    internal sealed record For(int Line, Node? Init, Node? Test, Node? Step, Node Body) : Node(Line);
    internal sealed record ForIn(int Line, string Name, bool Declare, Node Obj, Node Body) : Node(Line);
    internal sealed record Switch(int Line, Node Value, List<(Node? Test, List<Node> Body)> Cases) : Node(Line);
    internal sealed record With(int Line, Node Obj, Node Body) : Node(Line);
    internal sealed record Block(int Line, List<Node> Body) : Node(Line);
    internal sealed record Return(int Line, Node? Value) : Node(Line);
    internal sealed record Jump(int Line, bool IsBreak) : Node(Line);
    internal sealed record Empty(int Line) : Node(Line);
    /// <summary>class Name extends Base { members }: assignments to the constructor (static) or its prototype.</summary>
    internal sealed record Class(int Line, string Name, string? Base, Func Constructor, List<ClassMember> Members) : Node(Line);
    internal sealed record ClassMember(int Line, bool Static, string Name, Node? Value);

    /// <summary>Rebuilds a tree from the leaves up. The change sees each node as it was and as its children made it.</summary>
    internal sealed class Rewriter(Func<Node, Node, Node> change)
    {
        /// <summary>The functions around the node being changed, the innermost last.</summary>
        public readonly List<Func> Functions = [];
        /// <summary>Added by the change: edits what follows the statement being rebuilt, given the list and where that starts.</summary>
        public readonly List<Action<List<Node>, int>> After = [];

        public List<Node> List(List<Node> list)
        {
            var o = new List<Node>();
            var rest = list.ToList();
            for (int i = 0; i < rest.Count; i++)
            {
                o.Add(Visit(rest[i]));
                foreach (var after in After) after(rest, i + 1);
                After.Clear();
            }
            return o;
        }

        [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(n))]
        private Node? Maybe(Node? n) => n == null ? null : Visit(n);
        private List<Node> Each(List<Node> list) => list.ConvertAll(Visit);

        private Func Function(Func f)
        {
            Functions.Add(f);
            try { return f with { Body = List(f.Body) }; }
            finally { Functions.RemoveAt(Functions.Count - 1); }
        }

        public Node Visit(Node n) => change(n, n switch
        {
            Member m => m with { Obj = Visit(m.Obj), Key = Visit(m.Key) },
            Call c => c with { Callee = Visit(c.Callee), Args = Each(c.Args) },
            New c => c with { Callee = Visit(c.Callee), Args = Each(c.Args) },
            Unary u => u with { Arg = Visit(u.Arg) },
            Update u => u with { Target = Visit(u.Target) },
            Binary b => b with { A = Visit(b.A), B = Visit(b.B) },
            Assign a => a with { Target = Visit(a.Target), Value = Visit(a.Value) },
            Cond c => c with { Test = Visit(c.Test), A = Visit(c.A), B = Visit(c.B) },
            ArrayLit a => a with { Items = Each(a.Items) },
            ObjectLit o => o with { Props = o.Props.ConvertAll(p => (p.Key, Visit(p.Value))) },
            Func f => Function(f),
            VarDecl v => v with { Vars = v.Vars.ConvertAll(x => (x.Name, Maybe(x.Init))) },
            ExprStmt e => e with { Expr = Visit(e.Expr) },
            If i => i with { Test = Visit(i.Test), Then = Visit(i.Then), Else = Maybe(i.Else) },
            While w => w with { Test = Visit(w.Test), Body = Visit(w.Body) },
            For f => f with { Init = Maybe(f.Init), Test = Maybe(f.Test), Step = Maybe(f.Step), Body = Visit(f.Body) },
            ForIn f => f with { Obj = Visit(f.Obj), Body = Visit(f.Body) },
            Switch s => s with { Value = Visit(s.Value), Cases = s.Cases.ConvertAll(c => (Maybe(c.Test), List(c.Body))) },
            With w => w with { Obj = Visit(w.Obj), Body = Visit(w.Body) },
            Block b => b with { Body = List(b.Body) },
            Return r => r with { Value = Maybe(r.Value) },
            Class c => c with { Constructor = Function(c.Constructor), Members = c.Members.ConvertAll(m => m with { Value = Maybe(m.Value) }) },
            _ => n,
        });
    }

    // ---- Parser --------------------------------------------------------------------------------------------

    internal sealed class Parser(List<Token> tokens)
    {
        private int _p;
        private Token Cur => tokens[_p];
        public bool AtEnd => Cur.Kind == T.End;

        private bool Is(string punct) => Cur.Kind == T.Punct && Cur.Text == punct;
        private bool IsWord(string w) => Cur.Kind == T.Ident && Cur.Text == w;
        private Token Next() => tokens[_p++];
        private As2Compiler.CompileException Error(string m) => new(Cur.Line, m);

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

        private void TypeAnnotation() { if (Take(":")) DottedName(); }

        private string DottedName()
        {
            string s = Ident();
            while (Take(".")) s += "." + Ident();
            return s;
        }

        private List<Node> BlockBody()
        {
            Expect("{");
            var body = new List<Node>();
            while (!Take("}")) { if (AtEnd) throw Error("missing '}'"); body.Add(Statement()); }
            return body;
        }

        private Node ClassDecl(int line)
        {
            string name = DottedName();
            string? parent = null;
            if (IsWord("extends")) { _p++; parent = DottedName(); }
            if (IsWord("implements")) { _p++; do DottedName(); while (Take(",")); }
            Expect("{");
            string last = name[(name.LastIndexOf('.') + 1)..];
            Func? ctor = null;
            var members = new List<ClassMember>();
            while (!Take("}"))
            {
                if (AtEnd) throw Error("missing '}'");
                if (Take(";")) continue;
                bool isStatic = false;
                while (Cur.Kind == T.Ident && Cur.Text is "static" or "public" or "private")
                    if (Next().Text == "static") isStatic = true;
                int at = Cur.Line;
                if (IsWord("var"))
                {
                    _p++;
                    string v = Ident();
                    TypeAnnotation();
                    members.Add(new ClassMember(at, isStatic, v, Take("=") ? Assignment() : null));
                    Semi();
                    continue;
                }
                if (!IsWord("function")) throw Error($"expected 'function' or 'var', found '{Cur.Text}'");
                _p++;
                string fn = Ident();
                if (fn is "get" or "set" && Cur.Kind == T.Ident) fn = $"__{fn}__{Ident()}";
                var f = Function(fn, at) with { Name = "" };
                if (fn == last && !isStatic) ctor = f;
                else members.Add(new ClassMember(at, isStatic, fn, f));
            }
            return new Class(line, name, parent, ctor ?? new Func(line, "", [], []), members);
        }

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
                            TypeAnnotation();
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
                    case "class" when tokens[_p + 1].Kind == T.Ident:
                        _p++;
                        return ClassDecl(line);
                    case "with":
                    {
                        _p++;
                        Expect("(");
                        var obj = Expression();
                        Expect(")");
                        return new With(line, obj, Statement());
                    }
                    case "switch":
                    {
                        _p++;
                        Expect("(");
                        var value = Expression();
                        Expect(")");
                        Expect("{");
                        var cases = new List<(Node?, List<Node>)>();
                        while (!Take("}"))
                        {
                            Node? test = null;
                            if (IsWord("case")) { _p++; test = Expression(); }
                            else if (IsWord("default")) _p++;
                            else throw Error("expected 'case' or 'default'");
                            Expect(":");
                            var body = new List<Node>();
                            while (!IsWord("case") && !IsWord("default") && !Is("}")) { if (AtEnd) throw Error("missing '}'"); body.Add(Statement()); }
                            cases.Add((test, body));
                        }
                        return new Switch(line, value, cases);
                    }
                    case "try" or "throw" or "import" or "interface":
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
                TypeAnnotation();
                Take(",");
            }
            TypeAnnotation();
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
                if (left is not (Id or Member)) throw new As2Compiler.CompileException(op.Line, "can't assign to that");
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
            ["||", "or"], ["&&", "and"], ["|"], ["^"], ["&"], ["==", "!=", "===", "!=="], ["<", ">", "<=", ">=", "instanceof"],
            ["<<", ">>", ">>>"], ["+", "-", "add"], ["*", "/", "%"],
        ];

        private Node BinaryOp(int level)
        {
            if (level == Levels.Length) return UnaryOp();
            var left = BinaryOp(level + 1);
            while ((Cur.Kind == T.Punct || (Cur.Kind == T.Ident && Cur.Text is "instanceof" or "and" or "or" or "add")) && Levels[level].Contains(Cur.Text))
            {
                var op = Next();
                left = new Binary(op.Line, op.Text, left, BinaryOp(level + 1));
            }
            return left;
        }

        private Node UnaryOp()
        {
            int line = Cur.Line;
            if (Is("-") && tokens[_p + 1].Kind == T.Number)
            {
                _p++;
                var n = (Num)Primary();
                return new Num(line, -n.Value, n.IsInt && n.Value != 0);
            }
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
                    if (k.Kind is not (T.Ident or T.String or T.Number)) throw new As2Compiler.CompileException(k.Line, "expected a property name");
                    Expect(":");
                    props.Add((k.Text, Assignment()));
                    if (!Is("}")) Expect(",");
                }
                return new ObjectLit(t.Line, props);
            }
            throw Error($"unexpected '{t.Text}'");
        }
    }
}

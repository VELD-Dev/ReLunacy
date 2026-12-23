using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static ReLunacy.Engine.Ui.As2Syntax;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// Compiles ActionScript 2 to action byte code, through <see cref="As2"/>'s assembler text, the way Flash's compiler
/// writes it: locals in registers, class wrappers, one constant pool. Functions that print the same as in the
/// decompiled original keep the original's code. Not supported: try, interface, import. Members are written out in
/// full (this.x), as the decompiler shows them.
/// </summary>
public static partial class As2Compiler
{
    public sealed class CompileException(int line, string message) : Exception($"line {line}: {message}")
    {
        public int Line = line;
        public string Reason = message;
    }

    public static byte[] Compile(string source, As2Source? original = null) => As2.Assemble(ToAssembly(source, original));

    public static string ToAssembly(string source, As2Source? original = null)
    {
        var p = new Parser(Lexer.Lex(source));
        var c = new Codegen(original);
        while (!p.AtEnd) c.Statement(p.Statement());
        return Pool(c.Text) + c.Text;
    }

    /// <summary>The constant pool for a script: every string it pushes, as far as one action holds.</summary>
    private static string Pool(string text)
    {
        var seen = new HashSet<string>();
        var list = new List<string>();
        int size = 4;
        foreach (Match m in PushStrings().Matches(text))
            foreach (Capture c in m.Groups[1].Captures)
            {
                int bytes = Encoding.UTF8.GetByteCount(c.Value);
                if (size + bytes > 60000 || !seen.Add(c.Value)) continue;
                size += bytes;
                list.Add(c.Value);
            }
        return list.Count == 0 ? "" : "ConstantPool " + string.Join(", ", list) + "\n";
    }

    [GeneratedRegex("""^ *Push (?:[^"\n]*("(?:[^"\\\n]|\\.)*"))+""", RegexOptions.Multiline)]
    private static partial Regex PushStrings();

    [GeneratedRegex(@"^( *(?:If|Jump) )L(\d+)$|^L(\d+):$", RegexOptions.Multiline)]
    private static partial Regex Labels();

    /// <summary>The properties a class's __get__x/__set__x functions make, in the order Flash adds them.</summary>
    internal static List<string> Properties(List<ClassMember> members) =>
        members.Where(m => !m.Static && m.Value is Func && (m.Name.StartsWith("__get__") || m.Name.StartsWith("__set__")))
            .Select(m => m.Name[7..]).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>Reading it twice changes nothing: Flash repeats the target of += and ++ in the code.</summary>
    internal static bool Pure(Node n) => n switch
    {
        Id or Str or Num or Lit => true,
        Member m => Pure(m.Obj) && Pure(m.Key),
        Binary b => Pure(b.A) && Pure(b.B),
        Unary { Op: not "delete" } u => Pure(u.Arg),
        _ => false,
    };

    // ---- Code generation -------------------------------------------------------------------------------------

    private sealed class Codegen(As2Source? original)
    {
        private int _raw;

        /// <summary>Where the function being written keeps its names; null on a timeline.</summary>
        private Dictionary<string, int>? _registers;

        /// <summary>The register an identifier lives in, or -1. A timeline has its own four, written _r0.._r3.</summary>
        private int RegisterOf(string name)
        {
            if (_registers != null) return _registers.GetValueOrDefault(name, -1);
            return name.Length == 3 && name.StartsWith("_r") && name[2] is >= '0' and <= '3' ? name[2] - '0' : -1;
        }

        private readonly StringBuilder _sb = new();
        private int _labels;
        private readonly Stack<(string Break, string Continue, bool ForIn)> _loops = new();
        private int _indent;
        private int _line;

        public string Text => _sb.ToString();

        private string Label() => $"L{++_labels}";
        private void Op(string s)
        {
            // Values pushed one after the other share an action.
            bool push = s.StartsWith("Push ");
            if (push && _pushEnd == _sb.Length && _sb.Length - _pushStart < 4000)
            {
                _sb.Length--;
                _sb.Append(", ").Append(s, 5, s.Length - 5).Append('\n');
            }
            else
            {
                if (push) _pushStart = _sb.Length;
                _sb.Append(' ', _indent * 2).Append(s).Append('\n');
            }
            _pushEnd = push ? _sb.Length : -1;
        }

        private int _pushStart, _pushEnd = -1;

        private void Mark(string label)
        {
            _sb.Append(label).Append(":\n");
            _pushEnd = -1;
        }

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
                        if (RegisterOf(name) is var reg and >= 0)
                        {
                            if (init != null) Value(init); else Op("Push undefined");
                            Op($"StoreRegister {reg}");
                            Op("Pop");
                            continue;
                        }
                        PushStr(name);
                        if (init != null) { Value(init); Op("DefineLocal"); }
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
                    Value(i.Test);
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
                    if (RegisterOf(f.Name) is var reg and >= 0)
                    {
                        Op("Push r0");
                        Op($"StoreRegister {reg}");
                        Op("Pop");
                    }
                    else
                    {
                        PushStr(f.Name);
                        Op("Push r0");
                        Op(f.Declare ? "DefineLocal" : "SetVariable");
                    }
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
                case With w:
                    Value(w.Obj);
                    Op("With {");
                    _indent++;
                    Statement(w.Body);
                    _indent--;
                    Op("}");
                    break;
                case Switch s: SwitchOn(s); break;
                case Class c: ClassWrapper(c); break;
                case Jump j:
                {
                    if (_loops.Count == 0) throw Error(j.IsBreak ? "break outside a loop" : "continue outside a loop");
                    var loop = _loops.Peek();
                    if (!j.IsBreak && loop.Continue.Length == 0) throw Error("continue outside a loop");
                    Op($"Jump {(j.IsBreak ? loop.Break : loop.Continue)}");
                    break;
                }
                default:
                    throw Error("unsupported statement");
            }
        }

        private void SwitchOn(Switch s)
        {
            string end = Label();
            var labels = s.Cases.Select(_ => Label()).ToList();
            Value(s.Value);
            Op("StoreRegister 0");
            bool first = true;
            for (int i = 0; i < s.Cases.Count; i++)
            {
                if (s.Cases[i].Test is not { } test) continue;
                if (!first) Op("Push r0");
                first = false;
                Value(test);
                Op("StrictEquals");
                Op($"If {labels[i]}");
            }
            if (first) Op("Pop");
            int fallback = s.Cases.FindIndex(c => c.Test == null);
            Op($"Jump {(fallback < 0 ? end : labels[fallback])}");
            _loops.Push((end, _loops.Count > 0 ? _loops.Peek().Continue : "", false));
            for (int i = 0; i < s.Cases.Count; i++)
            {
                Mark(labels[i]);
                foreach (var n in s.Cases[i].Body) Statement(n);
            }
            Mark(end);
            _loops.Pop();
        }

        /// <summary>class X extends Y: the code Flash writes for it. Registers 1 and 2 hold the constructor and its
        /// prototype.</summary>
        private void ClassWrapper(Class c)
        {
            if (_registers != null) throw Error("a class belongs at the top of a script");
            int l = c.Line;
            Node Dotted(string path) => path.Split('.').Aggregate((Node?)null, (o, part) => o == null ? new Id(l, part) : new Member(l, o, new Str(l, part)))!;
            Node global = Dotted("_global." + c.Name);
            Node made = c.Name.Contains('.') ? Dotted(c.Name) : global;
            Node r1 = new Id(l, "_r1"), r2 = new Id(l, "_r2");
            string[] parts = c.Name.Split('.');
            for (int k = 1; k < parts.Length; k++)
            {
                var package = Dotted("_global." + string.Join('.', parts[..k]));
                Statement(new If(l, new Unary(l, "!", package), new ExprStmt(l, new Assign(l, "=", package, new New(l, new Id(l, "Object"), []))), null));
            }
            var body = new List<Node> { new ExprStmt(l, new Assign(l, "=", made, new Assign(l, "=", r1, c.Constructor))) };
            if (c.Base != null) body.Add(new ExprStmt(l, new Call(l, new Id(l, "extends"), [global, Dotted(c.Base)])));
            body.Add(new ExprStmt(l, new Assign(l, "=", r2, new Member(l, r1, new Str(l, "prototype")))));
            foreach (var m in c.Members)
                if (m.Value != null) body.Add(new ExprStmt(m.Line, new Assign(m.Line, "=", new Member(m.Line, m.Static ? r1 : r2, new Str(m.Line, m.Name)), m.Value)));
            foreach (string p in Properties(c.Members))
            {
                Node Accessor(string name) => c.Members.Any(m => !m.Static && m.Name == name) ? new Member(l, r2, new Str(l, name)) : new Func(l, "", [], []);
                body.Add(new ExprStmt(l, new Call(l, new Member(l, r2, new Str(l, "addProperty")), [new Str(l, p), Accessor("__get__" + p), Accessor("__set__" + p)])));
            }
            body.Add(new ExprStmt(l, new Call(l, new Id(l, "ASSetPropFlags"), [new Member(l, made, new Str(l, "prototype")), new Lit(l, "null"), new Num(l, 1, true)])));
            Statement(new If(l, new Unary(l, "!", global), new Block(l, body), null));
        }

        /// <summary>Names a function's variables: those nested functions, with or eval may look up stay named, the
        /// rest go in registers as Flash does.</summary>
        private sealed class Names
        {
            public readonly List<string> Locals = [];
            public readonly HashSet<string> Used = [], Nested = [];
            public bool ByName;

            public void Visit(Node? n, bool nested)
            {
                void All(IEnumerable<Node> list) { foreach (var x in list) Visit(x, nested); }
                switch (n)
                {
                    case null: return;
                    case Id id: (nested ? Nested : Used).Add(id.Name); return;
                    case Member m: Visit(m.Obj, nested); Visit(m.Key, nested); return;
                    case Call c:
                        if (c.Callee is Id { Name: "eval" or "set" }) ByName = true;
                        Visit(c.Callee, nested); All(c.Args); return;
                    case New c: Visit(c.Callee, nested); All(c.Args); return;
                    case Unary u: Visit(u.Arg, nested); return;
                    case Update u: Visit(u.Target, nested); return;
                    case Binary b: Visit(b.A, nested); Visit(b.B, nested); return;
                    case Assign a: Visit(a.Target, nested); Visit(a.Value, nested); return;
                    case Cond c: Visit(c.Test, nested); Visit(c.A, nested); Visit(c.B, nested); return;
                    case ArrayLit a: All(a.Items); return;
                    case ObjectLit o: All(o.Props.Select(p => p.Value)); return;
                    case Func f: foreach (var x in f.Body) Visit(x, true); return;
                    case VarDecl v:
                        foreach (var (name, init) in v.Vars) { Local(name, nested); Visit(init, nested); }
                        return;
                    case ExprStmt e: Visit(e.Expr, nested); return;
                    case If i: Visit(i.Test, nested); Visit(i.Then, nested); Visit(i.Else, nested); return;
                    case While w: Visit(w.Test, nested); Visit(w.Body, nested); return;
                    case For f: Visit(f.Init, nested); Visit(f.Test, nested); Visit(f.Step, nested); Visit(f.Body, nested); return;
                    case ForIn f:
                        if (f.Declare) Local(f.Name, nested); else (nested ? Nested : Used).Add(f.Name);
                        Visit(f.Obj, nested); Visit(f.Body, nested); return;
                    case Switch s: Visit(s.Value, nested); foreach (var (t, b) in s.Cases) { Visit(t, nested); All(b); } return;
                    case With w: ByName = true; Visit(w.Obj, nested); Visit(w.Body, nested); return;
                    case Block b: All(b.Body); return;
                    case Return r: Visit(r.Value, nested); return;
                }
            }

            private void Local(string name, bool nested) { if (nested) Nested.Add(name); else if (!Locals.Contains(name)) Locals.Add(name); }
        }

        private static readonly (string Name, int Preload, int Suppress)[] Implicit =
            [("this", 0x0100, 0x0200), ("arguments", 0x0400, 0x0800), ("super", 0x1000, 0x2000), ("_root", 0x4000, 0), ("_parent", 0x8000, 0), ("_global", 0x0001, 0)];

        private void Function(Func f, string name)
        {
            if (original != null && original.Functions.TryGetValue(As2Printer.Print(f), out var raw))
            {
                string prefix = $"R{++_raw}_";
                foreach (string line in Labels().Replace(raw, m => m.Groups[2].Success ? $"{m.Groups[1].Value}{prefix}{m.Groups[2].Value}" : $"{prefix}{m.Groups[3].Value}:").TrimEnd('\n').Split('\n'))
                    if (line.EndsWith(':') && !line.Contains(' ')) _sb.Append(line).Append('\n'); else Op(line);
                return;
            }
            var names = new Names();
            foreach (var s in f.Body) names.Visit(s, false);
            bool InRegister(string n) => !names.ByName && !names.Nested.Contains(n);
            var registers = new Dictionary<string, int>();
            int next = 1, flags = 0;
            foreach (var (implicitName, preload, suppress) in Implicit)
            {
                bool shadowed = f.Params.Contains(implicitName) || names.Locals.Contains(implicitName);
                // With and eval find these by name.
                if (names.Used.Contains(implicitName) && !shadowed)
                {
                    if (names.ByName) continue;
                    flags |= preload;
                    registers[implicitName] = next++;
                }
                else flags |= suppress;
            }
            var ps = new List<string>();
            for (int i = 0; i < f.Params.Count; i++)
            {
                string p = f.Params[i];
                // Of two parameters with one name, the last is the one the name means.
                int reg = InRegister(p) && !registers.ContainsKey(p) && f.Params.LastIndexOf(p) == i ? next++ : 0;
                if (reg > 0) registers[p] = reg;
                ps.Add($"r{reg} {As2.Quote(p)}");
            }
            // A register forgets the name: only locals that never had one go there, so a script reads back as it was written.
            foreach (string l in names.Locals)
                if (l.StartsWith("loc", StringComparison.Ordinal) && l.Length > 3 && l[3..].All(char.IsAsciiDigit) && InRegister(l) && !registers.ContainsKey(l) && next < 255) registers[l] = next++;
            Op(registers.Count == 0 && f.Params.Count == 0 && names.Locals.Count == 0
                ? $"DefineFunction {As2.Quote(name)} () {{"
                : $"DefineFunction2 {As2.Quote(name)} regs={next} flags=0x{flags:X4} ({string.Join(", ", ps)}) {{");
            _indent++;
            var savedLoops = _loops.ToArray();
            var savedRegisters = _registers;
            _loops.Clear();
            _registers = registers;
            foreach (var s in f.Body) Statement(s);
            _registers = savedRegisters;
            foreach (var l in savedLoops.Reverse()) _loops.Push(l);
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
                    if (c.Args[0] is Str fixedCommand && (c.Args.Count == 1 || c.Args[1] is Str))
                    {
                        Op($"GetURL {As2.Quote("FSCommand:" + fixedCommand.Value)}, {As2.Quote(c.Args.Count == 2 ? ((Str)c.Args[1]).Value : "")}");
                        if (!discard) Op("Push undefined");
                        return;
                    }
                    if (c.Args[0] is Str cmd) PushStr("FSCommand:" + cmd.Value);
                    else { PushStr("FSCommand:"); Expr(c.Args[0]); Op("Add2"); }
                    if (c.Args.Count == 2) Expr(c.Args[1]); else PushStr("");
                    Op("GetURL2 0");
                    if (!discard) Op("Push undefined");
                    return;
                case Call c when c.Callee is Id callee && Timeline(callee.Name, c.Args):
                    if (!discard) Op("Push undefined");
                    return;
                case Call c when c.Callee is Id { Name: "set" } && c.Args.Count == 2:
                    Value(c.Args[0]);
                    Value(c.Args[1]);
                    Op("SetVariable");
                    if (!discard) Op("Push undefined");
                    return;
                case Call c when c.Callee is Id { Name: "extends" } && c.Args.Count == 2:
                    Value(c.Args[0]);
                    Value(c.Args[1]);
                    Op("Extends");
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

        /// <summary>Flash's timeline functions, which are actions of their own.</summary>
        private bool Timeline(string name, List<Node> args)
        {
            switch (name, args.Count)
            {
                case ("stop", 0): Op("Stop"); return true;
                case ("play", 0): Op("Play"); return true;
                case ("nextFrame", 0): Op("NextFrame"); return true;
                case ("prevFrame", 0): Op("PrevFrame"); return true;
                case ("gotoAndStop" or "gotoAndPlay", 1):
                    if (args[0] is Num frame) Op($"GotoFrame {(int)frame.Value - 1}");
                    else if (args[0] is Str label) Op($"GoToLabel {As2.Quote(label.Value)}");
                    else
                    {
                        Value(args[0]);
                        Op($"GotoFrame2 {(name == "gotoAndPlay" ? 1 : 0)}");
                        return true;
                    }
                    if (name == "gotoAndPlay") Op("Play");
                    return true;
                default: return false;
            }
        }

        private void Value(Node n)
        {
            _line = n.Line;
            switch (n)
            {
                case Num num: Op("Push " + Number(num.Value, num.IsInt)); break;
                case Str s: PushStr(s.Value); break;
                case Lit l: Op("Push " + l.Word); break;
                case Id id when RegisterOf(id.Name) is var reg and >= 0: Op($"Push r{reg}"); break;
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
                        case Id id when RegisterOf(id.Name) >= 0: Value(id); Op("Push undefined"); Op("CallMethod"); break;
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
                        case Id id when RegisterOf(id.Name) >= 0: Value(id); Op("Push undefined"); Op("NewMethod"); break;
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
                    Op($"If {els}");
                    Value(c.B);
                    Op($"Jump {end}");
                    Mark(els);
                    Value(c.A);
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
                            else if (u.Arg is Id id && RegisterOf(id.Name) < 0) { PushStr(id.Name); Op("Delete2"); }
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
            [("ord", 1)] = "CharToAscii", [("length", 1)] = "StringLength", [("Number", 1)] = "ToNumber", [("String", 1)] = "ToString",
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
                "instanceof" => "InstanceOf", "and" => "And", "or" => "Or", "add" => "StringAdd",
                _ => throw Error($"unsupported operator {b.Op}"),
            });
        }

        private void Key(Node key)
        {
            if (key is Str s) PushStr(s.Value);
            else Value(key);
        }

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
                case Id id when RegisterOf(id.Name) is var reg and >= 0:
                    if (op != null) { Value(id); Value(a.Value); Op(op); } else Value(a.Value);
                    Op($"StoreRegister {reg}");
                    if (discard) Op("Pop");
                    return;
                case Id id:
                    PushStr(id.Name);
                    if (op != null) { Value(id); Value(a.Value); Op(op); } else Value(a.Value);
                    if (!discard) Op("StoreRegister 0");
                    Op("SetVariable");
                    break;
                case Member m:
                    if (op != null && !Pure(m)) throw Error("a compound assignment's target can't call anything");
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
            if (u.Target is Member m && !Pure(m)) throw Error("the target of ++ or -- can't call anything");
            string step = u.Op == "++" ? "Increment" : "Decrement";
            if (!discard && !u.Prefix) Value(u.Target);
            switch (u.Target)
            {
                case Id id when RegisterOf(id.Name) is var reg and >= 0:
                    Value(id);
                    Op(step);
                    Op($"StoreRegister {reg}");
                    if (discard || !u.Prefix) Op("Pop");
                    return;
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

using static ReLunacy.Engine.Ui.As2Syntax;

namespace ReLunacy.Engine.Ui;

/// <summary>A decompiled script: its ActionScript 2 source, and each function's own action code by its printed source,
/// so compiling an edited script keeps the untouched functions as the game shipped them.</summary>
public sealed class As2Source
{
    public string Text = "";
    public readonly Dictionary<string, string> Functions = [];
}

/// <summary>
/// ActionScript 2 byte code back to source. Follows the code Flash's own compiler writes: if/else, loops, switch,
/// short-circuit and conditional expressions, compound assignments, class wrappers. Registers holding locals have no
/// names in the movie, so they become loc1, loc2...
/// </summary>
public static class As2Decompiler
{
    public sealed class DecompileException(string message) : Exception(message);

    /// <param name="start">Where the code begins: 2 for a DoInitAction body (past its sprite id), else 0.</param>
    public static As2Source Decompile(byte[] body, int start = 0)
    {
        var result = new As2Source();
        result.Text = As2Printer.Print(Tree(body, start, result));
        return result;
    }

    /// <summary>The syntax tree. Assignments and calls carry the offset of their action as their line.</summary>
    internal static List<Node> Tree(byte[] body, int start, As2Source result) =>
        Classes(new Context(result, null).Run(Read(body, start, body.Length, [])));

    // ---- Instructions ------------------------------------------------------------------------------------------

    private sealed class Ins
    {
        public int Op, Offset, Target = -1;
        public Node? Value;       // Push: one value an instruction
        public int Reg = -1;      // Push of a register, StoreRegister
        public string Name = "", Text = "";
        public int Flags;
        public List<(int Reg, string Name)> Params = [];
        public List<Ins> Body = [];
        public Func<string> Raw = () => "";
    }

    private static List<Ins> Read(byte[] b, int start, int end, List<string> pool)
    {
        var list = new List<Ins>();
        var branches = new List<(Ins, int)>();
        int o = start;
        while (o < end)
        {
            int at = o, op = b[o++], len = 0;
            if (op >= 0x80) { len = b[o] | b[o + 1] << 8; o += 2; }
            var r = new SwfReader(b, o, o + len);
            o += len;
            if (op == 0) break;
            switch (op)
            {
                case 0x88:
                {
                    int count = r.U16();
                    pool.Clear();
                    for (int i = 0; i < count; i++) pool.Add(r.CString());
                    break;
                }
                case 0x96:
                    int first = at;
                    while (!r.AtEnd)
                    {
                        var push = new Ins { Op = 0x96, Offset = first };
                        first = -1;
                        int t = r.U8();
                        switch (t)
                        {
                            case 0: push.Value = new Str(0, r.CString()); break;
                            case 1: push.Value = Number(r.F32()); break;
                            case 2: push.Value = new Lit(0, "null"); break;
                            case 3: push.Value = new Lit(0, "undefined"); break;
                            case 4: push.Reg = r.U8(); break;
                            case 5: push.Value = new Lit(0, r.U8() != 0 ? "true" : "false"); break;
                            case 6: { byte[] d = r.Bytes(8); push.Value = Number(BitConverter.ToDouble([.. d[4..8], .. d[0..4]])); break; }
                            case 7: push.Value = new Num(0, (int)r.U32(), true); break;
                            case 8 or 9:
                            {
                                int i = t == 8 ? r.U8() : r.U16();
                                if (i >= pool.Count) throw new DecompileException($"constant {i} isn't in the pool");
                                push.Value = new Str(0, pool[i]);
                                break;
                            }
                            default: throw new DecompileException($"push type {t}");
                        }
                        list.Add(push);
                    }
                    break;
                case 0x99 or 0x9D:
                {
                    var ins = new Ins { Op = op, Offset = at };
                    branches.Add((ins, o + r.S16()));
                    list.Add(ins);
                    break;
                }
                case 0x87: list.Add(new Ins { Op = op, Offset = at, Reg = r.U8() }); break;
                case 0x81: list.Add(new Ins { Op = op, Offset = at, Flags = r.U16() }); break;
                case 0x9A: list.Add(new Ins { Op = op, Offset = at, Flags = r.U8() }); break;
                case 0x8C: list.Add(new Ins { Op = op, Offset = at, Name = r.CString() }); break;
                case 0x83: list.Add(new Ins { Op = op, Offset = at, Name = r.CString(), Text = r.CString() }); break;
                case 0x9B or 0x8E:
                {
                    var ins = new Ins { Op = op, Offset = at, Name = r.CString() };
                    int count = r.U16();
                    if (op == 0x8E) { r.U8(); ins.Flags = r.U8() << 8 | r.U8(); }
                    for (int i = 0; i < count; i++) ins.Params.Add((op == 0x8E ? r.U8() : 0, r.CString()));
                    int size = r.U16();
                    string[] saved = [.. pool];
                    ins.Body = Read(b, o, o + size, pool);
                    int to = o + size;
                    ins.Raw = () => As2.DisassembleRange(b, at, to, saved);
                    o = to;
                    list.Add(ins);
                    break;
                }
                case 0x94:
                {
                    int size = r.U16();
                    var ins = new Ins { Op = op, Offset = at, Body = Read(b, o, o + size, pool) };
                    o += size;
                    list.Add(ins);
                    break;
                }
                case >= 0x80: throw new DecompileException($"action 0x{op:X2}");
                default: list.Add(new Ins { Op = op, Offset = at }); break;
            }
        }
        foreach (var (ins, target) in branches)
        {
            int index = list.FindIndex(x => x.Offset >= target);
            // Past the last instruction, or onto a ConstantPool or End that has no entry of its own.
            ins.Target = index < 0 ? list.Count : index;
        }
        return list;
    }

    private static Num Number(double v) => new(0, v, v == Math.Floor(v) && Math.Abs(v) <= int.MaxValue && !(v == 0 && double.IsNegative(v)));

    // ---- One function -------------------------------------------------------------------------------------------------

    private sealed record Loop(int Break, int Continue, int Top);

    private sealed class Context(As2Source result, Ins? function)
    {
        private List<Ins> _code = [];
        private readonly Dictionary<int, string> _registers = [];
        private readonly HashSet<string> _declared = [];
        private readonly HashSet<string> _taken = [];
        private readonly List<string> _hoisted = [];
        private readonly Dictionary<List<Ins>, Dictionary<int, List<int>>> _backward = [];
        private int _locals;

        /// <summary>Reads ahead to see whether code fits a shape, without the declarations it meets counting.</summary>
        private T Try<T>(Func<T> read)
        {
            string[] declared = [.. _declared];
            int hoisted = _hoisted.Count;
            try { return read(); }
            finally
            {
                _declared.Clear();
                foreach (string d in declared) _declared.Add(d);
                _hoisted.RemoveRange(hoisted, _hoisted.Count - hoisted);
            }
        }

        public List<Node> Run(List<Ins> code)
        {
            _code = code;
            if (function is { Op: 0x8E })
            {
                int next = 1;
                foreach (var (bit, name) in new[] { (0x0100, "this"), (0x0400, "arguments"), (0x1000, "super"), (0x4000, "_root"), (0x8000, "_parent"), (0x0001, "_global") })
                    if ((function.Flags & bit) != 0) _registers[next++] = name;
                foreach (var (reg, name) in function.Params) { if (reg != 0) _registers[reg] = name; _declared.Add(name); }
            }
            CollectNames(code);
            var stack = new List<Node>();
            var statements = Block(0, code.Count, stack, null);
            if (stack.Count > 0) throw new DecompileException("values left on the stack");
            if (_hoisted.Count > 0) statements.Insert(0, new VarDecl(0, _hoisted.ConvertAll(n => (n, (Node?)null))));
            return statements;
        }

        private void CollectNames(List<Ins> code)
        {
            foreach (var i in code)
            {
                if (i.Value is Str s) _taken.Add(s.Value);
                foreach (var (_, name) in i.Params) _taken.Add(name);
                CollectNames(i.Body);
            }
        }

        private string Register(int reg)
        {
            if (_registers.TryGetValue(reg, out var name)) return name;
            if (function is not { Op: 0x8E }) return _registers[reg] = $"_r{reg}"; // The timeline's own four registers.
            do name = $"loc{++_locals}"; while (_taken.Contains(name));
            return _registers[reg] = name;
        }

        private static Node Pop(List<Node> stack)
        {
            if (stack.Count == 0) throw new DecompileException("stack underflow");
            var n = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return n;
        }

        private static List<Node> PopArgs(List<Node> stack)
        {
            if (Pop(stack) is not Num n) throw new DecompileException("argument count isn't constant");
            var args = new List<Node>();
            for (int i = 0; i < (int)n.Value; i++) args.Add(Pop(stack));
            return args;
        }

        /// <summary>Adds a statement. One made while values wait on the stack is a side effect inside an expression:
        /// x++ used for its value is the case Flash writes.</summary>
        private static void Emit(List<Node> stack, List<Node> to, Node statement)
        {
            if (stack.Count > 0)
            {
                if (statement is ExprStmt { Expr: Update { Prefix: true } u } && Same(stack[^1], u.Target)) { stack[^1] = u with { Prefix = false }; return; }
                throw new DecompileException("statement inside an expression");
            }
            to.Add(statement);
        }

        private Node AssignTo(Node target, Node value, int at = 0)
        {
            if (value is Unary { Op: "inc" or "dec" } step && Pure(target) && Same(step.Arg, target)) return new Update(at, step.Op == "inc" ? "++" : "--", true, target);
            if (value is Binary { Op: "+" or "-" or "*" or "/" or "%" or "&" or "|" or "^" or "<<" or ">>" or ">>>" } b && Pure(target) && Same(b.A, target))
                return new Assign(at, b.Op + "=", target, Plain(b.B));
            return new Assign(at, "=", target, Plain(value));
        }

        /// <summary>Increment/Decrement away from an update: x + 1 as Flash's own ++ value.</summary>
        private static Node Plain(Node n) => n is Unary { Op: "inc" or "dec" } u ? new Binary(0, u.Op == "inc" ? "+" : "-", u.Arg, new Num(0, 1, true)) : n;

        /// <summary>A register's first assignment declares it.</summary>
        private Node RegisterStatement(int reg, Node value)
        {
            string name = Register(reg);
            if (function is { Op: 0x8E } && _declared.Add(name) && name.StartsWith("loc"))
                return new VarDecl(0, [(name, value is Lit { Word: "undefined" } ? null : Plain(value))]);
            return new ExprStmt(0, AssignTo(new Id(0, name), value));
        }

        private static Node Negate(Node n) => n switch
        {
            Unary { Op: "!" } u => u.Arg,
            // Each of these is written as its opposite and a Not, so undoing the Not gives the opposite exactly.
            Binary { Op: ">=" } b => b with { Op = "<" },
            Binary { Op: "<=" } b => b with { Op = ">" },
            Binary { Op: "!=" } b => b with { Op = "==" },
            Binary { Op: "!==" } b => b with { Op = "===" },
            _ => new Unary(0, "!", n),
        };

        private static Node Variable(Node name) =>
            name is Str s && As2Printer.IsName(s.Value) ? new Id(0, s.Value) : new Call(0, new Id(0, "eval"), [name]);

        private int LoopEnd(int i, int end, Loop? loop)
        {
            if (loop != null && loop.Top == i) return -1;
            if (!_backward.TryGetValue(_code, out var map))
            {
                _backward[_code] = map = [];
                for (int j = 0; j < _code.Count; j++)
                    if (_code[j].Target >= 0 && _code[j].Target <= j) { if (!map.TryGetValue(_code[j].Target, out var l)) map[_code[j].Target] = l = []; l.Add(j); }
            }
            return map.TryGetValue(i, out var from) ? from.LastOrDefault(j => j < end, -1) : -1;
        }

        private List<Node> Block(int i, int end, List<Node> stack, Loop? loop)
        {
            var o = new List<Node>();
            while (i < end)
            {
                int back = LoopEnd(i, end, loop);
                if (back > i) { i = ReadLoop(i, back, stack, o); continue; }
                i = Step(i, end, stack, o, loop);
            }
            return o;
        }

        // ---- Loops

        private int ReadLoop(int top, int back, List<Node> stack, List<Node> o)
        {
            if (stack.Count > 0) throw new DecompileException("loop inside an expression");
            if (_code[back].Op == 0x9D)
            {
                // do { } while (test): the test is what the body leaves on the stack.
                var left = new List<Node>();
                var repeated = Block(top, back, left, new Loop(back + 1, -1, top));
                if (left.Count != 1) throw new DecompileException("do/while without a test");
                o.Add(new While(0, left[0], new Block(0, repeated), true));
                return back + 1;
            }
            var cond = new List<Node>();
            var none = new List<Node>();
            int i = top;
            Node test = new Lit(0, "true");
            int bodyStart = top;
            // The test is the code up to the first branch out, when that code does nothing else.
            string[] declared = [.. _declared];
            while (i < back)
            {
                var ins = _code[i];
                if (ins.Op == 0x9D && ins.Target == back + 1 && cond.Count == 1 && none.Count == 0)
                {
                    test = Negate(cond[0]);
                    bodyStart = i + 1;
                    break;
                }
                if (ins.Op == 0x99) break;
                try { i = Step(i, back, cond, none, null); } catch (DecompileException) { break; }
                if (none.Count > 0) break;
            }
            if (bodyStart == top)
            {
                _declared.Clear();
                foreach (string d in declared) _declared.Add(d);
            }
            // continue in a for loop jumps to its step, a place in the body nothing else explains.
            string[] before = [.. _declared];
            List<Node>? body = null;
            int step = -1;
            try { body = Block(bodyStart, back, [], new Loop(back + 1, top, top)); }
            catch (DecompileException)
            {
                step = Enumerable.Range(bodyStart, back - bodyStart).Where(j => _code[j].Op == 0x99 && _code[j].Target > j && _code[j].Target < back)
                    .Select(j => _code[j].Target).Where(t => IsStep(t, back)).DefaultIfEmpty(-1).Max();
                if (step < 0) throw;
                _declared.Clear();
                foreach (string d in before) _declared.Add(d);
            }
            if (body != null)
            {
                // for (init; test; step) is only a while with its step last: shown as for when all three name one variable.
                if (body.Count > 1 && body[^1] is ExprStmt { Expr: Update or Assign } last && Target(last.Expr) is { } counter && Mentions(test, counter)
                    && o.Count > 0 && Counter(o[^1]) is { } init && Same(init, counter) && !HasContinue(body))
                {
                    var start = o[^1];
                    o.RemoveAt(o.Count - 1);
                    body.RemoveAt(body.Count - 1);
                    o.Add(new For(0, start, test, Postfix(last.Expr), new Block(0, body)));
                }
                else o.Add(new While(0, test, new Block(0, body), false));
                return back + 1;
            }
            var inner = Block(bodyStart, step, [], new Loop(back + 1, step, top));
            var steps = Block(step, back, [], null);
            if (steps.Count == 0 || steps.Any(s => s is not ExprStmt)) throw new DecompileException("loop step");
            var expr = steps.Select(s => Postfix(((ExprStmt)s).Expr)).Aggregate((a, b) => new Binary(0, ",", a, b));
            Node? first = null;
            if (o.Count > 0 && Counter(o[^1]) != null) { first = o[^1]; o.RemoveAt(o.Count - 1); }
            o.Add(new For(0, first, test, expr, new Block(0, inner)));
            return back + 1;
        }

        private static Node Postfix(Node e) => e is Update u ? u with { Prefix = false } : e;

        /// <summary>From here to the loop's end is short straight code: a for loop's step.</summary>
        private bool IsStep(int from, int back)
        {
            if (back - from > 24) return false;
            for (int j = from; j < back; j++) if (_code[j].Op is 0x99 or 0x9D or 0x3E or 0x9B or 0x8E) return false;
            return true;
        }

        private static bool HasContinue(List<Node> body) => body.Any(n => n switch
        {
            Jump { IsBreak: false } => true,
            If i => HasContinue([i.Then]) || i.Else != null && HasContinue([i.Else]),
            Block b => HasContinue(b.Body),
            Switch s => s.Cases.Any(c => HasContinue(c.Body)),
            With w => HasContinue([w.Body]),
            _ => false,
        });

        private static Node? Target(Node e) => e switch { Update u => u.Target, Assign a => a.Target, _ => null };
        private static Node? Counter(Node s) => s switch
        {
            VarDecl { Vars: [{ Init: not null } v] } => new Id(0, v.Name),
            ExprStmt { Expr: Assign { Op: "=" } a } => a.Target,
            _ => null,
        };

        private static bool Mentions(Node n, Node what) => Same(n, what) || n switch
        {
            Member m => Mentions(m.Obj, what) || Mentions(m.Key, what),
            Binary b => Mentions(b.A, what) || Mentions(b.B, what),
            Unary u => Mentions(u.Arg, what),
            Call c => Mentions(c.Callee, what) || c.Args.Any(a => Mentions(a, what)),
            _ => false,
        };

        private int ReadForIn(int i, int end, Node obj, List<Node> stack, List<Node> o)
        {
            // Enumerate2 | top: StoreRegister 0, Push null, Equals2, If end | variable = r0 | body | Jump top
            int top = i + 1;
            if (stack.Count > 0 || top + 4 > end || _code[top].Op != 0x87 || _code[top + 3].Op != 0x9D) throw new DecompileException("for-in");
            int stop = _code[top + 3].Target;
            int back = -1;
            for (int j = top + 4; j < stop && j < end; j++) if (_code[j].Op == 0x99 && _code[j].Target == top) back = j;
            if (back < 0) throw new DecompileException("for-in without a loop");
            int k = top + 4;
            string name;
            bool declare = false;
            if (_code[k].Op == 0x96 && _code[k].Value is Str v && _code[k + 1].Reg == 0 && _code[k + 2].Op is 0x3C or 0x1D)
            {
                name = v.Value;
                declare = _code[k + 2].Op == 0x3C;
                k += 3;
            }
            else if (_code[k].Op == 0x96 && _code[k].Reg == 0 && _code[k + 1].Op == 0x87)
            {
                name = Register(_code[k + 1].Reg);
                declare = function is { Op: 0x8E } && _declared.Add(name);
                k += 2;
                if (_code[k].Op == 0x17) k++;
            }
            else throw new DecompileException("for-in variable");
            // break leaves through code that drains the enumeration, between the last jump and the end.
            var body = Block(k, back, [], new Loop(back + 1, top, top));
            o.Add(new ForIn(0, name, declare, obj, new Block(0, body)));
            return stop;
        }

        // ---- Switch

        private int ReadSwitch(int i, int end, Node value, List<Node> o, Loop? loop)
        {
            var tests = new List<(Node Test, int At)>();
            int k = i + 1;
            while (true)
            {
                var stack = new List<Node>();
                var none = new List<Node>();
                if (tests.Count > 0)
                {
                    if (k >= end || _code[k].Op != 0x96 || _code[k].Reg != 0) break;
                    k++;
                }
                try { while (k < end && _code[k].Op is not (0x66 or 0x9D or 0x99) && none.Count == 0) k = Step(k, end, stack, none, null); }
                catch (DecompileException) { return 0; }
                if (k + 1 >= end || _code[k].Op != 0x66 || _code[k + 1].Op != 0x9D || stack.Count != 1 || none.Count > 0) return 0;
                tests.Add((stack[0], _code[k + 1].Target));
                k += 2;
            }
            if (tests.Count == 0 || k >= end || _code[k].Op != 0x99) return 0;
            int fallback = _code[k].Target;
            int bodies = k + 1;
            int last = Math.Max(tests.Max(t => t.At), fallback);
            if (last > end) return 0;
            // Where break goes: past the default, or the default's own place when there isn't one.
            int stop = -1;
            for (int j = bodies; j < last; j++)
                if (_code[j].Op == 0x99 && _code[j].Target >= last && _code[j].Target <= end && (stop < 0 || _code[j].Target < stop)) stop = _code[j].Target;
            if (stop < 0) stop = fallback == last ? last : end;
            if (loop != null && stop > last && (stop == loop.Break || stop == loop.Continue)) return 0;
            bool hasDefault = fallback != stop;
            var starts = tests.Select(t => t.At).Append(fallback).Where(s => s != stop).Distinct().Order().ToList();
            var cases = new List<(Node?, List<Node>)>();
            var inside = new Loop(stop, loop?.Continue ?? -1, loop?.Top ?? -1);
            // Tests sharing a body are written in test order, the body under the last.
            for (int s = 0; s < starts.Count; s++)
            {
                var labels = tests.Where(t => t.At == starts[s]).Select(t => (Node?)t.Test).ToList();
                if (hasDefault && fallback == starts[s]) labels.Add(null);
                var body = Block(starts[s], s + 1 < starts.Count ? starts[s + 1] : stop, [], inside);
                for (int l = 0; l < labels.Count; l++) cases.Add((labels[l], l == labels.Count - 1 ? body : []));
            }
            foreach (var (test, _) in tests.Where(t => t.At == stop)) cases.Add((test, []));
            o.Add(new Switch(0, value, cases));
            return stop;
        }

        // ---- Everything else

        private int Step(int i, int end, List<Node> stack, List<Node> o, Loop? loop)
        {
            var ins = _code[i];
            void Bin(string op) { var b = Plain(Pop(stack)); var a = Plain(Pop(stack)); stack.Add(op == "-" && a is Num { Value: 0 } && b is not Num ? new Unary(0, "-", b) : new Binary(0, op, a, b)); }
            void Builtin(string name, int count)
            {
                var args = new List<Node>();
                for (int k = 0; k < count; k++) args.Insert(0, Plain(Pop(stack)));
                stack.Add(new Call(0, new Id(0, name), args));
            }
            void Do(Node expr) => Emit(stack, o, new ExprStmt(0, expr));
            Node Value() => Plain(Pop(stack));

            switch (ins.Op)
            {
                case 0x96:
                    stack.Add(ins.Value ?? new Id(0, Register(ins.Reg)));
                    return i + 1;
                case 0x17:
                    // Flash pops after a class wrapper's if, where one way in has nothing to pop.
                    if (stack.Count > 0) Do2(stack, o, Value());
                    return i + 1;
                case 0x1C: stack.Add(Variable(Value())); return i + 1;
                case 0x4E: { var k = Value(); stack.Add(new Member(0, Value(), k)); return i + 1; }
                case 0x1D or 0x4F or 0x3C:
                {
                    var v = Pop(stack);
                    var k = Value();
                    Node target = ins.Op == 0x4F ? new Member(0, Value(), k) : Variable(k);
                    // a = b = value: the value waits in register 0 and is pushed back.
                    if (v is Unary { Op: "kept" } kept)
                    {
                        if (i + 1 < end && _code[i + 1] is { Op: 0x96, Reg: 0 }) { stack.Add(AssignTo(target, kept.Arg, ins.Offset)); return i + 2; }
                        v = kept.Arg;
                    }
                    if (ins.Op == 0x3C)
                    {
                        if (target is not Id id) throw new DecompileException("computed local name");
                        Emit(stack, o, new VarDecl(0, [(id.Name, Plain(v))]));
                    }
                    else if (target is Call) Do(new Call(0, new Id(0, "set"), [k, Plain(v)]));
                    else Do(AssignTo(target, v, ins.Offset));
                    return i + 1;
                }
                case 0x41:
                    Emit(stack, o, new VarDecl(0, [(Value() is Str n ? n.Value : throw new DecompileException("computed local name"), null)]));
                    return i + 1;
                case 0x87:
                {
                    if (i + 1 < end && _code[i + 1].Op == 0x17)
                    {
                        var v = Pop(stack);
                        Emit(stack, o, RegisterStatement(ins.Reg, v));
                        return i + 2;
                    }
                    var value = Pop(stack);
                    if (ins.Reg == 0)
                    {
                        if (stack.Count == 0 && ReadSwitch(i, end, Plain(value), o, loop) is int next and > 0) return next;
                        stack.Add(new Unary(0, "kept", value));
                        return i + 1;
                    }
                    var target = new Id(0, Register(ins.Reg));
                    if (function is { Op: 0x8E } && target.Name.StartsWith("loc") && _declared.Add(target.Name)) _hoisted.Add(target.Name);
                    stack.Add(AssignTo(target, value));
                    return i + 1;
                }
                case 0x4C:
                {
                    // a && b: Dup Not If Pop b.  a || b: Dup If Pop b.
                    bool and = i + 1 < end && _code[i + 1].Op == 0x12;
                    int branch = and ? i + 2 : i + 1;
                    if (branch + 1 < end && _code[branch].Op == 0x9D && _code[branch + 1].Op == 0x17 && _code[branch].Target is var to && to > branch && to <= end)
                    {
                        var right = new List<Node>();
                        var side = Block(branch + 2, to, right, null);
                        if (side.Count > 0 || right.Count != 1) throw new DecompileException("short circuit");
                        stack.Add(new Binary(0, and ? "&&" : "||", Value(), Plain(right[0])));
                        return to;
                    }
                    throw new DecompileException("duplicate");
                }
                case 0x9D: return Branch(i, end, stack, o, loop);
                case 0x99:
                {
                    if (loop != null && ins.Target == loop.Break) Emit(stack, o, new Jump(0, true));
                    else if (loop != null && ins.Target == loop.Continue) Emit(stack, o, new Jump(0, false));
                    else if (ins.Target != i + 1 && ins.Target != end && !AfterReturn(i)) throw new DecompileException("jump");
                    return i + 1;
                }
                case 0x9B or 0x8E:
                {
                    var f = new Func(0, ins.Name, ins.Params.Select(p => p.Name).ToList(), new Context(result, ins).Run(ins.Body));
                    result.Functions.TryAdd(As2Printer.Print(f), ins.Raw());
                    if (ins.Name.Length > 0) Emit(stack, o, f); else stack.Add(f);
                    return i + 1;
                }
                case 0x94:
                {
                    var obj = Value();
                    var outer = _code;
                    _code = ins.Body;
                    var body = Block(0, _code.Count, [], null);
                    _code = outer;
                    Emit(stack, o, new With(0, obj, new Block(0, body)));
                    return i + 1;
                }
                case 0x55 or 0x46: return ReadForIn(i, end, ins.Op == 0x55 ? Value() : Variable(Value()), stack, o);
                case 0x3E:
                {
                    var v = Value();
                    Emit(stack, o, new Return(0, v is Lit { Word: "undefined" } ? null : v));
                    return i + 1;
                }
                case 0x3D: { var f = Variable(Value()); stack.Add(new Call(ins.Offset, f, PopArgs(stack).ConvertAll(Plain))); return i + 1; }
                case 0x52 or 0x53:
                {
                    var name = Value();
                    var obj = Value();
                    var args = PopArgs(stack).ConvertAll(Plain);
                    Node callee = name is Lit { Word: "undefined" } or Str { Value: "" } ? obj : new Member(0, obj, name);
                    stack.Add(ins.Op == 0x52 ? new Call(ins.Offset, callee, args) : new New(ins.Offset, callee, args));
                    return i + 1;
                }
                case 0x40: { var f = Variable(Value()); stack.Add(new New(ins.Offset, f, PopArgs(stack).ConvertAll(Plain))); return i + 1; }
                case 0x42: stack.Add(new ArrayLit(0, PopArgs(stack).ConvertAll(Plain))); return i + 1;
                case 0x43:
                {
                    if (Pop(stack) is not Num count) throw new DecompileException("object size");
                    var props = new List<(string, Node)>();
                    for (int k = 0; k < (int)count.Value; k++)
                    {
                        var v = Value();
                        props.Insert(0, (Value() is Str key ? key.Value : throw new DecompileException("computed key"), v));
                    }
                    stack.Add(new ObjectLit(0, props));
                    return i + 1;
                }
                case 0x12:
                {
                    var a = Value();
                    // != and friends are the opposite test and a Not; a doubled Not stays (it makes a Boolean).
                    stack.Add(a switch
                    {
                        Binary { Op: "==" } b => b with { Op = "!=" },
                        Binary { Op: "===" } b => b with { Op = "!==" },
                        Binary { Op: "<" } b => b with { Op = ">=" },
                        Binary { Op: ">" } b => b with { Op = "<=" },
                        _ => new Unary(0, "!", a),
                    });
                    return i + 1;
                }
                case 0x50: stack.Add(new Unary(0, "inc", Value())); return i + 1;
                case 0x51: stack.Add(new Unary(0, "dec", Value())); return i + 1;
                case 0x47: Bin("+"); return i + 1;
                case 0x0B: Bin("-"); return i + 1;
                case 0x0C: Bin("*"); return i + 1;
                case 0x0D: Bin("/"); return i + 1;
                case 0x3F: Bin("%"); return i + 1;
                case 0x48: Bin("<"); return i + 1;
                case 0x67: Bin(">"); return i + 1;
                case 0x49: Bin("=="); return i + 1;
                case 0x66: Bin("==="); return i + 1;
                case 0x60: Bin("&"); return i + 1;
                case 0x61: Bin("|"); return i + 1;
                case 0x62: Bin("^"); return i + 1;
                case 0x63: Bin("<<"); return i + 1;
                case 0x64: Bin(">>"); return i + 1;
                case 0x65: Bin(">>>"); return i + 1;
                case 0x54: Bin("instanceof"); return i + 1;
                case 0x10: Bin("and"); return i + 1;
                case 0x11: Bin("or"); return i + 1;
                case 0x21: Bin("add"); return i + 1;
                case 0x44: stack.Add(new Unary(0, "typeof", Value())); return i + 1;
                case 0x3A: { var k = Value(); stack.Add(new Unary(0, "delete", new Member(0, Value(), k))); return i + 1; }
                case 0x3B: stack.Add(new Unary(0, "delete", Variable(Value()))); return i + 1;
                case 0x4A: Builtin("Number", 1); return i + 1;
                case 0x4B: Builtin("String", 1); return i + 1;
                case 0x34: Builtin("getTimer", 0); return i + 1;
                case 0x18: Builtin("int", 1); return i + 1;
                case 0x30: Builtin("random", 1); return i + 1;
                case 0x45: Builtin("targetPath", 1); return i + 1;
                case 0x14: Builtin("length", 1); return i + 1;
                case 0x32: Builtin("ord", 1); return i + 1;
                case 0x33: Builtin("chr", 1); return i + 1;
                case 0x26: Do(new Call(0, new Id(0, "trace"), [Value()])); return i + 1;
                case 0x04: Do(new Call(0, new Id(0, "nextFrame"), [])); return i + 1;
                case 0x05: Do(new Call(0, new Id(0, "prevFrame"), [])); return i + 1;
                case 0x06: Do(new Call(0, new Id(0, "play"), [])); return i + 1;
                case 0x07: Do(new Call(0, new Id(0, "stop"), [])); return i + 1;
                case 0x81 or 0x8C:
                {
                    Node frame = ins.Op == 0x81 ? new Num(0, ins.Flags + 1, true) : new Str(0, ins.Name);
                    bool play = i + 1 < end && _code[i + 1].Op == 0x06;
                    Do(new Call(0, new Id(0, play ? "gotoAndPlay" : "gotoAndStop"), [frame]));
                    return play ? i + 2 : i + 1;
                }
                case 0x83: Do(Url(new Str(0, ins.Name), new Str(0, ins.Text))); return i + 1;
                case 0x9A when ins.Flags == 0: { var t = Value(); Do(Url(Value(), t)); return i + 1; }
                case 0x69:
                {
                    var parent = Value();
                    Do(new Call(0, new Id(0, "extends"), [Value(), parent]));
                    return i + 1;
                }
                default: throw new DecompileException($"action 0x{ins.Op:X2}");
            }
        }

        private bool AfterReturn(int i) => i > 0 && _code[i - 1].Op is 0x3E or 0x99;

        private static void Do2(List<Node> stack, List<Node> o, Node value) => Emit(stack, o, new ExprStmt(0, value));

        private static Node Url(Node url, Node target)
        {
            const string Prefix = "FSCommand:";
            if (url is Str s && s.Value.StartsWith(Prefix)) return new Call(0, new Id(0, "fscommand"), [new Str(0, s.Value[Prefix.Length..]), target]);
            return new Call(0, new Id(0, "getURL"), [url, target]);
        }

        private int Branch(int i, int end, List<Node> stack, List<Node> o, Loop? loop)
        {
            int to = _code[i].Target;
            var taken = Plain(Pop(stack));
            if (to <= i) throw new DecompileException("branch back");
            // if (x) break; written as a branch straight out of the loop.
            if (to > end)
            {
                if (loop != null && (to == loop.Break || to == loop.Continue)) { Emit(stack, o, new If(0, taken, new Block(0, [new Jump(0, to == loop.Break)]), null)); return i + 1; }
                throw new DecompileException("branch out");
            }
            int thenEnd = to, after = to;
            bool hasElse = false;
            if (to - 1 > i && _code[to - 1] is { Op: 0x99 } j && j.Target > to && j.Target <= end
                && !(loop != null && (j.Target == loop.Break || j.Target == loop.Continue) && !Leaves(i + 1, to - 1)))
            {
                hasElse = true;
                thenEnd = to - 1;
                after = j.Target;
            }
            var a = new List<Node>();
            var thenBody = Block(i + 1, thenEnd, a, loop);
            if (!hasElse)
            {
                // A class wrapper's last calls leave their results behind.
                if (a.Any(x => x is not Call)) throw new DecompileException("if leaves values");
                thenBody.AddRange(a.Select(x => new ExprStmt(0, x)));
                Emit(stack, o, new If(0, Negate(taken), new Block(0, thenBody), null));
                return after;
            }
            var b = new List<Node>();
            var elseBody = Block(to, after, b, loop);
            if (a.Count == 1 && b.Count == 1 && thenBody.Count == 0 && elseBody.Count == 0)
            {
                // cond ? x : y puts x where the branch goes.
                stack.Add(taken is Unary { Op: "!" } not ? new Cond(0, not.Arg, Plain(a[0]), Plain(b[0])) : new Cond(0, taken, Plain(b[0]), Plain(a[0])));
                return after;
            }
            if (a.Count > 0 || b.Count > 0) throw new DecompileException("if leaves values");
            Emit(stack, o, new If(0, Negate(taken), new Block(0, thenBody), elseBody.Count > 0 ? new Block(0, elseBody) : null));
            return after;
        }

        /// <summary>The code leaves a value: the arm of a conditional expression rather than an if's body.</summary>
        private bool Leaves(int from, int to)
        {
            return Try(() =>
            {
                try
                {
                    var s = new List<Node>();
                    var none = new List<Node>();
                    int k = from;
                    while (k < to && none.Count == 0) k = Step(k, to, s, none, null);
                    return s.Count == 1 && none.Count == 0;
                }
                catch (DecompileException) { return false; }
            });
        }

        private static bool Pure(Node n) => As2Compiler.Pure(n);
    }

    internal static bool Same(Node a, Node b) => (a, b) switch
    {
        (Id x, Id y) => x.Name == y.Name,
        (Str x, Str y) => x.Value == y.Value,
        (Num x, Num y) => x.Value == y.Value,
        (Lit x, Lit y) => x.Word == y.Word,
        (Member x, Member y) => Same(x.Obj, y.Obj) && Same(x.Key, y.Key),
        (Call x, Call y) => Same(x.Callee, y.Callee) && x.Args.Count == y.Args.Count && x.Args.Zip(y.Args).All(p => Same(p.First, p.Second)),
        (Binary x, Binary y) => x.Op == y.Op && Same(x.A, y.A) && Same(x.B, y.B),
        (Unary x, Unary y) => x.Op == y.Op && Same(x.Arg, y.Arg),
        _ => false,
    };

    // ---- Classes ------------------------------------------------------------------------------------------------------

    /// <summary>The wrappers Flash writes for a class, back to class declarations.</summary>
    private static List<Node> Classes(List<Node> list)
    {
        var o = new List<Node>();
        foreach (var n in list)
        {
            if (AsClass(n) is not { } c) { o.Add(n); continue; }
            // The "make the package object" statements before it come back with the class.
            string[] parts = c.Name.Split('.');
            for (int k = parts.Length - 1; k >= 1 && o.Count > 0; k--)
            {
                if (o[^1] is If { Test: Unary { Op: "!", Arg: var p } } && Path(p) == "_global." + string.Join('.', parts[..k])) o.RemoveAt(o.Count - 1);
            }
            o.Add(c);
        }
        return o;
    }

    private static string? Path(Node n) => n switch
    {
        Id i => i.Name,
        Member { Key: Str k } m when As2Printer.IsName(k.Value) && Path(m.Obj) is { } p => p + "." + k.Value,
        _ => null,
    };

    private static Class? AsClass(Node n)
    {
        if (n is not If { Test: Unary { Op: "!", Arg: var test }, Then: Block { Body: var body }, Else: null }) return null;
        if (Path(test) is not { } full || !full.StartsWith("_global.")) return null;
        string name = full[8..];
        int i = 0;
        if (body.Count < 3 || body[i++] is not ExprStmt { Expr: Assign { Op: "=", Value: Assign { Target: Id { Name: "_r1" }, Value: Func ctor } } head }) return null;
        if (Path(head.Target) is not { } made || made != full && made != name) return null;
        string? parent = null;
        if (body[i] is ExprStmt { Expr: Call { Callee: Id { Name: "extends" }, Args: [_, var b] } })
        {
            if ((parent = Path(b)) == null) return null;
            i++;
        }
        if (body[i++] is not ExprStmt { Expr: Assign { Target: Id { Name: "_r2" }, Value: Member { Obj: Id { Name: "_r1" }, Key: Str { Value: "prototype" } } } }) return null;
        if (body[^1] is not ExprStmt { Expr: Call { Callee: Id { Name: "ASSetPropFlags" }, Args: [var flagged, Lit { Word: "null" }, Num { Value: 1 }] } }) return null;
        if (Path(flagged) is not { } f || f != full + ".prototype" && f != name + ".prototype") return null;
        var members = new List<ClassMember>();
        var properties = new List<string>();
        for (; i < body.Count - 1; i++)
        {
            if (body[i] is ExprStmt { Expr: Call { Callee: Member { Obj: Id { Name: "_r2" }, Key: Str { Value: "addProperty" } }, Args: [Str prop, var get, var set] } })
            {
                if (!Accessor(get, "__get__" + prop.Value) || !Accessor(set, "__set__" + prop.Value)) return null;
                properties.Add(prop.Value);
                continue;
            }
            if (properties.Count > 0) return null;
            if (body[i] is not ExprStmt { Expr: Assign { Op: "=", Target: Member { Obj: Id { Name: "_r1" or "_r2" } owner, Key: Str key } } set2 }) return null;
            if (!As2Printer.IsName(key.Value) || UsesWrapper(set2.Value)) return null;
            members.Add(new ClassMember(0, owner.Name == "_r1", key.Value, set2.Value));
        }
        // The properties must be the ones the compiler would add for these members, in its order.
        if (!properties.SequenceEqual(As2Compiler.Properties(members))) return null;
        return new Class(0, name, parent, ctor, members);

        static bool Accessor(Node n, string name) =>
            n is Member { Obj: Id { Name: "_r2" }, Key: Str k } && k.Value == name || n is Func { Params.Count: 0, Body.Count: 0 };
    }

    private static bool UsesWrapper(Node n) => n switch
    {
        Id { Name: "_r1" or "_r2" } => true,
        Member m => UsesWrapper(m.Obj) || UsesWrapper(m.Key),
        Binary b => UsesWrapper(b.A) || UsesWrapper(b.B),
        Unary u => UsesWrapper(u.Arg),
        Call c => UsesWrapper(c.Callee) || c.Args.Any(UsesWrapper),
        New c => UsesWrapper(c.Callee) || c.Args.Any(UsesWrapper),
        Assign a => UsesWrapper(a.Target) || UsesWrapper(a.Value),
        ArrayLit a => a.Items.Any(UsesWrapper),
        ObjectLit a => a.Props.Any(p => UsesWrapper(p.Value)),
        _ => false,
    };
}

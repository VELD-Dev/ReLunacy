using System.Globalization;

namespace ReLunacy.Engine.Ui;

/// <summary>ActionScript's undefined; null is C#'s null.</summary>
public sealed class AsUndefined
{
    public static readonly AsUndefined Value = new();
    private AsUndefined() { }
    public override string ToString() => "undefined";
}

/// <summary>An ActionScript object: named values, some computed, found on itself then along its prototypes.</summary>
public class AsObject
{
    public sealed class Slot
    {
        public object? Value;
        public AsFunction? Getter, Setter;
        public bool Hidden, ReadOnly, Permanent;
    }

    public AsObject? Proto;
    public readonly Dictionary<string, Slot> Slots = [];
    public string ClassName = "Object";

    public AsObject(AsObject? proto = null) => Proto = proto;

    /// <summary>A value built into the object (a clip's _x, an array's length).</summary>
    public virtual bool TryGetBuiltin(As2Vm vm, string name, out object? value) { value = null; return false; }
    public virtual bool TrySetBuiltin(As2Vm vm, string name, object? value) => false;

    public bool TryGet(As2Vm vm, string name, out object? value)
    {
        if (Slots.TryGetValue(name, out var own)) { value = Read(vm, own); return true; }
        if (TryGetBuiltin(vm, name, out value)) return true;
        if (name == "__proto__") { value = (object?)Proto ?? AsUndefined.Value; return true; }
        int hops = 0;
        for (var p = Proto; p != null && hops++ < 64; p = p.Proto)
            if (p.Slots.TryGetValue(name, out var slot)) { value = Read(vm, slot); return true; }
        value = AsUndefined.Value;
        return false;
    }

    private object? Read(As2Vm vm, Slot s) => s.Getter != null ? s.Getter.Call(vm, this, [], null) : s.Value;

    public object? Get(As2Vm vm, string name) => TryGet(vm, name, out var v) ? v : AsUndefined.Value;

    public void Set(As2Vm vm, string name, object? value)
    {
        if (Slots.TryGetValue(name, out var own))
        {
            if (own.Setter != null) own.Setter.Call(vm, this, [value], null);
            else if (own.Getter == null && !own.ReadOnly) own.Value = value;
            return;
        }
        if (TrySetBuiltin(vm, name, value)) return;
        if (name == "__proto__") { Proto = value as AsObject; return; }
        int hops = 0;
        for (var p = Proto; p != null && hops++ < 64; p = p.Proto)
            if (p.Slots.TryGetValue(name, out var slot) && (slot.Setter != null || slot.Getter != null))
            {
                slot.Setter?.Call(vm, this, [value], null);
                return;
            }
        Slots[name] = new Slot { Value = value };
    }

    public void Define(string name, object? value) => Slots[name] = new Slot { Value = value, Hidden = true };

    /// <summary>The object along the prototypes that holds a member itself.</summary>
    public AsObject? Holder(string name)
    {
        int hops = 0;
        for (AsObject? p = this; p != null && hops++ < 64; p = p.Proto) if (p.Slots.ContainsKey(name)) return p;
        return null;
    }

    public virtual IEnumerable<string> Keys()
    {
        var seen = new HashSet<string>();
        int hops = 0;
        for (AsObject? p = this; p != null && hops++ < 64; p = p.Proto)
            foreach (var (k, s) in p.Slots.Reverse().ToList())
                if (seen.Add(k) && !s.Hidden) yield return k;
    }

    public virtual string Describe(As2Vm vm) => $"[object {ClassName}]";
}

public sealed class AsArray : AsObject
{
    public readonly List<object?> Items;
    public AsArray(As2Vm vm, IEnumerable<object?>? items = null) : base(vm.ArrayProto) { Items = items?.ToList() ?? []; ClassName = "Array"; }

    public override bool TryGetBuiltin(As2Vm vm, string name, out object? value)
    {
        value = AsUndefined.Value;
        if (name == "length") { value = (double)Items.Count; return true; }
        if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int i)) return false;
        if (i < Items.Count) value = Items[i];
        return true;
    }

    public override bool TrySetBuiltin(As2Vm vm, string name, object? value)
    {
        int length;
        if (name == "length")
        {
            length = Math.Clamp((int)vm.Number(value), 0, 1 << 20);
            if (length < Items.Count) Items.RemoveRange(length, Items.Count - length);
            while (Items.Count < length) Items.Add(AsUndefined.Value);
            return true;
        }
        if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int i) || i > 1 << 20) return false;
        while (Items.Count <= i) Items.Add(AsUndefined.Value);
        Items[i] = value;
        return true;
    }

    public override IEnumerable<string> Keys() => Enumerable.Range(0, Items.Count).Reverse().Select(i => i.ToString(CultureInfo.InvariantCulture)).Concat(base.Keys());
}

public abstract class AsFunction : AsObject
{
    protected AsFunction(As2Vm vm) : base(vm.FunctionProto) => ClassName = "Function";

    /// <param name="holder">The prototype the function was found on: super starts above it.</param>
    public abstract object? Call(As2Vm vm, object? self, object?[] args, AsObject? holder);

    public virtual AsObject? Construct(As2Vm vm, object?[] args)
    {
        var proto = Get(vm, "prototype") as AsObject;
        var o = new AsObject(proto);
        o.Define("constructor", this);
        Call(vm, o, args, proto);
        return o;
    }

    public override string Describe(As2Vm vm) => "[type Function]";
}

public sealed class AsNative(As2Vm vm, Func<object?, object?[], object?> body, Func<object?[], AsObject?>? construct = null) : AsFunction(vm)
{
    public override object? Call(As2Vm vm, object? self, object?[] args, AsObject? holder) => body(self, args);
    public override AsObject? Construct(As2Vm vm, object?[] args) => construct != null ? construct(args) : base.Construct(vm, args);
}

/// <summary>An action in a script: the tag, its code then, and where in it.</summary>
internal readonly record struct ScriptSite(SwfTag? Script, byte[]? Body, int Offset);

/// <summary>What scripts were running, the innermost first, when an object was made or a value of it set.</summary>
internal sealed record ScriptWrite(int Order, ScriptSite[] Stack)
{
    /// <summary>The game's tween sets it: the innermost line only asks for one.</summary>
    public bool Tween;
}

/// <summary>A function written in the movie, with the scopes it was made in.</summary>
public sealed class AsScript : AsFunction
{
    internal readonly As2Vm.Function Code;
    internal readonly List<AsObject> Scope;
    internal readonly AsObject Home;
    internal SwfTag? Script;
    internal byte[]? Body;

    internal AsScript(As2Vm vm, As2Vm.Function code, List<AsObject> scope, AsObject home) : base(vm)
    {
        Code = code;
        Scope = scope;
        Home = home;
        var proto = new AsObject(vm.ObjectProto);
        proto.Define("constructor", this);
        Define("prototype", proto);
    }

    public override object? Call(As2Vm vm, object? self, object?[] args, AsObject? holder) => vm.Invoke(this, self, args, holder);
}

/// <summary>What super means inside a function: the same object, looked up above the prototype the function is on.</summary>
internal sealed class AsSuper(object? self, AsObject? holder) : AsObject(holder?.Proto)
{
    public readonly object? Self = self;
    public readonly AsObject? HolderProto = holder;
}

/// <summary>
/// Runs ActionScript 2 byte code (SWF 8 rules) as Flash does, for the UI Editor's preview. Time and events come from
/// <see cref="MoviePlayer"/>; a step limit ends scripts that never return.
/// </summary>
public sealed partial class As2Vm
{
    public sealed class ScriptException(string message) : Exception(message);

    public readonly AsObject Global = new();
    public readonly AsObject ObjectProto = new(), FunctionProto, ArrayProto, ClipProto, TextFieldProto, StringProto, NumberProto;
    public readonly List<string> Log = [];
    /// <summary>Actions left before the running script is stopped; renewed each frame.</summary>
    public int Budget;
    private int _depth;
    public MoviePlayer Player { get; }

    public As2Vm(MoviePlayer player)
    {
        Player = player;
        FunctionProto = new AsObject(ObjectProto);
        ArrayProto = new AsObject(ObjectProto);
        ClipProto = new AsObject(ObjectProto);
        TextFieldProto = new AsObject(ObjectProto);
        StringProto = new AsObject(ObjectProto);
        NumberProto = new AsObject(ObjectProto);
        Global.Proto = ObjectProto;
        SetUp();
    }

    public void Trace(string s)
    {
        if (Log.Count > 2000) Log.RemoveRange(0, 500);
        Log.Add(s);
    }

    // ---- Conversions --------------------------------------------------------------------------------------------

    public double Number(object? v) => v switch
    {
        double d => d,
        bool b => b ? 1 : 0,
        string s => ParseNumber(s),
        AsArray or AsFunction or DisplayNode => double.NaN,
        AsObject o => Primitive(o) is var p and not AsObject ? Number(p) : double.NaN,
        _ => double.NaN,
    };

    private static double ParseNumber(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return long.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long h) ? h : double.NaN;
        return s.Length > 0 && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN;
    }

    public int Int(object? v)
    {
        double d = Number(v);
        return double.IsNaN(d) || double.IsInfinity(d) ? 0 : unchecked((int)(long)d);
    }

    public static bool Bool(object? v) => v switch
    {
        bool b => b,
        double d => d != 0 && !double.IsNaN(d),
        string s => s.Length > 0,
        null or AsUndefined => false,
        _ => true,
    };

    public string String(object? v)
    {
        switch (v)
        {
            case null: return "null";
            case string s: return s;
            case bool b: return b ? "true" : "false";
            case double d: return Text(d);
            case AsUndefined: return "undefined";
            case DisplayNode or AsFunction: return ((AsObject)v).Describe(this);
            case AsArray a:
                if (_depth > 100) return "";
                _depth++;
                string joined = string.Join(",", a.Items.Select(String));
                _depth--;
                return joined;
            case AsObject o:
                if (o.TryGet(this, "toString", out var f) && f is AsFunction fn && fn.Call(this, o, [], o.Holder("toString")) is string t) return t;
                return o.Describe(this);
            default: return v.ToString() ?? "";
        }
    }

    internal static string Text(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsInfinity(d)) return d > 0 ? "Infinity" : "-Infinity";
        if (d == Math.Floor(d) && Math.Abs(d) < 1e15) return d == 0 ? "0" : d.ToString("0", CultureInfo.InvariantCulture);
        return d.ToString("G15", CultureInfo.InvariantCulture).Replace("E", "e");
    }

    private object? Primitive(AsObject o)
    {
        if (o is DisplayNode) return String(o);
        if (o.TryGet(this, "valueOf", out var f) && f is AsFunction fn && fn.Call(this, o, [], null) is var v and not AsObject) return v;
        return String(o);
    }

    private object? Add(object? a, object? b)
    {
        if (a is AsObject oa) a = Primitive(oa);
        if (b is AsObject ob) b = Primitive(ob);
        return a is string || b is string ? String(a) + String(b) : Number(a) + Number(b);
    }

    public bool LooseEquals(object? a, object? b)
    {
        if (a is null or AsUndefined || b is null or AsUndefined) return a is null or AsUndefined && b is null or AsUndefined;
        if (a is AsObject && b is AsObject) return ReferenceEquals(a, b);
        if (a is string sa && b is string sb) return sa == sb;
        if (a is AsObject oa) a = Primitive(oa);
        if (b is AsObject ob) b = Primitive(ob);
        if (a is string s1 && b is string s2) return s1 == s2;
        return Number(a) == Number(b);
    }

    private static bool StrictEquals(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (AsUndefined, AsUndefined) => true,
        (double x, double y) => x == y,
        (bool x, bool y) => x == y,
        (string x, string y) => x == y,
        (AsObject x, AsObject y) => ReferenceEquals(x, y),
        _ => false,
    };

    private object? Less(object? a, object? b)
    {
        if (a is AsObject oa) a = Primitive(oa);
        if (b is AsObject ob) b = Primitive(ob);
        if (a is string x && b is string y) return string.CompareOrdinal(x, y) < 0;
        double na = Number(a), nb = Number(b);
        return double.IsNaN(na) || double.IsNaN(nb) ? AsUndefined.Value : na < nb;
    }

    // ---- Members ---------------------------------------------------------------------------------------------------

    public object? GetMember(object? o, string name) => o switch
    {
        AsObject a => a.Get(this, name),
        string s when name == "length" => (double)s.Length,
        string => StringProto.Get(this, name),
        double or bool => NumberProto.Get(this, name),
        _ => AsUndefined.Value,
    };

    public object? CallMethod(object? o, string name, params object?[] args)
    {
        if (o is AsSuper sup)
        {
            var found = sup.Proto?.Holder(name);
            return found != null && found.Get(this, name) is AsFunction sf ? sf.Call(this, sup.Self, args, found) : AsUndefined.Value;
        }
        return GetMember(o, name) is AsFunction f ? f.Call(this, o, args, (o as AsObject)?.Holder(name)) : AsUndefined.Value;
    }

    private object? CallValue(object? f, object? self, object?[] args)
    {
        // super(...): the constructor the class above was made with.
        if (f is AsSuper sup)
        {
            if (sup.HolderProto?.Slots.GetValueOrDefault("__constructor__")?.Value is AsFunction parent) parent.Call(this, sup.Self, args, sup.HolderProto.Proto);
            return AsUndefined.Value;
        }
        return f is AsFunction fn ? fn.Call(this, self, args, null) : AsUndefined.Value;
    }

    /// <summary>A value by its path, as the game and FSCommand arguments write them: "_root.a.b", "_level0.x", "x".</summary>
    public object? Resolve(string path, AsObject? from = null)
    {
        object? o = from ?? Player.Root;
        foreach (string part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            o = part is "_root" or "_level0" ? Player.Root : part == "_global" ? Global
                : GetMember(o, part) is var v && v is AsUndefined && ReferenceEquals(o, from ?? Player.Root) ? Global.Get(this, part) : v;
            if (o is null or AsUndefined) return AsUndefined.Value;
        }
        return o;
    }

    public void Assign(string path, object? value, AsObject? from = null)
    {
        int dot = path.LastIndexOf('.');
        var owner = dot < 0 ? from ?? Player.Root : Resolve(path[..dot], from);
        if (owner is AsObject o) o.Set(this, path[(dot + 1)..], value);
    }

    // ---- Code -------------------------------------------------------------------------------------------------------

    internal struct Action
    {
        public byte Op;
        public int Target, Number, Offset;
        public object?[]? Values;
        public string? A, B;
        public Function? Function;
        public Action[]? Block;
    }

    internal sealed class Function
    {
        public string Name = "";
        public string[] Params = [];
        public int[] ParamRegisters = [];
        public int Registers, Flags;
        public bool Two;
        public Action[] Body = [];
    }

    private sealed record RegisterValue(int Index);

    internal static Action[] Decode(byte[] b, int start, int end, List<string>? pool = null)
    {
        pool ??= [];
        var list = new List<Action>();
        var at = new Dictionary<int, int>();
        int o = start;
        while (o < end)
        {
            at[o] = list.Count;
            var a = new Action { Offset = o, Op = b[o++] };
            int len = 0;
            if (a.Op >= 0x80) { len = b[o] | b[o + 1] << 8; o += 2; }
            var r = new SwfReader(b, o, o + len);
            o += len;
            if (a.Op == 0) break;
            switch (a.Op)
            {
                case 0x88:
                {
                    int n = r.U16();
                    pool.Clear();
                    for (int i = 0; i < n; i++) pool.Add(r.CString());
                    break;
                }
                case 0x96:
                {
                    var values = new List<object?>();
                    while (!r.AtEnd)
                    {
                        int t = r.U8();
                        values.Add(t switch
                        {
                            0 => r.CString(), 1 => (double)r.F32(), 2 => null, 3 => AsUndefined.Value, 4 => new RegisterValue(r.U8()), 5 => r.U8() != 0,
                            6 => Double(r.Bytes(8)), 7 => (double)(int)r.U32(), 8 => Constant(pool, r.U8()), 9 => Constant(pool, r.U16()),
                            _ => throw new ScriptException($"push type {t}"),
                        });
                    }
                    a.Values = [.. values];
                    break;
                }
                case 0x99 or 0x9D: a.Target = o + r.S16(); break;
                case 0x87 or 0x9A or 0x8D or 0x9F: a.Number = r.U8(); break;
                case 0x81: a.Number = r.U16(); break;
                case 0x8B or 0x8C: a.A = r.CString(); break;
                case 0x83: a.A = r.CString(); a.B = r.CString(); break;
                case 0x9B or 0x8E:
                {
                    var f = new Function { Name = r.CString(), Two = a.Op == 0x8E };
                    int n = r.U16();
                    if (f.Two) { f.Registers = r.U8(); f.Flags = r.U8() << 8 | r.U8(); }
                    f.Params = new string[n];
                    f.ParamRegisters = new int[n];
                    for (int i = 0; i < n; i++) { if (f.Two) f.ParamRegisters[i] = r.U8(); f.Params[i] = r.CString(); }
                    int size = r.U16();
                    f.Body = Decode(b, o, o + size, pool);
                    o += size;
                    a.Function = f;
                    break;
                }
                case 0x94: { int size = r.U16(); a.Block = Decode(b, o, o + size, pool); o += size; break; }
            }
            list.Add(a);
        }
        at[o] = list.Count;
        var code = list.ToArray();
        for (int i = 0; i < code.Length; i++)
            if (code[i].Op is 0x99 or 0x9D) code[i].Target = at.TryGetValue(code[i].Target, out int index) ? index : code.Length;
        return code;

        static double Double(byte[] d) => BitConverter.ToDouble([.. d[4..8], .. d[0..4]]);
        static string Constant(List<string> pool, int i) => i < pool.Count ? pool[i] : "";
    }

    private sealed class Frame
    {
        public object? This = AsUndefined.Value;
        public object?[] Registers = [];
        public List<AsObject> Scope = [];
        public AsObject? Locals;
        public MovieClip Target = null!;
        public object?[] Arguments = [];
        public bool Returned;
        public object? Result = AsUndefined.Value;
        /// <summary>The script it runs, null for the editor's own, and the action it is at.</summary>
        public SwfTag? Script;
        public byte[]? Body;
        public int At;
    }

    private readonly List<Frame> _calls = [];
    private int _writes;

    /// <summary>The script lines running now, the innermost first; null outside scripts.</summary>
    internal ScriptWrite? Running()
    {
        if (_calls.Count == 0) return null;
        var stack = new ScriptSite[Math.Min(_calls.Count, 12)];
        for (int i = 0; i < stack.Length; i++) { var f = _calls[^(i + 1)]; stack[i] = new ScriptSite(f.Script, f.Body, f.At); }
        return new ScriptWrite(++_writes, stack);
    }

    private readonly object?[] _shared = new object?[256];

    /// <summary>Runs a timeline's script on its clip.</summary>
    internal void Run(Action[] code, MovieClip clip, SwfTag? script = null)
    {
        var f = new Frame { This = clip, Target = clip, Scope = [clip], Registers = _shared, Script = script, Body = script?.Body };
        _calls.Add(f);
        try { Execute(code, f); }
        catch (ScriptException e) { Trace($"[{clip.Path}] {e.Message}"); }
        finally { _calls.RemoveAt(_calls.Count - 1); }
    }

    /// <summary>Calls a script function from outside (timers, events, the game), reporting instead of throwing.</summary>
    public object? CallSafely(object? f, object? self, params object?[] args)
    {
        if (f is not AsFunction fn) return AsUndefined.Value;
        try { return fn.Call(this, self, args, null); }
        catch (ScriptException e) { Trace(e.Message); return AsUndefined.Value; }
    }

    public object? CallMethodSafely(object? o, string name, params object?[] args)
    {
        try { return CallMethod(o, name, args); }
        catch (ScriptException e) { Trace(e.Message); return AsUndefined.Value; }
    }

    internal object? Invoke(AsScript s, object? self, object?[] args, AsObject? holder)
    {
        if (_depth > 200) throw new ScriptException("Functions nest too deep.");
        _depth++;
        try
        {
            var code = s.Code;
            var locals = new AsObject();
            var target = self as MovieClip ?? s.Home as MovieClip ?? Player.Root;
            var f = new Frame
            {
                This = self, Locals = locals, Arguments = args, Target = s.Home as MovieClip ?? target,
                Scope = [.. s.Scope, locals], Registers = code.Two ? new object?[Math.Max(4, code.Registers + 1)] : new object?[4],
                Script = s.Script, Body = s.Body,
            };
            Array.Fill(f.Registers, AsUndefined.Value);
            AsObject? above = holder ?? (self as AsObject)?.Proto;
            if (code.Two)
            {
                int r = 1;
                void Preload(int bit, Func<object?> value) { if ((code.Flags & bit) != 0 && r < f.Registers.Length) f.Registers[r++] = value(); }
                Preload(0x0100, () => self);
                Preload(0x0400, () => Arguments(args));
                Preload(0x1000, () => new AsSuper(self, above));
                Preload(0x4000, () => Player.Root);
                Preload(0x8000, () => (object?)f.Target.Parent ?? AsUndefined.Value);
                Preload(0x0001, () => Global);
                if ((code.Flags & 0x0500) == 0 && (code.Flags & 0x0800) == 0) locals.Define("arguments", Arguments(args));
                if ((code.Flags & 0x3000) == 0) locals.Define("super", new AsSuper(self, above));
            }
            else
            {
                locals.Define("arguments", Arguments(args));
                locals.Define("super", new AsSuper(self, above));
            }
            for (int i = 0; i < code.Params.Length; i++)
            {
                object? v = i < args.Length ? args[i] : AsUndefined.Value;
                if (code.ParamRegisters[i] > 0) f.Registers[code.ParamRegisters[i]] = v;
                else locals.Define(code.Params[i], v);
            }
            _calls.Add(f);
            try { Execute(code.Body, f); }
            finally { _calls.RemoveAt(_calls.Count - 1); }
            return f.Result;
        }
        finally { _depth--; }
    }

    private AsArray Arguments(object?[] args) => new(this, args);

    private object? GetVariable(Frame f, string name)
    {
        switch (name)
        {
            case "this": return f.This;
            case "_root" or "_level0": return Player.Root;
            case "_global": return Global;
        }
        for (int i = f.Scope.Count - 1; i >= 0; i--) if (f.Scope[i].TryGet(this, name, out var v)) return v;
        if (Global.TryGet(this, name, out var g)) return g;
        int cut = name.LastIndexOfAny(['.', ':', '/']);
        if (cut > 0 && GetVariable(f, name[..cut]) is AsObject owner) return owner.Get(this, name[(cut + 1)..]);
        return AsUndefined.Value;
    }

    private void SetVariable(Frame f, string name, object? value)
    {
        for (int i = f.Scope.Count - 1; i >= 1; i--)
            if (f.Scope[i].TryGet(this, name, out _)) { f.Scope[i].Set(this, name, value); return; }
        int cut = name.LastIndexOfAny(['.', ':', '/']);
        if (cut > 0) { if (GetVariable(f, name[..cut]) is AsObject owner) owner.Set(this, name[(cut + 1)..], value); return; }
        (f.Scope.Count > 0 && f.Scope[0] is MovieClip home ? home : f.Target).Set(this, name, value);
    }

    /// <summary>GetProperty and SetProperty name clip values by number.</summary>
    private static readonly string[] Properties =
    [
        "_x", "_y", "_xscale", "_yscale", "_currentframe", "_totalframes", "_alpha", "_visible", "_width", "_height", "_rotation", "_target",
        "_framesloaded", "_name", "_droptarget", "_url", "_highquality", "_focusrect", "_soundbuftime", "_quality", "_xmouse", "_ymouse",
    ];

    private void Execute(Action[] code, Frame f)
    {
        var stack = new List<object?>();
        object? Pop()
        {
            if (stack.Count == 0) return AsUndefined.Value;
            var v = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return v;
        }
        void Push(object? v) => stack.Add(v);
        object?[] PopArgs()
        {
            int n = Math.Clamp(Int(Pop()), 0, 255);
            var args = new object?[n];
            for (int i = 0; i < n; i++) args[i] = Pop();
            return args;
        }

        DisplayNode? Node(object? target) => target as DisplayNode ?? (String(target) is { Length: > 0 } path ? GetVariable(f, path) as DisplayNode : f.Target);

        for (int pc = 0; pc < code.Length; pc++)
        {
            if (--Budget < 0) throw new ScriptException("The script ran too long and was stopped.");
            ref var a = ref code[pc];
            f.At = a.Offset;
            switch (a.Op)
            {
                case 0x96:
                    foreach (var v in a.Values!) Push(v is RegisterValue r ? r.Index < f.Registers.Length ? f.Registers[r.Index] ?? (f.Registers == _shared ? AsUndefined.Value : null) : AsUndefined.Value : v);
                    break;
                case 0x17: Pop(); break;
                case 0x87: if (a.Number < f.Registers.Length) f.Registers[a.Number] = stack.Count > 0 ? stack[^1] : AsUndefined.Value; break;
                case 0x4C: Push(stack.Count > 0 ? stack[^1] : AsUndefined.Value); break;
                case 0x4D: { var x = Pop(); var y = Pop(); Push(x); Push(y); break; }
                case 0x99: pc = a.Target - 1; break;
                case 0x9D: if (Bool(Pop())) pc = a.Target - 1; break;
                case 0x1C: Push(GetVariable(f, String(Pop()))); break;
                case 0x1D: { var v = Pop(); SetVariable(f, String(Pop()), v); break; }
                case 0x3C: { var v = Pop(); string n = String(Pop()); DefineLocal(f, n, v); break; }
                case 0x41: { string n = String(Pop()); var owner = f.Locals ?? f.Target; if (!owner.Slots.ContainsKey(n)) DefineLocal(f, n, AsUndefined.Value); break; }
                case 0x4E: { string n = Key(Pop()); Push(GetMember(Pop(), n)); break; }
                case 0x4F: { var v = Pop(); string n = Key(Pop()); if (Pop() is AsObject o) o.Set(this, n, v); break; }
                case 0x3A: { string n = Key(Pop()); Push(Pop() is AsObject o && o.Slots.TryGetValue(n, out var s) && !s.Permanent && o.Slots.Remove(n)); break; }
                case 0x3B:
                {
                    string n = String(Pop());
                    bool removed = false;
                    for (int i = f.Scope.Count - 1; i >= 0 && !removed; i--) removed = f.Scope[i].Slots.Remove(n);
                    Push(removed || Global.Slots.Remove(n));
                    break;
                }
                case 0x3D: { string n = String(Pop()); var args = PopArgs(); Push(CallNamed(f, n, args)); break; }
                case 0x52:
                {
                    var n = Pop();
                    var o = Pop();
                    var args = PopArgs();
                    Push(n is AsUndefined or null or "" ? CallValue(o, f.This, args) : CallMethod(o, String(n), args));
                    break;
                }
                case 0x40: { string n = String(Pop()); var args = PopArgs(); Push(GetVariable(f, n) is AsFunction c ? c.Construct(this, args) ?? (object)AsUndefined.Value : AsUndefined.Value); break; }
                case 0x53:
                {
                    var n = Pop();
                    var o = Pop();
                    var args = PopArgs();
                    var c = n is AsUndefined or null or "" ? o : GetMember(o, String(n));
                    Push(c is AsFunction fn ? fn.Construct(this, args) ?? (object)AsUndefined.Value : AsUndefined.Value);
                    break;
                }
                case 0x42: Push(new AsArray(this, PopArgs())); break;
                case 0x43:
                {
                    int n = Math.Max(0, Int(Pop()));
                    var o = new AsObject(ObjectProto);
                    var pairs = new List<(string, object?)>();
                    for (int i = 0; i < n; i++) { var v = Pop(); pairs.Add((String(Pop()), v)); }
                    pairs.Reverse();
                    foreach (var (k, v) in pairs) o.Set(this, k, v);
                    Push(o);
                    break;
                }
                case 0x9B or 0x8E:
                {
                    var made = new AsScript(this, a.Function!, [.. f.Scope], f.Target) { Script = f.Script, Body = f.Body };
                    if (a.Function!.Name.Length > 0) DefineLocal(f, a.Function.Name, made); else Push(made);
                    break;
                }
                case 0x3E: f.Result = Pop(); f.Returned = true; return;
                case 0x94:
                {
                    if (Pop() is AsObject with)
                    {
                        f.Scope.Add(with);
                        try { Execute(a.Block!, f); }
                        finally { f.Scope.RemoveAt(f.Scope.Count - 1); }
                        if (f.Returned) return;
                    }
                    break;
                }
                case 0x55 or 0x46:
                {
                    var o = a.Op == 0x55 ? Pop() : GetVariable(f, String(Pop()));
                    Push(null);
                    if (o is AsObject keyed) foreach (string k in keyed.Keys().Reverse().ToList()) Push(k);
                    break;
                }
                case 0x12: Push(!Bool(Pop())); break;
                case 0x47: { var y = Pop(); var x = Pop(); Push(Add(x, y)); break; }
                case 0x0A: { double y = Number(Pop()), x = Number(Pop()); Push(x + y); break; }
                case 0x0B: { double y = Number(Pop()), x = Number(Pop()); Push(x - y); break; }
                case 0x0C: { double y = Number(Pop()), x = Number(Pop()); Push(x * y); break; }
                case 0x0D: { double y = Number(Pop()), x = Number(Pop()); Push(x / y); break; }
                case 0x3F: { double y = Number(Pop()), x = Number(Pop()); Push(x % y); break; }
                case 0x50: Push(Number(Pop()) + 1); break;
                case 0x51: Push(Number(Pop()) - 1); break;
                case 0x48 or 0x0F: { var y = Pop(); var x = Pop(); Push(Less(x, y)); break; }
                case 0x67: { var y = Pop(); var x = Pop(); Push(Less(y, x)); break; }
                case 0x49 or 0x0E: { var y = Pop(); var x = Pop(); Push(LooseEquals(x, y)); break; }
                case 0x66: { var y = Pop(); var x = Pop(); Push(StrictEquals(x, y)); break; }
                case 0x13: { string y = String(Pop()), x = String(Pop()); Push(x == y); break; }
                case 0x29: { string y = String(Pop()), x = String(Pop()); Push(string.CompareOrdinal(x, y) < 0); break; }
                case 0x68: { string y = String(Pop()), x = String(Pop()); Push(string.CompareOrdinal(x, y) > 0); break; }
                case 0x10: { var y = Pop(); var x = Pop(); Push(Bool(x) && Bool(y)); break; }
                case 0x11: { var y = Pop(); var x = Pop(); Push(Bool(x) || Bool(y)); break; }
                case 0x60: { int y = Int(Pop()), x = Int(Pop()); Push((double)(x & y)); break; }
                case 0x61: { int y = Int(Pop()), x = Int(Pop()); Push((double)(x | y)); break; }
                case 0x62: { int y = Int(Pop()), x = Int(Pop()); Push((double)(x ^ y)); break; }
                case 0x63: { int y = Int(Pop()), x = Int(Pop()); Push((double)(x << y)); break; }
                case 0x64: { int y = Int(Pop()), x = Int(Pop()); Push((double)(x >> y)); break; }
                case 0x65: { int y = Int(Pop()), x = Int(Pop()); Push((double)((uint)x >> y)); break; }
                case 0x21: { string y = String(Pop()), x = String(Pop()); Push(x + y); break; }
                case 0x14 or 0x31: Push((double)String(Pop()).Length); break;
                case 0x18: Push((double)Int(Pop())); break;
                case 0x4A: Push(Number(Pop())); break;
                case 0x4B: Push(String(Pop())); break;
                case 0x32 or 0x36: { string s = String(Pop()); Push(s.Length > 0 ? (double)s[0] : 0.0); break; }
                case 0x33 or 0x37: Push(((char)Int(Pop())).ToString()); break;
                case 0x44: Push(Pop() switch { null => "null", AsUndefined => "undefined", double => "number", bool => "boolean", string => "string", MovieClip => "movieclip", AsFunction => "function", _ => "object" }); break;
                case 0x45: Push(Pop() is DisplayNode node ? node.Path : AsUndefined.Value); break;
                case 0x54: { var c = Pop() as AsObject; var o = Pop() as AsObject; var proto = c?.Get(this, "prototype"); bool found = false; for (var p = o?.Proto; p != null && !found; p = p.Proto) found = ReferenceEquals(p, proto); Push(found); break; }
                case 0x69:
                {
                    var parent = Pop() as AsFunction;
                    if (Pop() is AsFunction child && parent != null)
                    {
                        var proto = new AsObject(parent.Get(this, "prototype") as AsObject);
                        proto.Define("constructor", child);
                        proto.Define("__constructor__", parent);
                        child.Define("prototype", proto);
                    }
                    break;
                }
                case 0x22: { int i = Int(Pop()); var o = Node(Pop()); Push(o != null && i >= 0 && i < Properties.Length ? o.Get(this, Properties[i]) : AsUndefined.Value); break; }
                case 0x23: { var v = Pop(); int i = Int(Pop()); var o = Node(Pop()); if (o != null && i >= 0 && i < Properties.Length) o.Set(this, Properties[i], v); break; }
                case 0x26: Trace(String(Pop())); break;
                case 0x30: { int n = Int(Pop()); Push(n > 0 ? (double)Random.Shared.Next(n) : 0.0); break; }
                case 0x34: Push(Math.Floor(Player.Time * 1000)); break;
                case 0x04: f.Target.Goto(f.Target.CurrentFrame + 1, false); break;
                case 0x05: f.Target.Goto(f.Target.CurrentFrame - 1, false); break;
                case 0x06: f.Target.Playing = true; break;
                case 0x07: f.Target.Playing = false; break;
                case 0x81: f.Target.Goto(a.Number, false); break;
                case 0x8C: f.Target.GotoLabel(a.A!, false); break;
                case 0x9F: { var where = Pop(); f.Target.GotoValue(where, (a.Number & 1) != 0); break; }
                case 0x83: Player.GetUrl(a.A!, a.B!, f.Target); break;
                case 0x9A: { var target = Pop(); string url = String(Pop()); Player.GetUrl(url, String(target), f.Target); break; }
                case 0x25: if (Pop() is MovieClip gone) gone.Remove(); break;
                case 0x88 or 0x09: break;
                default: throw new ScriptException($"Action 0x{a.Op:X2} isn't supported by the preview.");
            }
        }
    }

    private string Key(object? k) => k is double d ? Text(d) : String(k);

    private void DefineLocal(Frame f, string name, object? value)
    {
        var owner = f.Locals ?? f.Target;
        if (f.Locals != null) { if (owner.Slots.TryGetValue(name, out var s)) s.Value = value; else owner.Slots[name] = new AsObject.Slot { Value = value }; }
        else owner.Set(this, name, value);
    }

    private object? CallNamed(Frame f, string name, object?[] args)
    {
        for (int i = f.Scope.Count - 1; i >= 0; i--)
            if (f.Scope[i].TryGet(this, name, out var v) && v is AsFunction fn)
                return fn.Call(this, f.Scope[i] is MovieClip home ? home : f.This, args, f.Scope[i].Holder(name));
        return GetVariable(f, name) is AsFunction global ? global.Call(this, f.This, args, null) : name == "super" ? CallValue(GetVariable(f, "super"), f.This, args) : AsUndefined.Value;
    }
}

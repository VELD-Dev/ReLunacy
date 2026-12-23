namespace ReLunacy.Engine.Ui;

/// <summary>Flash's built-in classes, as far as the games' menus use them.</summary>
public sealed partial class As2Vm
{
    private static readonly object? None = AsUndefined.Value;

    public AsNative Native(Func<object?, object?[], object?> body) => new(this, body);
    private void Method(AsObject proto, string name, Func<object?, object?[], object?> body) => proto.Define(name, Native(body));

    private AsNative Class(string name, AsObject proto, Func<object?[], AsObject?> make, Func<object?, object?[], object?>? call = null)
    {
        var c = new AsNative(this, call ?? ((_, a) => make(a)), make);
        c.Define("prototype", proto);
        proto.Define("constructor", c);
        Global.Define(name, c);
        return c;
    }

    private static object? Arg(object?[] a, int i) => i < a.Length ? a[i] : None;
    private int IntArg(object?[] a, int i, int fallback) => i < a.Length && a[i] is not AsUndefined ? Int(a[i]) : fallback;

    private void SetUp()
    {
        // Object and Function
        Method(ObjectProto, "toString", (o, _) => o is AsObject x ? x.Describe(this) : String(o));
        Method(ObjectProto, "valueOf", (o, _) => o);
        Method(ObjectProto, "hasOwnProperty", (o, a) => o is AsObject x && x.Slots.ContainsKey(String(Arg(a, 0))));
        Method(ObjectProto, "isPrototypeOf", (o, a) => { for (var p = (Arg(a, 0) as AsObject)?.Proto; p != null; p = p.Proto) if (ReferenceEquals(p, o)) return true; return false; });
        Method(ObjectProto, "addProperty", (o, a) =>
        {
            if (o is not AsObject x || Arg(a, 1) is not AsFunction get) return false;
            x.Slots[String(Arg(a, 0))] = new AsObject.Slot { Getter = get, Setter = Arg(a, 2) as AsFunction };
            return true;
        });
        Method(ObjectProto, "watch", (_, _) => false);
        Method(ObjectProto, "unwatch", (_, _) => false);
        var objectClass = Class("Object", ObjectProto, a => Arg(a, 0) as AsObject ?? new AsObject(ObjectProto));
        Method(objectClass, "registerClass", (_, a) =>
        {
            Player.RegisterClass(String(Arg(a, 0)), Arg(a, 1) as AsFunction);
            return true;
        });
        Method(FunctionProto, "call", (f, a) => (f as AsFunction)?.Call(this, Arg(a, 0), a.Skip(1).ToArray(), (Arg(a, 0) as AsObject)?.Proto) ?? None);
        Method(FunctionProto, "apply", (f, a) => (f as AsFunction)?.Call(this, Arg(a, 0), Arg(a, 1) is AsArray list ? [.. list.Items] : [], (Arg(a, 0) as AsObject)?.Proto) ?? None);
        Class("Function", FunctionProto, _ => null);
        Global.Define("ASSetPropFlags", Native((_, a) =>
        {
            if (Arg(a, 0) is not AsObject o) return None;
            int set = Int(Arg(a, 2)), clear = Int(Arg(a, 3));
            var names = Arg(a, 1) switch { null or AsUndefined => o.Slots.Keys.ToList(), AsArray l => l.Items.Select(String).ToList(), var s => [.. String(s).Split(',')] };
            foreach (string n in names)
                if (o.Slots.TryGetValue(n, out var slot))
                {
                    if ((clear & 1) != 0) slot.Hidden = false;
                    if ((clear & 2) != 0) slot.Permanent = false;
                    if ((clear & 4) != 0) slot.ReadOnly = false;
                    if ((set & 1) != 0) slot.Hidden = true;
                    if ((set & 2) != 0) slot.Permanent = true;
                    if ((set & 4) != 0) slot.ReadOnly = true;
                }
            return None;
        }));

        // Numbers and strings
        Global.Define("NaN", double.NaN);
        Global.Define("Infinity", double.PositiveInfinity);
        Global.Define("isNaN", Native((_, a) => double.IsNaN(Number(Arg(a, 0)))));
        Global.Define("isFinite", Native((_, a) => double.IsFinite(Number(Arg(a, 0)))));
        Global.Define("parseFloat", Native((_, a) => ParsePrefix(String(Arg(a, 0)))));
        Global.Define("parseInt", Native((_, a) =>
        {
            int radix = IntArg(a, 1, 10);
            string s = String(Arg(a, 0)).Trim();
            if (radix == 10 && !s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return Math.Truncate(ParsePrefix(s));
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { s = s[2..]; radix = 16; }
            double value = 0;
            int i = 0;
            for (; i < s.Length; i++)
            {
                int d = char.IsDigit(s[i]) ? s[i] - '0' : char.IsLetter(s[i]) ? char.ToLowerInvariant(s[i]) - 'a' + 10 : 99;
                if (d >= radix) break;
                value = value * radix + d;
            }
            return i == 0 ? double.NaN : value;
        }));
        Global.Define("escape", Native((_, a) => Uri.EscapeDataString(String(Arg(a, 0)))));
        Global.Define("unescape", Native((_, a) => Uri.UnescapeDataString(String(Arg(a, 0)))));
        Global.Define("getTimer", Native((_, _) => Math.Floor(Player.Time * 1000)));
        Global.Define("updateAfterEvent", Native((_, _) => None));
        Global.Define("getVersion", Native((_, _) => "PS3 8,0,0,0"));
        Global.Define("trace", Native((_, a) => { Trace(Show(Arg(a, 0))); return None; }));
        Global.Define("setInterval", Native((_, a) => Arg(a, 0) is AsFunction f
            ? Player.AddTimer(f, None, Number(Arg(a, 1)) / 1000, a.Skip(2).ToArray())
            : Player.AddTimer(Arg(a, 0), String(Arg(a, 1)), Number(Arg(a, 2)) / 1000, a.Skip(3).ToArray())));
        Global.Define("clearInterval", Native((_, a) => { Player.StopTimer(Int(Arg(a, 0))); return None; }));
        var number = Class("Number", NumberProto, a => { var o = new AsObject(NumberProto); double v = a.Length == 0 ? 0 : Number(a[0]); o.Define("valueOf", Native((_, _) => v)); o.Define("toString", Native((_, _) => Text(v))); return o; },
            (_, a) => a.Length == 0 ? 0.0 : Number(a[0]));
        number.Define("MAX_VALUE", double.MaxValue);
        number.Define("MIN_VALUE", double.Epsilon);
        number.Define("NaN", double.NaN);
        Method(NumberProto, "toString", (o, a) => IntArg(a, 0, 10) is var radix and not 10 && o is double d ? Radix(d, radix) : String(o));
        Global.Define("Boolean", Native((_, a) => Bool(Arg(a, 0))));
        var str = Class("String", StringProto, a => { var o = new AsObject(StringProto); string v = a.Length == 0 ? "" : String(a[0]); o.Define("valueOf", Native((_, _) => v)); o.Define("toString", Native((_, _) => v)); o.Define("length", (double)v.Length); return o; },
            (_, a) => a.Length == 0 ? "" : String(a[0]));
        Method(str, "fromCharCode", (_, a) => string.Concat(a.Select(c => (char)Int(c))));
        void S(string name, Func<string, object?[], object?> body) => Method(StringProto, name, (o, a) => body(String(o), a));
        S("toString", (s, _) => s);
        S("valueOf", (s, _) => s);
        S("charAt", (s, a) => Int(Arg(a, 0)) is var i && i >= 0 && i < s.Length ? s[i].ToString() : "");
        S("charCodeAt", (s, a) => Int(Arg(a, 0)) is var i && i >= 0 && i < s.Length ? (double)s[i] : double.NaN);
        S("concat", (s, a) => s + string.Concat(a.Select(String)));
        S("indexOf", (s, a) => (double)s.IndexOf(String(Arg(a, 0)), Math.Clamp(IntArg(a, 1, 0), 0, s.Length), StringComparison.Ordinal));
        S("lastIndexOf", (s, a) => (double)s.LastIndexOf(String(Arg(a, 0)), StringComparison.Ordinal));
        S("toUpperCase", (s, _) => s.ToUpperInvariant());
        S("toLowerCase", (s, _) => s.ToLowerInvariant());
        S("slice", (s, a) => { var (x, y) = Range(a, s.Length); return x < y ? s[x..y] : ""; });
        S("substr", (s, a) => { int i = IntArg(a, 0, 0); if (i < 0) i += s.Length; i = Math.Clamp(i, 0, s.Length); int n = IntArg(a, 1, s.Length); return s.Substring(i, Math.Clamp(n, 0, s.Length - i)); });
        S("substring", (s, a) => { int x = Math.Clamp(IntArg(a, 0, 0), 0, s.Length), y = Math.Clamp(IntArg(a, 1, s.Length), 0, s.Length); if (x > y) (x, y) = (y, x); return s[x..y]; });
        S("split", (s, a) => new AsArray(this, Arg(a, 0) is AsUndefined ? [s] : String(a[0]) is { Length: > 0 } sep ? s.Split(sep) : s.Select(c => (object?)c.ToString())));

        // Array
        var array = Class("Array", ArrayProto, a => a.Length == 1 && a[0] is double n
            ? new AsArray(this, Enumerable.Repeat(None, Math.Clamp((int)n, 0, 1 << 20))) : new AsArray(this, a));
        array.Define("NUMERIC", 16.0);
        array.Define("DESCENDING", 2.0);
        array.Define("CASEINSENSITIVE", 1.0);
        array.Define("RETURNINDEXEDARRAY", 8.0);
        void L(string name, Func<AsArray, object?[], object?> body) => Method(ArrayProto, name, (o, a) => o is AsArray l ? body(l, a) : None);
        L("push", (l, a) => { l.Items.AddRange(a); return (double)l.Items.Count; });
        L("pop", (l, _) => { if (l.Items.Count == 0) return None; var v = l.Items[^1]; l.Items.RemoveAt(l.Items.Count - 1); return v; });
        L("shift", (l, _) => { if (l.Items.Count == 0) return None; var v = l.Items[0]; l.Items.RemoveAt(0); return v; });
        L("unshift", (l, a) => { l.Items.InsertRange(0, a); return (double)l.Items.Count; });
        L("concat", (l, a) => new AsArray(this, l.Items.Concat(a.SelectMany(x => x is AsArray m ? m.Items : [x]))));
        L("join", (l, a) => string.Join(Arg(a, 0) is AsUndefined ? "," : String(a[0]), l.Items.Select(String)));
        L("toString", (l, _) => String(l));
        L("reverse", (l, _) => { l.Items.Reverse(); return l; });
        L("slice", (l, a) => { var (x, y) = Range(a, l.Items.Count); return new AsArray(this, x < y ? l.Items.GetRange(x, y - x) : []); });
        L("splice", (l, a) =>
        {
            int i = IntArg(a, 0, 0);
            if (i < 0) i += l.Items.Count;
            i = Math.Clamp(i, 0, l.Items.Count);
            int n = Math.Clamp(IntArg(a, 1, l.Items.Count), 0, l.Items.Count - i);
            var cut = new AsArray(this, l.Items.GetRange(i, n));
            l.Items.RemoveRange(i, n);
            if (a.Length > 2) l.Items.InsertRange(i, a.Skip(2));
            return cut;
        });
        Comparison<object?> Order(object? how, Func<object?, object?> key)
        {
            if (how is AsFunction f) return (x, y) => Int(f.Call(this, None, [x, y], null));
            int flags = how is double ? Int(how) : 0;
            return (x, y) =>
            {
                object? kx = key(x), ky = key(y);
                int c = (flags & 16) != 0 ? Number(kx).CompareTo(Number(ky)) : string.Compare(String(kx), String(ky), (flags & 1) != 0 ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                return (flags & 2) != 0 ? -c : c;
            };
        }
        void Sort(AsArray l, Comparison<object?> by) { var sorted = l.Items.Order(Comparer<object?>.Create(by)).ToList(); l.Items.Clear(); l.Items.AddRange(sorted); }
        L("sort", (l, a) => { Sort(l, Order(Arg(a, 0) is AsFunction ? a[0] : Arg(a, 0), x => x)); return l; });
        L("sortOn", (l, a) => { string field = String(Arg(a, 0) is AsArray names ? names.Items.FirstOrDefault() : Arg(a, 0)); Sort(l, Order(Arg(a, 1), x => GetMember(x, field))); return l; });

        // Math
        var math = new AsObject(ObjectProto);
        Global.Define("Math", math);
        math.Define("PI", Math.PI);
        math.Define("E", Math.E);
        math.Define("SQRT2", Math.Sqrt(2));
        void M(string name, Func<double, double> f) => Method(math, name, (_, a) => f(Number(Arg(a, 0))));
        M("abs", Math.Abs); M("floor", Math.Floor); M("ceil", Math.Ceiling); M("round", x => Math.Floor(x + 0.5)); M("sqrt", Math.Sqrt);
        M("sin", Math.Sin); M("cos", Math.Cos); M("tan", Math.Tan); M("asin", Math.Asin); M("acos", Math.Acos); M("atan", Math.Atan); M("exp", Math.Exp); M("log", Math.Log);
        Method(math, "atan2", (_, a) => Math.Atan2(Number(Arg(a, 0)), Number(Arg(a, 1))));
        Method(math, "pow", (_, a) => Math.Pow(Number(Arg(a, 0)), Number(Arg(a, 1))));
        Method(math, "min", (_, a) => a.Length == 0 ? double.PositiveInfinity : a.Min(Number));
        Method(math, "max", (_, a) => a.Length == 0 ? double.NegativeInfinity : a.Max(Number));
        Method(math, "random", (_, _) => Random.Shared.NextDouble());

        // Color
        var colour = new AsObject(ObjectProto);
        Class("Color", colour, a => { var o = new AsObject(colour); o.Define("target", Arg(a, 0) is string path ? Resolve(path) : Arg(a, 0)); return o; });
        DisplayNode? Of(object? c) => (c as AsObject)?.Get(this, "target") as DisplayNode;
        Method(colour, "setRGB", (c, a) =>
        {
            if (Of(c) is not { } n) return None;
            int rgb = Int(Arg(a, 0));
            n.Color = n.Color with { MulR = 0, MulG = 0, MulB = 0, AddR = rgb >> 16 & 255, AddG = rgb >> 8 & 255, AddB = rgb & 255 };
            return None;
        });
        Method(colour, "getRGB", (c, _) => Of(c) is { } n ? (double)(n.Color.AddR << 16 | n.Color.AddG << 8 | n.Color.AddB) : None);
        Method(colour, "setTransform", (c, a) =>
        {
            if (Of(c) is not { } n || Arg(a, 0) is not AsObject t) return None;
            int Mul(string k, int old) => t.TryGet(this, k, out var v) ? (int)(Number(v) * 2.56) : old;
            int Plus(string k, int old) => t.TryGet(this, k, out var v) ? Int(v) : old;
            var x = n.Color;
            n.Color = new SwfColorTransform(Mul("ra", x.MulR), Mul("ga", x.MulG), Mul("ba", x.MulB), Mul("aa", x.MulA), Plus("rb", x.AddR), Plus("gb", x.AddG), Plus("bb", x.AddB), Plus("ab", x.AddA));
            return None;
        });
        Method(colour, "getTransform", (c, _) =>
        {
            if (Of(c) is not { } n) return None;
            var t = new AsObject(ObjectProto);
            var x = n.Color;
            foreach (var (k, v) in new[] { ("ra", x.MulR / 2.56), ("ga", x.MulG / 2.56), ("ba", x.MulB / 2.56), ("aa", x.MulA / 2.56), ("rb", x.AddR), ("gb", x.AddG), ("bb", x.AddB), ("ab", x.AddA) }) t.Set(this, k, v);
            return t;
        });

        // TextFormat
        var format = new AsObject(ObjectProto);
        Class("TextFormat", format, a =>
        {
            var o = new AsObject(format);
            string[] names = ["font", "size", "color", "bold", "italic", "underline", "url", "target", "align", "leftMargin", "rightMargin", "indent", "leading"];
            for (int i = 0; i < names.Length; i++) o.Set(this, names[i], i < a.Length ? a[i] ?? null : null);
            return o;
        });

        // Listeners: Key, Mouse, Stage, AsBroadcaster
        void Broadcaster(AsObject o)
        {
            o.Define("_listeners", new AsArray(this));
            Method(o, "addListener", (t, a) => { if (GetMember(t, "_listeners") is AsArray l) { l.Items.Remove(Arg(a, 0)); l.Items.Add(Arg(a, 0)); } return true; });
            Method(o, "removeListener", (t, a) => GetMember(t, "_listeners") is AsArray l && l.Items.Remove(Arg(a, 0)));
            Method(o, "broadcastMessage", (t, a) =>
            {
                if (GetMember(t, "_listeners") is AsArray l) foreach (var x in l.Items.ToList()) CallMethod(x, String(Arg(a, 0)), a.Skip(1).ToArray());
                return None;
            });
        }
        var broadcaster = new AsObject(ObjectProto);
        Global.Define("AsBroadcaster", broadcaster);
        Method(broadcaster, "initialize", (_, a) => { if (Arg(a, 0) is AsObject o) Broadcaster(o); return None; });
        var key = new AsObject(ObjectProto);
        Global.Define("Key", key);
        Broadcaster(key);
        Method(key, "getCode", (_, _) => (double)Player.LastKey);
        Method(key, "getAscii", (_, _) => (double)Player.LastKey);
        Method(key, "isDown", (_, a) => Player.KeyDown && Player.LastKey == Int(Arg(a, 0)));
        foreach (var (n, code) in new[] { ("BACKSPACE", 8), ("TAB", 9), ("ENTER", 13), ("SHIFT", 16), ("CONTROL", 17), ("ESCAPE", 27), ("SPACE", 32), ("PGUP", 33), ("PGDN", 34), ("END", 35), ("HOME", 36), ("LEFT", 37), ("UP", 38), ("RIGHT", 39), ("DOWN", 40), ("INSERT", 45), ("DELETEKEY", 46) }) key.Define(n, (double)code);
        var mouse = new AsObject(ObjectProto);
        Global.Define("Mouse", mouse);
        Broadcaster(mouse);
        Method(mouse, "hide", (_, _) => 0.0);
        Method(mouse, "show", (_, _) => 0.0);
        var stage = new AsObject(ObjectProto);
        Global.Define("Stage", stage);
        Broadcaster(stage);
        stage.Set(this, "width", Player.Movie.Stage.Width / 20.0);
        stage.Set(this, "height", Player.Movie.Stage.Height / 20.0);
        var date = new AsObject(ObjectProto);
        Class("Date", date, _ => { var o = new AsObject(date); double at = Player.Time * 1000; o.Define("at", at); return o; });
        Method(date, "getTime", (o, _) => GetMember(o, "at"));
        Method(date, "getMilliseconds", (o, _) => Number(GetMember(o, "at")) % 1000);
        Method(date, "getSeconds", (o, _) => Math.Floor(Number(GetMember(o, "at")) / 1000) % 60);

        // flash.display, flash.filters, flash.geom: what the menus make of them
        AsObject Package(string path) { AsObject o = Global; foreach (string p in path.Split('.')) { if (o.Slots.GetValueOrDefault(p)?.Value is not AsObject next) o.Define(p, next = new AsObject(ObjectProto)); o = next; } return o; }
        var bitmaps = Package("flash.display.BitmapData");
        Method(bitmaps, "loadBitmap", (_, a) =>
        {
            string name = String(Arg(a, 0));
            if (Player.ExportedBitmap(name) is not { } bmp) return None;
            var o = new AsBitmap(this, bmp, name);
            o.Set(this, "width", (double)bmp.Width);
            o.Set(this, "height", (double)bmp.Height);
            return o;
        });
        var filters = Package("flash.filters");
        foreach (string f in new[] { "DropShadowFilter", "GlowFilter", "BlurFilter", "BevelFilter", "ColorMatrixFilter" })
        {
            var proto = new AsObject(ObjectProto) { ClassName = f };
            string[] names = f == "DropShadowFilter" ? ["distance", "angle", "color", "alpha", "blurX", "blurY", "strength"] : f == "GlowFilter" ? ["color", "alpha", "blurX", "blurY", "strength"] : ["blurX", "blurY"];
            var made = new AsNative(this, (_, _) => None, a => { var o = new AsObject(proto) { ClassName = f }; for (int i = 0; i < names.Length && i < a.Length; i++) o.Set(this, names[i], a[i]); return o; });
            made.Define("prototype", proto);
            filters.Define(f, made);
        }
        SetUpClips();
    }

    private (int, int) Range(object?[] a, int length)
    {
        int x = IntArg(a, 0, 0), y = IntArg(a, 1, length);
        if (x < 0) x += length;
        if (y < 0) y += length;
        return (Math.Clamp(x, 0, length), Math.Clamp(y, 0, length));
    }

    private static double ParsePrefix(string s)
    {
        s = s.TrimStart();
        int i = 0;
        bool digits = false, dot = false;
        if (i < s.Length && s[i] is '+' or '-') i++;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' && !dot)) { if (s[i] == '.') dot = true; else digits = true; i++; }
        return digits ? double.Parse(s[..i], System.Globalization.CultureInfo.InvariantCulture) : double.NaN;
    }

    private static string Radix(double d, int radix)
    {
        long v = (long)Math.Abs(d);
        if (radix is < 2 or > 36) return Text(d);
        string s = v == 0 ? "0" : "";
        for (; v > 0; v /= radix) s = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(v % radix)] + s;
        return d < 0 ? "-" + s : s;
    }

    private void SetUpClips()
    {
        void C(string name, Func<MovieClip, object?[], object?> body) => Method(ClipProto, name, (o, a) => o is MovieClip { Removed: false } c ? body(c, a) : None);
        Class("MovieClip", ClipProto, _ => new AsObject(ClipProto), (_, _) => None);
        C("attachMovie", (c, a) => (object?)c.Attach(String(Arg(a, 0)), String(Arg(a, 1)), DepthOf(c, "attachMovie", String(Arg(a, 1)), a, 2), Arg(a, 3) as AsObject) ?? None);
        C("createEmptyMovieClip", (c, a) => c.CreateEmpty(String(Arg(a, 0)), DepthOf(c, "createEmptyMovieClip", String(Arg(a, 0)), a, 1)));
        C("createTextField", (c, a) =>
        {
            var field = new TextField(this, c, new SwfRect(0, (int)(Number(Arg(a, 4)) is var w && double.IsNaN(w) ? 0 : w * 20), 0, (int)(Number(Arg(a, 5)) is var h && double.IsNaN(h) ? 0 : h * 20))) { Name = String(Arg(a, 0)) };
            field.SetPosition(Number(Arg(a, 2)) is var x && double.IsNaN(x) ? 0 : x, Number(Arg(a, 3)) is var y && double.IsNaN(y) ? 0 : y);
            field.Made = Running();
            field.Note("_x");
            field.Note("_y");
            c.Put(field, Int(Arg(a, 1)));
            return field;
        });
        C("duplicateMovieClip", (c, a) => c.Parent?.Duplicate(c, String(Arg(a, 0)), Int(Arg(a, 1))) ?? None);
        C("removeMovieClip", (c, _) => { if (c.Depth >= 0) c.Remove(); return None; });
        C("unloadMovie", (c, _) => { c.Unload(); return None; });
        C("loadMovie", (c, a) => { Player.Load(c, String(Arg(a, 0))); return None; });
        C("getDepth", (c, _) => (double)c.Depth);
        C("getNextHighestDepth", (c, _) => (double)c.NextDepth());
        C("getInstanceAtDepth", (c, a) => (object?)c.At(Int(Arg(a, 0))) ?? None);
        C("swapDepths", (c, a) => { c.Parent?.Swap(c, Arg(a, 0) is DisplayNode other ? other.Depth : Int(Arg(a, 0))); return None; });
        C("play", (c, _) => { c.Playing = true; return None; });
        C("stop", (c, _) => { c.Playing = false; return None; });
        C("nextFrame", (c, _) => { c.Goto(c.CurrentFrame + 1, false); return None; });
        C("prevFrame", (c, _) => { c.Goto(c.CurrentFrame - 1, false); return None; });
        C("gotoAndPlay", (c, a) => { c.GotoValue(Arg(a, 0), true); return None; });
        C("gotoAndStop", (c, a) => { c.GotoValue(Arg(a, 0), false); return None; });
        C("getURL", (c, a) => { Player.GetUrl(String(Arg(a, 0)), Arg(a, 1) is AsUndefined ? "" : String(Arg(a, 1)), c); return None; });
        C("getBounds", (c, a) =>
        {
            var to = Arg(a, 0) as DisplayNode ?? c;
            var o = new AsObject(ObjectProto);
            var b = c.LocalBounds();
            var m = c.GlobalMatrix() * (System.Numerics.Matrix3x2.Invert(to.GlobalMatrix(), out var inverse) ? inverse : System.Numerics.Matrix3x2.Identity);
            var hit = SwfHit.Of(c, b ?? default, m);
            foreach (var (k, v) in new[] { ("xMin", hit.Min.X), ("xMax", hit.Max.X), ("yMin", hit.Min.Y), ("yMax", hit.Max.Y) }) o.Set(this, k, v / 20.0);
            return o;
        });
        C("hitTest", (c, a) =>
        {
            var box = SwfHit.Of(c, c.LocalBounds() ?? default, c.GlobalMatrix());
            if (a.Length == 1)
            {
                if ((a[0] is string path ? Resolve(path) : a[0]) is not DisplayNode other) return false;
                var with = SwfHit.Of(other, other.LocalBounds() ?? default, other.GlobalMatrix());
                return box.Min.X <= with.Max.X && box.Max.X >= with.Min.X && box.Min.Y <= with.Max.Y && box.Max.Y >= with.Min.Y;
            }
            return box.Contains(new System.Numerics.Vector2((float)Number(Arg(a, 0)), (float)Number(Arg(a, 1))) * 20);
        });
        object? Point(object? p, System.Numerics.Matrix3x2 m)
        {
            if (p is not AsObject o) return None;
            var v = System.Numerics.Vector2.Transform(new System.Numerics.Vector2((float)Number(o.Get(this, "x")), (float)Number(o.Get(this, "y"))) * 20, m) / 20;
            o.Set(this, "x", (double)v.X);
            o.Set(this, "y", (double)v.Y);
            return None;
        }
        C("localToGlobal", (c, a) => Point(Arg(a, 0), c.GlobalMatrix()));
        C("globalToLocal", (c, a) => Point(Arg(a, 0), System.Numerics.Matrix3x2.Invert(c.GlobalMatrix(), out var i) ? i : System.Numerics.Matrix3x2.Identity));
        C("setMask", (c, a) => { c.Mask = Arg(a, 0) as MovieClip; return None; });
        C("attachBitmap", (c, a) => { if (Arg(a, 0) is AsBitmap b) c.CreateEmpty("", Int(Arg(a, 1))).Image = b.Bitmap; return None; });
        foreach (string n in new[] { "startDrag", "stopDrag", "attachAudio" }) C(n, (_, _) => None);
        // Drawing
        C("clear", (c, _) => { c.Drawing = null; return None; });
        C("beginFill", (c, a) => { c.Pen.Begin(Int(Arg(a, 0)), a.Length > 1 ? Number(a[1]) : 100); return None; });
        C("beginGradientFill", (c, a) => { c.Pen.Begin(Arg(a, 1) is AsArray { Items: [var first, ..] } ? Int(first) : 0, Arg(a, 2) is AsArray { Items: [var alpha, ..] } ? Number(alpha) : 100); return None; });
        C("endFill", (c, _) => { c.Pen.End(); return None; });
        C("lineStyle", (c, a) => { c.Pen.Line(a.Length == 0 || a[0] is AsUndefined ? null : Number(a[0]), Int(Arg(a, 1)), a.Length > 2 ? Number(a[2]) : 100); return None; });
        C("moveTo", (c, a) => { c.Pen.Move(Number(Arg(a, 0)), Number(Arg(a, 1))); return None; });
        C("lineTo", (c, a) => { c.Pen.To(Number(Arg(a, 0)), Number(Arg(a, 1))); return None; });
        C("curveTo", (c, a) => { c.Pen.Curve(Number(Arg(a, 0)), Number(Arg(a, 1)), Number(Arg(a, 2)), Number(Arg(a, 3))); return None; });

        void T(string name, Func<TextField, object?[], object?> body) => Method(TextFieldProto, name, (o, a) => o is TextField { Removed: false } t ? body(t, a) : None);
        Class("TextField", TextFieldProto, _ => new AsObject(TextFieldProto));
        T("setTextFormat", (t, a) =>
        {
            if (a.Length == 0 || a[^1] is not AsObject f) return None;
            int from = a.Length > 1 ? Int(a[0]) : 0, to = a.Length > 2 ? Int(a[1]) : a.Length > 1 ? from + 1 : int.MaxValue;
            t.Format(from, to, s => Style(s, f));
            return None;
        });
        T("setNewTextFormat", (t, a) => { if (Arg(a, 0) is AsObject f) t.NewStyle = Style(t.NewStyle, f); return None; });
        AsObject FormatOf(SwfTextStyle s)
        {
            var o = new AsObject(Global.Get(this, "TextFormat") is AsObject c ? c.Get(this, "prototype") as AsObject : ObjectProto);
            foreach (var (k, v) in new (string, object?)[] { ("font", s.FontName), ("size", (double)s.Size), ("color", (double)((int)(s.Color.X * 255) << 16 | (int)(s.Color.Y * 255) << 8 | (int)(s.Color.Z * 255))), ("leading", (double)s.Leading), ("align", s.Align switch { 1 => "right", 2 => "center", _ => "left" }) }) o.Set(this, k, v);
            return o;
        }
        T("getTextFormat", (t, a) => FormatOf(t.StyleAt(IntArg(a, 0, 0))));
        T("getNewTextFormat", (t, _) => FormatOf(t.NewStyle));
        T("getDepth", (t, _) => (double)t.Depth);
        T("removeTextField", (t, _) => { t.Remove(); return None; });
        T("replaceText", (t, a) => { int x = Math.Clamp(Int(Arg(a, 0)), 0, t.Text.Length), y = Math.Clamp(Int(Arg(a, 1)), x, t.Text.Length); t.Text = t.Text[..x] + String(Arg(a, 2)) + t.Text[y..]; return None; });
        T("setImageSubstitutions", (t, a) =>
        {
            if (Arg(a, 0) is not AsArray list) return None;
            foreach (var item in list.Items)
                if (item is AsObject o && String(o.Get(this, "subString")) is { Length: > 0 } sub && o.Get(this, "image") is AsBitmap b)
                    t.Images[sub[0]] = new SwfTextLayout.SwfTextImage(b.Bitmap, (float)Number(o.Get(this, "width")), (float)Number(o.Get(this, "height")), (float)Number(o.Get(this, "baseLineY")));
            t.Invalidate();
            return None;
        });
    }

    internal SwfTextStyle Style(SwfTextStyle s, AsObject f)
    {
        bool Has(string n, out object? v) => f.TryGet(this, n, out v) && v is not (null or AsUndefined);
        if (Has("font", out var font)) s = s with { FontName = String(font), Font = Player.Fonts.ByName(String(font)) };
        if (Has("size", out var size) && Number(size) is > 0 and < 2000 and var px) s = s with { Size = (float)px };
        if (Has("color", out var c)) { int rgb = Int(c); s = s with { Color = new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, 1) }; }
        if (Has("align", out var align)) s = s with { Align = String(align) switch { "right" => 1, "center" => 2, _ => 0 } };
        if (Has("leading", out var leading)) s = s with { Leading = (float)Number(leading) };
        if (Has("letterSpacing", out var spacing)) s = s with { LetterSpacing = (float)Number(spacing) };
        if (Has("leftMargin", out var left)) s = s with { LeftMargin = (float)Number(left) };
        if (Has("rightMargin", out var right)) s = s with { RightMargin = (float)Number(right) };
        if (Has("indent", out var indent)) s = s with { Indent = (float)Number(indent) };
        return s;
    }
}

/// <summary>flash.display.BitmapData, as a picture a script passes around.</summary>
public sealed class AsBitmap(As2Vm vm, SwfBitmap bitmap, string name) : AsObject(vm.ObjectProto)
{
    public readonly SwfBitmap Bitmap = bitmap;
    public readonly string Name = name;
    public override string Describe(As2Vm vm) => $"[BitmapData {Name}]";
}

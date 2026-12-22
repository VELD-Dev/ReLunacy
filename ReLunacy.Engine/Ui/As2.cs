using System.Globalization;
using System.Text;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// ActionScript 2 byte code (DoAction / DoInitAction bodies) to text and back. The text is one action a line;
/// functions and With blocks nest in braces; branches name labels. Strings found in the constant pool declared
/// above them are pushed by pool index, others inline, so edited code stays valid when the pool doesn't hold a
/// new string.
/// </summary>
public static class As2
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x00] = "End", [0x04] = "NextFrame", [0x05] = "PrevFrame", [0x06] = "Play", [0x07] = "Stop", [0x08] = "ToggleQuality",
        [0x09] = "StopSounds", [0x0A] = "Add", [0x0B] = "Subtract", [0x0C] = "Multiply", [0x0D] = "Divide", [0x0E] = "Equals",
        [0x0F] = "Less", [0x10] = "And", [0x11] = "Or", [0x12] = "Not", [0x13] = "StringEquals", [0x14] = "StringLength",
        [0x15] = "StringExtract", [0x17] = "Pop", [0x18] = "ToInteger", [0x1C] = "GetVariable", [0x1D] = "SetVariable",
        [0x20] = "SetTarget2", [0x21] = "StringAdd", [0x22] = "GetProperty", [0x23] = "SetProperty", [0x24] = "CloneSprite",
        [0x25] = "RemoveSprite", [0x26] = "Trace", [0x27] = "StartDrag", [0x28] = "EndDrag", [0x29] = "StringLess",
        [0x2A] = "Throw", [0x2B] = "CastOp", [0x2C] = "ImplementsOp", [0x30] = "RandomNumber", [0x31] = "MBStringLength",
        [0x32] = "CharToAscii", [0x33] = "AsciiToChar", [0x34] = "GetTime", [0x35] = "MBStringExtract", [0x36] = "MBCharToAscii",
        [0x37] = "MBAsciiToChar", [0x3A] = "Delete", [0x3B] = "Delete2", [0x3C] = "DefineLocal", [0x3D] = "CallFunction",
        [0x3E] = "Return", [0x3F] = "Modulo", [0x40] = "NewObject", [0x41] = "DefineLocal2", [0x42] = "InitArray",
        [0x43] = "InitObject", [0x44] = "TypeOf", [0x45] = "TargetPath", [0x46] = "Enumerate", [0x47] = "Add2", [0x48] = "Less2",
        [0x49] = "Equals2", [0x4A] = "ToNumber", [0x4B] = "ToString", [0x4C] = "PushDuplicate", [0x4D] = "StackSwap",
        [0x4E] = "GetMember", [0x4F] = "SetMember", [0x50] = "Increment", [0x51] = "Decrement", [0x52] = "CallMethod",
        [0x53] = "NewMethod", [0x54] = "InstanceOf", [0x55] = "Enumerate2", [0x60] = "BitAnd", [0x61] = "BitOr", [0x62] = "BitXor",
        [0x63] = "BitLShift", [0x64] = "BitRShift", [0x65] = "BitURShift", [0x66] = "StrictEquals", [0x67] = "Greater",
        [0x68] = "StringGreater", [0x69] = "Extends",
        [0x81] = "GotoFrame", [0x83] = "GetURL", [0x87] = "StoreRegister", [0x88] = "ConstantPool", [0x8A] = "WaitForFrame",
        [0x8B] = "SetTarget", [0x8C] = "GoToLabel", [0x8D] = "WaitForFrame2", [0x8E] = "DefineFunction2", [0x8F] = "Try",
        [0x94] = "With", [0x96] = "Push", [0x99] = "Jump", [0x9A] = "GetURL2", [0x9B] = "DefineFunction", [0x9D] = "If",
        [0x9E] = "Call", [0x9F] = "GotoFrame2",
    };

    private static readonly Dictionary<string, int> Codes = Names.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);

    // ---- Disassembly -------------------------------------------------------------------------------------

    public static string Disassemble(byte[] code, int start = 0, int end = -1)
    {
        if (end < 0) end = code.Length;
        var targets = new SortedSet<int>();
        CollectTargets(code, start, end, targets);
        var labels = new Dictionary<int, string>();
        foreach (int t in targets) labels[t] = $"L{labels.Count + 1}";
        var sb = new StringBuilder();
        var pool = new List<string>();
        Emit(code, start, end, 0, labels, pool, sb);
        if (labels.TryGetValue(end, out var last)) sb.Append(last).Append(":\n");
        return sb.ToString();
    }

    /// <summary>Part of a script on its own (a function), given the constant pool in force there.</summary>
    internal static string DisassembleRange(byte[] code, int start, int end, IEnumerable<string> constants)
    {
        var targets = new SortedSet<int>();
        CollectTargets(code, start, end, targets);
        var labels = new Dictionary<int, string>();
        foreach (int t in targets) labels[t] = $"L{labels.Count + 1}";
        var sb = new StringBuilder();
        Emit(code, start, end, 0, labels, [.. constants], sb);
        if (labels.TryGetValue(end, out var last)) sb.Append(last).Append(":\n");
        return sb.ToString();
    }

    private static void CollectTargets(byte[] b, int start, int end, SortedSet<int> targets)
    {
        int o = start;
        while (o < end)
        {
            int op = b[o++], len = 0;
            if (op >= 0x80) { len = b[o] | b[o + 1] << 8; o += 2; }
            if (op is 0x99 or 0x9D) targets.Add(o + len + (short)(b[o] | b[o + 1] << 8));
            o += len;
            if (op == 0) break;
        }
    }

    private static void Emit(byte[] b, int start, int end, int indent, Dictionary<int, string> labels, List<string> pool, StringBuilder sb)
    {
        int o = start;
        while (o < end)
        {
            if (labels.TryGetValue(o, out var label)) sb.Append(label).Append(":\n");
            int op = b[o++], len = 0;
            if (op >= 0x80) { len = b[o] | b[o + 1] << 8; o += 2; }
            int argStart = o;
            o += len;
            string name = Names.TryGetValue(op, out var n) ? n : $"Op{op:X2}";
            sb.Append(' ', indent * 2).Append(name);
            var r = new SwfReader(b, argStart, argStart + len);
            switch (op)
            {
                case 0x88:
                {
                    int count = r.U16();
                    pool.Clear();
                    for (int i = 0; i < count; i++) pool.Add(r.CString());
                    sb.Append(' ').Append(string.Join(", ", pool.Select(Quote)));
                    break;
                }
                case 0x96:
                    sb.Append(' ').Append(string.Join(", ", PushValues(r, pool)));
                    break;
                case 0x99 or 0x9D:
                    sb.Append(' ').Append(labels[o + r.S16()]);
                    break;
                case 0x87 or 0x8D:
                    sb.Append(' ').Append(r.U8());
                    break;
                case 0x81:
                    sb.Append(' ').Append(r.U16());
                    break;
                case 0x8A:
                    sb.Append(' ').Append(r.U16()).Append(", ").Append(r.U8());
                    break;
                case 0x8B or 0x8C:
                    sb.Append(' ').Append(Quote(r.CString()));
                    break;
                case 0x83:
                    sb.Append(' ').Append(Quote(r.CString())).Append(", ").Append(Quote(r.CString()));
                    break;
                case 0x9A:
                    sb.Append(' ').Append(r.U8());
                    break;
                case 0x9F:
                {
                    int f = r.U8();
                    sb.Append(' ').Append(f);
                    if ((f & 2) != 0) sb.Append(", ").Append(r.U16());
                    break;
                }
                case 0x9B:
                {
                    string fn = r.CString();
                    int count = r.U16();
                    var ps = new List<string>();
                    for (int i = 0; i < count; i++) ps.Add(Quote(r.CString()));
                    int size = r.U16();
                    sb.Append(' ').Append(Quote(fn)).Append(" (").Append(string.Join(", ", ps)).Append(") {\n");
                    Emit(b, o, o + size, indent + 1, labels, pool, sb);
                    sb.Append(' ', indent * 2).Append('}');
                    o += size;
                    break;
                }
                case 0x8E:
                {
                    string fn = r.CString();
                    int count = r.U16();
                    int regs = r.U8();
                    int flags = r.U8() << 8 | r.U8();
                    var ps = new List<string>();
                    for (int i = 0; i < count; i++) { int reg = r.U8(); ps.Add($"r{reg} {Quote(r.CString())}"); }
                    int size = r.U16();
                    sb.Append(' ').Append(Quote(fn)).Append($" regs={regs} flags=0x{flags:X4} (").Append(string.Join(", ", ps)).Append(") {\n");
                    Emit(b, o, o + size, indent + 1, labels, pool, sb);
                    sb.Append(' ', indent * 2).Append('}');
                    o += size;
                    break;
                }
                case 0x94:
                {
                    int size = r.U16();
                    sb.Append(" {\n");
                    Emit(b, o, o + size, indent + 1, labels, pool, sb);
                    sb.Append(' ', indent * 2).Append('}');
                    o += size;
                    break;
                }
                default:
                    if (len > 0) sb.Append(" 0x").Append(Convert.ToHexString(b, argStart, len));
                    break;
            }
            sb.Append('\n');
            if (op == 0) break;
        }
    }

    private static List<string> PushValues(SwfReader r, List<string> pool)
    {
        var vals = new List<string>();
        while (!r.AtEnd)
        {
            int t = r.U8();
            switch (t)
            {
                case 0: vals.Add(Quote(r.CString())); break;
                case 1: vals.Add(r.F32().ToString("R", CultureInfo.InvariantCulture) + "f"); break;
                case 2: vals.Add("null"); break;
                case 3: vals.Add("undefined"); break;
                case 4: vals.Add($"r{r.U8()}"); break;
                case 5: vals.Add(r.U8() != 0 ? "true" : "false"); break;
                case 6:
                {
                    byte[] d = r.Bytes(8);
                    double v = BitConverter.ToDouble([.. d[4..8], .. d[0..4]]);
                    string s = v.ToString("R", CultureInfo.InvariantCulture);
                    vals.Add(s.Contains('.') || s.Contains('E') || s.Contains("Infinity") || s.Contains("NaN") ? s : s + ".0");
                    break;
                }
                case 7: vals.Add(((int)r.U32()).ToString(CultureInfo.InvariantCulture)); break;
                case 8: { int i = r.U8(); vals.Add(i < pool.Count ? Quote(pool[i]) : $"c{i}"); break; }
                case 9: { int i = r.U16(); vals.Add(i < pool.Count ? Quote(pool[i]) : $"c{i}"); break; }
                default: vals.Add($"?{t}"); return vals;
            }
        }
        return vals;
    }

    public static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append($"\\x{(int)c:X2}");
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    // ---- Assembly ----------------------------------------------------------------------------------------

    public sealed class AssembleException(int line, string message) : Exception($"line {line}: {message}")
    {
        public int Line = line;
    }

    /// <summary>Assembles <see cref="Disassemble"/>'s text. A script without a final End gets one.</summary>
    public static byte[] Assemble(string text)
    {
        var a = new Assembler(text);
        return a.Run();
    }

    private sealed class Assembler(string text)
    {
        private readonly List<byte> _out = [];
        private readonly Dictionary<string, int> _labels = [];
        private readonly List<(int At, string Label, int Line)> _fixups = [];
        private readonly Stack<(int SizeAt, int Line)> _blocks = new();
        private List<string> _pool = [];
        private int _line;

        public byte[] Run()
        {
            var lines = text.Replace("\r", "").Split('\n');
            bool ended = false;
            for (_line = 1; _line <= lines.Length; _line++)
            {
                string s = StripComment(lines[_line - 1]).Trim();
                if (s.Length == 0) continue;
                ended = false;
                if (s == "}")
                {
                    if (_blocks.Count == 0) throw Error("'}' without a block");
                    var (at, _) = _blocks.Pop();
                    int size = _out.Count - (at + 2);
                    _out[at] = (byte)size;
                    _out[at + 1] = (byte)(size >> 8);
                    continue;
                }
                if (s.EndsWith(':') && !s.Contains(' '))
                {
                    _labels[s[..^1]] = _out.Count;
                    continue;
                }
                int sp = s.IndexOf(' ');
                string op = sp < 0 ? s : s[..sp];
                string args = sp < 0 ? "" : s[(sp + 1)..].Trim();
                EmitOp(op, args);
                if (op.Equals("End", StringComparison.OrdinalIgnoreCase) && _blocks.Count == 0) ended = true;
            }
            if (_blocks.Count > 0) throw new AssembleException(_blocks.Peek().Line, "block not closed");
            foreach (var (at, label, line) in _fixups)
            {
                if (!_labels.TryGetValue(label, out int target)) throw new AssembleException(line, $"unknown label {label}");
                int rel = target - (at + 2);
                if (rel is < short.MinValue or > short.MaxValue) throw new AssembleException(line, "branch too far");
                _out[at] = (byte)rel;
                _out[at + 1] = (byte)(rel >> 8);
            }
            if (!ended) _out.Add(0);
            return [.. _out];
        }

        private AssembleException Error(string m) => new(_line, m);

        private static string StripComment(string s)
        {
            bool inString = false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && inString) { i++; continue; }
                if (s[i] == '"') inString = !inString;
                else if (!inString && s[i] == ';') return s[..i];
                else if (!inString && s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/') return s[..i];
            }
            return s;
        }

        private void EmitOp(string op, string args)
        {
            int code;
            if (Codes.TryGetValue(op, out int c)) code = c;
            else if (op.StartsWith("Op", StringComparison.OrdinalIgnoreCase) && int.TryParse(op[2..], NumberStyles.HexNumber, null, out int raw)) code = raw;
            else throw Error($"unknown action {op}");

            if (code < 0x80)
            {
                if (args.Length > 0) throw Error($"{op} takes no arguments");
                _out.Add((byte)code);
                return;
            }

            var w = new SwfWriter();
            var tok = new Tokens(args, this);
            bool block = false;
            switch (code)
            {
                case 0x88:
                {
                    var list = new List<string>();
                    while (!tok.Done) { list.Add(tok.String()); tok.Comma(); }
                    w.U16(list.Count);
                    foreach (var s in list) w.CString(s);
                    _pool = list;
                    break;
                }
                case 0x96:
                    while (!tok.Done) { PushValue(w, tok); tok.Comma(); }
                    break;
                case 0x99 or 0x9D:
                    _out.Add((byte)code); _out.Add(2); _out.Add(0);
                    _fixups.Add((_out.Count, tok.Word(), _line));
                    _out.Add(0); _out.Add(0);
                    return;
                case 0x87 or 0x8D or 0x9A: w.U8(tok.Int()); break;
                case 0x81: w.U16(tok.Int()); break;
                case 0x8A: w.U16(tok.Int()); tok.Comma(); w.U8(tok.Int()); break;
                case 0x8B or 0x8C: w.CString(tok.String()); break;
                case 0x83: w.CString(tok.String()); tok.Comma(); w.CString(tok.String()); break;
                case 0x9F:
                {
                    int f = tok.Int();
                    w.U8(f);
                    if ((f & 2) != 0) { tok.Comma(); w.U16(tok.Int()); }
                    break;
                }
                case 0x9B:
                {
                    w.CString(tok.String());
                    var ps = new List<string>();
                    tok.Expect('(');
                    while (!tok.TryTake(')')) { ps.Add(tok.String()); tok.Comma(); }
                    w.U16(ps.Count);
                    foreach (var p in ps) w.CString(p);
                    tok.Expect('{');
                    block = true;
                    break;
                }
                case 0x8E:
                {
                    w.CString(tok.String());
                    int regs = 0, flags = 0;
                    while (tok.TryKey(out string key, out int value))
                    {
                        if (key == "regs") regs = value;
                        else if (key == "flags") flags = value;
                        else throw Error($"unknown key {key}");
                    }
                    var ps = new List<(int, string)>();
                    tok.Expect('(');
                    while (!tok.TryTake(')'))
                    {
                        string reg = tok.Word();
                        if (!reg.StartsWith('r') || !int.TryParse(reg[1..], out int ri)) throw Error("parameter needs a register, as r1 \"name\"");
                        ps.Add((ri, tok.String()));
                        tok.Comma();
                    }
                    w.U16(ps.Count);
                    w.U8(regs);
                    w.U8(flags >> 8);
                    w.U8(flags);
                    foreach (var (ri, name) in ps) { w.U8(ri); w.CString(name); }
                    tok.Expect('{');
                    block = true;
                    break;
                }
                case 0x94:
                    tok.Expect('{');
                    block = true;
                    break;
                default:
                {
                    string hex = tok.Word();
                    if (!hex.StartsWith("0x")) throw Error($"{op}: raw arguments are written 0x<hex>");
                    w.Bytes(Convert.FromHexString(hex[2..]));
                    break;
                }
            }
            if (!tok.Done) throw Error($"unexpected '{tok.Rest}'");
            byte[] body = w.ToArray();
            _out.Add((byte)code);
            int lenAt = _out.Count;
            _out.Add(0); _out.Add(0);
            _out.AddRange(body);
            int len = body.Length + (block ? 2 : 0);
            _out[lenAt] = (byte)len;
            _out[lenAt + 1] = (byte)(len >> 8);
            if (block)
            {
                _blocks.Push((_out.Count, _line));
                _out.Add(0); _out.Add(0);
            }
        }

        private void PushValue(SwfWriter w, Tokens tok)
        {
            if (tok.PeekQuote)
            {
                string s = tok.String();
                int i = _pool.IndexOf(s);
                if (i < 0) { w.U8(0); w.CString(s); }
                else if (i < 256) { w.U8(8); w.U8(i); }
                else { w.U8(9); w.U16(i); }
                return;
            }
            string word = tok.Word();
            switch (word)
            {
                case "null": w.U8(2); return;
                case "undefined": w.U8(3); return;
                case "true": w.U8(5); w.U8(1); return;
                case "false": w.U8(5); w.U8(0); return;
            }
            if (word.Length > 1 && word[0] == 'r' && int.TryParse(word[1..], out int reg)) { w.U8(4); w.U8(reg); return; }
            if (word.Length > 1 && word[0] == 'c' && int.TryParse(word[1..], out int ci))
            {
                if (ci < 256) { w.U8(8); w.U8(ci); } else { w.U8(9); w.U16(ci); }
                return;
            }
            if (word.EndsWith('f') && float.TryParse(word[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) { w.U8(1); w.F32(f); return; }
            if (int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv)) { w.U8(7); w.U32((uint)iv); return; }
            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
            {
                byte[] b = BitConverter.GetBytes(d);
                w.U8(6);
                w.Bytes([.. b[4..8], .. b[0..4]]);
                return;
            }
            throw Error($"can't push '{word}'");
        }

        private sealed class Tokens(string s, Assembler a)
        {
            private int _p;
            private void Skip() { while (_p < s.Length && char.IsWhiteSpace(s[_p])) _p++; }
            public bool Done { get { Skip(); return _p >= s.Length; } }
            public string Rest => s[_p..];
            public bool PeekQuote { get { Skip(); return _p < s.Length && s[_p] == '"'; } }

            public void Comma() { Skip(); if (_p < s.Length && s[_p] == ',') _p++; }
            public bool TryTake(char c) { Skip(); if (_p < s.Length && s[_p] == c) { _p++; return true; } return false; }
            public void Expect(char c) { if (!TryTake(c)) throw a.Error($"expected '{c}'"); }

            public string Word()
            {
                Skip();
                int start = _p;
                while (_p < s.Length && !char.IsWhiteSpace(s[_p]) && s[_p] is not (',' or '(' or ')' or '{' or '}' or '"')) _p++;
                if (_p == start) throw a.Error("expected a value");
                return s[start.._p];
            }

            public int Int()
            {
                string w = Word();
                if (w.StartsWith("0x") && int.TryParse(w[2..], NumberStyles.HexNumber, null, out int h)) return h;
                return int.TryParse(w, out int v) ? v : throw a.Error($"expected a number, got {w}");
            }

            public bool TryKey(out string key, out int value)
            {
                Skip();
                int eq = s.IndexOf('=', _p);
                int paren = s.IndexOf('(', _p);
                key = "";
                value = 0;
                if (eq < 0 || (paren >= 0 && eq > paren)) return false;
                key = s[_p..eq].Trim();
                _p = eq + 1;
                value = Int();
                return true;
            }

            public string String()
            {
                Skip();
                if (_p >= s.Length || s[_p] != '"') throw a.Error("expected a string");
                _p++;
                var sb = new StringBuilder();
                while (_p < s.Length && s[_p] != '"')
                {
                    char c = s[_p++];
                    if (c != '\\') { sb.Append(c); continue; }
                    char e = s[_p++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'x': sb.Append((char)Convert.ToInt32(s.Substring(_p, 2), 16)); _p += 2; break;
                        default: sb.Append(e); break;
                    }
                }
                if (_p >= s.Length) throw a.Error("unterminated string");
                _p++;
                return sb.ToString();
            }
        }
    }
}

using System.Numerics;
using System.Text;

namespace ReLunacy.Engine.Ui;

/// <summary>Reads SWF's little-endian fields and its MSB-first bit fields (RECT, MATRIX, CXFORM, shape records).</summary>
public sealed class SwfReader(byte[] data, int position = 0, int end = -1)
{
    public readonly byte[] Data = data;
    public int Position = position;
    public readonly int End = end < 0 ? data.Length : end;
    private int _bitPos = 8;
    private byte _bitByte;

    public bool AtEnd => Position >= End;
    public void Align() => _bitPos = 8;

    public byte U8() { Align(); return Data[Position++]; }
    public ushort U16() { Align(); var v = (ushort)(Data[Position] | Data[Position + 1] << 8); Position += 2; return v; }
    public short S16() => (short)U16();
    public uint U32() { Align(); var v = BitConverter.ToUInt32(Data, Position); Position += 4; return v; }
    public float F32() { Align(); var v = BitConverter.ToSingle(Data, Position); Position += 4; return v; }
    public byte[] Bytes(int count) { Align(); var b = Data.AsSpan(Position, count).ToArray(); Position += count; return b; }
    public byte[] Rest() => Bytes(End - Position);

    public string CString()
    {
        Align();
        int start = Position;
        while (Data[Position] != 0) Position++;
        string s = Encoding.UTF8.GetString(Data, start, Position - start);
        Position++;
        return s;
    }

    public uint UB(int bits)
    {
        uint v = 0;
        for (int i = 0; i < bits; i++)
        {
            if (_bitPos == 8) { _bitByte = Data[Position++]; _bitPos = 0; }
            v = v << 1 | (uint)(_bitByte >> (7 - _bitPos) & 1);
            _bitPos++;
        }
        return v;
    }

    public int SB(int bits)
    {
        if (bits == 0) return 0;
        uint v = UB(bits);
        int shift = 32 - bits;
        return (int)(v << shift) >> shift;
    }

    public SwfRect Rect()
    {
        Align();
        int n = (int)UB(5);
        var r = new SwfRect(SB(n), SB(n), SB(n), SB(n));
        Align();
        return r;
    }

    public SwfMatrix Matrix()
    {
        Align();
        var m = SwfMatrix.Identity;
        if (UB(1) == 1) { int n = (int)UB(5); m.ScaleX = SB(n) / 65536f; m.ScaleY = SB(n) / 65536f; }
        if (UB(1) == 1) { int n = (int)UB(5); m.Skew0 = SB(n) / 65536f; m.Skew1 = SB(n) / 65536f; }
        int t = (int)UB(5);
        m.TranslateX = SB(t);
        m.TranslateY = SB(t);
        Align();
        return m;
    }

    public SwfColorTransform ColorTransform(bool alpha)
    {
        Align();
        var c = SwfColorTransform.Identity;
        bool add = UB(1) == 1, mult = UB(1) == 1;
        int n = (int)UB(4);
        if (mult) { c.MulR = SB(n); c.MulG = SB(n); c.MulB = SB(n); if (alpha) c.MulA = SB(n); }
        if (add) { c.AddR = SB(n); c.AddG = SB(n); c.AddB = SB(n); if (alpha) c.AddA = SB(n); }
        Align();
        return c;
    }

    public SwfColor Rgb() => new(U8(), U8(), U8(), 255);
    public SwfColor Rgba() => new(U8(), U8(), U8(), U8());
}

/// <summary>Writes what <see cref="SwfReader"/> reads; bit fields use the fewest bits that hold their values.</summary>
public sealed class SwfWriter
{
    private readonly MemoryStream _s = new();
    private int _bitPos;
    private byte _bitByte;

    public int Length { get { Align(); return (int)_s.Length; } }
    public byte[] ToArray() { Align(); return _s.ToArray(); }

    public void Align()
    {
        if (_bitPos == 0) return;
        _s.WriteByte(_bitByte);
        _bitByte = 0;
        _bitPos = 0;
    }

    public void U8(int v) { Align(); _s.WriteByte((byte)v); }
    public void U16(int v) { Align(); _s.WriteByte((byte)v); _s.WriteByte((byte)(v >> 8)); }
    public void U32(uint v) { Align(); Span<byte> b = stackalloc byte[4]; BitConverter.TryWriteBytes(b, v); _s.Write(b); }
    public void F32(float v) { Align(); Span<byte> b = stackalloc byte[4]; BitConverter.TryWriteBytes(b, v); _s.Write(b); }
    public void Bytes(ReadOnlySpan<byte> b) { Align(); _s.Write(b); }
    public void CString(string s) { Align(); _s.Write(Encoding.UTF8.GetBytes(s)); _s.WriteByte(0); }

    public void UB(int bits, uint v)
    {
        for (int i = bits - 1; i >= 0; i--)
        {
            _bitByte |= (byte)((v >> i & 1) << (7 - _bitPos));
            if (++_bitPos == 8) { _s.WriteByte(_bitByte); _bitByte = 0; _bitPos = 0; }
        }
    }

    public void SB(int bits, int v) => UB(bits, (uint)v & (bits == 32 ? 0xFFFFFFFF : (1u << bits) - 1));

    public static int SignedBits(params int[] values)
    {
        int bits = 0;
        foreach (int v in values)
        {
            int n = v == 0 ? 0 : 33 - (v < 0 ? BitOperations.LeadingZeroCount((uint)~v) : BitOperations.LeadingZeroCount((uint)v));
            bits = Math.Max(bits, n);
        }
        return bits;
    }

    public void Rect(SwfRect r)
    {
        Align();
        int n = Math.Max(1, SignedBits(r.XMin, r.XMax, r.YMin, r.YMax));
        UB(5, (uint)n);
        SB(n, r.XMin); SB(n, r.XMax); SB(n, r.YMin); SB(n, r.YMax);
        Align();
    }

    public void Matrix(SwfMatrix m)
    {
        Align();
        int Fx(float f) => (int)MathF.Round(f * 65536f);
        bool scale = m.ScaleX != 1f || m.ScaleY != 1f;
        UB(1, scale ? 1u : 0u);
        if (scale) { int sx = Fx(m.ScaleX), sy = Fx(m.ScaleY), n = Math.Max(1, SignedBits(sx, sy)); UB(5, (uint)n); SB(n, sx); SB(n, sy); }
        bool rot = m.Skew0 != 0f || m.Skew1 != 0f;
        UB(1, rot ? 1u : 0u);
        if (rot) { int r0 = Fx(m.Skew0), r1 = Fx(m.Skew1), n = Math.Max(1, SignedBits(r0, r1)); UB(5, (uint)n); SB(n, r0); SB(n, r1); }
        int t = SignedBits(m.TranslateX, m.TranslateY);
        UB(5, (uint)t);
        SB(t, m.TranslateX); SB(t, m.TranslateY);
        Align();
    }

    public void ColorTransform(SwfColorTransform c, bool alpha)
    {
        Align();
        bool mult = c.MulR != 256 || c.MulG != 256 || c.MulB != 256 || (alpha && c.MulA != 256);
        bool add = c.AddR != 0 || c.AddG != 0 || c.AddB != 0 || (alpha && c.AddA != 0);
        UB(1, add ? 1u : 0u);
        UB(1, mult ? 1u : 0u);
        var values = new List<int>();
        if (mult) values.AddRange(alpha ? [c.MulR, c.MulG, c.MulB, c.MulA] : [c.MulR, c.MulG, c.MulB]);
        if (add) values.AddRange(alpha ? [c.AddR, c.AddG, c.AddB, c.AddA] : [c.AddR, c.AddG, c.AddB]);
        int n = Math.Max(1, SignedBits([.. values]));
        UB(4, (uint)n);
        foreach (int v in values) SB(n, v);
        Align();
    }

    public void Rgb(SwfColor c) { U8(c.R); U8(c.G); U8(c.B); }
    public void Rgba(SwfColor c) { U8(c.R); U8(c.G); U8(c.B); U8(c.A); }
}

/// <summary>Twips (1/20 pixel).</summary>
public record struct SwfRect(int XMin, int XMax, int YMin, int YMax)
{
    public readonly int Width => XMax - XMin;
    public readonly int Height => YMax - YMin;
}

public record struct SwfColor(byte R, byte G, byte B, byte A)
{
    public readonly Vector4 ToVector() => new(R / 255f, G / 255f, B / 255f, A / 255f);
    public static SwfColor FromVector(Vector4 v) =>
        new((byte)Math.Clamp(v.X * 255f + 0.5f, 0, 255), (byte)Math.Clamp(v.Y * 255f + 0.5f, 0, 255),
            (byte)Math.Clamp(v.Z * 255f + 0.5f, 0, 255), (byte)Math.Clamp(v.W * 255f + 0.5f, 0, 255));
}

/// <summary>x' = ScaleX·x + Skew1·y + TranslateX; y' = Skew0·x + ScaleY·y + TranslateY (translation in twips).</summary>
public record struct SwfMatrix(float ScaleX, float ScaleY, float Skew0, float Skew1, int TranslateX, int TranslateY)
{
    public static SwfMatrix Identity => new(1, 1, 0, 0, 0, 0);

    public readonly Matrix3x2 ToMatrix3x2() => new(ScaleX, Skew0, Skew1, ScaleY, TranslateX, TranslateY);

    public static SwfMatrix FromMatrix3x2(Matrix3x2 m) =>
        new(m.M11, m.M22, m.M12, m.M21, (int)MathF.Round(m.M31), (int)MathF.Round(m.M32));
}

/// <summary>Multipliers are 8.8 fixed (256 = 1); additions are -255..255.</summary>
public record struct SwfColorTransform(int MulR, int MulG, int MulB, int MulA, int AddR, int AddG, int AddB, int AddA)
{
    public static SwfColorTransform Identity => new(256, 256, 256, 256, 0, 0, 0, 0);

    public readonly Vector4 Apply(Vector4 c) => new(
        Math.Clamp(c.X * MulR / 256f + AddR / 255f, 0, 1), Math.Clamp(c.Y * MulG / 256f + AddG / 255f, 0, 1),
        Math.Clamp(c.Z * MulB / 256f + AddB / 255f, 0, 1), Math.Clamp(c.W * MulA / 256f + AddA / 255f, 0, 1));

    public static SwfColorTransform Combine(SwfColorTransform parent, SwfColorTransform child) => new(
        child.MulR * parent.MulR / 256, child.MulG * parent.MulG / 256, child.MulB * parent.MulB / 256, child.MulA * parent.MulA / 256,
        child.AddR * parent.MulR / 256 + parent.AddR, child.AddG * parent.MulG / 256 + parent.AddG,
        child.AddB * parent.MulB / 256 + parent.AddB, child.AddA * parent.MulA / 256 + parent.AddA);
}

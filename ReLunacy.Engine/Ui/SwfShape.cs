using System.Numerics;

namespace ReLunacy.Engine.Ui;

public enum SwfFillKind { Solid, LinearGradient, RadialGradient, FocalGradient, Bitmap }

public sealed class SwfFillStyle
{
    public SwfFillKind Kind;
    public SwfColor Color;
    public SwfMatrix Matrix = SwfMatrix.Identity;
    public List<(byte Ratio, SwfColor Color)> Stops = [];
    public int BitmapId;
    /// <summary>Repeating (0x40/0x42) or clipped bitmap fill.</summary>
    public bool Repeat;
    public float Focal;
}

public enum SwfLineCap { Round, None, Square }
public enum SwfLineJoin { Round, Bevel, Miter }

public sealed class SwfLineStyle
{
    public int Width;
    public SwfColor Color;
    public SwfLineCap StartCap, EndCap;
    public SwfLineJoin Join;
    /// <summary>How far a mitred corner reaches, in half widths, before it is cut flat.</summary>
    public float MiterLimit = 3;

    /// <summary>DefineShape4's two flag bytes, and the miter limit that follows for mitred corners.</summary>
    internal bool ReadEnds(SwfReader r)
    {
        byte a = r.U8(), b = r.U8();
        StartCap = (SwfLineCap)Math.Min(a >> 6, 2);
        EndCap = (SwfLineCap)Math.Min(b & 3, 2);
        Join = (SwfLineJoin)Math.Min(a >> 4 & 3, 2);
        if (Join == SwfLineJoin.Miter) MiterLimit = r.U16() / 256f;
        return (a & 0x08) != 0;
    }
}

/// <summary>A shape flattened for drawing: per fill style, the edges bounding it (curves cut into lines, in twips),
/// filled even-odd; per line style, the polylines stroked with it.</summary>
public sealed class SwfShape
{
    public int Id;
    public SwfRect Bounds;
    public List<(SwfFillStyle Style, List<Vector2> Edges)> Fills = [];
    public List<(SwfLineStyle Style, List<Vector2[]> Lines)> Strokes = [];

    public static SwfShape Parse(SwfTag tag)
    {
        var r = new SwfReader(tag.Body);
        int version = tag.Kind switch { SwfTagCode.DefineShape => 1, SwfTagCode.DefineShape2 => 2, SwfTagCode.DefineShape3 => 3, _ => 4 };
        var shape = new SwfShape { Id = r.U16(), Bounds = r.Rect() };
        if (version == 4) { r.Rect(); r.U8(); }
        var fills = ReadFillStyles(r, version);
        var lines = ReadLineStyles(r, version);
        ReadRecords(r, shape, version, fills, lines, morph: false);
        return shape;
    }

    /// <summary>A morph shape at its start (ratio 0), which is how it sits until a tween drives it.</summary>
    public static SwfShape ParseMorph(SwfTag tag)
    {
        var r = new SwfReader(tag.Body);
        bool two = tag.Kind == SwfTagCode.DefineMorphShape2;
        var shape = new SwfShape { Id = r.U16(), Bounds = r.Rect() };
        r.Rect();
        if (two) { r.Rect(); r.Rect(); r.U8(); }
        r.U32();
        int fillCount = r.U8();
        if (fillCount == 0xFF) fillCount = r.U16();
        var fills = new List<SwfFillStyle>();
        for (int i = 0; i < fillCount; i++) fills.Add(ReadFill(r, 3, morph: true));
        int lineCount = r.U8();
        if (lineCount == 0xFF) lineCount = r.U16();
        var lines = new List<SwfLineStyle>();
        for (int i = 0; i < lineCount; i++)
        {
            int w = r.U16();
            r.U16();
            if (!two) { var c = r.Rgba(); r.Rgba(); lines.Add(new SwfLineStyle { Width = w, Color = c }); continue; }
            var line = new SwfLineStyle { Width = w };
            if (line.ReadEnds(r)) { var f = ReadFill(r, 3, morph: true); line.Color = f.Kind == SwfFillKind.Solid ? f.Color : f.Stops.FirstOrDefault().Color; }
            else { line.Color = r.Rgba(); r.Rgba(); }
            lines.Add(line);
        }
        ReadRecords(r, shape, 3, fills, lines, morph: true);
        return shape;
    }

    /// <summary>A font's glyph: shape records alone, their single fill the text's colour.</summary>
    internal static SwfShape ParseGlyph(SwfReader r)
    {
        var shape = new SwfShape();
        ReadRecords(r, shape, 1, [new SwfFillStyle()], [], morph: true, curveSteps: 5);
        return shape;
    }

    private static List<SwfFillStyle> ReadFillStyles(SwfReader r, int version)
    {
        int count = r.U8();
        if (count == 0xFF && version >= 2) count = r.U16();
        var list = new List<SwfFillStyle>(count);
        for (int i = 0; i < count; i++) list.Add(ReadFill(r, version, morph: false));
        return list;
    }

    private static SwfFillStyle ReadFill(SwfReader r, int version, bool morph)
    {
        var f = new SwfFillStyle();
        int type = r.U8();
        SwfColor Col() => version >= 3 ? r.Rgba() : r.Rgb();
        switch (type)
        {
            case 0x00:
                f.Kind = SwfFillKind.Solid;
                f.Color = Col();
                if (morph) r.Rgba();
                break;
            case 0x10 or 0x12 or 0x13:
                f.Kind = type == 0x10 ? SwfFillKind.LinearGradient : type == 0x12 ? SwfFillKind.RadialGradient : SwfFillKind.FocalGradient;
                f.Matrix = r.Matrix();
                if (morph) r.Matrix();
                int n = morph ? r.U8() : r.U8() & 0x0F;
                for (int i = 0; i < n; i++)
                {
                    byte ratio = r.U8();
                    var c = Col();
                    if (morph) { r.U8(); r.Rgba(); }
                    f.Stops.Add((ratio, c));
                }
                if (type == 0x13) f.Focal = r.S16() / 256f;
                break;
            case >= 0x40 and <= 0x43:
                f.Kind = SwfFillKind.Bitmap;
                f.BitmapId = r.U16();
                f.Matrix = r.Matrix();
                if (morph) r.Matrix();
                f.Repeat = (type & 1) == 0;
                break;
            default:
                throw new InvalidDataException($"Unknown fill style type {type:X2}.");
        }
        return f;
    }

    private static List<SwfLineStyle> ReadLineStyles(SwfReader r, int version)
    {
        int count = r.U8();
        if (count == 0xFF) count = r.U16();
        var list = new List<SwfLineStyle>(count);
        for (int i = 0; i < count; i++)
        {
            int w = r.U16();
            if (version < 4) { list.Add(new SwfLineStyle { Width = w, Color = version >= 3 ? r.Rgba() : r.Rgb() }); continue; }
            var line = new SwfLineStyle { Width = w };
            if (line.ReadEnds(r)) { var f = ReadFill(r, 4, morph: false); line.Color = f.Kind == SwfFillKind.Solid ? f.Color : f.Stops.FirstOrDefault().Color; }
            else line.Color = r.Rgba();
            list.Add(line);
        }
        return list;
    }

    private static void ReadRecords(SwfReader r, SwfShape shape, int version, List<SwfFillStyle> fills, List<SwfLineStyle> lines, bool morph, int curveSteps = 24)
    {
        int fillBits = (int)r.UB(4), lineBits = (int)r.UB(4);
        var fillEdges = new Dictionary<SwfFillStyle, List<Vector2>>();
        var strokeLines = new Dictionary<SwfLineStyle, List<Vector2[]>>();
        SwfFillStyle? f0 = null, f1 = null;
        SwfLineStyle? line = null;
        var current = new List<Vector2>();
        int x = 0, y = 0;

        void FlushLine()
        {
            if (line != null && current.Count > 1)
            {
                if (!strokeLines.TryGetValue(line, out var l)) strokeLines[line] = l = [];
                l.Add([.. current]);
            }
            current = [new Vector2(x, y)];
        }

        void Edge(Vector2 a, Vector2 b)
        {
            if (f0 != f1)
            {
                if (f0 != null) Add(f0, a, b);
                if (f1 != null) Add(f1, a, b);
            }
            if (line != null) current.Add(b);
        }

        void Add(SwfFillStyle s, Vector2 a, Vector2 b)
        {
            if (!fillEdges.TryGetValue(s, out var e)) fillEdges[s] = e = [];
            e.Add(a);
            e.Add(b);
        }

        current.Add(Vector2.Zero);
        while (true)
        {
            if (r.UB(1) == 0)
            {
                uint flags = r.UB(5);
                if (flags == 0) break;
                FlushLine();
                if ((flags & 0x01) != 0) { int n = (int)r.UB(5); x = r.SB(n); y = r.SB(n); current = [new Vector2(x, y)]; }
                if ((flags & 0x02) != 0) { int i = (int)r.UB(fillBits); f0 = i > 0 && i <= fills.Count ? fills[i - 1] : null; }
                if ((flags & 0x04) != 0) { int i = (int)r.UB(fillBits); f1 = i > 0 && i <= fills.Count ? fills[i - 1] : null; }
                if ((flags & 0x08) != 0) { int i = (int)r.UB(lineBits); line = i > 0 && i <= lines.Count ? lines[i - 1] : null; current = [new Vector2(x, y)]; }
                if ((flags & 0x10) != 0 && !morph)
                {
                    fills = ReadFillStyles(r, version);
                    lines = ReadLineStyles(r, version);
                    fillBits = (int)r.UB(4);
                    lineBits = (int)r.UB(4);
                    f0 = f1 = null;
                    line = null;
                }
                continue;
            }
            bool straight = r.UB(1) == 1;
            int bits = (int)r.UB(4) + 2;
            var from = new Vector2(x, y);
            if (straight)
            {
                if (r.UB(1) == 1) { x += r.SB(bits); y += r.SB(bits); }
                else if (r.UB(1) == 1) y += r.SB(bits);
                else x += r.SB(bits);
                Edge(from, new Vector2(x, y));
            }
            else
            {
                int cx = x + r.SB(bits), cy = y + r.SB(bits);
                x = cx + r.SB(bits);
                y = cy + r.SB(bits);
                var c = new Vector2(cx, cy);
                var to = new Vector2(x, y);
                // Enough segments to stay within about a pixel.
                float len = Vector2.Distance(from, c) + Vector2.Distance(c, to);
                int steps = Math.Clamp((int)(len / 60f), 2, curveSteps);
                var prev = from;
                for (int i = 1; i <= steps; i++)
                {
                    float t = i / (float)steps, u = 1 - t;
                    var p = u * u * from + 2 * u * t * c + t * t * to;
                    Edge(prev, p);
                    prev = p;
                }
            }
        }
        FlushLine();
        foreach (var (s, e) in fillEdges) shape.Fills.Add((s, e));
        foreach (var (s, l) in strokeLines) shape.Strokes.Add((s, l));
    }
}

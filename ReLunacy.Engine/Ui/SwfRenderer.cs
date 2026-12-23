using System.Numerics;

namespace ReLunacy.Engine.Ui;

/// <summary>RGBA8 pixels of a bitmap a movie uses.</summary>
public sealed record SwfBitmap(int Width, int Height, byte[] Rgba);

/// <summary>A drawn object's place on screen, for picking: its corners, in order around the box.</summary>
public sealed record SwfHit(object Object, Vector2[] Corners)
{
    public Vector2 Min => Corners.Aggregate(Vector2.Min);
    public Vector2 Max => Corners.Aggregate(Vector2.Max);

    public bool Contains(Vector2 p)
    {
        bool negative = false, positive = false;
        for (int i = 0; i < 4; i++)
        {
            var a = Corners[i];
            var e = Corners[(i + 1) % 4] - a;
            float side = e.X * (p.Y - a.Y) - e.Y * (p.X - a.X);
            if (side < 0) negative = true; else if (side > 0) positive = true;
        }
        return !(negative && positive);
    }

    public static SwfHit Of(object o, SwfRect b, Matrix3x2 m) => new(o,
    [
        Vector2.Transform(new Vector2(b.XMin, b.YMin), m), Vector2.Transform(new Vector2(b.XMax, b.YMin), m),
        Vector2.Transform(new Vector2(b.XMax, b.YMax), m), Vector2.Transform(new Vector2(b.XMin, b.YMax), m),
    ]);
}

/// <summary>
/// A list of filled polygons to draw, in order: shapes, glyphs and pictures, with masks. The editor draws it on the graphics
/// card (<see cref="SwfGpuRenderer"/>); <see cref="Render"/> does in software, for tools without one.
/// </summary>
public sealed class SwfScene
{
    internal enum Op { Fill, MaskBegin, MaskEnd, MaskPop }

    /// <summary>What a fill is painted with: one colour, a picture or a gradient.</summary>
    internal sealed class Paint
    {
        public Vector4 Solid;
        public SwfBitmap? Bitmap;
        public SwfFillStyle? Gradient;
        public bool Repeat;
        /// <summary>From output pixels to the picture's pixels, or to the gradient's square.</summary>
        public Matrix3x2 Inverse;
        public SwfColorTransform Colour = SwfColorTransform.Identity;

        private Func<float, float, Vector4>? _at;
        public Func<float, float, Vector4>? At => _at ??= Bitmap != null ? Sampler(this) : Gradient != null ? Ramp(this) : null;
        public bool Plain => Bitmap == null && Gradient == null;
    }

    /// <summary>What a fill's points are: edges filled even-odd, the edges of one four-cornered box, or triangles that are
    /// painted once where they cover each other (a line's pieces).</summary>
    internal enum Form { Edges, Quad, Triangles }

    internal readonly record struct Command(Op Op, Vector2[] Edges, float MinX, float MinY, float MaxX, float MaxY, Paint? Paint, Form Form = Form.Edges);

    private readonly List<Command> _commands = [];
    internal IReadOnlyList<Command> Commands => _commands;

    public void Clear() { _commands.Clear(); _grid = null; }

    /// <summary>A stretched clip's scaling grid: shapes in it keep their borders' size and the middle takes the rest.</summary>
    internal sealed class Grid
    {
        private readonly Matrix3x2 _world, _inverse;
        private readonly float[] _fromX, _toX, _fromY, _toY;

        private Grid(SwfRect grid, SwfRect bounds, float width, float height, Matrix3x2 world, Matrix3x2 inverse)
        {
            (_world, _inverse) = (world, inverse);
            (_fromX, _toX) = Axis(bounds.XMin, grid.XMin, grid.XMax, bounds.XMax, width);
            (_fromY, _toY) = Axis(bounds.YMin, grid.YMin, grid.YMax, bounds.YMax, height);
        }

        /// <param name="own">The clip's own placement: only its scale is made up for, not its parents'.</param>
        /// <param name="world">From the clip to the output.</param>
        public static Grid? Of(SwfRect grid, SwfRect bounds, Matrix3x2 own, Matrix3x2 world)
        {
            float width = bounds.Width * new Vector2(own.M11, own.M12).Length(), height = bounds.Height * new Vector2(own.M21, own.M22).Length();
            return width > 0 && height > 0 && Matrix3x2.Invert(world, out var inverse) ? new Grid(grid, bounds, width, height, world, inverse) : null;
        }

        // As the game does (0x8ABE60), down to the 0.05 that leaves some middle when the borders alone are too large.
        private static (float[] From, float[] To) Axis(float start, float a, float b, float end, float size)
        {
            float first = (a - start) / size, last = (end - b) / size;
            if (first + last > 1) { float sum = first + last + 0.05f; first /= sum; last /= sum; }
            return ([start, a, b, end], [start, start + first * (end - start), end - last * (end - start), end]);
        }

        private static (float Scale, float Offset) Cell(float[] from, float[] to, float at)
        {
            int i = at < from[1] ? 0 : at > from[2] ? 2 : 1;
            float length = from[i + 1] - from[i], scale = length > 0 ? (to[i + 1] - to[i]) / length : 1;
            return (scale, to[i] - from[i] * scale);
        }

        /// <summary>What the cell a point falls in does to the output.</summary>
        public Matrix3x2 At(Vector2 output)
        {
            var p = Vector2.Transform(output, _inverse);
            var (sx, ox) = Cell(_fromX, _toX, p.X);
            var (sy, oy) = Cell(_fromY, _toY, p.Y);
            return _inverse * new Matrix3x2(sx, 0, 0, sy, ox, oy) * _world;
        }

        public Vector2 Move(Vector2 output)
        {
            var p = Vector2.Transform(output, _inverse);
            var (sx, ox) = Cell(_fromX, _toX, p.X);
            var (sy, oy) = Cell(_fromY, _toY, p.Y);
            return Vector2.Transform(new Vector2(p.X * sx + ox, p.Y * sy + oy), _world);
        }
    }

    private Grid? _grid;

    /// <summary>Shapes added next follow a clip's grid, the innermost clip that has one; returns what to put back after it.</summary>
    internal Grid? Use(Grid? grid) { var last = _grid; _grid = grid; return last; }

    /// <summary>What is added next up to <see cref="EndMask"/> is a mask for what follows it, until <see cref="PopMask"/>.</summary>
    public void BeginMask() => _commands.Add(new Command(Op.MaskBegin, [], 0, 0, 0, 0, null));
    public void EndMask() => _commands.Add(new Command(Op.MaskEnd, [], 0, 0, 0, 0, null));
    public void PopMask() => _commands.Add(new Command(Op.MaskPop, [], 0, 0, 0, 0, null));

    private void Fill(Vector2[] edges, Paint paint, Form form = Form.Edges)
    {
        if (edges.Length < 3 || paint.Plain && paint.Solid.W <= 0) return;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var p in edges) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
        if (float.IsNaN(min.X + min.Y + max.X + max.Y)) return;
        _commands.Add(new Command(Op.Fill, edges, min.X, min.Y, max.X, max.Y, paint, form));
    }

    public void Rectangle(SwfRect r, Matrix3x2 m, Vector4 colour) => Fill(Quad(r.XMin, r.YMin, r.XMax, r.YMax, m), new Paint { Solid = colour }, Form.Quad);

    private static Vector2[] Quad(float x0, float y0, float x1, float y1, Matrix3x2 m)
    {
        Vector2 a = Vector2.Transform(new(x0, y0), m), b = Vector2.Transform(new(x1, y0), m), c = Vector2.Transform(new(x1, y1), m), d = Vector2.Transform(new(x0, y1), m);
        return [a, b, b, c, c, d, d, a];
    }

    /// <summary>A bitmap at its own size (one pixel is 20 twips), or stretched over <paramref name="size"/> twips.</summary>
    public void Bitmap(SwfBitmap bmp, Matrix3x2 m, SwfColorTransform cx, Vector2? size = null)
    {
        var s = size ?? new Vector2(bmp.Width * 20, bmp.Height * 20);
        var pixels = Matrix3x2.CreateScale(s.X / bmp.Width, s.Y / bmp.Height) * m;
        if (Matrix3x2.Invert(pixels, out var inverse)) Fill(Quad(0, 0, s.X, s.Y, m), new Paint { Bitmap = bmp, Inverse = inverse, Colour = cx }, Form.Quad);
    }

    public void Shape(SwfShape shape, Matrix3x2 m, SwfColorTransform cx, Func<int, SwfBitmap?> bitmaps)
    {
        foreach (var (style, edges) in shape.Fills)
        {
            var pts = new Vector2[edges.Count];
            for (int i = 0; i < edges.Count; i++) pts[i] = Vector2.Transform(edges[i], m);
            var painted = m;
            if (_grid != null && pts.Length > 0)
            {
                // A gradient or picture takes the cell its fill sits in: the frames give each border and corner its own.
                if (style.Kind != SwfFillKind.Solid)
                {
                    Vector2 min = pts[0], max = pts[0];
                    foreach (var p in pts) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
                    painted = m * _grid.At((min + max) / 2);
                }
                for (int i = 0; i < pts.Length; i++) pts[i] = _grid.Move(pts[i]);
            }
            Fill(pts, PaintOf(style, painted, cx, bitmaps));
        }
        float scale = MathF.Sqrt(MathF.Abs(m.GetDeterminant()));
        foreach (var (style, lines) in shape.Strokes)
        {
            float half = MathF.Max(0.5f, style.Width * scale * 0.5f);
            var triangles = new List<Vector2>();
            foreach (var line in lines) Stroke(triangles, line, m, style, half);
            Fill([.. triangles], new Paint { Solid = cx.Apply(style.Color.ToVector()) }, Form.Triangles);
        }
    }

    private void Stroke(List<Vector2> to, Vector2[] line, Matrix3x2 m, SwfLineStyle style, float half)
    {
        var points = new List<Vector2>(line.Length);
        foreach (var p in line)
        {
            var at = Vector2.Transform(p, m);
            if (_grid != null) at = _grid.Move(at);
            if (points.Count == 0 || Vector2.DistanceSquared(points[^1], at) > 1e-6f) points.Add(at);
        }
        if (points.Count < 2) return;
        bool closed = points.Count > 3 && Vector2.DistanceSquared(points[0], points[^1]) < 1e-4f;
        // The angle a round end or corner is cut in, a quarter pixel off at most.
        float step = 2 * MathF.Acos(1 - MathF.Min(0.25f / half, 1));
        void Fan(Vector2 centre, Vector2 from, float angle)
        {
            int count = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(angle) / step));
            var last = from;
            for (int i = 1; i <= count; i++)
            {
                var next = Vector2.TransformNormal(from, Matrix3x2.CreateRotation(angle * i / count));
                to.Add(centre); to.Add(centre + last); to.Add(centre + next);
                last = next;
            }
        }
        void Corner(Vector2 at, Vector2 before, Vector2 after)
        {
            float turn = before.X * after.Y - before.Y * after.X, along = Vector2.Dot(before, after);
            if (MathF.Abs(turn) < 1e-4f && along > 0) return;
            // The outer side of the bend.
            float side = turn > 0 ? -half : half;
            Vector2 a = new Vector2(-before.Y, before.X) * side, b = new Vector2(-after.Y, after.X) * side;
            if (style.Join == SwfLineJoin.Round) { Fan(at, a, MathF.Atan2(turn, along)); return; }
            to.Add(at); to.Add(at + a); to.Add(at + b);
            float reach = MathF.Sqrt(MathF.Max(0, (1 + along) / 2));
            if (style.Join != SwfLineJoin.Miter || reach * MathF.Max(1, style.MiterLimit) < 1) return;
            var tip = Vector2.Normalize(a + b) * (half / reach);
            to.Add(at + a); to.Add(at + tip); to.Add(at + b);
        }
        void End(Vector2 at, Vector2 outward, SwfLineCap cap)
        {
            var n = new Vector2(-outward.Y, outward.X) * half;
            if (cap == SwfLineCap.Round) Fan(at, n, -MathF.PI);
            else if (cap == SwfLineCap.Square) Box(at, at + outward * half, n);
        }
        void Box(Vector2 a, Vector2 b, Vector2 n)
        {
            to.Add(a + n); to.Add(b + n); to.Add(b - n);
            to.Add(a + n); to.Add(b - n); to.Add(a - n);
        }
        Vector2 first = default, before = default;
        for (int i = 0; i + 1 < points.Count; i++)
        {
            var d = Vector2.Normalize(points[i + 1] - points[i]);
            Box(points[i], points[i + 1], new Vector2(-d.Y, d.X) * half);
            if (i == 0) first = d;
            else Corner(points[i], before, d);
            before = d;
        }
        if (closed) { Corner(points[0], before, first); return; }
        End(points[0], -first, style.StartCap);
        End(points[^1], before, style.EndCap);
    }

    public void Text(SwfTextLayout layout, Matrix3x2 m, SwfColorTransform cx, Vector4? colour = null)
    {
        foreach (var g in layout.Glyphs)
        {
            if (g.Image is { } image)
            {
                if (colour != null) continue;
                var at = Matrix3x2.CreateTranslation(g.Position.X, g.Position.Y - image.BaseLine / 64f * image.Height * 20 * 1.4f) * m;
                Bitmap(image.Bitmap, at, cx, new Vector2(image.Width, image.Height) * 20);
                continue;
            }
            if (g.Style.Font is not { } font || font.Glyph(g.Char) is not { } shape) continue;
            float scale = g.Style.Size * 20 / font.Em;
            var gm = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(g.Position) * m;
            foreach (var (_, edges) in shape.Fills)
            {
                var pts = new Vector2[edges.Count];
                for (int i = 0; i < edges.Count; i++) pts[i] = Vector2.Transform(edges[i], gm);
                Fill(pts, new Paint { Solid = cx.Apply(colour ?? g.Style.Color) });
            }
        }
    }

    private static Func<float, float, Vector4> Sampler(Paint paint)
    {
        var bmp = paint.Bitmap!;
        var (inverse, cx, repeat) = (paint.Inverse, paint.Colour, paint.Repeat);
        byte[] px = bmp.Rgba;
        int w = bmp.Width, h = bmp.Height;
        Vector4 Texel(int u, int v)
        {
            if (repeat) { u = (u % w + w) % w; v = (v % h + h) % h; }
            else { u = Math.Clamp(u, 0, w - 1); v = Math.Clamp(v, 0, h - 1); }
            int i = (v * w + u) * 4;
            return new Vector4(px[i], px[i + 1], px[i + 2], px[i + 3]);
        }
        bool plain = cx == SwfColorTransform.Identity;
        return (x, y) =>
        {
            var uv = Vector2.Transform(new Vector2(x, y), inverse) - new Vector2(0.5f);
            float fu = MathF.Floor(uv.X), fv = MathF.Floor(uv.Y), tu = uv.X - fu, tv = uv.Y - fv;
            int u = (int)fu, v = (int)fv;
            var c = Vector4.Lerp(Vector4.Lerp(Texel(u, v), Texel(u + 1, v), tu), Vector4.Lerp(Texel(u, v + 1), Texel(u + 1, v + 1), tu), tv) / 255f;
            return plain ? c : cx.Apply(c);
        };
    }

    /// <summary>A gradient's 256 colours.</summary>
    internal static Vector4[] RampOf(SwfFillStyle style)
    {
        var ramp = new Vector4[256];
        for (int i = 0, s = 0; i < 256; i++)
        {
            while (s < style.Stops.Count && style.Stops[s].Ratio < i) s++;
            var next = style.Stops[Math.Min(s, style.Stops.Count - 1)];
            var prev = style.Stops[Math.Max(0, Math.Min(s, style.Stops.Count) - 1)];
            float span = next.Ratio - prev.Ratio;
            ramp[i] = Vector4.Lerp(prev.Color.ToVector(), next.Color.ToVector(), span <= 0 ? 1 : Math.Clamp((i - prev.Ratio) / span, 0, 1));
        }
        return ramp;
    }

    private static Func<float, float, Vector4> Ramp(Paint paint)
    {
        var ramp = RampOf(paint.Gradient!);
        for (int i = 0; i < ramp.Length; i++) ramp[i] = paint.Colour.Apply(ramp[i]);
        var inverse = paint.Inverse;
        bool linear = paint.Gradient!.Kind == SwfFillKind.LinearGradient;
        return (x, y) =>
        {
            var g = Vector2.Transform(new Vector2(x, y), inverse);
            float t = linear ? (g.X + 16384f) / 32768f : g.Length() / 16384f;
            return ramp[(int)(Math.Clamp(t, 0f, 1f) * 255f)];
        };
    }

    private static Paint PaintOf(SwfFillStyle style, Matrix3x2 m, SwfColorTransform cx, Func<int, SwfBitmap?> bitmaps)
    {
        if (style.Kind == SwfFillKind.Solid) return new Paint { Solid = cx.Apply(style.Color.ToVector()) };
        if (!Matrix3x2.Invert(style.Matrix.ToMatrix3x2() * m, out var inverse)) return new Paint();
        if (style.Kind == SwfFillKind.Bitmap)
            return bitmaps(style.BitmapId) is { } bmp ? new Paint { Bitmap = bmp, Inverse = inverse, Repeat = style.Repeat, Colour = cx } : new Paint { Solid = cx.Apply(new Vector4(0.5f, 0.5f, 0.55f, 0.35f)) };
        return style.Stops.Count == 0 ? new Paint() : new Paint { Gradient = style, Inverse = inverse, Colour = cx };
    }

    // ---- Drawing ------------------------------------------------------------------------------------------------

    public byte[] Render(int width, int height, Vector4 background)
    {
        var bytes = new byte[width * height * 4];
        const int Band = 32;
        Parallel.For(0, (height + Band - 1) / Band, i => RenderBand(bytes, width, i * Band, Math.Min(height, (i + 1) * Band), background));
        return bytes;
    }

    private void RenderBand(byte[] output, int w, int top, int bottom, Vector4 background)
    {
        int rows = bottom - top;
        var rgba = new Vector4[w * rows];
        Array.Fill(rgba, background with { X = background.X * background.W, Y = background.Y * background.W, Z = background.Z * background.W });
        var cover = new float[w];
        var xs = new List<float>();
        var spans = new List<(float From, float To)>();
        // Masks in force, each already multiplied by the one around it.
        var masks = new Stack<float[]>();
        var making = new Stack<float[]>();
        foreach (var c in _commands)
        {
            switch (c.Op)
            {
                case Op.MaskBegin: making.Push(new float[w * rows]); continue;
                case Op.MaskEnd:
                {
                    var mask = making.Pop();
                    if (masks.TryPeek(out var outer)) for (int i = 0; i < mask.Length; i++) mask[i] *= outer[i];
                    masks.Push(mask);
                    continue;
                }
                case Op.MaskPop: masks.Pop(); continue;
            }
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Max(c.MinX, -1))), x1 = (int)MathF.Min(w - 1, MathF.Ceiling(c.MaxX));
            int y0 = Math.Max(top, (int)MathF.Floor(MathF.Max(c.MinY, -1))), y1 = (int)MathF.Min(bottom - 1, MathF.Ceiling(c.MaxY));
            if (x0 > x1 || y0 > y1) continue;
            float[]? target = making.TryPeek(out var building) ? building : null;
            float[]? clip = target == null && masks.TryPeek(out var active) ? active : null;
            var paint = c.Paint!;
            for (int y = y0; y <= y1; y++)
            {
                if (!(c.Form == Form.Triangles ? Pieces(c.Edges, y, x0, x1, cover, spans) : Coverage(c.Edges, y, x0, x1, cover, xs))) continue;
                int row = (y - top) * w;
                for (int x = x0; x <= x1; x++)
                {
                    float a = cover[x];
                    if (a <= 0) continue;
                    cover[x] = 0;
                    if (a > 1) a = 1;
                    if (target != null) { target[row + x] = MathF.Max(target[row + x], a); continue; }
                    if (clip != null && (a *= clip[row + x]) <= 0) continue;
                    var src = paint.At == null ? paint.Solid : paint.At(x + 0.5f, y + 0.5f);
                    a *= src.W;
                    if (a <= 0) continue;
                    src.W = 1;
                    rgba[row + x] = src * a + rgba[row + x] * (1 - a);
                }
            }
        }
        for (int i = 0, o = top * w * 4; i < rgba.Length; i++, o += 4)
        {
            var v = Vector4.Clamp(rgba[i], Vector4.Zero, Vector4.One);
            float un = v.W > 0 ? 255f / v.W : 0;
            output[o] = (byte)MathF.Min(255, v.X * un + 0.5f);
            output[o + 1] = (byte)MathF.Min(255, v.Y * un + 0.5f);
            output[o + 2] = (byte)MathF.Min(255, v.Z * un + 0.5f);
            output[o + 3] = (byte)(v.W * 255f + 0.5f);
        }
    }

    /// <summary>What triangles cover of a row together.</summary>
    private static bool Pieces(Vector2[] points, int y, int x0, int x1, float[] cover, List<(float From, float To)> spans)
    {
        bool any = false;
        for (int s = 0; s < Sub; s++)
        {
            float sy = y + (s + 0.5f) / Sub;
            spans.Clear();
            for (int i = 0; i + 2 < points.Length; i += 3)
            {
                float from = float.MaxValue, to = float.MinValue;
                for (int k = 0; k < 3; k++)
                {
                    Vector2 a = points[i + k], b = points[i + (k + 1) % 3];
                    if (a.Y <= sy == b.Y <= sy) continue;
                    float x = a.X + (sy - a.Y) / (b.Y - a.Y) * (b.X - a.X);
                    from = MathF.Min(from, x);
                    to = MathF.Max(to, x);
                }
                if (to > from) spans.Add((from, to));
            }
            if (spans.Count == 0) continue;
            spans.Sort();
            var (start, end) = spans[0];
            foreach (var (from, to) in spans)
            {
                if (from > end) { any |= Cover(start, end, x0, x1, cover); (start, end) = (from, to); }
                else end = MathF.Max(end, to);
            }
            any |= Cover(start, end, x0, x1, cover);
        }
        return any;
    }

    private const int Sub = 4;

    private static bool Cover(float from, float to, int x0, int x1, float[] cover)
    {
        float xa = MathF.Max(from, x0), xb = MathF.Min(to, x1 + 1);
        if (xb <= xa) return false;
        int pa = (int)xa, pb = Math.Min((int)xb, x1);
        for (int px = pa; px <= pb; px++)
        {
            float c = MathF.Min(xb, px + 1) - MathF.Max(xa, px);
            if (c > 0) cover[px] += c / Sub;
        }
        return true;
    }

    private static bool Coverage(Vector2[] edges, int y, int x0, int x1, float[] cover, List<float> xs)
    {
        bool any = false;
        for (int s = 0; s < Sub; s++)
        {
            float sy = y + (s + 0.5f) / Sub;
            xs.Clear();
            for (int i = 0; i + 1 < edges.Length; i += 2)
            {
                var a = edges[i];
                var b = edges[i + 1];
                if (a.Y <= sy == b.Y <= sy) continue;
                xs.Add(a.X + (sy - a.Y) / (b.Y - a.Y) * (b.X - a.X));
            }
            if (xs.Count < 2) continue;
            xs.Sort();
            for (int i = 0; i + 1 < xs.Count; i += 2) any |= Cover(xs[i], xs[i + 1], x0, x1, cover);
        }
        return any;
    }
}

/// <summary>Draws a movie's timeline as its tags place it, scripts not run.</summary>
public sealed class SwfRenderer(SwfLibrary library, Func<int, SwfBitmap?> bitmaps, SwfFonts fonts, SwfScene? scene = null)
{
    public readonly SwfScene Scene = scene ?? new();
    public readonly List<SwfHit> Hits = [];
    private const int MaxDepth = 24;

    /// <summary>Adds a timeline frame. <paramref name="view"/> maps twips to output pixels. Hidden depths are skipped.</summary>
    public void Timeline(int timelineId, int frame, Matrix3x2 view, IReadOnlySet<int>? hidden = null) =>
        DrawTimeline(library.Timeline(timelineId), frame, view, SwfColorTransform.Identity, 0, true, hidden);

    /// <summary>One character on its own.</summary>
    /// <param name="own">Its own placement within the view.</param>
    public void Character(int id, Matrix3x2 view, SwfColorTransform? colour = null, Matrix3x2? own = null) => DrawCharacter(id, view, own ?? Matrix3x2.Identity, colour ?? SwfColorTransform.Identity, 0);

    private void DrawTimeline(List<SwfTag> timeline, int frame, Matrix3x2 m, SwfColorTransform cx, int depth, bool top, IReadOnlySet<int>? hidden)
    {
        var masks = new Stack<int>();
        foreach (var o in SwfLibrary.DisplayList(timeline, frame).Values)
        {
            while (masks.TryPeek(out int until) && o.Depth > until) { Scene.PopMask(); masks.Pop(); }
            if (hidden?.Contains(o.Depth) == true) continue;
            var om = o.Matrix.ToMatrix3x2() * m;
            if (top && library.Bounds(o.CharacterId) is { } b) Hits.Add(SwfHit.Of(o, b, om));
            if (o.ClipDepth is { } clip)
            {
                Scene.BeginMask();
                DrawCharacter(o.CharacterId, om, o.Matrix.ToMatrix3x2(), SwfColorTransform.Identity, depth + 1);
                Scene.EndMask();
                masks.Push(clip);
                continue;
            }
            DrawCharacter(o.CharacterId, om, o.Matrix.ToMatrix3x2(), SwfColorTransform.Combine(cx, o.ColorTransform), depth + 1);
        }
        while (masks.Count > 0) { Scene.PopMask(); masks.Pop(); }
    }

    private void DrawCharacter(int id, Matrix3x2 m, Matrix3x2 own, SwfColorTransform cx, int depth)
    {
        if (depth > MaxDepth) return;
        if (library.Shape(id) is { } shape) { Scene.Shape(shape, m, cx, bitmaps); return; }
        if (!library.Characters.TryGetValue(id, out var tag)) return;
        switch (tag.Kind)
        {
            case SwfTagCode.DefineSprite when library.Grids.TryGetValue(id, out var grid) && library.Bounds(id) is { } bounds:
            {
                var outer = Scene.Use(SwfScene.Grid.Of(grid, bounds, own, m));
                DrawTimeline(tag.Children!, 0, m, cx, depth, false, null);
                Scene.Use(outer);
                break;
            }
            case SwfTagCode.DefineSprite: DrawTimeline(tag.Children!, 0, m, cx, depth, false, null); break;
            case SwfTagCode.GfxDefineExternalImage or SwfTagCode.GfxDefineExternalImage2: if (bitmaps(id) is { } bmp) Scene.Bitmap(bmp, m, cx); break;
            case SwfTagCode.DefineEditText:
            {
                var e = SwfEditText.Parse(tag.Body);
                string text = e.PlainText;
                if (text.Length == 0) text = e.VariableName.Length > 0 ? "{" + e.VariableName + "}" : "Text";
                var style = StyleOf(e, library, fonts);
                Scene.Text(SwfTextLayout.Build(text, _ => style, e.Bounds, e.WordWrap, e.Multiline), m, cx);
                break;
            }
        }
    }

    public static SwfTextStyle StyleOf(SwfEditText e, SwfLibrary library, SwfFonts fonts) => new()
    {
        Font = e.FontId is { } id ? fonts.ById(library, id) : fonts.ByName(e.FontClass),
        Size = e.FontHeight > 0 ? e.FontHeight / 20f : 12,
        Color = (e.Color ?? new SwfColor(0, 0, 0, 255)).ToVector(),
        Align = e.HasLayout ? e.Align : 0,
        Leading = e.Leading / 20f, LeftMargin = e.LeftMargin / 20f, RightMargin = e.RightMargin / 20f, Indent = e.Indent / 20f,
    };
}

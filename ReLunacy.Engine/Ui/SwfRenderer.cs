using System.Numerics;

namespace ReLunacy.Engine.Ui;

/// <summary>RGBA8 pixels of a bitmap a movie uses.</summary>
public sealed record SwfBitmap(int Width, int Height, byte[] Rgba);

/// <summary>A text field to draw over the rendered image (fonts come from gfxfontlib, so the editor draws text itself).</summary>
public sealed record SwfTextItem(Vector2 Min, Vector2 Max, float Size, Vector4 Color, string Text, int Align, SwfDisplayObject? Owner);

/// <summary>A top-level object's screen rectangle, for picking.</summary>
public sealed record SwfHit(SwfDisplayObject Object, Vector2 Min, Vector2 Max);

/// <summary>
/// Software renderer for a timeline frame: shapes filled even-odd with 4×4-sample coverage, solid/gradient/bitmap
/// paints, colour transforms down the sprite tree. Masks are drawn as nothing (their content shows unclipped).
/// Good enough to see and place menu parts; the game's own GFx renderer stays the reference.
/// </summary>
public sealed class SwfRenderer(SwfLibrary library, Func<int, SwfBitmap?> bitmaps)
{
    public readonly List<SwfTextItem> Texts = [];
    public readonly List<SwfHit> Hits = [];
    private float[] _rgba = [];
    private float[] _cov = [];
    private int _w, _h;
    private const int MaxDepth = 24;

    /// <summary>Renders a timeline frame. <paramref name="view"/> maps twips to output pixels.</summary>
    public byte[] Render(int timelineId, int frame, int width, int height, Matrix3x2 view, Vector4 background)
    {
        _w = width;
        _h = height;
        _rgba = new float[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            _rgba[i * 4] = background.X; _rgba[i * 4 + 1] = background.Y; _rgba[i * 4 + 2] = background.Z; _rgba[i * 4 + 3] = background.W;
        }
        _cov = new float[width * height];
        Texts.Clear();
        Hits.Clear();
        DrawTimeline(library.Timeline(timelineId), frame, view, SwfColorTransform.Identity, 0, top: true);

        var bytes = new byte[width * height * 4];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)Math.Clamp(_rgba[i] * 255f + 0.5f, 0, 255);
        return bytes;
    }

    /// <summary>Renders one character on its own, as a library preview.</summary>
    public byte[] RenderCharacter(int id, int width, int height, Matrix3x2 view, Vector4 background)
    {
        _w = width;
        _h = height;
        _rgba = new float[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            _rgba[i * 4] = background.X; _rgba[i * 4 + 1] = background.Y; _rgba[i * 4 + 2] = background.Z; _rgba[i * 4 + 3] = background.W;
        }
        _cov = new float[width * height];
        Texts.Clear();
        Hits.Clear();
        DrawCharacter(id, null, view, SwfColorTransform.Identity, 0, 0);
        var bytes = new byte[width * height * 4];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)Math.Clamp(_rgba[i] * 255f + 0.5f, 0, 255);
        return bytes;
    }

    private void DrawTimeline(List<SwfTag> timeline, int frame, Matrix3x2 m, SwfColorTransform cx, int depth, bool top)
    {
        foreach (var o in SwfLibrary.DisplayList(timeline, frame).Values)
        {
            if (o.ClipDepth != null) continue;
            var om = o.Matrix.ToMatrix3x2() * m;
            var ocx = SwfColorTransform.Combine(cx, o.ColorTransform);
            DrawCharacter(o.CharacterId, o, om, ocx, depth + 1, 0);
            if (top && library.Bounds(o.CharacterId) is { } b) Hits.Add(ScreenRect(o, b, om));
        }
    }

    private static SwfHit ScreenRect(SwfDisplayObject o, SwfRect b, Matrix3x2 m)
    {
        var pts = new[] { new Vector2(b.XMin, b.YMin), new(b.XMax, b.YMin), new(b.XMin, b.YMax), new(b.XMax, b.YMax) }.Select(p => Vector2.Transform(p, m)).ToArray();
        return new SwfHit(o, new Vector2(pts.Min(p => p.X), pts.Min(p => p.Y)), new Vector2(pts.Max(p => p.X), pts.Max(p => p.Y)));
    }

    private void DrawCharacter(int id, SwfDisplayObject? owner, Matrix3x2 m, SwfColorTransform cx, int depth, int frame)
    {
        if (depth > MaxDepth) return;
        if (library.Shape(id) is { } shape) { DrawShape(shape, m, cx); return; }
        if (!library.Characters.TryGetValue(id, out var tag)) return;
        switch (tag.Kind)
        {
            case SwfTagCode.DefineSprite:
                DrawTimeline(tag.Children!, frame, m, cx, depth, top: false);
                break;
            case SwfTagCode.DefineEditText:
            {
                var e = SwfEditText.Parse(tag.Body);
                var min = Vector2.Transform(new Vector2(e.Bounds.XMin, e.Bounds.YMin), m);
                var max = Vector2.Transform(new Vector2(e.Bounds.XMax, e.Bounds.YMax), m);
                float scale = new Vector2(m.M11, m.M12).Length();
                var colour = cx.Apply((e.Color ?? new SwfColor(255, 255, 255, 255)).ToVector());
                string text = e.PlainText;
                if (text.Length == 0 && e.VariableName.Length > 0) text = "{" + e.VariableName + "}";
                Texts.Add(new SwfTextItem(min, max, e.FontHeight * scale, colour, text, e.HasLayout ? e.Align : 0, owner));
                break;
            }
        }
    }

    private void DrawShape(SwfShape shape, Matrix3x2 m, SwfColorTransform cx)
    {
        foreach (var (style, edges) in shape.Fills)
        {
            var pts = new Vector2[edges.Count];
            for (int i = 0; i < edges.Count; i++) pts[i] = Vector2.Transform(edges[i], m);
            FillPolygon(pts, Paint(style, m, cx));
        }
        float scale = MathF.Sqrt(MathF.Abs(m.GetDeterminant()));
        foreach (var (style, lines) in shape.Strokes)
        {
            float half = MathF.Max(0.5f, style.Width * scale * 0.5f);
            var colour = cx.Apply(style.Color.ToVector());
            Func<float, float, Vector4> paint = (_, _) => colour;
            foreach (var line in lines)
                for (int i = 0; i + 1 < line.Length; i++)
                {
                    var a = Vector2.Transform(line[i], m);
                    var b = Vector2.Transform(line[i + 1], m);
                    var d = b - a;
                    if (d.LengthSquared() < 1e-6f) continue;
                    var n = Vector2.Normalize(new Vector2(-d.Y, d.X)) * half;
                    var ext = Vector2.Normalize(d) * half;
                    Vector2 p0 = a - ext + n, p1 = b + ext + n, p2 = b + ext - n, p3 = a - ext - n;
                    FillPolygon([p0, p1, p1, p2, p2, p3, p3, p0], paint);
                }
        }
    }

    private Func<float, float, Vector4> Paint(SwfFillStyle style, Matrix3x2 m, SwfColorTransform cx)
    {
        switch (style.Kind)
        {
            case SwfFillKind.Solid:
            {
                var c = cx.Apply(style.Color.ToVector());
                return (_, _) => c;
            }
            case SwfFillKind.Bitmap:
            {
                var bmp = bitmaps(style.BitmapId);
                if (bmp == null || !Matrix3x2.Invert(style.Matrix.ToMatrix3x2() * m, out var inv))
                    return (_, _) => cx.Apply(new Vector4(1, 0, 1, 0.5f));
                bool repeat = style.Repeat;
                return (x, y) =>
                {
                    var uv = Vector2.Transform(new Vector2(x, y), inv);
                    int u = (int)MathF.Floor(uv.X), v = (int)MathF.Floor(uv.Y);
                    if (repeat) { u = ((u % bmp.Width) + bmp.Width) % bmp.Width; v = ((v % bmp.Height) + bmp.Height) % bmp.Height; }
                    else { u = Math.Clamp(u, 0, bmp.Width - 1); v = Math.Clamp(v, 0, bmp.Height - 1); }
                    int i = (v * bmp.Width + u) * 4;
                    return cx.Apply(new Vector4(bmp.Rgba[i] / 255f, bmp.Rgba[i + 1] / 255f, bmp.Rgba[i + 2] / 255f, bmp.Rgba[i + 3] / 255f));
                };
            }
            default:
            {
                if (style.Stops.Count == 0 || !Matrix3x2.Invert(style.Matrix.ToMatrix3x2() * m, out var inv)) return (_, _) => Vector4.Zero;
                var stops = style.Stops.Select(s => (s.Ratio / 255f, cx.Apply(s.Color.ToVector()))).ToArray();
                bool linear = style.Kind == SwfFillKind.LinearGradient;
                return (x, y) =>
                {
                    var g = Vector2.Transform(new Vector2(x, y), inv);
                    float t = linear ? (g.X + 16384f) / 32768f : g.Length() / 16384f;
                    t = Math.Clamp(t, 0, 1);
                    if (t <= stops[0].Item1) return stops[0].Item2;
                    for (int i = 1; i < stops.Length; i++)
                        if (t <= stops[i].Item1)
                        {
                            float span = stops[i].Item1 - stops[i - 1].Item1;
                            return Vector4.Lerp(stops[i - 1].Item2, stops[i].Item2, span <= 0 ? 1 : (t - stops[i - 1].Item1) / span);
                        }
                    return stops[^1].Item2;
                };
            }
        }
    }

    /// <summary>Fills the area inside an edge list (pairs of points) even-odd, sampling 4 sub-scanlines a pixel.</summary>
    private void FillPolygon(Vector2[] edges, Func<float, float, Vector4> paint)
    {
        if (edges.Length < 4) return;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in edges) { minX = MathF.Min(minX, p.X); maxX = MathF.Max(maxX, p.X); minY = MathF.Min(minY, p.Y); maxY = MathF.Max(maxY, p.Y); }
        int x0 = Math.Max(0, (int)MathF.Floor(minX)), x1 = Math.Min(_w - 1, (int)MathF.Ceiling(maxX));
        int y0 = Math.Max(0, (int)MathF.Floor(minY)), y1 = Math.Min(_h - 1, (int)MathF.Ceiling(maxY));
        if (x0 > x1 || y0 > y1) return;

        const int Sub = 4;
        var xs = new List<float>();
        for (int y = y0; y <= y1; y++)
        {
            int row = y * _w;
            bool any = false;
            for (int s = 0; s < Sub; s++)
            {
                float sy = y + (s + 0.5f) / Sub;
                xs.Clear();
                for (int i = 0; i + 1 < edges.Length; i += 2)
                {
                    var a = edges[i];
                    var b = edges[i + 1];
                    if ((a.Y <= sy) == (b.Y <= sy)) continue;
                    xs.Add(a.X + (sy - a.Y) / (b.Y - a.Y) * (b.X - a.X));
                }
                if (xs.Count < 2) continue;
                xs.Sort();
                for (int i = 0; i + 1 < xs.Count; i += 2)
                {
                    float xa = Math.Max(xs[i], x0), xb = Math.Min(xs[i + 1], x1 + 1);
                    if (xb <= xa) continue;
                    any = true;
                    int pa = (int)xa, pb = Math.Min((int)xb, x1);
                    for (int px = pa; px <= pb; px++)
                    {
                        float cover = Math.Min(xb, px + 1) - Math.Max(xa, px);
                        if (cover > 0) _cov[row + px] += cover / Sub;
                    }
                }
            }
            if (!any) continue;
            for (int x = x0; x <= x1; x++)
            {
                float c = _cov[row + x];
                if (c <= 0) continue;
                _cov[row + x] = 0;
                var src = paint(x + 0.5f, y + 0.5f);
                float a = Math.Min(1f, c) * src.W;
                if (a <= 0) continue;
                int o = (row + x) * 4;
                float inv = 1 - a;
                _rgba[o] = src.X * a + _rgba[o] * inv;
                _rgba[o + 1] = src.Y * a + _rgba[o + 1] * inv;
                _rgba[o + 2] = src.Z * a + _rgba[o + 2] * inv;
                _rgba[o + 3] = a + _rgba[o + 3] * inv;
            }
        }
    }
}

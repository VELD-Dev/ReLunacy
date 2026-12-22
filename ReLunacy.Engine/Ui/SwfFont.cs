using System.Numerics;

namespace ReLunacy.Engine.Ui;

/// <summary>DefineFont2/DefineFont3: glyph outlines by character, with the layout table when the movie carries one.</summary>
public sealed class SwfFont
{
    public int Id;
    public string Name = "";
    public bool Bold, Italic;
    /// <summary>Units in an em: 1024, or 20 times that in DefineFont3.</summary>
    public float Em;
    public float Ascent, Descent, Leading;
    private readonly Dictionary<char, int> _codes = [];
    private int[] _offsets = [];
    private short[] _advances = [];
    private byte[] _body = [];
    private readonly Dictionary<int, SwfShape?> _glyphs = [];

    public int GlyphCount => _offsets.Length;

    public static SwfFont Parse(SwfTag tag)
    {
        var r = new SwfReader(tag.Body);
        bool three = tag.Kind == SwfTagCode.DefineFont3;
        var f = new SwfFont { Id = r.U16(), _body = tag.Body, Em = three ? 20480 : 1024 };
        int flags = r.U8();
        r.U8();
        f.Name = System.Text.Encoding.UTF8.GetString(r.Bytes(r.U8())).TrimEnd('\0', ' ');
        f.Bold = (flags & 1) != 0;
        f.Italic = (flags & 2) != 0;
        f.Ascent = f.Em * 0.9f;
        f.Descent = f.Em * 0.25f;
        int count = r.U16();
        if (count == 0) return f;
        bool wide = (flags & 0x08) != 0;
        int table = r.Position;
        f._offsets = new int[count];
        for (int i = 0; i < count; i++) f._offsets[i] = table + (wide ? (int)r.U32() : r.U16());
        r.Position = table + (wide ? (int)r.U32() : r.U16());
        bool wideCodes = three || (flags & 0x04) != 0;
        for (int i = 0; i < count; i++) f._codes.TryAdd((char)(wideCodes ? r.U16() : r.U8()), i);
        if ((flags & 0x80) == 0) return f;
        f.Ascent = r.U16();
        f.Descent = r.U16();
        f.Leading = r.S16();
        f._advances = new short[count];
        for (int i = 0; i < count; i++) f._advances[i] = r.S16();
        return f;
    }

    public bool Has(char c) => _codes.ContainsKey(c);

    public float Advance(char c) => _codes.TryGetValue(c, out int i) && i < _advances.Length ? _advances[i] : Em * 0.5f;

    public SwfShape? Glyph(char c)
    {
        if (!_codes.TryGetValue(c, out int i)) return null;
        lock (_glyphs)
        {
            if (_glyphs.TryGetValue(i, out var shape)) return shape;
            try { shape = SwfShape.ParseGlyph(new SwfReader(_body, _offsets[i])); }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException) { shape = null; }
            return _glyphs[i] = shape;
        }
    }
}

/// <summary>How one character of a text field looks.</summary>
public sealed record SwfTextStyle
{
    public SwfFont? Font { get; init; }
    public string FontName { get; init; } = "";
    /// <summary>Pixels.</summary>
    public float Size { get; init; } = 12;
    public Vector4 Color { get; init; } = new(0, 0, 0, 1);
    /// <summary>0 left, 1 right, 2 centre, 3 justify.</summary>
    public int Align { get; init; }
    public float Leading { get; init; }
    public float LetterSpacing { get; init; }
    public float LeftMargin { get; init; }
    public float RightMargin { get; init; }
    public float Indent { get; init; }
}

/// <summary>A text field's characters placed in its box. Units are twips, as the movie's.</summary>
public sealed class SwfTextLayout
{
    public sealed record Glyph(char Char, SwfTextStyle Style, Vector2 Position, SwfTextImage? Image);

    /// <summary>A picture standing in for a character (setImageSubstitutions: controller buttons in text).</summary>
    public sealed record SwfTextImage(SwfBitmap Bitmap, float Width, float Height, float BaseLine);

    public readonly List<Glyph> Glyphs = [];
    public float Width, Height;
    public int Lines;
    /// <summary>Flash keeps two pixels between a text field's edge and its text.</summary>
    public const float Gutter = 40;

    public static SwfTextLayout Build(string text, Func<int, SwfTextStyle> style, SwfRect box, bool wordWrap, bool multiline,
        IReadOnlyDictionary<char, SwfTextImage>? images = null)
    {
        var layout = new SwfTextLayout();
        float boxWidth = box.Width - 2 * Gutter;
        float y = box.YMin + Gutter;
        int start = 0;
        bool firstOfParagraph = true;

        float Advance(int i)
        {
            var s = style(i);
            if (images != null && images.TryGetValue(text[i], out var image)) return image.Width * 20 + s.LetterSpacing * 20;
            return s.Font == null ? s.Size * 10 : s.Font.Advance(text[i]) / s.Font.Em * s.Size * 20 + s.LetterSpacing * 20;
        }

        while (start <= text.Length)
        {
            // One line: up to a break, or the last space that still fits.
            float width = 0, atSpace = 0;
            int end = start, space = -1;
            var lineStyle = style(Math.Min(start, Math.Max(0, text.Length - 1)));
            float inset = (lineStyle.LeftMargin + lineStyle.RightMargin + (firstOfParagraph ? lineStyle.Indent : 0)) * 20;
            bool broke = false;
            while (end < text.Length)
            {
                char c = text[end];
                if (c is '\n' or '\r') { broke = true; break; }
                float a = Advance(end);
                if (wordWrap && width + a > boxWidth - inset && end > start && c != ' ')
                {
                    if (space >= 0) { end = space; width = atSpace; }
                    break;
                }
                if (c == ' ') { space = end; atSpace = width; }
                width += a;
                end++;
            }
            float ascent = 0, descent = 0, leading = lineStyle.Leading * 20;
            for (int i = start; i < Math.Max(end, start + 1); i++)
            {
                var s = style(Math.Min(i, Math.Max(0, text.Length - 1)));
                float em = s.Font?.Em ?? 1024;
                ascent = MathF.Max(ascent, (s.Font?.Ascent ?? em * 0.9f) / em * s.Size * 20);
                descent = MathF.Max(descent, (s.Font?.Descent ?? em * 0.25f) / em * s.Size * 20);
            }
            float x = box.XMin + Gutter + (lineStyle.LeftMargin + (firstOfParagraph ? lineStyle.Indent : 0)) * 20;
            if (lineStyle.Align == 1) x = box.XMax - Gutter - lineStyle.RightMargin * 20 - width;
            else if (lineStyle.Align == 2) x = (box.XMin + box.XMax - width) / 2;
            for (int i = start; i < end; i++)
            {
                SwfTextImage? image = null;
                images?.TryGetValue(text[i], out image);
                layout.Glyphs.Add(new Glyph(text[i], style(i), new Vector2(x, y + ascent), image));
                x += Advance(i);
            }
            layout.Width = MathF.Max(layout.Width, width);
            layout.Lines++;
            y += ascent + descent + leading;
            layout.Height = y - box.YMin - Gutter;
            if (broke)
            {
                start = end + 1;
                if (text[end] == '\r' && start < text.Length && text[start] == '\n') start++;
                firstOfParagraph = true;
                if (!multiline && !wordWrap) break;
                if (start > text.Length) break;
                continue;
            }
            if (end >= text.Length) break;
            start = end;
            while (start < text.Length && text[start] == ' ') start++;
            firstOfParagraph = false;
        }
        return layout;
    }
}

/// <summary>Finds the font a movie names. ACiT's movies import "$EB" from gfxfontlib.swf and name device fonts the
/// game takes from gfxfontlib_latin.swf.</summary>
public sealed class SwfFonts(Func<string, SwfLibrary?> openMovie)
{
    private static readonly string[] Libraries = ["gfxfontlib.swf", "gfxfontlib_latin.swf"];
    private Dictionary<string, SwfFont>? _shared;

    private Dictionary<string, SwfFont> Shared
    {
        get
        {
            if (_shared != null) return _shared;
            _shared = new(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Libraries)
            {
                if (openMovie(file) is not { } library) continue;
                foreach (var (id, _) in library.Characters)
                {
                    if (library.Font(id) is not { GlyphCount: > 0 } font) continue;
                    _shared.TryAdd(font.Name, font);
                    if (library.Exports.TryGetValue(id, out var name)) _shared[name] = font;
                }
            }
            return _shared;
        }
    }

    public SwfFont? Default => Shared.GetValueOrDefault("$EB") ?? Shared.Values.FirstOrDefault();

    public SwfFont? ByName(string? name) => name != null && Shared.TryGetValue(name.Trim(), out var f) ? f : Default;

    /// <summary>A text field's font: its own glyphs, or the shared font of that name.</summary>
    public SwfFont? ById(SwfLibrary library, int id)
    {
        if (library.Imports.TryGetValue(id, out var import)) return ByName(import.Name);
        if (library.Font(id) is not { } font) return Default;
        // A movie's own Arial holds a handful of characters; the game draws from the library fonts.
        return Shared.TryGetValue(font.Name, out var full) ? full : font.GlyphCount > 40 ? font : Default ?? font;
    }
}

namespace ReLunacy.Engine.Ui;

/// <summary>PlaceObject2/PlaceObject3: puts a character on a depth, or moves/changes the one there. PlaceObject3's
/// extras after the clip depth (filters, blend mode, cache-as-bitmap, visibility) and clip actions are kept as read.</summary>
public sealed class SwfPlace
{
    public bool Place3;
    public bool Move;
    public int Depth;
    public int? CharacterId;
    public SwfMatrix? Matrix;
    public SwfColorTransform? ColorTransform;
    public int? Ratio;
    public string? Name;
    public int? ClipDepth;
    /// <summary>PlaceObject3: the class name, when the flag for it is set.</summary>
    public string? ClassName;
    /// <summary>PlaceObject3's second flag byte with the class-name bit cleared (filters, blend, cache, visible, image).</summary>
    public byte Flags3;
    /// <summary>Everything after the clip depth: PlaceObject3's extras, then clip actions.</summary>
    public byte[] Tail = [];
    public bool HasClipActions;

    public static SwfPlace Parse(SwfTag tag)
    {
        var r = new SwfReader(tag.Body);
        var p = new SwfPlace { Place3 = tag.Kind == SwfTagCode.PlaceObject3 };
        byte f = r.U8();
        byte f3 = p.Place3 ? r.U8() : (byte)0;
        p.HasClipActions = (f & 0x80) != 0;
        p.Move = (f & 0x01) != 0;
        p.Depth = r.U16();
        p.Flags3 = (byte)(f3 & ~0x08);
        if (p.Place3 && ((f3 & 0x08) != 0 || ((f3 & 0x10) != 0 && (f & 0x02) != 0))) p.ClassName = r.CString();
        if ((f & 0x02) != 0) p.CharacterId = r.U16();
        if ((f & 0x04) != 0) p.Matrix = r.Matrix();
        if ((f & 0x08) != 0) p.ColorTransform = r.ColorTransform(true);
        if ((f & 0x10) != 0) p.Ratio = r.U16();
        if ((f & 0x20) != 0) p.Name = r.CString();
        if ((f & 0x40) != 0) p.ClipDepth = r.U16();
        p.Tail = r.Rest();
        return p;
    }

    public SwfTag ToTag()
    {
        var w = new SwfWriter();
        int f = (HasClipActions ? 0x80 : 0) | (ClipDepth != null ? 0x40 : 0) | (Name != null ? 0x20 : 0) | (Ratio != null ? 0x10 : 0)
            | (ColorTransform != null ? 0x08 : 0) | (Matrix != null ? 0x04 : 0) | (CharacterId != null ? 0x02 : 0) | (Move ? 0x01 : 0);
        w.U8(f);
        if (Place3) w.U8(Flags3 | (ClassName != null && (Flags3 & 0x10) == 0 ? 0x08 : 0));
        w.U16(Depth);
        if (Place3 && ClassName != null) w.CString(ClassName);
        if (CharacterId is { } id) w.U16(id);
        if (Matrix is { } m) w.Matrix(m);
        if (ColorTransform is { } c) w.ColorTransform(c, true);
        if (Ratio is { } ratio) w.U16(ratio);
        if (Name != null) w.CString(Name);
        if (ClipDepth is { } clip) w.U16(clip);
        w.Bytes(Tail);
        return new SwfTag { Code = (int)(Place3 ? SwfTagCode.PlaceObject3 : SwfTagCode.PlaceObject2), Body = w.ToArray() };
    }

    /// <summary>Writes this placement back into a tag in place (same tag object, so timelines holding it see it).</summary>
    public void WriteInto(SwfTag tag)
    {
        var t = ToTag();
        tag.Code = t.Code;
        tag.Body = t.Body;
    }

    public static bool IsPlace(SwfTag t) => t.Kind is SwfTagCode.PlaceObject2 or SwfTagCode.PlaceObject3;
}

/// <summary>DefineEditText: a text field, the one kind of text the menus fill from code (its variable name binds it).</summary>
public sealed class SwfEditText
{
    public int Id;
    public SwfRect Bounds;
    public bool WordWrap, Multiline, Password, ReadOnly, AutoSize, NoSelect, Border, WasStatic, Html, UseOutlines;
    public int? FontId;
    public string? FontClass;
    public int FontHeight;
    public SwfColor? Color;
    public int? MaxLength;
    public int Align, LeftMargin, RightMargin, Indent, Leading;
    public bool HasLayout;
    public string VariableName = "";
    public string? InitialText;

    public static SwfEditText Parse(byte[] body)
    {
        var r = new SwfReader(body);
        var e = new SwfEditText { Id = r.U16(), Bounds = r.Rect() };
        byte a = r.U8(), b = r.U8();
        bool hasText = (a & 0x80) != 0, hasColor = (a & 0x04) != 0, hasMax = (a & 0x02) != 0, hasFont = (a & 0x01) != 0;
        e.WordWrap = (a & 0x40) != 0; e.Multiline = (a & 0x20) != 0; e.Password = (a & 0x10) != 0; e.ReadOnly = (a & 0x08) != 0;
        bool hasFontClass = (b & 0x80) != 0;
        e.AutoSize = (b & 0x40) != 0; e.HasLayout = (b & 0x20) != 0; e.NoSelect = (b & 0x10) != 0; e.Border = (b & 0x08) != 0;
        e.WasStatic = (b & 0x04) != 0; e.Html = (b & 0x02) != 0; e.UseOutlines = (b & 0x01) != 0;
        if (hasFont) e.FontId = r.U16();
        if (hasFontClass) e.FontClass = r.CString();
        if (hasFont || hasFontClass) e.FontHeight = r.U16();
        if (hasColor) e.Color = r.Rgba();
        if (hasMax) e.MaxLength = r.U16();
        if (e.HasLayout) { e.Align = r.U8(); e.LeftMargin = r.U16(); e.RightMargin = r.U16(); e.Indent = r.U16(); e.Leading = r.S16(); }
        e.VariableName = r.CString();
        if (hasText) e.InitialText = r.CString();
        return e;
    }

    public byte[] Write()
    {
        var w = new SwfWriter();
        w.U16(Id);
        w.Rect(Bounds);
        w.U8((InitialText != null ? 0x80 : 0) | (WordWrap ? 0x40 : 0) | (Multiline ? 0x20 : 0) | (Password ? 0x10 : 0) | (ReadOnly ? 0x08 : 0)
             | (Color != null ? 0x04 : 0) | (MaxLength != null ? 0x02 : 0) | (FontId != null ? 0x01 : 0));
        w.U8((FontClass != null ? 0x80 : 0) | (AutoSize ? 0x40 : 0) | (HasLayout ? 0x20 : 0) | (NoSelect ? 0x10 : 0) | (Border ? 0x08 : 0)
             | (WasStatic ? 0x04 : 0) | (Html ? 0x02 : 0) | (UseOutlines ? 0x01 : 0));
        if (FontId is { } font) w.U16(font);
        if (FontClass != null) w.CString(FontClass);
        if (FontId != null || FontClass != null) w.U16(FontHeight);
        if (Color is { } c) w.Rgba(c);
        if (MaxLength is { } max) w.U16(max);
        if (HasLayout) { w.U8(Align); w.U16(LeftMargin); w.U16(RightMargin); w.U16(Indent); w.U16((ushort)(short)Leading); }
        w.CString(VariableName);
        if (InitialText != null) w.CString(InitialText);
        return w.ToArray();
    }

    /// <summary>The initial text without HTML markup.</summary>
    public string PlainText
    {
        get
        {
            string t = InitialText ?? "";
            if (!Html) return t;
            var sb = new System.Text.StringBuilder();
            bool inTag = false;
            for (int i = 0; i < t.Length; i++)
            {
                char ch = t[i];
                if (ch == '<')
                {
                    inTag = true;
                    if (t.AsSpan(i).StartsWith("</p>", StringComparison.OrdinalIgnoreCase) || t.AsSpan(i).StartsWith("<br", StringComparison.OrdinalIgnoreCase)) sb.Append('\n');
                }
                else if (ch == '>') inTag = false;
                else if (!inTag) sb.Append(ch);
            }
            return System.Net.WebUtility.HtmlDecode(sb.ToString()).TrimEnd('\n');
        }
    }
}

/// <summary>GFx tag 1001: a bitmap the movie loads from a file next to it (format 13 = .tga).</summary>
public sealed record SwfExternalImage(int Id, int Format, int Width, int Height, string ExportName, string FileName)
{
    /// <summary>DefineExternalImage2, All 4 One's and Into the Nexus's: a wider id, otherwise the same.</summary>
    public static SwfExternalImage Parse2(byte[] body) => Parse([body[0], body[1], .. body[4..]]);

    public static SwfExternalImage Parse(byte[] body)
    {
        var r = new SwfReader(body);
        int id = r.U16(), format = r.U16(), w = r.U16(), h = r.U16();
        string P() { int n = r.U8(); return System.Text.Encoding.UTF8.GetString(r.Bytes(n)); }
        return new SwfExternalImage(id, format, w, h, P(), P());
    }
}

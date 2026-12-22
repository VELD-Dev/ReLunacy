using System.IO.Compression;
using System.Text;

namespace ReLunacy.Engine.Ui;

/// <summary>One SWF tag. Bodies are kept as read so an unchanged tag writes back byte for byte; a DefineSprite's
/// timeline lives in <see cref="Children"/> and its body is rebuilt from them.</summary>
public sealed class SwfTag
{
    public int Code;
    public byte[] Body = [];
    /// <summary>The long (6-byte) header, which some tags were written with even when short would fit.</summary>
    public bool LongHeader;
    public List<SwfTag>? Children;

    public SwfTagCode Kind => (SwfTagCode)Code;
    public string Name => Enum.IsDefined(Kind) ? Kind.ToString() : $"Tag{Code}";

    /// <summary>The character id the tag defines (or acts on, for DoInitAction), when it has one.</summary>
    public int? CharacterId => SwfTags.Defines(Kind) || Kind == SwfTagCode.DoInitAction ? Body.Length >= 2 ? Body[0] | Body[1] << 8 : null : null;

    public SwfTag Clone() => new()
    {
        Code = Code, Body = (byte[])Body.Clone(), LongHeader = LongHeader,
        Children = Children?.Select(c => c.Clone()).ToList(),
    };
}

/// <summary>
/// A Flash movie as Scaleform GFx ships it: ACiT, All 4 One and Into the Nexus menus (scaleform/*.swf, ui/screens/*.swf)
/// are SWF 8 with ActionScript 2, under a "GFX" signature, with GFx's own tags (1000 exporter info, 1001 external
/// .tga images...). Reads and writes the tag stream; <see cref="SwfLibrary"/> gives the characters meaning.
/// </summary>
public sealed class SwfMovie
{
    /// <summary>"FWS", "CWS", "GFX" or "CFX" (C = zlib compressed).</summary>
    public string Signature = "GFX";
    public byte Version = 8;
    public SwfRect Stage;
    /// <summary>Frames per second, 8.8 fixed.</summary>
    public ushort FrameRate = 60 << 8;
    public ushort FrameCount = 1;
    public List<SwfTag> Tags = [];

    public float Fps => FrameRate / 256f;
    public bool IsGfx => Signature[1..] == "FX";

    public static SwfMovie Parse(byte[] file)
    {
        if (file.Length < 8) throw new InvalidDataException("Too short for a SWF header.");
        string sig = Encoding.ASCII.GetString(file, 0, 3);
        if (sig is not ("FWS" or "CWS" or "GFX" or "CFX")) throw new InvalidDataException($"Not a SWF/GFx movie ({sig}).");
        byte[] body;
        if (sig[0] == 'C')
        {
            using var z = new ZLibStream(new MemoryStream(file, 8, file.Length - 8), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            z.CopyTo(ms);
            body = ms.ToArray();
        }
        else body = file[8..];

        var r = new SwfReader(body);
        var movie = new SwfMovie { Signature = sig, Version = file[3], Stage = r.Rect() };
        movie.FrameRate = r.U16();
        movie.FrameCount = r.U16();
        movie.Tags = ReadTags(body, r.Position, body.Length);
        return movie;
    }

    internal static List<SwfTag> ReadTags(byte[] data, int start, int end)
    {
        var tags = new List<SwfTag>();
        int p = start;
        while (p + 2 <= end)
        {
            int header = data[p] | data[p + 1] << 8;
            p += 2;
            int code = header >> 6, length = header & 0x3F;
            bool longHeader = length == 0x3F;
            if (longHeader) { length = BitConverter.ToInt32(data, p); p += 4; }
            if (p + length > end) throw new InvalidDataException($"Tag {code} at {p:#x} runs past its container.");
            var tag = new SwfTag { Code = code, Body = data.AsSpan(p, length).ToArray(), LongHeader = longHeader };
            if (code == (int)SwfTagCode.DefineSprite) tag.Children = ReadTags(data, p + 4, p + length);
            tags.Add(tag);
            p += length;
            if (code == 0) break;
        }
        return tags;
    }

    public byte[] Write()
    {
        var w = new SwfWriter();
        w.Rect(Stage);
        w.U16(FrameRate);
        w.U16(FrameCount);
        WriteTags(w, Tags);
        byte[] body = w.ToArray();

        using var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes(Signature));
        file.WriteByte(Version);
        file.Write(BitConverter.GetBytes((uint)(body.Length + 8)));
        if (Signature[0] == 'C')
        {
            using var z = new ZLibStream(file, CompressionLevel.Optimal, leaveOpen: true);
            z.Write(body);
        }
        else file.Write(body);
        return file.ToArray();
    }

    internal static void WriteTags(SwfWriter w, List<SwfTag> tags)
    {
        foreach (var tag in tags)
        {
            byte[] body = tag.Body;
            if (tag.Children != null)
            {
                var sw = new SwfWriter();
                sw.Bytes(body.AsSpan(0, 2));
                sw.U16(tag.Children.Count(t => t.Kind == SwfTagCode.ShowFrame));
                WriteTags(sw, tag.Children);
                body = sw.ToArray();
                tag.Body = body;
            }
            bool longHeader = tag.LongHeader || body.Length >= 0x3F;
            w.U16(tag.Code << 6 | (longHeader ? 0x3F : body.Length));
            if (longHeader) w.U32((uint)body.Length);
            w.Bytes(body);
        }
    }

    /// <summary>Every tag, sprites' timelines included, with the sprite each belongs to (null at the root).</summary>
    public IEnumerable<(SwfTag Tag, SwfTag? Sprite)> AllTags()
    {
        foreach (var t in Tags)
        {
            yield return (t, null);
            if (t.Children == null) continue;
            foreach (var c in t.Children) yield return (c, t);
        }
    }

    /// <summary>The next unused character id.</summary>
    public int NextCharacterId()
    {
        int max = 0;
        foreach (var (t, _) in AllTags())
            if (SwfTags.Defines(t.Kind) && t.CharacterId is { } id) max = Math.Max(max, id);
        return max + 1;
    }
}

public enum SwfTagCode
{
    End = 0, ShowFrame = 1, DefineShape = 2, PlaceObject = 4, RemoveObject = 5, DefineBits = 6, DefineButton = 7,
    JPEGTables = 8, SetBackgroundColor = 9, DefineFont = 10, DefineText = 11, DoAction = 12, DefineFontInfo = 13,
    DefineSound = 14, StartSound = 15, DefineButtonSound = 17, SoundStreamHead = 18, SoundStreamBlock = 19,
    DefineBitsLossless = 20, DefineBitsJPEG2 = 21, DefineShape2 = 22, Protect = 24, PlaceObject2 = 26,
    RemoveObject2 = 28, DefineShape3 = 32, DefineText2 = 33, DefineButton2 = 34, DefineBitsJPEG3 = 35,
    DefineBitsLossless2 = 36, DefineEditText = 37, DefineSprite = 39, FrameLabel = 43, SoundStreamHead2 = 45,
    DefineMorphShape = 46, DefineFont2 = 48, ExportAssets = 56, ImportAssets = 57, EnableDebugger = 58,
    DoInitAction = 59, DefineVideoStream = 60, DefineFontInfo2 = 62, EnableDebugger2 = 64, ScriptLimits = 65,
    SetTabIndex = 66, FileAttributes = 69, PlaceObject3 = 70, ImportAssets2 = 71, DefineFontAlignZones = 73,
    CSMTextSettings = 74, DefineFont3 = 75, Metadata = 77, DefineScalingGrid = 78, DoABC = 82, DefineShape4 = 83,
    DefineMorphShape2 = 84, DefineSceneAndFrameLabelData = 86, DefineBinaryData = 87, DefineFontName = 88,
    GfxExporterInfo = 1000, GfxDefineExternalImage = 1001, GfxFontTextureInfo = 1002, GfxDefineExternalGradient = 1003,
    GfxDefineGradientMap = 1004, GfxDefineCompactedFont = 1005, GfxDefineExternalSound = 1006,
    GfxDefineExternalStreamSound = 1007, GfxDefineSubImage = 1008, GfxDefineExternalImage2 = 1009,
}

public static class SwfTags
{
    public static bool Defines(SwfTagCode c) => c is SwfTagCode.DefineShape or SwfTagCode.DefineShape2 or SwfTagCode.DefineShape3
        or SwfTagCode.DefineShape4 or SwfTagCode.DefineSprite or SwfTagCode.DefineEditText or SwfTagCode.DefineText
        or SwfTagCode.DefineText2 or SwfTagCode.DefineButton or SwfTagCode.DefineButton2 or SwfTagCode.DefineFont
        or SwfTagCode.DefineFont2 or SwfTagCode.DefineFont3 or SwfTagCode.DefineMorphShape or SwfTagCode.DefineMorphShape2
        or SwfTagCode.DefineBits or SwfTagCode.DefineBitsJPEG2 or SwfTagCode.DefineBitsJPEG3 or SwfTagCode.DefineBitsLossless
        or SwfTagCode.DefineBitsLossless2 or SwfTagCode.DefineSound or SwfTagCode.DefineVideoStream or SwfTagCode.DefineBinaryData
        or SwfTagCode.GfxDefineExternalImage or SwfTagCode.GfxDefineExternalImage2 or SwfTagCode.GfxDefineSubImage
        or SwfTagCode.GfxDefineExternalSound or SwfTagCode.GfxDefineCompactedFont;

    public static bool IsShape(SwfTagCode c) => c is SwfTagCode.DefineShape or SwfTagCode.DefineShape2 or SwfTagCode.DefineShape3 or SwfTagCode.DefineShape4;
}

namespace ReLunacy.Engine.Ui;

/// <summary>One object on a timeline's display list at a frame.</summary>
public sealed class SwfDisplayObject
{
    public int Depth;
    public int CharacterId;
    public SwfMatrix Matrix = SwfMatrix.Identity;
    public SwfColorTransform ColorTransform = SwfColorTransform.Identity;
    public string? Name;
    public int? ClipDepth;
    public int Ratio;
    /// <summary>The PlaceObject tag that last set this object, the one an edit rewrites.</summary>
    public SwfTag? Source;
}

/// <summary>A movie's characters by id, what it exports (the controls AS2 instances with attachMovie) and imports,
/// and each timeline's frames.</summary>
public sealed class SwfLibrary
{
    public readonly SwfMovie Movie;
    public readonly Dictionary<int, SwfTag> Characters = [];
    /// <summary>Linkage name by character id.</summary>
    public readonly Dictionary<int, string> Exports = [];
    /// <summary>Imported characters: id → (movie, name).</summary>
    public readonly Dictionary<int, (string Url, string Name)> Imports = [];
    public readonly Dictionary<int, SwfExternalImage> ExternalImages = [];
    /// <summary>Sprites with a scaling grid: what lies outside the box keeps its size when the sprite is stretched.</summary>
    public readonly Dictionary<int, SwfRect> Grids = [];
    private readonly Dictionary<int, SwfShape?> _shapes = [];
    private readonly Dictionary<int, SwfFont?> _fonts = [];

    public SwfLibrary(SwfMovie movie)
    {
        Movie = movie;
        Refresh();
    }

    public void Refresh()
    {
        Characters.Clear();
        Exports.Clear();
        Imports.Clear();
        ExternalImages.Clear();
        Grids.Clear();
        _shapes.Clear();
        _fonts.Clear();
        foreach (var (t, _) in Movie.AllTags())
        {
            if (SwfTags.Defines(t.Kind) && t.CharacterId is { } id) Characters[id] = t;
            switch (t.Kind)
            {
                case SwfTagCode.ExportAssets:
                {
                    var r = new SwfReader(t.Body);
                    int n = r.U16();
                    for (int i = 0; i < n; i++) { int cid = r.U16(); Exports[cid] = r.CString(); }
                    break;
                }
                case SwfTagCode.ImportAssets or SwfTagCode.ImportAssets2:
                {
                    var r = new SwfReader(t.Body);
                    string url = r.CString();
                    if (t.Kind == SwfTagCode.ImportAssets2) { r.U8(); r.U8(); }
                    int n = r.U16();
                    for (int i = 0; i < n; i++) { int cid = r.U16(); Imports[cid] = (url, r.CString()); }
                    break;
                }
                case SwfTagCode.DefineScalingGrid:
                {
                    var r = new SwfReader(t.Body);
                    int cid = r.U16();
                    Grids[cid] = r.Rect();
                    break;
                }
                case SwfTagCode.GfxDefineExternalImage or SwfTagCode.GfxDefineExternalImage2:
                    var img = t.Kind == SwfTagCode.GfxDefineExternalImage ? SwfExternalImage.Parse(t.Body) : SwfExternalImage.Parse2(t.Body);
                    ExternalImages[img.Id] = img;
                    break;
            }
        }
    }

    public string Describe(int id)
    {
        string kind = Characters.TryGetValue(id, out var t) ? t.Name.Replace("Define", "") : Imports.ContainsKey(id) ? "Import" : "?";
        return Exports.TryGetValue(id, out var name) ? $"{name} ({kind} {id})" : $"{kind} {id}";
    }

    public SwfShape? Shape(int id)
    {
        if (_shapes.TryGetValue(id, out var s)) return s;
        s = null;
        if (Characters.TryGetValue(id, out var t))
        {
            try
            {
                if (SwfTags.IsShape(t.Kind)) s = SwfShape.Parse(t);
                else if (t.Kind is SwfTagCode.DefineMorphShape or SwfTagCode.DefineMorphShape2) s = SwfShape.ParseMorph(t);
            }
            catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException) { s = null; }
        }
        _shapes[id] = s;
        return s;
    }

    public SwfFont? Font(int id)
    {
        if (_fonts.TryGetValue(id, out var f)) return f;
        f = null;
        if (Characters.TryGetValue(id, out var t) && t.Kind is SwfTagCode.DefineFont2 or SwfTagCode.DefineFont3)
        {
            try { f = SwfFont.Parse(t); }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException) { }
        }
        return _fonts[id] = f;
    }

    /// <summary>The character exported under a name, any letter case.</summary>
    public int? ByExport(string name)
    {
        foreach (var (id, n) in Exports) if (n.Equals(name, StringComparison.OrdinalIgnoreCase)) return id;
        return null;
    }

    public void InvalidateShape(int id) => _shapes.Remove(id);

    /// <summary>The root timeline (id 0) or a sprite's.</summary>
    public List<SwfTag> Timeline(int spriteId) =>
        spriteId == 0 ? Movie.Tags : Characters.TryGetValue(spriteId, out var t) && t.Children != null ? t.Children : [];

    public static int FrameCount(List<SwfTag> timeline) => Math.Max(1, timeline.Count(t => t.Kind == SwfTagCode.ShowFrame));

    /// <summary>Frame labels: frame index → label.</summary>
    public static List<(int Frame, string Label)> Labels(List<SwfTag> timeline)
    {
        var list = new List<(int, string)>();
        int frame = 0;
        foreach (var t in timeline)
        {
            if (t.Kind == SwfTagCode.ShowFrame) frame++;
            else if (t.Kind == SwfTagCode.FrameLabel) list.Add((frame, new SwfReader(t.Body).CString()));
        }
        return list;
    }

    /// <summary>Plays a timeline from its start up to and including <paramref name="frame"/>.</summary>
    public static SortedDictionary<int, SwfDisplayObject> DisplayList(List<SwfTag> timeline, int frame)
    {
        var list = new SortedDictionary<int, SwfDisplayObject>();
        int current = 0;
        foreach (var t in timeline)
        {
            if (t.Kind == SwfTagCode.ShowFrame)
            {
                if (current++ == frame) break;
                continue;
            }
            if (SwfPlace.IsPlace(t))
            {
                var p = SwfPlace.Parse(t);
                list.TryGetValue(p.Depth, out var o);
                if (p.CharacterId is { } cid && (o == null || !p.Move || o.CharacterId != cid))
                {
                    var fresh = new SwfDisplayObject { Depth = p.Depth, CharacterId = cid };
                    if (o != null && p.Move) { fresh.Matrix = o.Matrix; fresh.ColorTransform = o.ColorTransform; fresh.Name = o.Name; fresh.ClipDepth = o.ClipDepth; }
                    o = list[p.Depth] = fresh;
                }
                if (o == null) continue;
                if (p.Matrix is { } m) o.Matrix = m;
                if (p.ColorTransform is { } c) o.ColorTransform = c;
                if (p.Name != null) o.Name = p.Name;
                if (p.ClipDepth != null) o.ClipDepth = p.ClipDepth;
                if (p.Ratio is { } ratio) o.Ratio = ratio;
                o.Source = t;
            }
            else if (t.Kind == SwfTagCode.RemoveObject2) list.Remove(new SwfReader(t.Body).U16());
            else if (t.Kind == SwfTagCode.RemoveObject) list.Remove(new SwfReader(t.Body, 2).U16());
        }
        return list;
    }

    /// <summary>Where in a timeline the given frame's tags end (the index of its ShowFrame), so tags added to the
    /// frame go just before it.</summary>
    public static int FrameEnd(List<SwfTag> timeline, int frame)
    {
        int current = 0;
        for (int i = 0; i < timeline.Count; i++)
            if (timeline[i].Kind == SwfTagCode.ShowFrame && current++ == frame) return i;
        int end = timeline.FindLastIndex(t => t.Kind == SwfTagCode.End);
        return end < 0 ? timeline.Count : end;
    }

    /// <summary>The ActionScript tags a timeline runs on a frame.</summary>
    public static List<SwfTag> FrameActions(List<SwfTag> timeline, int frame)
    {
        var list = new List<SwfTag>();
        int current = 0;
        foreach (var t in timeline)
        {
            if (t.Kind == SwfTagCode.ShowFrame) { if (current++ == frame) break; continue; }
            if (current == frame && t.Kind == SwfTagCode.DoAction) list.Add(t);
        }
        return list;
    }

    /// <summary>A character's bounds in its own space (twips), following sprites one display list deep at frame 0.</summary>
    public SwfRect? Bounds(int id, int depth = 0)
    {
        if (Shape(id) is { } s) return s.Bounds;
        if (!Characters.TryGetValue(id, out var t)) return null;
        if (t.Kind == SwfTagCode.DefineEditText) return SwfEditText.Parse(t.Body).Bounds;
        if (t.Kind is SwfTagCode.DefineText or SwfTagCode.DefineText2) return new SwfReader(t.Body, 2).Rect();
        if (t.Kind != SwfTagCode.DefineSprite || depth > 8) return null;
        SwfRect? total = null;
        foreach (var o in DisplayList(t.Children!, 0).Values)
        {
            if (Bounds(o.CharacterId, depth + 1) is not { } b) continue;
            var tb = Transform(b, o.Matrix);
            total = total is { } u ? new SwfRect(Math.Min(u.XMin, tb.XMin), Math.Max(u.XMax, tb.XMax), Math.Min(u.YMin, tb.YMin), Math.Max(u.YMax, tb.YMax)) : tb;
        }
        return total;
    }

    public static SwfRect Transform(SwfRect r, SwfMatrix m)
    {
        var mm = m.ToMatrix3x2();
        var pts = new[] { new System.Numerics.Vector2(r.XMin, r.YMin), new(r.XMax, r.YMin), new(r.XMin, r.YMax), new(r.XMax, r.YMax) }
            .Select(p => System.Numerics.Vector2.Transform(p, mm)).ToArray();
        return new SwfRect((int)pts.Min(p => p.X), (int)pts.Max(p => p.X), (int)pts.Min(p => p.Y), (int)pts.Max(p => p.Y));
    }
}

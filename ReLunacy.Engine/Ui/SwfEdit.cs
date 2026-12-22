namespace ReLunacy.Engine.Ui;

/// <summary>Adds to a movie: symbols, text fields, rectangles, images, linkage names and scripts, with every
/// definition kept ahead of what uses it, as the player reads a movie from its start.</summary>
public static class SwfEdit
{
    public static int FreeId(SwfMovie movie)
    {
        int max = 0;
        foreach (var (t, _) in movie.AllTags())
        {
            if (SwfTags.Defines(t.Kind) && t.CharacterId is { } id) max = Math.Max(max, id);
            if (t.Kind is not (SwfTagCode.ImportAssets or SwfTagCode.ImportAssets2)) continue;
            var r = new SwfReader(t.Body);
            r.CString();
            if (t.Kind == SwfTagCode.ImportAssets2) r.U16();
            for (int n = r.U16(); n > 0; n--) { max = Math.Max(max, r.U16()); r.CString(); }
        }
        return max < 0xFFFF ? max + 1 : throw new InvalidDataException("The movie has no character id left.");
    }

    /// <summary>Where new definitions and scripts go: ahead of the first frame's end.</summary>
    private static int DefinitionsEnd(SwfMovie movie)
    {
        int i = movie.Tags.FindIndex(t => t.Kind is SwfTagCode.ShowFrame or SwfTagCode.End || SwfPlace.IsPlace(t) || t.Kind == SwfTagCode.DoAction);
        return i < 0 ? movie.Tags.Count : i;
    }

    private static int Define(SwfMovie movie, SwfTag tag)
    {
        movie.Tags.Insert(DefinitionsEnd(movie), tag);
        return tag.CharacterId!.Value;
    }

    /// <summary>An empty movie: one frame, nothing on it.</summary>
    public static SwfMovie NewMovie(int width, int height, float fps) => new()
    {
        Signature = "GFX", Version = 8, Stage = new SwfRect(0, width * 20, 0, height * 20), FrameRate = (ushort)(fps * 256), FrameCount = 1,
        Tags =
        [
            new SwfTag { Code = (int)SwfTagCode.FileAttributes, Body = [0, 0, 0, 0] },
            new SwfTag { Code = (int)SwfTagCode.SetBackgroundColor, Body = [0, 0, 0] },
            new SwfTag { Code = (int)SwfTagCode.ShowFrame },
            new SwfTag { Code = (int)SwfTagCode.End },
        ],
    };

    /// <summary>An empty movie clip symbol with one frame.</summary>
    public static int NewSprite(SwfMovie movie, string? export)
    {
        int id = FreeId(movie);
        Define(movie, new SwfTag
        {
            Code = (int)SwfTagCode.DefineSprite, Body = [(byte)id, (byte)(id >> 8), 1, 0], LongHeader = true,
            Children = [new SwfTag { Code = (int)SwfTagCode.ShowFrame }, new SwfTag { Code = (int)SwfTagCode.End }],
        });
        if (!string.IsNullOrWhiteSpace(export)) SetExport(movie, id, export);
        return id;
    }

    /// <summary>The movie's own "$EB" font (imported from the font library), imported when it isn't yet.</summary>
    private static int MenuFont(SwfMovie movie, SwfLibrary library)
    {
        foreach (var (key, import) in library.Imports) if (import.Name.Equals("$EB", StringComparison.OrdinalIgnoreCase)) return key;
        int id = FreeId(movie);
        var w = new SwfWriter();
        w.CString("gfxfontlib.swf");
        w.U8(1);
        w.U8(0);
        w.U16(1);
        w.U16(id);
        w.CString("$EB");
        int at = movie.Tags.FindIndex(t => SwfTags.Defines(t.Kind));
        movie.Tags.Insert(at < 0 ? DefinitionsEnd(movie) : at, new SwfTag { Code = (int)SwfTagCode.ImportAssets2, Body = w.ToArray(), LongHeader = true });
        return id;
    }

    public static int NewTextField(SwfMovie movie, SwfLibrary library, string text, int width, int height, float size)
    {
        int font = MenuFont(movie, library);
        int id = FreeId(movie);
        var e = new SwfEditText
        {
            Id = id, Bounds = new SwfRect(0, width * 20, 0, height * 20), FontId = font, FontHeight = (int)(size * 20), Color = new SwfColor(255, 255, 255, 255),
            InitialText = text, ReadOnly = true, NoSelect = true, HasLayout = true, UseOutlines = true,
        };
        return Define(movie, new SwfTag { Code = (int)SwfTagCode.DefineEditText, Body = e.Write(), LongHeader = true });
    }

    public static int NewRectangle(SwfMovie movie, int width, int height, SwfColor colour)
    {
        int id = FreeId(movie);
        return Define(movie, Rectangle(id, width * 20, height * 20, colour));
    }

    /// <summary>A one-colour rectangle's definition, its size in twips.</summary>
    public static SwfTag Rectangle(int id, int width, int height, SwfColor colour) => Rectangle(id, width, height, w => { w.U8(0); w.Rgba(colour); });

    /// <summary>A shape's size and colour when it is a rectangle <see cref="NewRectangle"/> made.</summary>
    public static (int Width, int Height, SwfColor Colour)? SolidRectangle(SwfTag tag)
    {
        if (tag.Kind != SwfTagCode.DefineShape3) return null;
        var r = new SwfReader(tag.Body);
        int id = r.U16();
        var box = r.Rect();
        if (r.U8() != 1 || r.U8() != 0) return null;
        var colour = r.Rgba();
        return Rectangle(id, box.Width, box.Height, colour).Body.AsSpan().SequenceEqual(tag.Body) ? (box.Width, box.Height, colour) : null;
    }

    /// <summary>A picture the movie loads from <paramref name="file"/> beside it, as a shape the size of the picture.</summary>
    public static int NewImage(SwfMovie movie, string file, int width, int height)
    {
        int bitmap = FreeId(movie);
        byte[] name = System.Text.Encoding.UTF8.GetBytes(file);
        var w = new SwfWriter();
        w.U16(bitmap);
        w.U16(13);
        w.U16(width);
        w.U16(height);
        w.U8(name.Length);
        w.Bytes(name);
        w.U8(name.Length);
        w.Bytes(name);
        Define(movie, new SwfTag { Code = (int)SwfTagCode.GfxDefineExternalImage, Body = w.ToArray(), LongHeader = true });
        return Define(movie, Rectangle(FreeId(movie), width * 20, height * 20, f =>
        {
            f.U8(0x41);
            f.U16(bitmap);
            f.Matrix(SwfMatrix.Identity with { ScaleX = 20, ScaleY = 20 });
        }));
    }

    /// <summary>DefineShape3: one filled rectangle from (0, 0).</summary>
    private static SwfTag Rectangle(int id, int width, int height, Action<SwfWriter> fill)
    {
        var s = new SwfWriter();
        s.U16(id);
        s.Rect(new SwfRect(0, width, 0, height));
        s.U8(1);
        fill(s);
        s.U8(0);
        s.UB(4, 1);
        s.UB(4, 0);
        s.UB(1, 0);
        s.UB(5, 0b00101);
        s.UB(5, 1);
        s.SB(1, 0);
        s.SB(1, 0);
        s.UB(1, 1);
        foreach (var (dx, dy) in new[] { (width, 0), (0, height), (-width, 0), (0, -height) })
        {
            int bits = Math.Max(2, SwfWriter.SignedBits(dx, dy));
            s.UB(1, 1);
            s.UB(1, 1);
            s.UB(4, (uint)(bits - 2));
            s.UB(1, 0);
            s.UB(1, dx == 0 ? 1u : 0u);
            s.SB(bits, dx == 0 ? dy : dx);
        }
        s.UB(6, 0);
        return new SwfTag { Code = (int)SwfTagCode.DefineShape3, Body = s.ToArray(), LongHeader = true };
    }

    /// <summary>32-bit uncompressed .tga, top row first, as the game's own pictures are.</summary>
    public static byte[] Tga(SwfBitmap bitmap)
    {
        var file = new byte[18 + bitmap.Rgba.Length];
        file[2] = 2;
        file[12] = (byte)bitmap.Width;
        file[13] = (byte)(bitmap.Width >> 8);
        file[14] = (byte)bitmap.Height;
        file[15] = (byte)(bitmap.Height >> 8);
        file[16] = 32;
        file[17] = 0x28;
        for (int i = 0; i < bitmap.Rgba.Length; i += 4)
        {
            file[18 + i] = bitmap.Rgba[i + 2];
            file[19 + i] = bitmap.Rgba[i + 1];
            file[20 + i] = bitmap.Rgba[i];
            file[21 + i] = bitmap.Rgba[i + 3];
        }
        return file;
    }

    /// <summary>Sets a symbol's linkage name (what attachMovie takes); null or empty takes it away.</summary>
    public static void SetExport(SwfMovie movie, int id, string? name)
    {
        bool set = string.IsNullOrWhiteSpace(name);
        foreach (var tag in movie.Tags.Where(t => t.Kind == SwfTagCode.ExportAssets).ToList())
        {
            var r = new SwfReader(tag.Body);
            var list = new List<(int Id, string Name)>();
            for (int n = r.U16(); n > 0; n--) list.Add((r.U16(), r.CString()));
            if (!list.Any(e => e.Id == id)) continue;
            list = list.Where(e => e.Id != id || !set).Select(e => e.Id == id ? (id, name!) : e).ToList();
            set = true;
            if (list.Count == 0) { movie.Tags.Remove(tag); continue; }
            var w = new SwfWriter();
            w.U16(list.Count);
            foreach (var e in list) { w.U16(e.Id); w.CString(e.Name); }
            tag.Body = w.ToArray();
        }
        if (set) return;
        var one = new SwfWriter();
        one.U16(1);
        one.U16(id);
        one.CString(name!);
        int after = movie.Tags.FindIndex(t => t.CharacterId == id && SwfTags.Defines(t.Kind));
        movie.Tags.Insert(after < 0 ? DefinitionsEnd(movie) : after + 1, new SwfTag { Code = (int)SwfTagCode.ExportAssets, Body = one.ToArray() });
    }

    /// <summary>Gives a symbol a class script, run once before the movie's first frame.</summary>
    public static SwfTag AddClass(SwfMovie movie, int id, string source)
    {
        var tag = new SwfTag { Code = (int)SwfTagCode.DoInitAction, Body = [(byte)id, (byte)(id >> 8), .. As2Compiler.Compile(source)], LongHeader = true };
        movie.Tags.Insert(DefinitionsEnd(movie), tag);
        return tag;
    }

    /// <summary>Adds an instance of a symbol to a frame, above what is there. False when the symbol holds the timeline
    /// it would go on.</summary>
    public static SwfTag? AddInstance(SwfMovie movie, SwfLibrary library, int timelineId, int frame, int characterId, SwfMatrix matrix, string? name)
    {
        if (timelineId != 0 && Uses(library, characterId, timelineId, [])) return null;
        var timeline = library.Timeline(timelineId);
        var list = SwfLibrary.DisplayList(timeline, frame);
        int depth = 1;
        // Above every depth any frame uses, so a later frame doesn't replace it.
        foreach (var t in timeline) if (SwfPlace.IsPlace(t)) depth = Math.Max(depth, SwfPlace.Parse(t).Depth + 1);
        if (list.Count > 0) depth = Math.Max(depth, list.Keys.Max() + 1);
        var tag = new SwfPlace { Depth = depth, CharacterId = characterId, Matrix = matrix, Name = name }.ToTag();
        timeline.Insert(SwfLibrary.FrameEnd(timeline, frame), tag);
        if (timelineId != 0) MoveBefore(movie, library, characterId, timelineId);
        return tag;
    }

    private static IEnumerable<int> Needs(SwfLibrary library, int id)
    {
        if (!library.Characters.TryGetValue(id, out var tag)) yield break;
        if (tag.Children != null)
            foreach (var c in tag.Children) if (SwfPlace.IsPlace(c) && SwfPlace.Parse(c).CharacterId is { } child) yield return child;
        if (library.Shape(id) is { } shape)
            foreach (var (style, _) in shape.Fills) if (style.Kind == SwfFillKind.Bitmap) yield return style.BitmapId;
        if (tag.Kind == SwfTagCode.DefineEditText && SwfEditText.Parse(tag.Body).FontId is { } font) yield return font;
    }

    /// <summary>Whether a symbol holds another, at any depth.</summary>
    public static bool Uses(SwfLibrary library, int id, int other, HashSet<int> seen)
    {
        if (id == other) return true;
        if (!seen.Add(id)) return false;
        return Needs(library, id).Any(n => Uses(library, n, other, seen));
    }

    /// <summary>Puts a symbol's definition, and those it needs, ahead of another's.</summary>
    private static void MoveBefore(SwfMovie movie, SwfLibrary library, int id, int before)
    {
        int at = movie.Tags.FindIndex(t => t.Kind == SwfTagCode.DefineSprite && t.CharacterId == before);
        int own = movie.Tags.FindIndex(t => SwfTags.Defines(t.Kind) && t.CharacterId == id);
        if (at < 0) return;
        if (own > at)
        {
            var tag = movie.Tags[own];
            movie.Tags.RemoveAt(own);
            movie.Tags.Insert(at, tag);
        }
        foreach (int need in Needs(library, id).Distinct().ToList()) MoveBefore(movie, library, need, id);
        // An import a font needs must come first too.
        if (own >= 0 || !library.Imports.ContainsKey(id)) return;
        int import = movie.Tags.FindIndex(t => t.Kind is SwfTagCode.ImportAssets or SwfTagCode.ImportAssets2 && Imports(t, id));
        if (import <= at) return;
        var moved = movie.Tags[import];
        movie.Tags.RemoveAt(import);
        movie.Tags.Insert(at, moved);
    }

    private static bool Imports(SwfTag t, int id)
    {
        var r = new SwfReader(t.Body);
        r.CString();
        if (t.Kind == SwfTagCode.ImportAssets2) r.U16();
        for (int n = r.U16(); n > 0; n--) { if (r.U16() == id) return true; r.CString(); }
        return false;
    }

    /// <summary>Takes a depth off a timeline from a frame on: the placement itself when it starts there.</summary>
    public static void Remove(List<SwfTag> timeline, int frame, int depth)
    {
        int end = SwfLibrary.FrameEnd(timeline, frame), start = end;
        while (start > 0 && timeline[start - 1].Kind != SwfTagCode.ShowFrame) start--;
        bool placedHere = false;
        for (int i = end - 1; i >= start; i--)
        {
            if (!SwfPlace.IsPlace(timeline[i]) || SwfPlace.Parse(timeline[i]) is not { } p || p.Depth != depth) continue;
            placedHere |= p.CharacterId != null && !p.Move;
            timeline.RemoveAt(i);
        }
        if (!placedHere)
        {
            timeline.Insert(end = SwfLibrary.FrameEnd(timeline, frame), new SwfTag { Code = (int)SwfTagCode.RemoveObject2, Body = [(byte)depth, (byte)(depth >> 8)] });
        }
        // Later moves and removals of that instance go with it, up to the next one put on the depth.
        for (int i = placedHere ? SwfLibrary.FrameEnd(timeline, frame) : end + 1; i < timeline.Count; i++)
        {
            if (timeline[i].Kind == SwfTagCode.RemoveObject2 && (timeline[i].Body[0] | timeline[i].Body[1] << 8) == depth) { timeline.RemoveAt(i); break; }
            if (!SwfPlace.IsPlace(timeline[i]) || SwfPlace.Parse(timeline[i]) is not { } p || p.Depth != depth) continue;
            if (p.CharacterId != null && !p.Move) break;
            timeline.RemoveAt(i--);
        }
    }

    /// <summary>Exchanges two depths on a whole timeline.</summary>
    public static void SwapDepths(List<SwfTag> timeline, int a, int b)
    {
        int Other(int d) => d == a ? b : d == b ? a : d;
        foreach (var t in timeline)
        {
            if (SwfPlace.IsPlace(t))
            {
                var p = SwfPlace.Parse(t);
                if (Other(p.Depth) == p.Depth) continue;
                p.Depth = Other(p.Depth);
                p.WriteInto(t);
            }
            else if (t.Kind is SwfTagCode.RemoveObject2 or SwfTagCode.RemoveObject)
            {
                int o = t.Kind == SwfTagCode.RemoveObject ? 2 : 0, d = Other(t.Body[o] | t.Body[o + 1] << 8);
                t.Body[o] = (byte)d;
                t.Body[o + 1] = (byte)(d >> 8);
            }
        }
    }

    /// <summary>Adds an empty script to a frame, or returns the one it has.</summary>
    public static SwfTag FrameScript(List<SwfTag> timeline, int frame)
    {
        if (SwfLibrary.FrameActions(timeline, frame).FirstOrDefault(t => t.Kind == SwfTagCode.DoAction) is { } has) return has;
        var tag = new SwfTag { Code = (int)SwfTagCode.DoAction, Body = [0] };
        timeline.Insert(SwfLibrary.FrameEnd(timeline, frame), tag);
        return tag;
    }
}

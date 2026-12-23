using System.Globalization;
using System.Numerics;

namespace ReLunacy.Engine.Ui;

/// <summary>What the preview asks the editor for, in place of the game.</summary>
public sealed class MoviePlayerHost
{
    /// <summary>A character's bitmap in a movie's library.</summary>
    public required Func<SwfLibrary, int, SwfBitmap?> Bitmap { get; init; }
    /// <summary>Another movie of the game, by file name.</summary>
    public required Func<string, SwfLibrary?> OpenMovie { get; init; }
    /// <summary>An img:// picture, by name.</summary>
    public Func<string, SwfBitmap?> Image { get; init; } = _ => null;
    /// <summary>A text tag in the game's language.</summary>
    public Func<string, string?> Localize { get; init; } = _ => null;
    /// <summary>Answers an FSCommand the player doesn't know; false when it doesn't either.</summary>
    public Func<string, string, bool> Command { get; init; } = (_, _) => false;
    /// <summary>The installed mods, for a movie that asks the LunaSDK loader.</summary>
    public Func<IReadOnlyList<UiModInfo>>? Mods { get; init; }
}

/// <summary>Something on the stage: a placed character, a text field or a movie clip.</summary>
public abstract class DisplayNode : AsObject
{
    protected readonly As2Vm Vm;
    public string Name = "";
    public int Depth;
    public MovieClip? Parent;
    public bool Removed;
    public bool Visible = true;
    public SwfColorTransform Color = SwfColorTransform.Identity;
    /// <summary>The PlaceObject tag that put it here, when a timeline did.</summary>
    public SwfTag? Source;
    /// <summary>A script moved it, so its timeline no longer does.</summary>
    internal bool Taken;
    /// <summary>It masks the depths up to this one.</summary>
    internal int? ClipUntil;
    /// <summary>The script lines that set a value of it, the last one last, and the one that made it.</summary>
    internal readonly Dictionary<string, List<ScriptWrite>> Writes = [];
    internal ScriptWrite? Made;

    internal void Note(string property)
    {
        if (Vm.Running() is not { } write) return;
        if (!Writes.TryGetValue(property, out var list)) Writes[property] = list = [];
        list.RemoveAll(w => w.Stack.AsSpan().SequenceEqual(write.Stack));
        list.Add(write);
        if (list.Count > 8) list.RemoveAt(0);
    }

    private double _x, _y, _scaleX = 100, _scaleY = 100, _rotation, _skew;

    protected DisplayNode(As2Vm vm, AsObject proto, MovieClip? parent) : base(proto)
    {
        Vm = vm;
        Parent = parent;
    }

    public string Path => Parent == null ? "_level0" : $"{Parent.Path}.{Name}";
    public override string Describe(As2Vm vm) => Path;

    public Matrix3x2 Matrix
    {
        get
        {
            double r = _rotation * Math.PI / 180, s = r + _skew * Math.PI / 180;
            return new Matrix3x2((float)(_scaleX / 100 * Math.Cos(r)), (float)(_scaleX / 100 * Math.Sin(r)), (float)(-_scaleY / 100 * Math.Sin(s)), (float)(_scaleY / 100 * Math.Cos(s)), (float)(_x * 20), (float)(_y * 20));
        }
        set
        {
            _x = value.M31 / 20;
            _y = value.M32 / 20;
            _rotation = Math.Atan2(value.M12, value.M11) * 180 / Math.PI;
            _scaleX = Math.Sqrt((double)value.M11 * value.M11 + (double)value.M12 * value.M12) * 100;
            _scaleY = Math.Sqrt((double)value.M21 * value.M21 + (double)value.M22 * value.M22) * 100;
            _skew = value.M21 == 0 && value.M22 == 0 ? 0 : Math.Atan2(-value.M21, value.M22) * 180 / Math.PI - _rotation;
        }
    }

    public Matrix3x2 GlobalMatrix() => Parent == null ? Matrix : Matrix * Parent.GlobalMatrix();
    public void SetPosition(double x, double y) { _x = x; _y = y; }

    /// <summary>What it covers in its own space, twips; null when it draws nothing.</summary>
    public abstract SwfRect? LocalBounds();

    private SwfHit? Box() => LocalBounds() is { } b ? SwfHit.Of(this, b, Matrix) : null;

    /// <summary>How far the left and top of a text field sit from its origin: its _x and _y count from there.</summary>
    protected virtual Vector2 Origin => Vector2.Zero;

    protected static double Rounded(double v) => Math.Round(v * 20) / 20;

    public override bool TryGetBuiltin(As2Vm vm, string name, out object? value)
    {
        value = name switch
        {
            "_x" => Rounded(_x + Origin.X / 20), "_y" => Rounded(_y + Origin.Y / 20), "_xscale" => _scaleX, "_yscale" => _scaleY, "_rotation" => _rotation,
            "_alpha" => Math.Round(Color.MulA / 2.56, 4), "_visible" => Visible, "_name" => Name, "_parent" => (object?)Parent ?? AsUndefined.Value,
            "_width" => Box() is { } b ? Rounded((b.Max.X - b.Min.X) / 20) : 0.0, "_height" => Box() is { } b ? Rounded((b.Max.Y - b.Min.Y) / 20) : 0.0,
            "_target" => "/" + Path.Replace("_level0.", "").Replace('.', '/'), "_url" => "", "_quality" => "HIGH", "_xmouse" or "_ymouse" => 0.0,
            _ => null,
        };
        return value != null;
    }

    public override bool TrySetBuiltin(As2Vm vm, string name, object? value)
    {
        if (name.Length < 2 || name[0] != '_') return false;
        double n = vm.Number(value);
        bool ok = double.IsFinite(n);
        switch (name)
        {
            case "_x": if (ok) _x = n - Origin.X / 20; break;
            case "_y": if (ok) _y = n - Origin.Y / 20; break;
            case "_xscale": if (ok) _scaleX = n; break;
            case "_yscale": if (ok) _scaleY = n; break;
            case "_rotation": if (ok) _rotation = Math.IEEERemainder(n, 360); break;
            case "_alpha": if (ok) Color = Color with { MulA = (int)Math.Round(Math.Clamp(n, -1000, 1000) * 2.56) }; Note(name); return true;
            case "_visible": Visible = As2Vm.Bool(value); return true;
            case "_name": Name = vm.String(value); return true;
            case "_width" when ok: SetSize(n, true); break;
            case "_height" when ok: SetSize(n, false); break;
            case "_width" or "_height" or "_parent" or "_target" or "_url" or "_xmouse" or "_ymouse" or "_quality" or "_currentframe" or "_totalframes": return true;
            default: return false;
        }
        Taken = true;
        if (ok) Note(name);
        return true;
    }

    protected virtual void SetSize(double pixels, bool wide)
    {
        if (LocalBounds() is not { } b) return;
        double own = (wide ? b.Width : b.Height) / 20.0;
        if (own <= 0) return;
        // Turned sideways, a clip's width is its height's doing; the menus only size upright clips.
        if (wide) _scaleX = pixels / own * 100; else _scaleY = pixels / own * 100;
    }

    public void Remove()
    {
        if (Parent == null || Removed) return;
        Parent.Drop(this);
    }

    internal virtual void Leave() => Removed = true;

    public abstract void Draw(SwfScene scene, Matrix3x2 m, SwfColorTransform cx, MoviePlayer player);
}

/// <summary>A shape, picture or static text a timeline placed: scripts can't reach it.</summary>
public sealed class CharacterNode(As2Vm vm, MovieClip parent, SwfLibrary library, int id) : DisplayNode(vm, vm.ObjectProto, parent)
{
    public readonly SwfLibrary Library = library;
    public readonly int CharacterId = id;

    public override SwfRect? LocalBounds() => Library.Bounds(CharacterId);

    public override void Draw(SwfScene scene, Matrix3x2 m, SwfColorTransform cx, MoviePlayer player)
    {
        if (Library.Shape(CharacterId) is { } shape) scene.Shape(shape, m, cx, id => player.Host.Bitmap(Library, id));
        else if (player.Host.Bitmap(Library, CharacterId) is { } bmp) scene.Bitmap(bmp, m, cx);
    }
}

public sealed class TextField : DisplayNode
{
    private SwfRect _box;
    private string _text = "";
    private List<SwfTextStyle> _styles = [];
    private SwfTextLayout? _layout;
    private bool _wordWrap, _multiline;
    private string _autoSize = "none";
    private SwfTextStyle _newStyle;
    public readonly Dictionary<char, SwfTextLayout.SwfTextImage> Images = [];
    public readonly string Variable = "";
    public readonly int CharacterId = -1;
    public bool Border, Background;
    public Vector4 BorderColor = new(0, 0, 0, 1), BackgroundColor = new(1, 1, 1, 1);

    public TextField(As2Vm vm, MovieClip parent, SwfRect box) : base(vm, vm.TextFieldProto, parent)
    {
        _box = box;
        _newStyle = new SwfTextStyle { Font = vm.Player.Fonts.Default, FontName = "$EB", Size = 12 };
    }

    public TextField(As2Vm vm, MovieClip parent, SwfEditText e, SwfLibrary library, int id) : this(vm, parent, e.Bounds)
    {
        CharacterId = id;
        _wordWrap = e.WordWrap;
        _multiline = e.Multiline;
        Variable = e.VariableName;
        Border = e.Border;
        _newStyle = SwfRenderer.StyleOf(e, library, vm.Player.Fonts);
        if (e.AutoSize) _autoSize = e.Align switch { 1 => "right", 2 => "center", _ => "left" };
        Text = e.PlainText;
    }

    protected override Vector2 Origin => new(_box.XMin, _box.YMin);
    public override SwfRect? LocalBounds() { _ = Layout; return _box; }
    public SwfTextStyle NewStyle { get => _newStyle; set => _newStyle = value; }
    public SwfTextStyle StyleAt(int i) => i >= 0 && i < _styles.Count ? _styles[i] : _newStyle;

    public string Text
    {
        get => _text;
        set
        {
            _text = value.Replace("\r\n", "\n").Replace('\r', '\n');
            _styles = Enumerable.Repeat(_newStyle, _text.Length).ToList();
            Invalidate();
        }
    }

    public void Invalidate() => _layout = null;

    public void Format(int from, int to, Func<SwfTextStyle, SwfTextStyle> change)
    {
        if (from <= 0 && to >= _text.Length) _newStyle = change(_newStyle);
        for (int i = Math.Max(0, from); i < Math.Min(to, _styles.Count); i++) _styles[i] = change(_styles[i]);
        Invalidate();
    }

    public SwfTextLayout Layout
    {
        get
        {
            if (_layout != null) return _layout;
            bool wrap = _wordWrap;
            _layout = SwfTextLayout.Build(_text, StyleAt, _box, wrap, _multiline, Images);
            if (_autoSize == "none") return _layout;
            int height = (int)(_layout.Height + 2 * SwfTextLayout.Gutter);
            var box = _box with { YMax = _box.YMin + height };
            if (!wrap)
            {
                int width = (int)(_layout.Width + 2 * SwfTextLayout.Gutter);
                box = _autoSize switch
                {
                    "right" => box with { XMin = _box.XMax - width },
                    "center" => box with { XMin = (_box.XMin + _box.XMax - width) / 2, XMax = (_box.XMin + _box.XMax + width) / 2 },
                    _ => box with { XMax = _box.XMin + width },
                };
            }
            if (box != _box)
            {
                _box = box;
                _layout = SwfTextLayout.Build(_text, StyleAt, _box, wrap, _multiline, Images);
            }
            return _layout;
        }
    }

    protected override void SetSize(double pixels, bool wide)
    {
        _box = wide ? _box with { XMax = _box.XMin + (int)(pixels * 20) } : _box with { YMax = _box.YMin + (int)(pixels * 20) };
        Invalidate();
    }

    public override bool TryGetBuiltin(As2Vm vm, string name, out object? value)
    {
        value = name switch
        {
            "text" or "htmlText" => _text, "length" => (double)_text.Length, "textWidth" => Math.Round(Layout.Width / 20.0), "textHeight" => Math.Round(Layout.Height / 20.0),
            "autoSize" => _autoSize, "wordWrap" => _wordWrap, "multiline" => _multiline, "border" => Border, "background" => Background,
            "textColor" => (double)((int)(_newStyle.Color.X * 255) << 16 | (int)(_newStyle.Color.Y * 255) << 8 | (int)(_newStyle.Color.Z * 255)),
            "scroll" => 1.0, "maxscroll" => 1.0, "bottomScroll" or "numLines" => (double)Layout.Lines, _ => null,
        };
        return value != null || base.TryGetBuiltin(vm, name, out value);
    }

    public override bool TrySetBuiltin(As2Vm vm, string name, object? value)
    {
        switch (name)
        {
            case "text": Text = vm.String(value); return true;
            case "htmlText": Text = new SwfEditText { Html = true, InitialText = vm.String(value) }.PlainText; return true;
            case "autoSize": _autoSize = value is bool b ? b ? "left" : "none" : vm.String(value).ToLowerInvariant(); Invalidate(); return true;
            case "wordWrap": _wordWrap = As2Vm.Bool(value); Invalidate(); return true;
            case "multiline": _multiline = As2Vm.Bool(value); Invalidate(); return true;
            case "border": Border = As2Vm.Bool(value); return true;
            case "background": Background = As2Vm.Bool(value); return true;
            case "textColor": Format(0, int.MaxValue, s => s with { Color = Rgb(vm.Int(value)) }); return true;
            case "borderColor": BorderColor = Rgb(vm.Int(value)); return true;
            case "backgroundColor": BackgroundColor = Rgb(vm.Int(value)); return true;
            case "scroll" or "maxscroll" or "bottomScroll" or "textWidth" or "textHeight" or "length": return true;
        }
        return base.TrySetBuiltin(vm, name, value);
    }

    private static Vector4 Rgb(int c) => new((c >> 16 & 255) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f, 1);

    /// <summary>A field bound to a variable shows its value.</summary>
    internal void Follow()
    {
        if (Variable.Length == 0 || Parent == null || Vm.Resolve(Variable, Parent) is not { } v || v is AsUndefined) return;
        string s = Vm.String(v);
        if (s != _text) Text = s;
    }

    public override void Draw(SwfScene scene, Matrix3x2 m, SwfColorTransform cx, MoviePlayer player)
    {
        var layout = Layout;
        if (Background) scene.Rectangle(_box, m, cx.Apply(BackgroundColor));
        if (_text.Length == 0) return;
        if (Slots.GetValueOrDefault("filters")?.Value is AsArray { Items: [AsObject { ClassName: "DropShadowFilter" } shadow, ..] })
        {
            double distance = Vm.Number(shadow.Get(Vm, "distance")), angle = Vm.Number(shadow.Get(Vm, "angle")) * Math.PI / 180;
            if (double.IsFinite(distance + angle))
            {
                var offset = Matrix3x2.CreateTranslation((float)(Math.Cos(angle) * distance * 20), (float)(Math.Sin(angle) * distance * 20));
                double alpha = Vm.Number(shadow.Get(Vm, "alpha"));
                scene.Text(layout, offset * m, cx, Rgb(Vm.Int(shadow.Get(Vm, "color"))) with { W = double.IsFinite(alpha) ? (float)Math.Clamp(alpha, 0, 1) : 1 });
            }
        }
        scene.Text(layout, m, cx);
    }
}

/// <summary>Lines and fills a script draws on a clip.</summary>
public sealed class ClipDrawing
{
    public readonly SwfShape Shape = new();
    private List<Vector2>? _fill;
    private SwfLineStyle? _line;
    private List<Vector2[]>? _lines;
    private Vector2 _at, _start;

    private static SwfColor Colour(int rgb, double alpha) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, (byte)Math.Clamp((double.IsNaN(alpha) ? 100 : alpha) * 2.55, 0, 255));

    public void Begin(int rgb, double alpha)
    {
        End();
        _fill = [];
        _start = _at;
        Shape.Fills.Add((new SwfFillStyle { Color = Colour(rgb, alpha) }, _fill));
    }

    public void End()
    {
        if (_fill != null && _at != _start) { _fill.Add(_at); _fill.Add(_start); }
        _fill = null;
    }

    public void Line(double? width, int rgb, double alpha)
    {
        _line = width == null ? null : new SwfLineStyle { Width = (int)(width.Value * 20), Color = Colour(rgb, alpha) };
        if (_line != null) Shape.Strokes.Add((_line, _lines = []));
    }

    public void Move(double x, double y)
    {
        if (_fill != null && _at != _start) { _fill.Add(_at); _fill.Add(_start); }
        _at = _start = new Vector2((float)x, (float)y) * 20;
    }

    public void To(double x, double y) => Edge(new Vector2((float)x, (float)y) * 20);

    private void Edge(Vector2 to)
    {
        if (float.IsNaN(to.X + to.Y)) return;
        if (_fill != null) { _fill.Add(_at); _fill.Add(to); }
        if (_line != null) _lines!.Add([_at, to]);
        var min = Vector2.Min(_at, to);
        var max = Vector2.Max(_at, to);
        var b = Shape.Bounds;
        Shape.Bounds = b == default ? new SwfRect((int)min.X, (int)max.X, (int)min.Y, (int)max.Y)
            : new SwfRect(Math.Min(b.XMin, (int)min.X), Math.Max(b.XMax, (int)max.X), Math.Min(b.YMin, (int)min.Y), Math.Max(b.YMax, (int)max.Y));
        _at = to;
    }

    public void Curve(double cx, double cy, double x, double y)
    {
        Vector2 from = _at, c = new Vector2((float)cx, (float)cy) * 20, to = new Vector2((float)x, (float)y) * 20;
        for (int i = 1; i <= 8; i++) { float t = i / 8f, u = 1 - t; Edge(u * u * from + 2 * u * t * c + t * t * to); }
    }
}

public sealed class MovieClip : DisplayNode
{
    /// <summary>Flash keeps depths a timeline fills apart from those scripts use.</summary>
    internal const int TimelineDepth = -16384;

    public SwfLibrary Library;
    /// <summary>The symbol it is an instance of; 0 for a movie's own timeline, -1 when a script made it empty.</summary>
    public int CharacterId;
    private List<SwfTag> _timeline = [];
    private List<(int Start, int End)> _frames = [(0, 0)];
    public int CurrentFrame { get; private set; } = -1;
    public bool Playing = true;
    public readonly SortedDictionary<int, DisplayNode> Children = [];
    public ClipDrawing? Drawing;
    public ClipDrawing Pen => Drawing ??= new ClipDrawing();
    public SwfBitmap? Image;
    /// <summary>A picture the preview couldn't find, by name.</summary>
    public string? MissingImage;
    /// <summary>The img:// picture the clip shows, by name.</summary>
    public string? ImageName;
    public MovieClip? Mask;
    private bool _loaded;

    internal MovieClip(As2Vm vm, MovieClip? parent, SwfLibrary library, int characterId) : base(vm, vm.ClipProto, parent)
    {
        Library = library;
        SetSymbol(library, characterId);
    }

    private void SetSymbol(SwfLibrary library, int id)
    {
        Library = library;
        CharacterId = id;
        _timeline = id < 0 ? [] : library.Timeline(id);
        _frames = [];
        int start = 0;
        for (int i = 0; i < _timeline.Count; i++)
            if (_timeline[i].Kind == SwfTagCode.ShowFrame) { _frames.Add((start, i)); start = i + 1; }
        if (_frames.Count == 0) _frames.Add((0, _timeline.Count));
        CurrentFrame = -1;
        Playing = true;
    }

    public int FrameCount => _frames.Count;

    public IEnumerable<(string Name, DisplayNode Node)> Named() => Children.Values.Where(c => c.Name.Length > 0).Select(c => (c.Name, c));

    public override bool TryGetBuiltin(As2Vm vm, string name, out object? value)
    {
        if (name == "_currentframe") { value = (double)CurrentFrame + 1; return true; }
        if (name is "_totalframes" or "_framesloaded") { value = (double)_frames.Count; return true; }
        if (base.TryGetBuiltin(vm, name, out value)) return true;
        foreach (var c in Children.Values)
            if (c.Name == name && c is not CharacterNode) { value = c; return true; }
        value = null;
        return false;
    }

    public override IEnumerable<string> Keys() => base.Keys().Concat(Children.Values.Where(c => c is not CharacterNode && c.Name.Length > 0).Select(c => c.Name));

    public override SwfRect? LocalBounds()
    {
        SwfRect? total = Drawing?.Shape.Bounds;
        if (total is { Width: 0, Height: 0 }) total = null;
        void Include(Vector2 min, Vector2 max)
        {
            total = total is { } t ? new SwfRect(Math.Min(t.XMin, (int)min.X), Math.Max(t.XMax, (int)max.X), Math.Min(t.YMin, (int)min.Y), Math.Max(t.YMax, (int)max.Y))
                : new SwfRect((int)min.X, (int)max.X, (int)min.Y, (int)max.Y);
        }
        if (Image != null) Include(Vector2.Zero, new Vector2(Image.Width, Image.Height) * 20);
        foreach (var c in Children.Values)
            if (c.LocalBounds() is { } b)
            {
                var hit = SwfHit.Of(c, b, c.Matrix);
                Include(hit.Min, hit.Max);
            }
        return total;
    }

    // ---- Children

    public DisplayNode? At(int depth) => Children.GetValueOrDefault(depth);
    public int NextDepth() => Math.Max(0, Children.Count == 0 ? 0 : Children.Keys.Last() + 1);

    internal void Put(DisplayNode node, int depth)
    {
        if (Children.TryGetValue(depth, out var old)) Drop(old);
        node.Depth = depth;
        node.Parent = this;
        Children[depth] = node;
    }

    internal void Drop(DisplayNode node)
    {
        if (!Children.TryGetValue(node.Depth, out var there) || !ReferenceEquals(there, node)) return;
        Children.Remove(node.Depth);
        node.Leave();
    }

    internal override void Leave()
    {
        if (Removed) return;
        if (Slots.GetValueOrDefault("onUnload")?.Value is AsFunction f) Vm.CallSafely(f, this);
        foreach (var c in Children.Values.ToList()) c.Leave();
        base.Leave();
    }

    public void Swap(DisplayNode node, int depth)
    {
        if (!Children.TryGetValue(node.Depth, out var there) || !ReferenceEquals(there, node) || depth == node.Depth) return;
        int from = node.Depth;
        Children.TryGetValue(depth, out var other);
        Children.Remove(from);
        if (other != null) { other.Depth = from; Children[from] = other; }
        node.Depth = depth;
        Children[depth] = node;
    }

    public MovieClip CreateEmpty(string name, int depth)
    {
        var c = new MovieClip(Vm, this, Library, -1) { Name = name, Made = Vm.Running() };
        Put(c, depth);
        c.Enter();
        return c;
    }

    public DisplayNode? Attach(string export, string name, int depth, AsObject? with)
    {
        var library = Library;
        int? id = library.ByExport(export);
        if (id == null) { library = Vm.Player.Library; id = library.ByExport(export); }
        if (id is not { } symbol) { Vm.Warn("attachMovie" + export, _ => $"attachMovie: no symbol is called \"{export}\""); return null; }
        return Place(library, symbol, name, depth, with, null);
    }

    public MovieClip? Duplicate(MovieClip source, string name, int depth)
    {
        if (Place(source.Library, source.CharacterId, name, depth, null, null) is not MovieClip c) return null;
        c.Matrix = source.Matrix;
        c.Color = source.Color;
        c.Image = source.Image;
        return c;
    }

    private DisplayNode Place(SwfLibrary library, int id, string name, int depth, AsObject? with, Action<DisplayNode>? before)
    {
        DisplayNode node;
        // A symbol imported from another movie is that movie's.
        if (id > 0 && !library.Characters.ContainsKey(id) && library.Imports.TryGetValue(id, out var import)
            && Vm.Player.Host.OpenMovie(import.Url) is { } other && other.ByExport(import.Name) is { } theirs) (library, id) = (other, theirs);
        if (library.Characters.TryGetValue(id, out var tag) && tag.Kind == SwfTagCode.DefineEditText) node = new TextField(Vm, this, SwfEditText.Parse(tag.Body), library, id);
        else if (id < 0 || tag?.Kind == SwfTagCode.DefineSprite) node = new MovieClip(Vm, this, library, id);
        else node = new CharacterNode(Vm, this, library, id);
        node.Name = name;
        if (before == null) node.Made = Vm.Running();
        before?.Invoke(node);
        Put(node, depth);
        if (node is not MovieClip clip) return node;
        AsFunction? type = Vm.Player.ClassOf(library, id);
        var proto = type?.Get(Vm, "prototype") as AsObject;
        if (proto != null) clip.Proto = proto;
        // A size needs something to size: it waits for the first frame.
        static bool Sizes(string k) => k is "_width" or "_height";
        if (with != null) foreach (string k in with.Keys().Where(k => !Sizes(k)).ToList()) clip.Set(Vm, k, with.Get(Vm, k));
        clip.Enter();
        if (with != null) foreach (string k in with.Keys().Where(Sizes).ToList()) clip.Set(Vm, k, with.Get(Vm, k));
        if (type != null)
        {
            clip.Define("constructor", type);
            type.Call(Vm, clip, [], proto);
        }
        return clip;
    }

    /// <summary>Puts up the first frame.</summary>
    internal void Enter()
    {
        if (CurrentFrame < 0) ShowFrame(0);
        Vm.Player.Loaded(this);
    }

    internal void Load(SwfLibrary library)
    {
        Unload();
        SetSymbol(library, 0);
        ShowFrame(0);
    }

    public void Unload()
    {
        foreach (var c in Children.Values.ToList()) Drop(c);
        Image = null;
        MissingImage = null;
        ImageName = null;
        Drawing = null;
        _timeline = [];
        _frames = [(0, 0)];
        CharacterId = -1;
    }

    // ---- Timeline

    public void GotoValue(object? where, bool play)
    {
        if (where is string label && !double.TryParse(label, CultureInfo.InvariantCulture, out _)) GotoLabel(label, play);
        else if (Vm.Int(where) is > 0 and var n) Goto(n - 1, play);
        else Playing = play;
    }

    public void GotoLabel(string label, bool play)
    {
        foreach (var (frame, name) in SwfLibrary.Labels(_timeline))
            if (name.Equals(label, StringComparison.OrdinalIgnoreCase)) { Goto(frame, play); return; }
        Playing = play;
    }

    public void Goto(int frame, bool play)
    {
        frame = Math.Clamp(frame, 0, _frames.Count - 1);
        Playing = play;
        if (frame != CurrentFrame) ShowFrame(frame);
    }

    internal void Step()
    {
        if (!Playing || _frames.Count < 2) return;
        ShowFrame(CurrentFrame + 1 < _frames.Count ? CurrentFrame + 1 : 0);
    }

    /// <summary>Puts its timeline on a frame without running what the frame does.</summary>
    public void Hold(int frame)
    {
        if (frame >= 0 && frame < _frames.Count && frame != CurrentFrame) ShowFrame(frame, false);
    }

    private void ShowFrame(int frame, bool run = true)
    {
        int from = CurrentFrame;
        CurrentFrame = frame;
        if (frame == from + 1) for (int i = _frames[frame].Start; i < _frames[frame].End; i++) Apply(_timeline[i]);
        else
        {
            // A jump: what the frame should hold, keeping the instances that are already it.
            var wanted = SwfLibrary.DisplayList(_timeline, frame);
            foreach (var c in Children.Values.Where(c => c.Depth < 0).ToList())
                if (!wanted.TryGetValue(c.Depth - TimelineDepth, out var w) || w.CharacterId != Symbol(c)) Drop(c);
            foreach (var w in wanted.Values)
            {
                if (Children.TryGetValue(w.Depth + TimelineDepth, out var there)) { Change(there, w.Matrix, w.ColorTransform, w.Source); continue; }
                Place(Library, w.CharacterId, w.Name ?? Unnamed(), w.Depth + TimelineDepth, null, n => { n.Matrix = w.Matrix.ToMatrix3x2(); n.Color = w.ColorTransform; n.Source = w.Source; Clip(n, w.ClipDepth); });
            }
        }
        if (!run) return;
        for (int i = _frames[frame].Start; i < _frames[frame].End; i++)
            if (_timeline[i].Kind == SwfTagCode.DoAction) Vm.Player.Queue(this, _timeline[i]);
    }

    private static int Symbol(DisplayNode n) => n switch { MovieClip c => c.CharacterId, CharacterNode c => c.CharacterId, TextField t => t.CharacterId, _ => -1 };
    private string Unnamed() => $"instance{++Vm.Player.Unnamed}";
    private void Clip(DisplayNode n, int? until) { if (until is { } u) n.ClipUntil = u + TimelineDepth; }

    private static void Change(DisplayNode n, SwfMatrix? m, SwfColorTransform? cx, SwfTag? source)
    {
        if (n.Taken) return;
        if (m is { } matrix) n.Matrix = matrix.ToMatrix3x2();
        if (cx is { } colour) n.Color = colour;
        if (source != null) n.Source = source;
    }

    private void Apply(SwfTag t)
    {
        if (SwfPlace.IsPlace(t))
        {
            var p = SwfPlace.Parse(t);
            int depth = p.Depth + TimelineDepth;
            Children.TryGetValue(depth, out var there);
            if (p.CharacterId is not { } id || p.Move && there != null && Symbol(there) == id) { if (there != null) Change(there, p.Matrix, p.ColorTransform, t); return; }
            if (there != null && !p.Move) return;
            Place(Library, id, p.Name ?? there?.Name ?? Unnamed(), depth, null, n =>
            {
                if (there != null) { n.Matrix = there.Matrix; n.Color = there.Color; }
                if (p.Matrix is { } m) n.Matrix = m.ToMatrix3x2();
                if (p.ColorTransform is { } cx) n.Color = cx;
                n.Source = t;
                Clip(n, p.ClipDepth);
            });
        }
        else if (t.Kind == SwfTagCode.RemoveObject2) { if (Children.TryGetValue(new SwfReader(t.Body).U16() + TimelineDepth, out var n)) Drop(n); }
        else if (t.Kind == SwfTagCode.RemoveObject) { if (Children.TryGetValue(new SwfReader(t.Body, 2).U16() + TimelineDepth, out var n)) Drop(n); }
    }

    internal void Load() { if (_loaded || Removed) return; _loaded = true; if (Get(Vm, "onLoad") is AsFunction f) Vm.CallSafely(f, this); }

    /// <summary>Where the edited timeline stores this clip, while that is drawn rather than where it runs.</summary>
    private Matrix3x2? _stored;

    public override void Draw(SwfScene scene, Matrix3x2 m, SwfColorTransform cx, MoviePlayer player)
    {
        if (player.Editing is { } edit && ReferenceEquals(edit.Clip, this))
        {
            // Edited at its own proportions, so that its objects sit under their boxes.
            var around = scene.Use(null);
            DrawEdited(scene, m, player, edit);
            scene.Use(around);
            return;
        }
        if (Library.Grids.TryGetValue(CharacterId, out var grid) && LocalBounds() is { } bounds)
        {
            var outer = scene.Use(SwfScene.Grid.Of(grid, bounds, _stored ?? Matrix, m));
            DrawContent(scene, m, cx, player);
            scene.Use(outer);
        }
        else DrawContent(scene, m, cx, player);
    }

    private void DrawContent(SwfScene scene, Matrix3x2 m, SwfColorTransform cx, MoviePlayer player)
    {
        if (Drawing != null) scene.Shape(Drawing.Shape, m, cx, _ => null);
        if (Image != null) scene.Bitmap(Image, m, cx);
        var masks = new Stack<int>();
        foreach (var c in Children.Values)
        {
            while (masks.TryPeek(out int until) && c.Depth > until) { scene.PopMask(); masks.Pop(); }
            if (c.ClipUntil is { } clip)
            {
                scene.BeginMask();
                c.Draw(scene, c.Matrix * m, SwfColorTransform.Identity, player);
                scene.EndMask();
                masks.Push(clip);
                continue;
            }
            if (!c.Visible || c.Color.MulA <= 0 && c.Color.AddA <= 0 || player.IsMask(c)) continue;
            var mask = (c as MovieClip)?.Mask;
            if (mask is { Removed: false })
            {
                scene.BeginMask();
                mask.Draw(scene, mask.GlobalMatrix() * player.View, SwfColorTransform.Identity, player);
                scene.EndMask();
            }
            // What a mod's scripts put among the game's own is part of its movie.
            bool bright = player.Editing is { Bright: false } edit && ReferenceEquals(edit.Clip, player.Own) && player.IsOver && player.Places(c);
            if (bright) player.Editing!.Bright = true;
            c.Draw(scene, c.Matrix * m, SwfColorTransform.Combine(bright ? MoviePlayer.Undim(cx) : cx, c.Color), player);
            if (bright) player.Editing!.Bright = false;
            if (mask is { Removed: false }) scene.PopMask();
        }
        while (masks.Count > 0) { scene.PopMask(); masks.Pop(); }
    }

    /// <summary>The running copy of an object this clip's timeline places; null when there is none now.</summary>
    public DisplayNode? Running(SwfDisplayObject o) =>
        Children.Values.FirstOrDefault(c => c.Source != null && ReferenceEquals(c.Source, o.Source) && Symbol(c) == o.CharacterId)
        ?? (Children.TryGetValue(o.Depth + TimelineDepth, out var there) && Symbol(there) == o.CharacterId ? there : null);

    /// <summary>The clip while it is edited: its timeline's objects where the movie stores them, holding what runs in them,
    /// among what scripts attached.</summary>
    private void DrawEdited(SwfScene scene, Matrix3x2 m, MoviePlayer player, MovieEdit edit)
    {
        edit.Drawn = true;
        if (Drawing != null) scene.Shape(Drawing.Shape, m, SwfColorTransform.Identity, _ => null);
        if (Image != null) scene.Bitmap(Image, m, SwfColorTransform.Identity);
        var all = new List<(int Depth, DisplayNode? Node, SwfDisplayObject? Placed)>();
        foreach (var o in edit.Placed.Values)
        {
            var node = Running(o);
            all.Add((node?.Depth ?? o.Depth + TimelineDepth, node, o));
        }
        foreach (var c in Children.Values) if (c.Source == null) all.Add((c.Depth, c, null));
        var masks = new Stack<int>();
        foreach (var (depth, node, o) in all.OrderBy(e => e.Depth))
        {
            while (masks.TryPeek(out int until) && depth > until) { scene.PopMask(); masks.Pop(); }
            if (o != null && edit.Hidden.Contains(o.Depth)) continue;
            // The running copy may stand on another frame: its colour only counts when a script set it.
            var shown = node is { Taken: false } && o != null ? o.ColorTransform : node?.Color ?? SwfColorTransform.Identity;
            bool off = node != null && (!node.Visible || shown.MulA <= 0 && shown.AddA <= 0);
            if (off && (o == null || !edit.Selected.Contains(o.Depth))) continue;
            if (node != null && player.IsMask(node)) continue;
            var om = (o?.Matrix.ToMatrix3x2() ?? node!.Matrix) * m;
            var cx = o?.ColorTransform ?? node!.Color;
            // Placed clear for a script to fade in.
            if (o != null && node is { Taken: true } && cx.MulA <= 0) cx = node.Color;
            void Paint(SwfColorTransform colour)
            {
                if (node != null && (o == null || !edit.Changed.Contains(o.CharacterId)))
                {
                    if (node is MovieClip clip) clip._stored = o?.Matrix.ToMatrix3x2();
                    node.Draw(scene, om, colour, player);
                    if (node is MovieClip drawn) drawn._stored = null;
                }
                else new SwfRenderer(Library, id => player.Host.Bitmap(Library, id), player.Fonts, scene).Character(o!.CharacterId, om, colour, o.Matrix.ToMatrix3x2());
            }
            if (o != null && (node?.LocalBounds() ?? Library.Bounds(o.CharacterId)) is { } b) edit.Hits.Add(SwfHit.Of(o, b, om));
            if (o?.ClipDepth is { } clip)
            {
                scene.BeginMask();
                Paint(SwfColorTransform.Identity);
                scene.EndMask();
                masks.Push(clip + TimelineDepth);
                continue;
            }
            var mask = (node as MovieClip)?.Mask;
            if (mask is { Removed: false })
            {
                scene.BeginMask();
                mask.Draw(scene, mask.GlobalMatrix() * player.View, SwfColorTransform.Identity, player);
                scene.EndMask();
            }
            Paint(cx);
            if (mask is { Removed: false }) scene.PopMask();
        }
        while (masks.Count > 0) { scene.PopMask(); masks.Pop(); }
    }
}

/// <summary>A clip of a running movie shown as its timeline stores it, for editing in place.</summary>
public sealed class MovieEdit
{
    public required MovieClip Clip { get; init; }
    /// <summary>What the edited frame of its timeline holds.</summary>
    public required SortedDictionary<int, SwfDisplayObject> Placed { get; init; }
    public required IReadOnlySet<int> Hidden { get; init; }
    /// <summary>Depths drawn even when a script hides them.</summary>
    public required IReadOnlySet<int> Selected { get; init; }
    /// <summary>Characters changed since the movie started: drawn as stored, the running copies being old.</summary>
    public required IReadOnlySet<int> Changed { get; init; }
    public List<SwfHit> Hits { get; } = [];
    internal bool Drawn, Bright;
}

/// <summary>
/// Plays a movie as the game would: its scripts run, timelines step, and the game's answers to FSCommands stand in
/// (tweens, timers, text tags). This is what shows a menu, since the menus build themselves from code.
/// </summary>
public sealed class MoviePlayer
{
    public readonly SwfMovie Movie;
    public readonly SwfLibrary Library;
    public readonly MoviePlayerHost Host;
    public readonly SwfFonts Fonts;
    public readonly As2Vm Vm;
    public readonly MovieClip Root;
    public double Time { get; private set; }
    public int LastKey { get; private set; }
    public bool KeyDown { get; private set; }
    internal int Unnamed;
    internal Matrix3x2 View = Matrix3x2.Identity;
    private readonly Dictionary<(SwfLibrary, int), AsFunction> _classes = [];
    private readonly Dictionary<byte[], As2Vm.Action[]> _code = [];
    private readonly Queue<(MovieClip Clip, SwfTag Tag)> _queue = [];
    private readonly List<MovieClip> _entered = [];
    private readonly List<Timer> _timers = [];
    private readonly List<Tween> _tweens = [];
    private readonly HashSet<MovieClip> _masks = [];
    private int _handles;
    private double _late;

    private sealed class Timer
    {
        public int Id;
        public object? Function, Self;
        public string? Path;
        public object?[] Args = [];
        public double Every, Next;
        public int Left = -1;
    }

    private sealed class Tween
    {
        public int Id;
        public string Target = "", Property = "", Mode = "", Type = "";
        public double From, To, Duration, Start;
        public bool Reports;
        public AsObject? Object;
    }

    public MoviePlayer(SwfMovie movie, MoviePlayerHost host, SwfFonts fonts, SwfLibrary? library = null)
    {
        Movie = movie;
        Library = library ?? new SwfLibrary(movie);
        Host = host;
        Fonts = fonts;
        Vm = new As2Vm(this) { Budget = 20_000_000 };
        Root = new MovieClip(Vm, null, Library, 0);
        Vm.Global.Define("_root", Root);
        Edited = Library;
        Own = Root;
    }

    // ---- A mod's movie over the game's

    private readonly List<Action> _answers = [];
    private readonly Dictionary<string, UiModSettings> _settings = [];
    private UiModSettings Settings(string guid) => _settings.TryGetValue(guid, out var s) ? s : _settings[guid] = new();
    private HashSet<SwfTag>? _ownTags;
    /// <summary>The movie being edited: the one played, or the mod's loaded over it.</summary>
    public SwfLibrary Edited { get; private set; }
    /// <summary>The clip holding it.</summary>
    public MovieClip Own { get; private set; }
    public bool IsOver => _ownTags != null;

    /// <summary>Loads a mod's movie into a clip of its own on _root, as the LunaSDK loader does.</summary>
    public void LoadOver(SwfLibrary library, string name)
    {
        Vm.Budget = 20_000_000;
        _ownTags = library.Movie.AllTags().Select(t => t.Tag).ToHashSet();
        Edited = library;
        Own = Root.CreateEmpty(name, 100000);
        _loadedMovies.Add(library);
        RunInits(library);
        Own.Load(library);
        RunQueue();
        FinishEntering();
    }

    internal bool Owns(SwfTag? tag) => _ownTags == null || tag != null && _ownTags.Contains(tag);

    /// <summary>Whether the edited movie puts an object where it is; the rest belongs to the game's.</summary>
    public bool Places(DisplayNode node)
    {
        if (_ownTags == null) return true;
        if (ReferenceEquals(node, Own)) return false;
        if (node.Source != null && Owns(node.Source)) return true;
        bool By(ScriptWrite w) { int at = w.Tween ? 1 : 0; return at < w.Stack.Length && w.Stack[at].Script is { } tag && _ownTags.Contains(tag); }
        return node.Made is { } made && By(made) || node.Writes.Where(w => w.Key is "_x" or "_y").Any(w => w.Value.Any(By));
    }

    /// <summary>What the edited movie's scripts put among the game's own objects, the front one first.</summary>
    public List<DisplayNode> Added()
    {
        var added = new List<DisplayNode>();
        void In(MovieClip clip)
        {
            foreach (var c in clip.Children.Values.Reverse())
            {
                if (ReferenceEquals(c, Own)) continue;
                if (Places(c)) added.Add(c); else if (c is MovieClip inner) In(inner);
            }
        }
        if (IsOver) In(Root);
        return added;
    }

    /// <summary>Plays an object's entrance again, from where it stands once in.</summary>
    public void Play(DisplayNode node, Entrance entrance)
    {
        foreach (var t in _tweens.Where(t => ReferenceEquals(t.Object, node)).ToList()) { _tweens.Remove(t); node.Set(Vm, t.Property, t.To); }
        void Tween(string property, double from, double to) => Command("CreateTween", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"easeOut:expo:{from}:{to}:{entrance.Seconds}:0:{node.Path}.{property}"));
        double At(string property) => Vm.Number(node.Get(Vm, property));
        if (entrance.X != 0) Tween("_x", At("_x") + entrance.X, At("_x"));
        if (entrance.Y != 0) Tween("_y", At("_y") + entrance.Y, At("_y"));
        if (entrance.Fade) Tween("_alpha", 0, At("_alpha"));
    }

    /// <summary>Runs class definitions and the first frame.</summary>
    public void Start()
    {
        Vm.Budget = 20_000_000;
        RunInits(Library);
        Root.Enter();
        RunQueue();
        FinishEntering();
    }

    private void RunInits(SwfLibrary library)
    {
        var context = ReferenceEquals(library, Library) ? Root : new MovieClip(Vm, null, library, -1);
        foreach (var t in library.Movie.Tags)
            if (t.Kind == SwfTagCode.DoInitAction) Vm.Run(Code(t), context, t);
    }

    private As2Vm.Action[] Code(SwfTag t)
    {
        if (_code.TryGetValue(t.Body, out var c)) return c;
        try { c = As2Vm.Decode(t.Body, t.Kind == SwfTagCode.DoInitAction ? 2 : 0, t.Body.Length); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or As2Vm.ScriptException) { Vm.Write(As2LogKind.Error, e.Message); c = []; }
        return _code[t.Body] = c;
    }

    /// <summary>Runs ActionScript on _root, as the game's own calls do.</summary>
    public void Execute(string source) => Execute(source, Root);

    public void Execute(string source, MovieClip on)
    {
        Vm.Budget = 20_000_000;
        byte[] code = As2Compiler.Compile(source);
        Vm.Run(As2Vm.Decode(code, 0, code.Length), on);
        RunQueue();
        FinishEntering();
    }

    // ---- Time

    /// <summary>Moves time on, in the movie's own frames. Returns whether anything ran.</summary>
    public bool Advance(double seconds)
    {
        double frame = 1.0 / Math.Max(1, Movie.Fps);
        _late = Math.Min(_late + seconds, 0.25);
        bool ran = false;
        while (_late >= frame)
        {
            _late -= frame;
            Frame(frame);
            ran = true;
        }
        return ran;
    }

    public void Frame(double seconds)
    {
        Time += seconds;
        Vm.Budget = 5_000_000;
        var answers = _answers.ToList();
        _answers.Clear();
        foreach (var answer in answers) answer();
        foreach (var t in _timers.ToList())
        {
            if (!_timers.Contains(t) || Time < t.Next) continue;
            t.Next = Math.Max(Time, t.Next + t.Every);
            if (t.Left > 0 && --t.Left == 0) _timers.Remove(t);
            if (t.Path != null) CallPath(t.Path);
            else if (t.Function is AsFunction f) Vm.CallSafely(f, t.Self, t.Args);
        }
        foreach (var t in _tweens.ToList()) if (_tweens.Contains(t)) StepTween(t);
        foreach (var clip in Clips(Root).ToList())
        {
            if (clip.Removed) continue;
            clip.Step();
            if (clip.Get(Vm, "onEnterFrame") is AsFunction f) Vm.CallSafely(f, clip);
        }
        RunQueue();
        FinishEntering();
    }

    private static IEnumerable<MovieClip> Clips(MovieClip c)
    {
        foreach (var child in c.Children.Values.OfType<MovieClip>().ToList()) foreach (var inner in Clips(child)) yield return inner;
        yield return c;
    }

    internal void Queue(MovieClip clip, SwfTag tag) => _queue.Enqueue((clip, tag));
    internal void Loaded(MovieClip clip) => _entered.Add(clip);

    private void RunQueue()
    {
        int guard = 10000;
        while (_queue.TryDequeue(out var next) && guard-- > 0) if (!next.Clip.Removed) Vm.Run(Code(next.Tag), next.Clip, next.Tag);
        foreach (var field in Fields(Root)) field.Follow();
    }

    private void FinishEntering()
    {
        var list = _entered.ToList();
        _entered.Clear();
        foreach (var c in list) c.Load();
        RunQueue();
    }

    private static IEnumerable<TextField> Fields(MovieClip c)
    {
        foreach (var child in c.Children.Values.ToList())
            if (child is TextField t) yield return t;
            else if (child is MovieClip m) foreach (var inner in Fields(m)) yield return inner;
    }

    private void CallPath(string path)
    {
        int dot = path.LastIndexOf('.');
        object? owner = dot < 0 ? Root : Vm.Resolve(path[..dot]);
        Vm.CallMethodSafely(owner, path[(dot + 1)..]);
    }

    internal object? AddTimer(object? target, object? selfOrName, double seconds, object?[] args)
    {
        var t = new Timer { Id = ++_handles, Every = Math.Max(0.001, double.IsFinite(seconds) ? seconds : 0.001), Args = args };
        t.Next = Time + t.Every;
        if (target is AsFunction f) { t.Function = f; t.Self = selfOrName; }
        else { t.Self = target; t.Function = selfOrName is string name ? Vm.GetMember(target, name) : null; }
        _timers.Add(t);
        return (double)t.Id;
    }

    internal void StopTimer(int id) => _timers.RemoveAll(t => t.Id == id);

    // ---- Input

    /// <summary>Presses and lets go a key, as the game sends its pad's buttons (Key codes).</summary>
    public void Press(int code)
    {
        Vm.Budget = 5_000_000;
        LastKey = code;
        KeyDown = true;
        Broadcast("onKeyDown");
        KeyDown = false;
        Broadcast("onKeyUp");
        RunQueue();
        FinishEntering();
    }

    private void Broadcast(string message)
    {
        // A clip listening to Key hears it once; one taken off the stage no longer does.
        var listeners = Vm.Global.Get(Vm, "Key") is AsObject key && key.Get(Vm, "_listeners") is AsArray list ? list.Items.ToList() : [];
        // Those there when the key goes down: a menu it opens doesn't hear it too.
        var clips = Clips(Root).Where(c => !listeners.Contains(c)).ToList();
        foreach (object? listener in listeners)
            if (listener is AsObject o and not MovieClip { Removed: true }) Vm.CallMethodSafely(o, message);
        foreach (var c in clips) if (!c.Removed && c.Slots.GetValueOrDefault(message)?.Value is AsFunction f) Vm.CallSafely(f, c);
    }

    // ---- Classes, pictures and movies

    internal void RegisterClass(string export, AsFunction? type)
    {
        foreach (var library in new[] { Library }.Concat(_loadedMovies))
            if (library.ByExport(export) is { } id) { if (type == null) _classes.Remove((library, id)); else _classes[(library, id)] = type; }
    }

    internal AsFunction? ClassOf(SwfLibrary library, int id) => _classes.GetValueOrDefault((library, id));
    private readonly List<SwfLibrary> _loadedMovies = [];

    internal SwfBitmap? ExportedBitmap(string name) => Library.ByExport(name) is { } id ? Host.Bitmap(Library, id) : null;

    internal void Load(MovieClip clip, string url)
    {
        if (url.StartsWith("img://", StringComparison.OrdinalIgnoreCase))
        {
            string name = url[6..];
            clip.Unload();
            clip.ImageName = name;
            clip.Image = Host.Image(name);
            clip.MissingImage = clip.Image == null ? name : null;
            return;
        }
        if (Host.OpenMovie(url) is not { } library) { clip.MissingImage = url; Vm.Warn("loadMovie" + url, _ => $"loadMovie: \"{url}\" wasn't found"); return; }
        if (!_loadedMovies.Contains(library)) { _loadedMovies.Add(library); RunInits(library); }
        clip.Load(library);
    }

    /// <summary>The game put another picture under a name: every clip showing it follows.</summary>
    public void RefreshImage(string name)
    {
        void Visit(MovieClip clip)
        {
            if (string.Equals(clip.ImageName, name, StringComparison.OrdinalIgnoreCase))
            {
                clip.Image = Host.Image(name);
                clip.MissingImage = clip.Image == null ? name : null;
            }
            foreach (var child in clip.Children.Values) if (child is MovieClip c) Visit(c);
        }
        Visit(Root);
    }

    /// <summary>Whether a clip shows the picture.</summary>
    public bool Shows(string name)
    {
        bool Visit(MovieClip clip) => string.Equals(clip.ImageName, name, StringComparison.OrdinalIgnoreCase)
            || clip.Children.Values.Any(child => child is MovieClip c && Visit(c));
        return Visit(Root);
    }

    // ---- FSCommands

    internal void GetUrl(string url, string target, MovieClip from)
    {
        const string Prefix = "FSCommand:";
        if (!url.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) { Vm.Write(As2LogKind.Command, $"getURL {url} {target}"); return; }
        Command(url[Prefix.Length..], target);
    }

    private void Command(string name, string args)
    {
        Vm.Write(As2LogKind.Command, $"{name} {args}");
        string[] p = args.Split(':');
        double Num(int i) => i < p.Length && double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
        switch (name.ToLowerInvariant())
        {
            case "localize" or "localize2":
            {
                int cut = args.LastIndexOf(':');
                if (cut < 0) return;
                string tag = args[..cut];
                string? text = Host.Localize(tag);
                // A mod's own text keeps the default its script set.
                if (text == null && tag.StartsWith("luna.", StringComparison.OrdinalIgnoreCase)) return;
                Vm.Assign(args[(cut + 1)..], text ?? tag);
                return;
            }
            case "delayfunc" or "repeatfunc":
            {
                var t = new Timer { Id = ++_handles, Path = p[0], Every = Math.Max(0.001, Num(1)), Left = name.StartsWith("delay", StringComparison.OrdinalIgnoreCase) ? 1 : p.Length > 2 && Num(2) > 0 ? (int)Num(2) : -1 };
                t.Next = Time + t.Every;
                _timers.Add(t);
                (Vm.Resolve("Timing") as AsObject)?.Set(Vm, "timing_handle", (double)t.Id);
                return;
            }
            case "stoprepeat":
                _timers.RemoveAll(t => t.Path == args || t.Path != null && Num(0) == t.Id);
                (Vm.Resolve("Timing") as AsObject)?.Set(Vm, "timing_handle", 1.0);
                return;
            case "createtween":
            {
                // mode:type:from:to:seconds:reports:path.property
                if (p.Length < 7) return;
                string target = string.Join(':', p[6..]);
                int dot = target.LastIndexOf('.');
                if (dot < 0) return;
                var t = new Tween { Id = ++_handles, Mode = p[0], Type = p[1], From = Num(2), To = Num(3), Duration = Num(4), Reports = Num(5) != 0, Target = target[..dot], Property = target[(dot + 1)..], Start = Time };
                t.Object = Vm.Resolve(t.Target) as AsObject;
                _tweens.RemoveAll(x => ReferenceEquals(x.Object, t.Object) && x.Property == t.Property);
                _tweens.Add(t);
                t.Object?.Set(Vm, t.Property, t.From);
                // One to no number, of a value not set yet, never moves anything.
                if (t.Object is DisplayNode moved && double.IsFinite(t.From) && moved.Writes.TryGetValue(t.Property, out var writes) && writes.Count > 0)
                {
                    if (double.IsFinite(t.To)) writes[^1].Tween = true; else writes.RemoveAt(writes.Count - 1);
                }
                (Vm.Resolve("FSTween") as AsObject)?.Set(Vm, "static_tweenHandle", (double)t.Id);
                return;
            }
            case "luna.getmods" when Host.Mods is { } mods:
                _answers.Add(() =>
                {
                    object? clip = Vm.Resolve(args);
                    foreach (var mod in mods()) Vm.CallMethodSafely(clip, "luna_addMod", mod.Guid, mod.Name, mod.Version, mod.Author, mod.Description, false, "", (double)(mod.HasCode ? Settings(mod.Guid).Count : 0));
                    Vm.CallMethodSafely(clip, "luna_endMods");
                });
                return;
            case "luna.getconfig" when args.Split('|') is [var asker, var guid]:
                _answers.Add(() => Settings(guid).Send(Vm, Vm.Resolve(asker), guid));
                return;
            case "luna.stepconfig" when args.Split('|') is [var asker, var guid, var key, var steps]:
                _answers.Add(() => Settings(guid).Move(Vm, Vm.Resolve(asker), key, int.TryParse(steps, out int by) ? by : 1));
                return;
            case "luna.saveconfig":
                return;
            case "stoptween":
                _tweens.RemoveAll(t => t.Id == (int)Num(0));
                return;
        }
        Host.Command(name, args);
    }

    private void StepTween(Tween t)
    {
        double at = t.Duration <= 0 ? 1 : Math.Clamp((Time - t.Start) / t.Duration, 0, 1);
        if (t.Object is DisplayNode { Removed: true } or null) { _tweens.Remove(t); return; }
        t.Object.Set(Vm, t.Property, t.From + (t.To - t.From) * Ease(t.Type.ToLowerInvariant(), t.Mode.ToLowerInvariant(), at));
        if (at < 1) return;
        _tweens.Remove(t);
        if (t.Reports && Vm.Resolve("FSTween") is AsObject tweens) Vm.CallMethodSafely(tweens, "completeTween", (double)t.Id);
    }

    private static double Ease(string type, string mode, double t)
    {
        if (type.Contains("linear") || type.Contains("none")) return t;
        double In(double x) => type switch
        {
            _ when type.Contains("sine") => 1 - Math.Cos(x * Math.PI / 2),
            _ when type.Contains("quad") => x * x,
            _ when type.Contains("cubic") => x * x * x,
            _ when type.Contains("quart") => Math.Pow(x, 4),
            _ when type.Contains("quint") || type.Contains("quit") => Math.Pow(x, 5),
            _ when type.Contains("expo") => x <= 0 ? 0 : Math.Pow(2, 10 * (x - 1)),
            _ when type.Contains("circ") => 1 - Math.Sqrt(1 - x * x),
            _ when type.Contains("back") => x * x * (2.70158 * x - 1.70158),
            _ when type.Contains("elastic") => x is 0 or 1 ? x : -Math.Pow(2, 10 * (x - 1)) * Math.Sin((x - 1.075) * Math.PI * 2 / 0.3),
            _ when type.Contains("bounce") => 1 - Bounce(1 - x),
            _ => x,
        };
        double Out(double x) => 1 - In(1 - x);
        if (mode.Contains("inout")) return t < 0.5 ? In(t * 2) / 2 : 0.5 + Out(t * 2 - 1) / 2;
        if (mode.Contains("outin")) return t < 0.5 ? Out(t * 2) / 2 : 0.5 + In(t * 2 - 1) / 2;
        return mode.Contains("in") ? In(t) : Out(t);
    }

    private static double Bounce(double t) =>
        t < 1 / 2.75 ? 7.5625 * t * t : t < 2 / 2.75 ? 7.5625 * (t -= 1.5 / 2.75) * t + 0.75
        : t < 2.5 / 2.75 ? 7.5625 * (t -= 2.25 / 2.75) * t + 0.9375 : 7.5625 * (t -= 2.625 / 2.75) * t + 0.984375;

    // ---- Drawing

    internal bool IsMask(DisplayNode n) => n is MovieClip c && _masks.Contains(c);

    public void Draw(SwfScene scene, Matrix3x2 view)
    {
        View = view;
        _masks.Clear();
        foreach (var c in Clips(Root)) if (c.Mask is { Removed: false } m) _masks.Add(m);
        Root.Draw(scene, Root.Matrix * view, Root.Color, this);
    }

    /// <summary>Draws one object alone, filling a box of pixels. False when it shows nothing.</summary>
    public bool Draw(SwfScene scene, DisplayNode node, Vector2 size)
    {
        if (node.LocalBounds() is not { Width: > 0, Height: > 0 } b) return false;
        float zoom = Math.Min(3 / 20f, Math.Min(size.X / b.Width, size.Y / b.Height));
        var m = Matrix3x2.CreateTranslation(-(b.XMin + b.Width / 2f), -(b.YMin + b.Height / 2f)) * Matrix3x2.CreateScale(zoom) * Matrix3x2.CreateTranslation(size / 2);
        View = Matrix3x2.Invert(node.GlobalMatrix(), out var back) ? back * m : m;
        _masks.Clear();
        foreach (var c in Clips(Root)) if (c.Mask is { Removed: false } mask) _masks.Add(mask);
        node.Draw(scene, m, SwfColorTransform.Identity, this);
        return true;
    }

    internal MovieEdit? Editing;
    private const int Dim = 90;
    private static readonly SwfColorTransform Dimmed = SwfColorTransform.Identity with { MulR = Dim, MulG = Dim, MulB = Dim };

    internal static SwfColorTransform Undim(SwfColorTransform cx)
    {
        static int Full(int v) => v * 256 / Dim;
        return cx with { MulR = Full(cx.MulR), MulG = Full(cx.MulG), MulB = Full(cx.MulB), AddR = Full(cx.AddR), AddG = Full(cx.AddG), AddB = Full(cx.AddB) };
    }

    /// <summary>Draws the movie with one clip as its timeline stores it, and what is around it dimmed.</summary>
    public void Draw(SwfScene scene, Matrix3x2 view, MovieEdit edit)
    {
        View = view;
        _masks.Clear();
        foreach (var c in Clips(Root)) if (c.Mask is { Removed: false } m) _masks.Add(m);
        Editing = edit;
        try
        {
            Root.Draw(scene, Root.Matrix * view, Dimmed, this);
            // Inside something hidden.
            if (!edit.Drawn) edit.Clip.Draw(scene, edit.Clip.GlobalMatrix() * view, SwfColorTransform.Identity, this);
        }
        finally { Editing = null; }
    }

    /// <summary>A clip on the stage made from a symbol, one that shows if any does.</summary>
    public MovieClip? Instance(int symbol) => symbol == 0 ? Own
        : Clips(Root).Where(c => !c.Removed && c.CharacterId == symbol && ReferenceEquals(c.Library, Edited)).OrderByDescending(Shown).FirstOrDefault();

    /// <summary>Everything on the stage.</summary>
    internal IEnumerable<DisplayNode> Nodes() => Clips(Root).SelectMany(c => c.Children.Values);

    private static bool Shown(DisplayNode node)
    {
        for (DisplayNode? n = node; n != null; n = n.Parent) if (!n.Visible || n.Color.MulA <= 0) return false;
        return true;
    }

    /// <summary>The object at a <see cref="DisplayNode.Path"/>.</summary>
    public DisplayNode? Find(string path)
    {
        DisplayNode? at = Root;
        foreach (string name in path.Split('.').Skip(1)) at = (at as MovieClip)?.Children.Values.FirstOrDefault(c => c.Name == name);
        return at;
    }
}

using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using NeoVeldrid;
using NeoVeldrid.SPIRV;
using ReLunacy.Engine.Rendering.Resources;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// Draws a <see cref="SwfScene"/> on the graphics card, multisampled. A fill's outline is a fan of triangles that flip the
/// lowest stencil bit, which leaves it set where the even-odd rule fills; a box over it then paints there. A line's pieces set
/// the bit instead, so that where they overlap is painted once. The other stencil bits are the masks in force.
/// </summary>
public sealed class SwfGpuRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public Vector2 Position, Uv;
        public Vector4 Multiply, Add;
        public float Kind;
    }

    /// <summary>Flip draws outlines and Mark a line's pieces; the others test the masks. Cover paints where the outline filled, Quad all it covers,
    /// CoverMask and QuadMask set a mask's bit instead, ClearFill and ClearMask take a bit back.</summary>
    private enum Pass { Flip, Mark, Cover, Quad, CoverMask, QuadMask, ClearFill, ClearMask }

    private readonly record struct State(Pass Pass, byte Active, byte Building);

    private struct Batch
    {
        public State State;
        public ResourceSet Texture;
        public uint Start, Count;
    }

    private sealed class Picture : IDisposable
    {
        public required GpuTexture Texture;
        public required ResourceSet Set;
        public int Used;
        public void Dispose() { Set.Dispose(); Texture.Dispose(); }
    }

    private const string VertexShader = """
        #version 450
        layout(location = 0) in vec2 inPosition;
        layout(location = 1) in vec2 inUv;
        layout(location = 2) in vec4 inMultiply;
        layout(location = 3) in vec4 inAdd;
        layout(location = 4) in float inKind;
        layout(location = 0) out vec2 fsUv;
        layout(location = 1) out vec4 fsMultiply;
        layout(location = 2) out vec4 fsAdd;
        layout(location = 3) out float fsKind;
        void main()
        {
            gl_Position = vec4(inPosition, 0.0, 1.0);
            fsUv = inUv;
            fsMultiply = inMultiply;
            fsAdd = inAdd;
            fsKind = inKind;
        }
        """;

    private const string FragmentShader = """
        #version 450
        layout(location = 0) in vec2 fsUv;
        layout(location = 1) in vec4 fsMultiply;
        layout(location = 2) in vec4 fsAdd;
        layout(location = 3) in float fsKind;
        layout(location = 0) out vec4 outColor;
        layout(set = 0, binding = 0) uniform texture2D Picture;
        layout(set = 0, binding = 1) uniform sampler Clamped;
        layout(set = 0, binding = 2) uniform sampler Repeated;
        void main()
        {
            int kind = int(fsKind + 0.5);
            // Sampled outside the branches: the size of a pixel in the picture has to be known everywhere.
            vec2 uv = kind < 3 ? fsUv : vec2((clamp(kind == 3 ? fsUv.x : length(fsUv), 0.0, 1.0) * 255.0 + 0.5) / 256.0, 0.5);
            vec4 clamped = texture(sampler2D(Picture, Clamped), uv);
            vec4 repeated = texture(sampler2D(Picture, Repeated), uv);
            vec4 colour = kind == 0 ? vec4(1.0) : kind == 2 ? repeated : clamped;
            outColor = clamp(colour * fsMultiply + fsAdd, 0.0, 1.0);
        }
        """;

    private const PixelFormat Colour = PixelFormat.R8_G8_B8_A8_UNorm, Stencil = PixelFormat.D32_Float_S8_UInt;
    /// <summary>The target grows in steps, so that dragging a splitter does not make a new one each frame.</summary>
    private const uint Step = 256;
    /// <summary>Draws a picture is kept for after its last use.</summary>
    private const int KeepFor = 240;

    private readonly GraphicsDevice _device;
    private readonly CommandList _commands;
    private readonly Shader[] _shaders;
    private readonly ResourceLayout _layout;
    private readonly Sampler _clamp, _repeat;
    private readonly Dictionary<State, Pipeline> _pipelines = [];
    private readonly Dictionary<object, Picture> _pictures = new(ReferenceEqualityComparer.Instance);
    private readonly Picture _white;
    private readonly TextureSampleCount _samples;
    private readonly float _up;
    private DeviceBuffer? _buffer;
    private Texture? _colour, _stencil;
    private Framebuffer? _framebuffer;
    private int _draw;

    private Vertex[] _vertices = new Vertex[4096];
    private int _count;
    private readonly List<Batch> _batches = [];
    /// <summary>Fills waiting to be drawn together: none covers another, and all are painted from one picture.</summary>
    private readonly List<SwfScene.Command> _pending = [];
    private ResourceSet? _pendingTexture;
    private Vector2 _size;

    /// <summary>What was drawn; larger than the drawn size, which starts at its top left. Replaced by <see cref="Resize"/>.</summary>
    public Texture? Output { get; private set; }

    public SwfGpuRenderer(GraphicsDevice device)
    {
        _device = device;
        _up = device.IsClipSpaceYInverted ? -1 : 1;
        var factory = device.ResourceFactory;
        _commands = factory.CreateCommandList();
        _shaders = factory.CreateFromSpirv(
            new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(VertexShader), "main"),
            new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(FragmentShader), "main"),
            new CrossCompileOptions());
        _layout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Picture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("Clamped", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("Repeated", ResourceKind.Sampler, ShaderStages.Fragment)));
        Sampler Make(SamplerAddressMode mode) => factory.CreateSampler(new SamplerDescription(mode, mode, mode,
            SamplerFilter.MinLinear_MagLinear_MipLinear, null, 0, 0, 16, 0, SamplerBorderColor.TransparentBlack));
        _clamp = Make(SamplerAddressMode.Clamp);
        _repeat = Make(SamplerAddressMode.Wrap);
        var limit = (TextureSampleCount)Math.Min((int)device.GetSampleCountLimit(Colour, false), (int)device.GetSampleCountLimit(Stencil, true));
        _samples = limit < TextureSampleCount.Count8 ? limit : TextureSampleCount.Count8;
        _white = Load(1, 1, [255, 255, 255, 255], false);
    }

    /// <summary>Whether the target is too small, or much too large, for a picture; <see cref="Resize"/> then replaces it.</summary>
    public bool Fits(int width, int height) => Output is { } o && o.Width >= width && o.Height >= height && o.Width < width + 2 * Step && o.Height < height + 2 * Step;

    public void Resize(int width, int height)
    {
        ReleaseTarget();
        uint w = ((uint)width + Step - 1) / Step * Step, h = ((uint)height + Step - 1) / Step * Step;
        var factory = _device.ResourceFactory;
        _colour = factory.CreateTexture(TextureDescription.Texture2D(w, h, 1, 1, Colour, TextureUsage.RenderTarget, _samples));
        _stencil = factory.CreateTexture(TextureDescription.Texture2D(w, h, 1, 1, Stencil, TextureUsage.DepthStencil, _samples));
        Output = factory.CreateTexture(TextureDescription.Texture2D(w, h, 1, 1, Colour, TextureUsage.RenderTarget | TextureUsage.Sampled));
        // The pipelines only need the formats, which stay.
        _framebuffer = factory.CreateFramebuffer(new FramebufferDescription(_stencil, _colour));
    }

    /// <summary>Draws a scene over an opaque background into <see cref="Output"/>. Once a frame at most: the last draw has to be done.</summary>
    public void Render(SwfScene scene, int width, int height, Vector3 background)
    {
        if (_framebuffer == null) return;
        _draw++;
        foreach (var (key, picture) in _pictures.Where(p => _draw - p.Value.Used > KeepFor).ToList())
        {
            _pictures.Remove(key);
            picture.Dispose();
        }
        Build(scene, width, height);

        uint bytes = (uint)(_count * Marshal.SizeOf<Vertex>());
        if (_buffer == null || _buffer.SizeInBytes < bytes)
        {
            _buffer?.Dispose();
            _buffer = _device.ResourceFactory.CreateBuffer(new BufferDescription(Math.Max(bytes * 3 / 2, 1 << 16), BufferUsage.VertexBuffer | BufferUsage.Dynamic));
        }
        if (_count > 0) _device.UpdateBuffer(_buffer, 0, _vertices.AsSpan(0, _count));

        _commands.Begin();
        _commands.SetFramebuffer(_framebuffer);
        _commands.ClearColorTarget(0, new RgbaFloat(background.X, background.Y, background.Z, 1f));
        _commands.ClearDepthStencil(1f, 0);
        _commands.SetViewport(0, new Viewport(0, 0, width, height, 0, 1));
        _commands.SetScissorRect(0, 0, 0, (uint)width, (uint)height);
        _commands.SetVertexBuffer(0, _buffer);
        State? state = null;
        ResourceSet? texture = null;
        foreach (var batch in _batches)
        {
            if (state != batch.State)
            {
                _commands.SetPipeline(PipelineOf(batch.State));
                state = batch.State;
                texture = null;
            }
            if (texture != batch.Texture) _commands.SetGraphicsResourceSet(0, texture = batch.Texture);
            _commands.Draw(batch.Count, 1, batch.Start, 0);
        }
        if (_samples == TextureSampleCount.Count1) _commands.CopyTexture(_colour, Output);
        else _commands.ResolveTexture(_colour, Output);
        _commands.End();
        _device.SubmitCommands(_commands);
    }

    // ---- Building ---------------------------------------------------------------------------------------------------

    private void Build(SwfScene scene, int width, int height)
    {
        _size = new Vector2(width, height);
        _count = 0;
        _batches.Clear();
        _pending.Clear();
        // The bits of masks in force, and of those being drawn. Past seven deep a mask has no bit and hides nothing.
        var active = new Stack<byte>();
        var making = new Stack<byte>();
        byte inForce = 0, used = 0;
        State Now(Pass pass) => new(pass, inForce, making.TryPeek(out byte bit) ? bit : (byte)0);
        foreach (var c in scene.Commands)
        {
            switch (c.Op)
            {
                case SwfScene.Op.MaskBegin:
                {
                    Flush(Now(Pass.Cover));
                    byte bit = 2;
                    while (bit != 0 && (used & bit) != 0) bit <<= 1;
                    used |= bit;
                    making.Push(bit);
                    continue;
                }
                case SwfScene.Op.MaskEnd:
                    Flush(Now(Pass.Cover));
                    active.Push(making.Pop());
                    inForce |= active.Peek();
                    continue;
                case SwfScene.Op.MaskPop:
                {
                    Flush(Now(Pass.Cover));
                    byte bit = active.Pop();
                    inForce &= (byte)~bit;
                    used &= (byte)~bit;
                    if (bit == 0) continue;
                    int start = _count;
                    Box(Vector2.Zero, _size, null);
                    Add(new State(Pass.ClearMask, 0, bit), _white.Set, start);
                    continue;
                }
            }
            bool mask = making.TryPeek(out byte building);
            if (mask && building == 0) continue;
            if (c.MaxX <= 0 || c.MaxY <= 0 || c.MinX >= width || c.MinY >= height) continue;
            var texture = mask ? _white.Set : TextureOf(c.Paint!);
            if (c.Form == SwfScene.Form.Quad)
            {
                Flush(Now(Pass.Cover));
                int start = _count;
                var paint = mask ? null : c.Paint;
                Vector2 p0 = c.Edges[0], p1 = c.Edges[2], p2 = c.Edges[4], p3 = c.Edges[6];
                Push(p0, paint); Push(p1, paint); Push(p2, paint);
                Push(p0, paint); Push(p2, paint); Push(p3, paint);
                Add(Now(mask ? Pass.QuadMask : Pass.Quad), texture, start);
                continue;
            }
            if (_pending.Count > 0 && (_pendingTexture != texture || _pending.Count >= 128 || Covers(c))) Flush(Now(Pass.Cover));
            _pendingTexture = texture;
            _pending.Add(c);
        }
        Flush(Now(Pass.Cover));
    }

    private bool Covers(in SwfScene.Command c)
    {
        // A pixel of room, as the boxes are drawn that much larger.
        foreach (var p in _pending)
            if (c.MinX < p.MaxX + 2 && p.MinX < c.MaxX + 2 && c.MinY < p.MaxY + 2 && p.MinY < c.MaxY + 2) return true;
        return false;
    }

    private void Flush(State state)
    {
        if (_pending.Count == 0) return;
        bool mask = state.Building != 0;
        int start = _count;
        foreach (var c in _pending)
        {
            if (c.Form == SwfScene.Form.Triangles) continue;
            var anchor = c.Edges[0];
            for (int i = 0; i + 1 < c.Edges.Length; i += 2)
            {
                if (c.Edges[i] == anchor || c.Edges[i + 1] == anchor) continue;
                Push(anchor, null); Push(c.Edges[i], null); Push(c.Edges[i + 1], null);
            }
        }
        Add(new State(Pass.Flip, 0, 0), _white.Set, start);
        start = _count;
        foreach (var c in _pending)
            if (c.Form == SwfScene.Form.Triangles)
                foreach (var p in c.Edges) Push(p, null);
        Add(new State(Pass.Mark, 0, 0), _white.Set, start);
        start = _count;
        foreach (var c in _pending)
            Box(Vector2.Max(new Vector2(c.MinX - 1, c.MinY - 1), Vector2.Zero), Vector2.Min(new Vector2(c.MaxX + 1, c.MaxY + 1), _size), mask ? null : c.Paint);
        Add(state with { Pass = mask ? Pass.CoverMask : Pass.Cover }, _pendingTexture!, start);
        if (mask)
        {
            int count = _count - start;
            _batches.Add(new Batch { State = new State(Pass.ClearFill, 0, 0), Texture = _white.Set, Start = (uint)start, Count = (uint)count });
        }
        _pending.Clear();
    }

    private void Add(State state, ResourceSet texture, int start)
    {
        if (_count == start) return;
        if (_batches.Count > 0 && _batches[^1] is var last && last.State == state && last.Texture == texture && last.Start + last.Count == start)
        {
            last.Count += (uint)(_count - start);
            _batches[^1] = last;
            return;
        }
        _batches.Add(new Batch { State = state, Texture = texture, Start = (uint)start, Count = (uint)(_count - start) });
    }

    private void Box(Vector2 min, Vector2 max, SwfScene.Paint? paint)
    {
        Vector2 b = new(max.X, min.Y), d = new(min.X, max.Y);
        Push(min, paint); Push(b, paint); Push(max, paint);
        Push(min, paint); Push(max, paint); Push(d, paint);
    }

    private void Push(Vector2 at, SwfScene.Paint? paint)
    {
        if (_count == _vertices.Length) Array.Resize(ref _vertices, _count * 2);
        ref var v = ref _vertices[_count++];
        v = default;
        v.Position = new Vector2(at.X / _size.X * 2 - 1, (1 - at.Y / _size.Y * 2) * _up);
        if (paint == null) return;
        if (paint.Plain) { v.Multiply = paint.Solid; return; }
        var cx = paint.Colour;
        v.Multiply = new Vector4(cx.MulR, cx.MulG, cx.MulB, cx.MulA) / 256f;
        v.Add = new Vector4(cx.AddR, cx.AddG, cx.AddB, cx.AddA) / 255f;
        var p = Vector2.Transform(at, paint.Inverse);
        if (paint.Bitmap is { } bitmap)
        {
            v.Uv = p / new Vector2(bitmap.Width, bitmap.Height);
            v.Kind = paint.Repeat ? 2 : 1;
        }
        else if (paint.Gradient!.Kind == SwfFillKind.LinearGradient)
        {
            v.Uv = new Vector2((p.X + 16384f) / 32768f, 0);
            v.Kind = 3;
        }
        else
        {
            v.Uv = p / 16384f;
            v.Kind = 4;
        }
    }

    // ---- Resources --------------------------------------------------------------------------------------------------

    private ResourceSet TextureOf(SwfScene.Paint paint)
    {
        if (paint.Plain) return _white.Set;
        object key = (object?)paint.Bitmap ?? paint.Gradient!;
        if (!_pictures.TryGetValue(key, out var picture))
        {
            if (paint.Bitmap is { } bitmap) picture = Load(bitmap.Width, bitmap.Height, bitmap.Rgba, true);
            else
            {
                var ramp = SwfScene.RampOf(paint.Gradient!);
                var pixels = new byte[ramp.Length * 4];
                for (int i = 0; i < ramp.Length; i++)
                    for (int c = 0; c < 4; c++) pixels[i * 4 + c] = (byte)(Math.Clamp(ramp[i][c], 0, 1) * 255f + 0.5f);
                picture = Load(ramp.Length, 1, pixels, false);
            }
            _pictures[key] = picture;
        }
        picture.Used = _draw;
        return picture.Set;
    }

    private Picture Load(int width, int height, byte[] rgba, bool mipmap)
    {
        var texture = new GpuTexture(_device, (uint)width, (uint)height, rgba, mipmap);
        return new Picture { Texture = texture, Set = _device.ResourceFactory.CreateResourceSet(new ResourceSetDescription(_layout, texture.DeviceTexture, _clamp, _repeat)) };
    }

    private Pipeline PipelineOf(State state)
    {
        if (_pipelines.TryGetValue(state, out var made)) return made;
        const byte fill = 1;
        byte active = state.Active, bit = state.Building;
        // What the stencil has to hold (under Test), and what a sample that passes or fails does to the bits in Write.
        (ComparisonKind Compare, StencilOperation Pass, StencilOperation Fail, byte Test, byte Write, byte Reference) s = state.Pass switch
        {
            Pass.Flip => (ComparisonKind.Always, StencilOperation.Invert, StencilOperation.Keep, 0xFF, fill, 0),
            Pass.Mark => (ComparisonKind.Always, StencilOperation.Replace, StencilOperation.Keep, 0xFF, fill, fill),
            Pass.Cover => (ComparisonKind.Equal, StencilOperation.Zero, StencilOperation.Zero, (byte)(active | fill), fill, (byte)(active | fill)),
            Pass.Quad => (ComparisonKind.Equal, StencilOperation.Keep, StencilOperation.Keep, active, 0, active),
            Pass.CoverMask => (ComparisonKind.Equal, StencilOperation.Replace, StencilOperation.Keep, (byte)(active | fill), bit, (byte)(active | fill | bit)),
            Pass.QuadMask => (ComparisonKind.Equal, StencilOperation.Replace, StencilOperation.Keep, active, bit, (byte)(active | bit)),
            Pass.ClearFill => (ComparisonKind.Always, StencilOperation.Zero, StencilOperation.Keep, 0xFF, fill, 0),
            _ => (ComparisonKind.Always, StencilOperation.Zero, StencilOperation.Keep, 0xFF, bit, 0),
        };
        var stencil = new StencilBehaviorDescription(s.Fail, s.Pass, s.Fail, s.Compare);
        var blend = state.Pass is Pass.Cover or Pass.Quad
            ? new BlendAttachmentDescription(true, BlendFactor.SourceAlpha, BlendFactor.InverseSourceAlpha, BlendFunction.Add, BlendFactor.Zero, BlendFactor.One, BlendFunction.Add)
            : new BlendAttachmentDescription(false, ColorWriteMask.None, BlendFactor.One, BlendFactor.Zero, BlendFunction.Add, BlendFactor.One, BlendFactor.Zero, BlendFunction.Add);
        var description = new GraphicsPipelineDescription(
            new BlendStateDescription(RgbaFloat.White, blend),
            new DepthStencilStateDescription(false, false, ComparisonKind.Always, true, stencil, stencil, s.Test, s.Write, s.Reference),
            RasterizerStateDescription.CullNone,
            PrimitiveTopology.TriangleList,
            new ShaderSetDescription(
            [
                new VertexLayoutDescription(
                    new VertexElementDescription("inPosition", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2),
                    new VertexElementDescription("inUv", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2),
                    new VertexElementDescription("inMultiply", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
                    new VertexElementDescription("inAdd", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
                    new VertexElementDescription("inKind", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float1)),
            ], _shaders),
            [_layout],
            _framebuffer!.OutputDescription);
        return _pipelines[state] = _device.ResourceFactory.CreateGraphicsPipeline(ref description);
    }

    private void ReleaseTarget()
    {
        _framebuffer?.Dispose();
        _colour?.Dispose();
        _stencil?.Dispose();
        Output?.Dispose();
        (_framebuffer, _colour, _stencil, Output) = (null, null, null, null);
    }

    public void Dispose()
    {
        ReleaseTarget();
        foreach (var picture in _pictures.Values) picture.Dispose();
        _pictures.Clear();
        _white.Dispose();
        foreach (var pipeline in _pipelines.Values) pipeline.Dispose();
        _pipelines.Clear();
        _buffer?.Dispose();
        _clamp.Dispose();
        _repeat.Dispose();
        _layout.Dispose();
        foreach (var shader in _shaders) shader.Dispose();
        _commands.Dispose();
    }
}

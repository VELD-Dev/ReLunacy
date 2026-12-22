using System.Globalization;
using System.Numerics;
using ReLunacy.Engine.Assets.Browser;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Rendering;
using ReLunacy.Engine.Rendering.Vulkan;
using ReLunacy.Engine.Scene;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility;
using LunaLog = ReLunacy.Utility.LunaLog;

namespace ReLunacy.Core.Placement;

/// <summary>
/// The picture A Crack in Time's menus show a model in (img://moby_image): the Moby an FSCommand names, alone, from the game's
/// camera (0x4AB01C): 45 degrees, straight on, at the distance the menu gives. The Moby comes from the open level, or from the
/// first of the game's levels that holds it. The profile has its own: Ratchet, larger, from 0x331B60's camera. Needs an open level: its renderer draws it.
/// </summary>
public sealed class UiModelRenderer : IDisposable
{
    // The profile's picture is larger than the menus' (0x3309CC, 0x4AB344).
    private const uint MenuSize = 400, ProfileSize = 640;
    private const double Interval = 1 / 30.0;

    private readonly SceneLighting _lighting = new();
    private static readonly IReadOnlyList<(Matrix4x4 world, Vector4 color, uint pickId)> NoVolumes = [];

    private int _art = -1, _item = -1;
    private bool _upgraded;
    private float _pitch, _yaw, _distance;
    private bool _distanceGiven, _changed, _profile;
    private Vector3 _ambient, _colourA, _colourB, _directionA, _directionB;
    private double _since;

    private object? _level;
    private int _builtArt = -1;
    private Task<(ulong Tuid, ulong Bangles, Engine.Packing.AssetCopy? Copy)>? _read;
    private ThumbnailService.Scene? _scene;
    private VulkanRenderer? _renderer;
    private Vector3 _centre;
    private float _radius;

    /// <summary>Whether a model was asked for that only an open level can show.</summary>
    public bool NeedsLevel => _art >= 0 && LunaWindow.Instance.Level == null;

    /// <summary>Answers the commands that set the model up.</summary>
    public bool Command(string name, string args)
    {
        string[] p = args.Split(':');
        float Num(int i) => i < p.Length && float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : 0f;
        Vector3 Triple() => new(Num(0), Num(1), Num(2));
        // As the game reads a colour (0x4AC750, 0x95C564): 128 a unit up to 255, then to linear.
        Vector3 Colour()
        {
            float Channel(int i) => MathF.Pow(Math.Clamp((int)(Num(i) * 128f), 0, 255) / 255f, 2.2f);
            return new Vector3(Channel(0), Channel(1), Channel(2));
        }
        bool Set(ref Vector3 to, Vector3 value)
        {
            _changed |= to != value;
            to = value;
            return true;
        }
        switch (name.ToLowerInvariant())
        {
            case "displayinvitem" when _profile:
                return true;
            case "displayinvitem":
                if (!int.TryParse(p[0], out int item)) return true;
                _item = item;
                Show(CrackInTimeUi.ArtOf(item, _upgraded));
                return true;
            case "changetov5":
                _upgraded = true;
                if (_item >= 0) Show(CrackInTimeUi.ArtOf(_item, true));
                return true;
            case "setinitialrotation":
                (float pitch, float yaw) = (Num(0), Num(1));
                _changed |= pitch != _pitch || yaw != _yaw;
                (_pitch, _yaw) = (pitch, yaw);
                return true;
            case "setrenderdistance":
                _distance = Num(0);
                _distanceGiven = _distance > 0;
                _changed = true;
                return true;
            case "setrendercolorambient": return Set(ref _ambient, Colour());
            case "setrendercolordira": return Set(ref _colourA, Colour());
            case "setrendercolordirb": return Set(ref _colourB, Colour());
            case "setrenderdira": return Set(ref _directionA, Direction(Triple()));
            case "setrenderdirb": return Set(ref _directionB, Direction(Triple()));
        }
        return false;
    }

    private static Vector3 Direction(Vector3 v) => v.LengthSquared() > 0 ? Vector3.Normalize(v) : Vector3.UnitY;

    /// <summary>Shows Ratchet as the profile does.</summary>
    public void ShowProfile()
    {
        _profile = true;
        Show(CrackInTimeUi.RatchetArt);
        (_pitch, _yaw) = (0f, 0f);
        // The game lights this one with the level it stands in; the second light, from the front, stands in for it.
        _ambient = new Vector3(0.7f);
        _colourB = Vector3.One;
    }

    /// <summary>Shows an art class as a new item starts: turned and as far as the game puts it (0x4AAEA0).</summary>
    private void Show(int art)
    {
        if (art < 0) return;
        _art = art;
        (_pitch, _yaw) = (0.1744f, 1.5708f);
        _distanceGiven = false;
        _changed = true;
    }

    /// <summary>The movie starts over.</summary>
    public void Restart()
    {
        _art = _item = -1;
        _upgraded = _profile = false;
        // The lights until a menu sets its own (0x4AB344).
        _ambient = new Vector3(0.15f);
        _colourA = new Vector3(0.44f);
        _colourB = new Vector3(0.15f);
        _directionA = new Vector3(-0.5328f, 0.55919f, -0.63508f);
        _directionB = new Vector3(0.18791f, -0.17365f, 0.966701f);
    }

    /// <summary>Moves the model along, once a frame while a menu shows it; a new picture, or null when nothing changed.</summary>
    public SwfBitmap? Update(double deltaTime)
    {
        var window = LunaWindow.Instance;
        if (!ReferenceEquals(_level, window.Level)) { Drop(); _level = window.Level; }
        if (_art < 0 || window.Level is not { } level || window.AssetManager is not { } assets) return null;
        try
        {
            if (_builtArt != _art) { Drop(); _builtArt = _art; Read(window, level); }
            if (_read is { IsCompleted: true } read)
            {
                _read = null;
                var (tuid, bangles, copy) = read.GetAwaiter().GetResult();
                _scene = tuid != 0 ? ThumbnailService.Singleton.MobyScene(tuid, bangles, copy, level, assets) : null;
                if (_scene == null) LunaLog.LogWarn($"[UI] No model for art class 0x{_art:X}.");
            }
            if (_scene != null && !assets.HasPendingUploads)
            {
                (_centre, _radius) = ThumbnailService.Bounds(_scene);
                _renderer = ThumbnailService.CreateRenderer(window, assets, _scene, null!, _profile ? ProfileSize : MenuSize);
                _scene = null;
                _changed = true;
            }
            _since += deltaTime;
            if (_renderer == null || !_changed || _since < Interval) return null;
            _since = 0;
            _changed = false;
            return Render(window, _renderer);
        }
        catch (Exception e)
        {
            LunaLog.LogError($"[UI] Model 0x{_art:X} failed: {e.Message}");
            Drop();
            _builtArt = _art;
            return null;
        }
    }

    private void Read(LunaWindow window, Engine.Loading.Readers.LevelData level)
    {
        if (window.fileManager is not { } files || GameAssetCopies.Target() is not { } target) return;
        string source = Path.GetFullPath(files.SourcePath);
        string folder = File.Exists(source) ? Path.GetDirectoryName(source)! : source;
        int art = _art, item = _profile ? -1 : _item;
        _read = Task.Run<(ulong, ulong, Engine.Packing.AssetCopy?)>(() =>
        {
            var levels = LevelArchive.Siblings(source);
            var own = levels.FirstOrDefault(l => Path.GetFullPath(l.Folder) == Path.GetFullPath(folder));
            if (own != null && CrackInTimeUi.MobyOf(own, art) is > 0 and var here) return (here, CrackInTimeUi.ShownBangles(own, here, item) ?? ulong.MaxValue, null);
            foreach (var other in levels)
                if (other != own && CrackInTimeUi.MobyOf(other, art) is > 0 and var tuid
                    && GameAssetCopies.ReadForPreview(new GameAsset(GameAssetKind.Moby, tuid, "", "", 0), other, target) is { } copy)
                    return (tuid, CrackInTimeUi.ShownBangles(other, tuid, item) ?? ulong.MaxValue, copy);
            return (0, 0, null);
        });
    }

    private SwfBitmap? Render(LunaWindow window, VulkanRenderer renderer)
    {
        uint size = _profile ? ProfileSize : MenuSize;
        float distance = _distanceGiven ? _distance : Math.Clamp(_radius, 0.75f, 2f) * 2.5f;
        // The game turns the model before a still camera; here the camera and the lights go round the still model.
        Matrix4x4.Invert(Matrix4x4.CreateRotationY(_yaw) * Matrix4x4.CreateRotationX(_pitch), out var back);
        Vector3 Back(Vector3 v) => Vector3.TransformNormal(v, back);
        var target = _profile ? Back(Vector3.UnitY) : _centre;
        var eye = _profile ? Back(new Vector3(0f, 1f, 3.4f)) : _centre + Back(new Vector3(0f, 0f, -distance));
        var camera = new EditorCamera(eye, target, Back(Vector3.UnitY), 45f, 0.05f, 100f);
        camera.Resize(size, size);
        camera.Update();
        var light = _lighting.BuildLightData(eye);
        light.EnvHasLighting = 1f;
        light.EnvAmbient = _ambient;
        light.EnvLight0Colour = _colourA;
        light.EnvLight1Colour = _colourB;
        light.EnvDirection0 = Back(_directionA);
        light.EnvDirection1 = Back(_directionB);
        renderer.RetailBackfaceCulling = Program.Settings.BackfaceCulling;

        ThumbnailImage? Over(float shade)
        {
            renderer.ClearColour = new Vector4(shade, shade, shade, 1f);
            renderer.Frame(camera.GetView(), camera.GetProjection(), light, NoVolumes, 0.1f, selected: null, outlineColor: default,
                outlineThickness: 0f, cameraPosition: eye, mobyDistanceCulling: false, lit: Program.Settings.EnableLighting);
            renderer.SubmitFrameBlocking();
            return ThumbnailService.ReadBack(window.GraphicsDevice, renderer.ColorTexture);
        }

        // What black and white behind the model differ by is what shows through it.
        if (Over(0f) is not { } black || Over(1f) is not { } white) return null;
        var pixels = new byte[black.Rgba.Length];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int through = Math.Clamp(white.Rgba[i + 1] - black.Rgba[i + 1], 0, 255);
            int alpha = 255 - through;
            if (alpha == 0) continue;
            for (int c = 0; c < 3; c++) pixels[i + c] = (byte)Math.Min(255, black.Rgba[i + c] * 255 / alpha);
            pixels[i + 3] = (byte)alpha;
        }
        return new SwfBitmap(black.Width, black.Height, pixels);
    }

    private void Drop()
    {
        _renderer?.Dispose();
        _renderer = null;
        _scene = null;
        _read = null;
        _builtArt = -1;
    }

    public void Dispose() => Drop();
}

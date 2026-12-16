using System.Numerics;
using Newtonsoft.Json;
using ReLunacy.Utility;
using NeoVeldrid;

public enum UpdateChannel
{
    Stable,
    Nightly,
}

/// <summary>What the hierarchy's top folders are (BasicEntityExplorer).</summary>
public enum HierarchyGroupBy
{
    Layer,
    Pod,
    Area,
    Scent,
    Type,
}

/// <summary>One saved dockspace layout: the raw ImGui ini blob (dock node tree + whichever windows
/// were already open when it was saved), plus which Frame TYPES were open and which dock node each
/// one was docked into. The ini blob alone isn't enough to restore a frame that's currently CLOSED:
/// ImGui only auto-places a window when it calls Begin() with the same identity string the ini
/// recorded, and that string embeds a "###{frameId}" suffix assigned by a per-session counter -
/// reopening a closed frame gives it a brand new id that will essentially never match, no matter
/// how faithfully the ini itself is reproduced. FrameDockIds is what lets DockspaceLayoutManager
/// reopen a missing frame and explicitly place it, instead of it appearing correctly docked only by
/// accident (or not at all).</summary>
public class SavedLayout
{
    public string Ini = string.Empty;
    // Frame.GetType().Name -> the live DockId (ImGuiWindowPtr.DockId) that window had when saved.
    // Only frames that were actually DOCKED somewhere (not floating) get an entry here - a floating
    // window has nothing meaningful to force a reopened frame into. See DockspaceLayoutManager.
    public Dictionary<string, uint> FrameDockIds = [];
}

[JsonObject]
public class EditorSettings
{
    public bool DebugMode;
    // Windowed-mode geometry (desktop coordinates - see EditorWindow.GetWindowSize), and whether the
    // editor was maximized on exit. Only WindowMaximized is ever true-to-life while maximized -
    // WindowWidth/Height deliberately keep whatever they were the last time the window was NOT
    // maximized (see LunaWindow.OnClose), since SDL reports the maximized/screen-filling size while
    // maximized, not a size worth restoring to. Defaults to maximized on a fresh install rather than
    // a fixed 1280x720, matching every other editor-style app's expected first-launch experience.
    public int WindowWidth;
    public int WindowHeight;
    public bool WindowMaximized;
    // Render menu's per-type visibility toggles + Moby distance culling - mirrors of
    // EntityManager.Singleton's own render{Mobys,Ties,...}/MobyDistanceCullingEnabled fields.
    // EntityManager (ReLunacy.Engine) can't read these directly - it has no reference to this
    // app-layer settings object (same reason VolumeWireThickness/VolumeColor are synced in from
    // View3D every frame instead) - so RenderMenuDraw writes through to both on every toggle
    // instead, and Window.Init copies these into EntityManager.Singleton once at startup so the
    // very first frame already reflects last session's choices, not the engine's own hardcoded
    // defaults. Not level-specific state (unlike per-zone visibility, which resets with each level
    // load) - these are "what kinds of things do I want to see" preferences that should carry over
    // regardless of which level is open.
    public bool RenderMobys;
    public bool RenderTies;
    public bool RenderUFrags;
    public bool RenderFoliage;
    // Inverted so a settings file from before shrubs swayed lets them sway.
    public bool StillShrubs;
    public bool RenderVolumes;
    // Inverted so a settings file from before the cameras (and the other controllers) existed shows them.
    public bool HideCameras;
    public bool HideControllers;
    public bool HideMeshless;
    // The hierarchy's Group by switch.
    public HierarchyGroupBy HierarchyGroupBy;
    public bool HidePaths;
    // The level view's particle effects. Inverted, as the cameras' switch, so older settings files show them.
    public bool HideEffects;
    // The space sector boundary shell. Inverted, as the effects' switch, so older settings files show it.
    public bool HideSectorBounds;
    // The Aphelion's flight height plane. Inverted like the boundary's switch.
    public bool HideFlyPlane;
    // Water bodies and vertical fog. Inverted like the fly plane's switch.
    public bool HideWater;
    public bool RenderNavmesh;
    public bool RenderCollision;
    public bool RenderMobyCollision;
    // The collision overlay's look (the viewport toolbar's collision panel). Read by View3D each frame.
    public ReLunacy.Engine.Rendering.CollisionColorMode CollisionColorMode;
    public ReLunacy.Engine.Rendering.CollisionCategories CollisionCategories;
    public ReLunacy.Engine.Rendering.CollisionPrimitiveKinds CollisionPrimitiveKinds;
    public float CollisionOpacity;
    public bool CollisionOutlines;
    // The Moby collision layer's own filters and colours, shared by the 3D view and the asset viewer.
    public ReLunacy.Engine.Rendering.MobyCollisionParts MobyCollisionParts;
    public ReLunacy.Engine.Rendering.MobyCollisionColorMode MobyCollisionColorMode;
    public ReLunacy.Engine.Rendering.CollisionPrimitiveKinds MobyCollisionPrimitiveKinds;
    public uint MobyCollisionMaskBits;
    public bool RenderBoundingSpheres;
    public bool RenderSky;
    public bool GameShaders;
    public bool OldEngineFog;
    public bool OldEngineReflections;
    public bool MobyDistanceCullingEnabled;
    public float RenderDistance;
    public float CamMoveSpeed;
    public float CamMaxSpeed;
    public float CamFOV;
    public float CamSensivity;
    public bool FrustrumCulling;
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
    public uint MSAA_Level; // TextureSampleCount ordinal (0 = disabled, 1 = 2x, 2 = 4x, etc.)
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
    public bool EnableFxaa;
    public bool VSync;
    public GraphicsBackend GraphicsBackend;
    public int TargetFPS;
    public double FrametimeCap;
    public string Language = "en";
    public bool UseFallbackLanguage;
    public bool OverlayFramerate;
    public bool OverlayLevelStats;
    public bool OverlayProfiler;
    public bool OverlayCamInfo;
    public int ProfilerRefreshRate;
    public int ProfilerFrameSampleSize;
    public float OverlayOpacity;
    public Vector2 OverlayPadding;
    public int OverlayPos;
    public float ToolsGizmoSize;
    public bool GizmoLocal;
    public bool GizmoSnapEnabled;
    // Absolute snaps the result to multiples of the step; relative snaps the drag.
    public bool GizmoSnapAbsolute;
    // Ctrl+Alt surface drag: turn the object's up to the surface normal instead of keeping it upright.
    public bool GizmoSurfaceAlign;
    public float GizmoSnapTranslation;
    public float GizmoSnapRotation;
    public float GizmoSnapScale;
    public float VolumeWireThickness;
    // The camera controllers' model, relative to the OBJ's own size (EntityCamera.ModelScale).
    public float CameraModelScale;
    // The controller icons' size, relative to the controller diamond.
    public float ControllerIconScale;
    // Horizontal FOV, in degrees, of a camera looked through when its settings give none and the game's own
    // default is not known (View3D.GameDefaultFieldOfView).
    public float CameraPovFov;
    // Hook on RPCS3: how often, in milliseconds, the game's Mobys (positions, bangles) and the inspected Moby's
    // fields are read. 0 reads the fields every frame.
    public int LiveMobyIntervalMs;
    public int LiveFieldsIntervalMs;
    // Hook on RPCS3: draw the Mobys the game spawned (bolts, the wrench, Clank).
    public bool LiveShowSpawned;
    // Mobys in the 3D View play their idle clip.
    public bool PlayDefaultAnimations;
    public Vector4 VolumeColor;
    public Vector4 NavmeshColor;
    public Vector4 VolumeSelectedColor;
    public Vector4 SelectionOutlineColor;
    internal LunaLog.LogLevel LogLevel;
    public Dictionary<string, string> CustomShaders = [];
    // The Objects Library's favourite assets per game (the game's id as the key): "M:" or "T:" and the asset's
    // id in hex, Moby or Tie.
    public Dictionary<string, List<string>> AssetFavourites = [];
    // The Mobys and Ties the user added to the Objects Library's Quick access, per game, keyed as AssetFavourites.
    public Dictionary<string, List<string>> QuickAccess = [];
    // Dockspace layouts saved via View > Layout > Save Current Layout As... - each value is an ImGui
    // ini-settings blob (ImGui.SaveIniSettingsToMemoryS/LoadIniSettingsFromMemory), which captures
    // every dock node split and window dock assignment in one string. ActiveLayoutName is which of
    // these (if any) is currently in effect; it's re-saved on exit (DockspaceLayoutManager.
    // SaveActiveLayout) so in-session tweaks persist, and reloaded on next startup (Window.Init) so
    // the editor reopens exactly as it was left.
    //
    // null/empty means "no saved layout selected" - deliberately NOT defaulted to "Default": that
    // string is also the hardcoded DockBuilder preset's name (DockspacePreset.Default, and the
    // literal MenuItem in View > Layout), so if a real SavedLayouts["Default"] entry existed too,
    // the Layout menu would render both a MenuItem and a BeginMenu with the same ID ("Default"),
    // which is exactly the "PopID"/duplicate-ID assertion this caused. It also meant TryLoadLayout
    // succeeded on every launch after the first (since SaveActiveLayout unconditionally wrote to
    // whatever ActiveLayoutName was, which used to default to "Default"), permanently short-circuiting
    // ApplyDefaultLayout via _layoutApplied and replaying whatever the last (possibly undocked) ini
    // blob was instead - nothing ever looked "pre-docked" again. See EditorSettings.TryLoadFromFile
    // for the one-time migration that clears an already-poisoned "Default" entry on existing installs.
    public Dictionary<string, SavedLayout> SavedLayouts = [];
    public string? ActiveLayoutName;
    // Last USRDIR path scanned in the Game Browser frame (File > Open Game Browser) - persisted
    // across both frame reopens and app restarts so the browser doesn't start empty every time.
    // See GameBrowserFrame's constructor, which auto re-scans this path (if set) as soon as the
    // frame is opened, instead of making the user re-Browse/Paste/Scan it by hand every session.
    public string GameBrowserRootPath = string.Empty;
    // File > Recent Projects: .lunaproj paths, newest first (ProjectSession.Remember).
    public List<string> RecentProjects = [];
    // Where File > New Project suggests putting a project; the last location used.
    public string ProjectsFolder = string.Empty;
    // Opt-in only: the outline's history documents that both winding-based and
    // normal-based backface techniques were tried for the selection outline and both broke -
    // triangle winding in these source assets isn't reliably consistent (sometimes not even within
    // a single mesh), which is why AssetManager hardcodes CULL_NONE by default. This flag exists so
    // culling can be flipped on live, per-session, to see how bad it actually is on real data rather
    // than assuming - not a confirmed-safe rendering mode.
    public bool BackfaceCulling;
    // Stable checks GitHub's "latest release"; Nightly checks the rolling "nightly" tag (see
    // UpdateChecker). Independent of which build is actually running.
    public UpdateChannel UpdateChannel;

    /// <summary>Whether the update check offers prereleases (alphas, betas, release candidates) on
    /// the stable channel. Ignored when the running build is ITSELF a prerelease, which would
    /// otherwise be stranded with no update ever offered - see UpdateChecker.</summary>
    public bool IncludePrereleases;
    // First real lighting pass for the live renderer (see LitModelShaderSource); everything else
    // is unlit. Opt-in, off by default as experimental.
    public bool EnableLighting;
    // Name of a Themes/<name>.json file for the Lua code editor. Missing or unreadable falls back
    // to the built-in defaults rather than leaving the editor unreadable.
    public string CodeEditorTheme = "dark";
    // Scene-wide default texture filtering for the 3D view (AssetManager also supports per-texture
    // overrides, see AssetManager.SetTextureFiltering).
    public ReLunacy.Engine.Rendering.TextureFiltering TextureFiltering;

    // Far clip for the asset viewer's preview camera only (the 3D view uses RenderDistance instead).
    // Adjustable from the overlay toolbar over the preview.
    public float AssetViewerFarPlane;

    // The asset viewer's Tie and Moby collision overlay: shown, shown without the render mesh, Ties coloured by material.
    public bool AssetViewerCollision;
    public bool AssetViewerCollisionOnly;
    public bool AssetViewerCollisionByMaterial;

    // Clear colour of the asset viewer's preview, set from its overlay toolbar.
    public Vector4 AssetViewerBackground;

    public bool HideStartupConfigMessage;

    [JsonIgnore]
    public static readonly Vector4 DefaultAssetViewerBackground = new(0.68f, 0.85f, 0.90f, 1f);

    [JsonIgnore]
    public float CamFOVRad => CamFOV * (MathF.PI / 180f);

    [JsonIgnore]
    public string SettingsFilePath { get; private set; } = string.Empty;

    [JsonConstructor]
    public EditorSettings()
    {
        DebugMode = false;
        WindowWidth = 1280;
        WindowHeight = 720;
        WindowMaximized = true;
        RenderMobys = true;
        RenderTies = true;
        RenderUFrags = true;
        RenderFoliage = true;
        RenderVolumes = true;
        RenderNavmesh = false;
        RenderCollision = false;
        RenderMobyCollision = false;
        CollisionColorMode = ReLunacy.Engine.Rendering.CollisionColorMode.Type;
        CollisionCategories = ReLunacy.Engine.Rendering.CollisionCategories.All;
        CollisionPrimitiveKinds = ReLunacy.Engine.Rendering.CollisionPrimitiveKinds.All;
        CollisionOpacity = 0.85f;
        CollisionOutlines = true;
        MobyCollisionParts = ReLunacy.Engine.Rendering.MobyCollisionParts.All;
        MobyCollisionColorMode = ReLunacy.Engine.Rendering.MobyCollisionColorMode.Kind;
        MobyCollisionPrimitiveKinds = ReLunacy.Engine.Rendering.CollisionPrimitiveKinds.All;
        MobyCollisionMaskBits = uint.MaxValue;
        RenderBoundingSpheres = false;
        RenderSky = true;
        GameShaders = true;
        OldEngineFog = true;
        OldEngineReflections = true;
        MobyDistanceCullingEnabled = true;
        RenderDistance = 3000f;
        CamMoveSpeed = 15f;
        CamMaxSpeed = 25f;
        CamFOV = 82.4f;
        CamSensivity = 1f;
        FrustrumCulling = true;
        VSync = false;
        GraphicsBackend = GraphicsBackend.Vulkan;
        TargetFPS = 60;
        FrametimeCap = 1.0 / 60.0;
        MSAA_Level = 0;
        Language = "en";
        UseFallbackLanguage = true;
        OverlayFramerate = true;
        OverlayLevelStats = false;
        OverlayProfiler = false;
        OverlayCamInfo = true;
        ProfilerRefreshRate = 250;
        ProfilerFrameSampleSize = 10;
        OverlayOpacity = 0.35f;
        OverlayPadding = new Vector2(10f, 10f);
        OverlayPos = 0;
        ToolsGizmoSize = 0.06f;
        GizmoLocal = false;
        GizmoSnapEnabled = false;
        GizmoSnapAbsolute = false;
        GizmoSurfaceAlign = false;
        GizmoSnapTranslation = 1.0f;
        GizmoSnapRotation = 15.0f;
        GizmoSnapScale = 0.25f;
        VolumeWireThickness = 0.1f;
        CameraModelScale = 0.5f;
        ControllerIconScale = 3f;
        CameraPovFov = 75.9f;
        LiveMobyIntervalMs = 33;
        LiveFieldsIntervalMs = 33;
        LiveShowSpawned = true;
        PlayDefaultAnimations = true;
        VolumeColor = new Vector4(1f, 1f, 0f, 1f);
        // Semi-transparent blue; alpha is the overlay's opacity over the level.
        NavmeshColor = new Vector4(0.2f, 0.45f, 1f, 0.35f);
        VolumeSelectedColor = new Vector4(1f, 1f, 1f, 1f);
        SelectionOutlineColor = new Vector4(1f, 0.65f, 0f, 1f);
        BackfaceCulling = false;
        UpdateChannel = UpdateChannel.Stable;
        IncludePrereleases = false;
        EnableLighting = false;
        CodeEditorTheme = "dark";
        AssetViewerFarPlane = 100f;
        AssetViewerBackground = DefaultAssetViewerBackground;
        // Bilinear by default, matching the game's own PS3 behavior; Point is selectable for raw texel data.
        TextureFiltering = ReLunacy.Engine.Rendering.TextureFiltering.Bilinear;
#if DEBUG
        LogLevel = LunaLog.LogLevel.Debug;
#else
        LogLevel = LunaLog.LogLevel.Info;
#endif
        CustomShaders = [];
        SavedLayouts = [];
        ActiveLayoutName = null;
        HideStartupConfigMessage = false;
    }

    public void SaveSettingsToFile()
    {
        string output = JsonConvert.SerializeObject(this, Formatting.Indented);
        File.WriteAllText(SettingsFilePath, output);
    }

    public void ReloadSettings() => JsonConvert.PopulateObject(File.ReadAllText(SettingsFilePath), this);

    public static bool TryLoadFromFile(string path, out EditorSettings? settings)
    {
        if (File.Exists(path))
        {
            try
            {
                settings = JsonConvert.DeserializeObject<EditorSettings>(File.ReadAllText(path));
            }
            catch (JsonException)
            {
                // SavedLayouts changed shape (plain ini string -> SavedLayout object) after this
                // field already shipped once - an old file's SavedLayouts entries won't deserialize
                // into the new type, and Newtonsoft aborts the whole object on a field failure like
                // this rather than skipping just that field. Treating that as "no file" (LoadOrCreate
                // then makes a fresh one, rewriting the file) loses the rest of the settings too, but
                // that's still better than crashing on launch - this is pre-release software still
                // under active layout-feature development, not a shipped format to migrate carefully.
                settings = null;
            }
            if (settings != null)
            {
                settings.SettingsFilePath = path;
                // One-time cleanup for installs that saved a settings file before ActiveLayoutName
                // stopped defaulting to "Default" - see the field's doc comment for why a
                // SavedLayouts["Default"] entry is never legitimate. Silent and self-healing: strips
                // it once, and it can't come back since nothing writes that key anymore.
                if (settings.SavedLayouts.Remove("Default") | (settings.ActiveLayoutName == "Default"))
                    settings.ActiveLayoutName = null;
            }
            return settings != null;
        }
        settings = null;
        return false;
    }

    public static EditorSettings LoadOrCreate(string path)
    {
        if (TryLoadFromFile(path, out var settings) && settings != null)
            return settings;

        settings = new EditorSettings { SettingsFilePath = path };
        settings.SaveSettingsToFile();
        return settings;
    }
}

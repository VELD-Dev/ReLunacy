namespace ReLunacy.Utility;

/// <summary>Font Awesome 6 Free Solid glyphs, merged into the default ImGui font by ImGuiController.
/// Use anywhere ImGui takes text, directly or via <see cref="ImGuiPlus.Label"/> /
/// <see cref="ImGuiPlus.IconButton"/>. Stored as <c>\uXXXX</c> escapes in the Private Use Area
/// (0xE000-0xF8FF).</summary>
public static class Icons
{
    // General / app
    public const string Home = "\uf015";
    public const string Gear = "\uf013";
    public const string Gears = "\uf085";
    public const string Wrench = "\uf0ad";
    public const string Save = "\uf0c7";  // floppy-disk
    public const string Search = "\uf002";  // magnifying-glass
    public const string Close = "\uf00d";  // xmark
    public const string Check = "\uf00c";
    public const string Plus = "\uf067";
    public const string Minus = "\uf068";
    public const string Trash = "\uf1f8";
    public const string Star = "\uf005";
    public const string Download = "\uf019";
    public const string Upload = "\uf093";
    public const string Refresh = "\uf021";  // arrows-rotate
    public const string Info = "\uf05a";  // circle-info
    public const string Warning = "\uf071";  // triangle-exclamation

    // Files / assets
    public const string Folder = "\uf07b";
    public const string FolderOpen = "\uf07c";
    public const string File = "\uf15b";
    public const string ArrowLeft = "\uf060";
    public const string ArrowRight = "\uf061";
    public const string ArrowUp = "\uf062";
    public const string List = "\uf03a";
    public const string Grid = "\uf00a";  // table-cells

    // View / visibility
    public const string Eye = "\uf06e";
    public const string EyeSlash = "\uf070";
    public const string Camera = "\uf030";
    public const string Play = "\uf04b";
    public const string Pause = "\uf04c";

    // Level assets (the editor's domain)
    public const string Cube = "\uf1b2";  // mobys
    public const string Cubes = "\uf1b3";  // ties
    public const string Ghost = "\uf6e2";  // meshless objects
    public const string Image = "\uf03e";  // textures
    public const string Palette = "\uf53f";  // shaders / materials
    public const string VectorSquare = "\uf5cb";  // volumes
    public const string Map = "\uf279";  // level
    public const string MountainSun = "\ue52f";  // UFrags
    public const string Tree = "\uf1bb";  // foliage
    public const string Seedling = "\uf4d8";  // shrubs
    public const string VolumeHigh = "\uf028";  // sounds
    public const string Font = "\uf031";  // text tables
    public const string CircleDot = "\uf192";  // bounding spheres
    public const string Filter = "\uf0b0";
    public const string BezierCurve = "\uf55b";  // paths
    public const string Droplet = "\uf043";
    public const string LayerGroup = "\uf5fd";
    public const string WindowMaximize = "\uf2d0";  // UI editor
    public const string Route = "\uf4d7";  // navmesh
    public const string DrawPolygon = "\uf5ee";  // collision
    public const string Shapes = "\uf61f";  // Moby collision
    public const string Fire = "\uf06d";  // effects
    public const string Globe = "\uf0ac";  // sector boundary
    public const string Plane = "\uf072";  // fly height
    public const string Flag = "\uf024";  // Clues
    public const string Skull = "\uf54c";  // death Clues
    public const string WandSparkles = "\ue2ca";  // FX controllers
    public const string Smog = "\uf75f";  // fog
    public const string LocationDot = "\uf3c5";  // location volumes
    public const string Bolt = "\uf0e7";  // quick access

    // Lighting
    public const string Lightbulb = "\uf0eb";
    public const string Sun = "\uf185";
    public const string Microchip = "\uf2db";  // RSX (game) shaders

    // Debug / dev
    public const string Bug = "\uf188";
    public const string Code = "\uf121";
    public const string Terminal = "\uf120";
    public const string Gamepad = "\uf11b";

    // Editing
    public const string Undo = "\uf2ea";  // rotate-left
    public const string Redo = "\uf2f9";  // rotate-right
    public const string Stop = "\uf04d";
    public const string StepForward = "\uf051";
    public const string StepBackward = "\uf048";
    public const string Film = "\uf008";
    public const string Key = "\uf084";
    public const string Copy = "\uf0c5";
    public const string Pen = "\uf304";
    public const string Magnet = "\uf076";
    public const string ArrowDown = "\uf063";
    public const string Keyboard = "\uf11c";
    public const string External = "\uf35d";  // up-right-from-square
}

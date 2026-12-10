using System.Numerics;
using System.Runtime.InteropServices;
using ReLunacy.Core.Frames.Modals;
using ReLunacy.Core.Placement;
using ReLunacy.Core.Project;
using ReLunacy.Engine.Assets.LevelElements;
using ReLunacy.Engine.Importing;
using ReLunacy.Engine.Scene;
using ReLunacy.Engine.Rendering;
using ReLunacy.MenuBar;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>
/// View > Objects Library, docked left of the 3D view: a Quick access list on top (Clues, controllers, volumes and paths
/// the editor makes, then the Mobys and Ties the user added), then the level's loaded Moby and Tie classes as a grid of
/// 3D thumbnails (AssetThumbnails), searched by name, with favourites and quick access kept per game in the editor
/// settings. A tile is dragged into the 3D view to place a new instance there (InstancePlacer); that needs a new-engine
/// level. UFrags are not offered.
/// </summary>
public sealed class ObjectsLibraryFrame : DockedFrame
{
    protected override ImGuiCond DockingConditions { get; set; } = ImGuiCond.Appearing;
    protected override Vector2 DefaultPosition { get; set; } = ImGui.GetWorkCenter(ImGui.GetMainViewport());
    protected override ImGuiWindowFlags WindowFlags { get; set; } = ImGuiWindowFlags.None;
    internal override ImGuiDir DefaultDockSide => ImGuiDir.Left;

    /// <summary>What the payload of a drag carries (see <see cref="InstancePlacer.PayloadType"/>): a
    /// <see cref="PlaceableKind"/> and an asset id, or <see cref="BuiltInKind"/> and a <see cref="BuiltIn"/>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Payload
    {
        public int Kind;
        public ulong Id;
    }

    /// <summary>The payload kind of a dragged <see cref="BuiltIn"/>.</summary>
    public const int BuiltInKind = -1;

    /// <summary>The Quick access items every level has.</summary>
    public enum BuiltIn { BaseClue, DeathClue, FxController, VerticalFog, LocationVolume, Path, Volume, Controller }

    private static readonly (BuiltIn Item, string Icon)[] BuiltIns =
    [
        (BuiltIn.BaseClue, Icons.Flag),
        (BuiltIn.DeathClue, Icons.Skull),
        (BuiltIn.FxController, Icons.WandSparkles),
        (BuiltIn.VerticalFog, Icons.Smog),
        (BuiltIn.LocationVolume, Icons.LocationDot),
        (BuiltIn.Path, Icons.BezierCurve),
        (BuiltIn.Volume, Icons.VectorSquare),
        (BuiltIn.Controller, Icons.Gear),
    ];

    public static string BuiltInIcon(BuiltIn item) => BuiltIns.FirstOrDefault(b => b.Item == item).Icon ?? Icons.Cube;

    private sealed record Item(ulong Id, string Name);

    private const float ThumbSize = 96f;
    private const float Pad = 4f;

    private static string? _reveal;
    private bool _selectTies;

    /// <summary>Shows a class just imported: the library opens on the Ties tab, searched for its name.</summary>
    public static void Reveal(ulong id, string name)
    {
        _reveal = name;
        if (!LunaWindow.Instance.IsAnyFrameOpened<ObjectsLibraryFrame>()) LunaWindow.Instance.AddFrame(new ObjectsLibraryFrame());
    }

    private string _search = "";
    private bool _favouritesOnly;
    private List<Item> _mobys = [], _ties = [];
    private (object? Level, int Mobys, int Ties) _built;

    public ObjectsLibraryFrame()
    {
        FrameName = LM.Get("GUI_Frame_ObjectsLibrary");
    }

    protected override void Render(double deltaTime)
    {
        var window = LunaWindow.Instance;
        var level = window.Level;
        var assets = window.AssetManager;
        if (level == null || assets == null)
        {
            ImGui.TextDisabled(LM.Get("GUI_ObjectsLibrary_NoLevel"));
            return;
        }
        Rebuild(level, assets);
        AssetThumbnails.Singleton.Pump();

        if (_reveal != null) { _search = _reveal; _favouritesOnly = false; _selectTies = true; _reveal = null; }

        bool placeable = InstancePlacer.Available;
        DrawQuickAccess(placeable);

        ImGui.SetNextItemWidth(MathF.Max(80f, ImGui.GetContentRegionAvail().X - 36f));
        ImGui.InputTextWithHint("##asset_search", $"{Icons.Search}  {LM.Get("GUI_ObjectsLibrary_Search")}", ref _search, 128);
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Text, _favouritesOnly ? Gold : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        if (ImGui.Button($"{Icons.Star}##favourites_only")) _favouritesOnly = !_favouritesOnly;
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_ObjectsLibrary_FavouritesTip"));

        if (!placeable) ImGui.TextDisabled(LM.Get("GUI_ObjectsLibrary_NewEngineOnly"));

        if (!ImGui.BeginTabBar("##asset_kinds")) return;
        if (ImGui.BeginTabItem($"{Icons.Cube} {LM.Get("GUI_ObjectsLibrary_Mobys")}"))
        {
            DrawGrid(PlaceableKind.Moby, _mobys, placeable);
            ImGui.EndTabItem();
        }
        bool selectTies = _selectTies;
        _selectTies = false;
        if (ImGui.BeginTabItem($"{Icons.Cubes} {LM.Get("GUI_ObjectsLibrary_Ties")}", selectTies ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            ImGui.BeginDisabled(!ImportModelModal.Available);
            if (ImGui.Button(LM.Get("GUI_ObjectsLibrary_ImportModel"))) ImportModelModal.Choose();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(LM.Get(ImportModelModal.Available ? "GUI_ObjectsLibrary_ImportModelTip" : "GUI_ImportModel_ACiTOnly"));
            DrawGrid(PlaceableKind.Tie, _ties, placeable);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private static readonly Vector4 Gold = new(1f, 0.8f, 0.2f, 1f);

    /// <summary>The loaded classes, by name; built again when the level or the number of loaded classes changes.</summary>
    private void Rebuild(object level, AssetManager assets)
    {
        var data = LunaWindow.Instance.Level!;
        var key = (level, assets.Mobys.Count, assets.Ties.Count);
        if (_built == key) return;
        _built = key;
        _mobys = [.. assets.Mobys.Keys.Where(data.Mobys.ContainsKey)
            .Select(id => new Item(id, ShortName(data.Mobys[id].Name, id))).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];
        _ties = [.. assets.Ties.Keys.Where(data.Ties.ContainsKey)
            .Select(id => new Item(id, ShortName(data.Ties[id].Name, id))).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static string ShortName(string? name, ulong id) => !string.IsNullOrEmpty(name) ? name.Split('/')[^1] : $"{id:X}";

    // --- Favourites and quick access ----------------------------------------------------------------

    private static string GameKey => LunaWindow.Instance.Level?.GameDefinition?.Id.ToString() ?? "unknown";
    private static string AssetKey(PlaceableKind kind, ulong id) => $"{(kind == PlaceableKind.Moby ? 'M' : 'T')}:{id:X}";

    private static bool InList(Dictionary<string, List<string>> lists, PlaceableKind kind, ulong id) =>
        lists.TryGetValue(GameKey, out var list) && list.Contains(AssetKey(kind, id));

    private static void Toggle(Dictionary<string, List<string>> lists, PlaceableKind kind, ulong id)
    {
        if (!lists.TryGetValue(GameKey, out var list)) lists[GameKey] = list = [];
        string key = AssetKey(kind, id);
        if (!list.Remove(key)) list.Add(key);
        Program.Settings.SaveSettingsToFile();
    }

    private static bool IsFavourite(PlaceableKind kind, ulong id) => InList(Program.Settings.AssetFavourites, kind, id);
    private static bool IsQuick(PlaceableKind kind, ulong id) => InList(Program.Settings.QuickAccess, kind, id);

    // --- Quick access -------------------------------------------------------------------------------

    private readonly bool[] _canCreate = new bool[BuiltIns.Length];
    private double _canCreateAt = double.NegativeInfinity;

    private void DrawQuickAccess(bool placeable)
    {
        if (!ImGui.CollapsingHeader($"{Icons.Bolt}  {LM.Get("GUI_ObjectsLibrary_QuickAccess")}###quick_access", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var view = LunaWindow.Instance.IsAnyFrameOpened<View3D>() ? LunaWindow.Instance.GetFirstFrame<View3D>() : null;
        var region = placeable ? InstancePlacer.TargetRegion() : null;
        // What the region can make looks through its instances, so it is asked twice a second, not every frame.
        if (ImGui.GetTime() - _canCreateAt > 0.5)
        {
            _canCreateAt = ImGui.GetTime();
            for (int i = 0; i < BuiltIns.Length; i++) _canCreate[i] = region != null && CanCreate(BuiltIns[i].Item, region);
        }

        var user = new List<(PlaceableKind Kind, Item Item)>();
        if (Program.Settings.QuickAccess.TryGetValue(GameKey, out var keys))
            foreach (var key in keys)
            {
                var kind = key.StartsWith("T:") ? PlaceableKind.Tie : PlaceableKind.Moby;
                if (!ulong.TryParse(key.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out ulong id)) continue;
                if ((kind == PlaceableKind.Tie ? _ties : _mobys).FirstOrDefault(i => i.Id == id) is { } item) user.Add((kind, item));
            }

        var spacing = ImGui.GetStyle().ItemSpacing;
        var size = new Vector2(ThumbSize + Pad * 2f, ThumbSize + Pad * 2f + ImGui.GetTextLineHeight());
        int columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing.X) / (size.X + spacing.X)));
        int n = 0;
        ImGui.PushID("##quick");
        for (int i = 0; i < BuiltIns.Length; i++, n++)
        {
            if (n % columns != 0) ImGui.SameLine();
            DrawBuiltInTile(BuiltIns[i].Item, BuiltIns[i].Icon, size, view, _canCreate[i] && view != null);
        }
        foreach (var (kind, item) in user)
        {
            if (n++ % columns != 0) ImGui.SameLine();
            DrawTile(kind, item, size, placeable);
        }
        ImGui.PopID();
        ImGui.Spacing();
    }

    private static bool CanCreate(BuiltIn item, EntityRegion region) => item switch
    {
        BuiltIn.BaseClue or BuiltIn.DeathClue => ClueClass(item, region) != null,
        BuiltIn.FxController => FxTemplate(region) != null,
        BuiltIn.VerticalFog => InstancePlacer.ControllerTemplate(region, LevelWaterView.VerticalFogControllerClass) != null,
        BuiltIn.LocationVolume => PropertyInspectorFrame.CanLinkLocation(region),
        BuiltIn.Controller => region.Controllers.Any(c => c.Settings.Length >= 4),
        _ => true,
    };

    private static ClassOption? ClueClass(BuiltIn item, EntityRegion region)
    {
        if (item == BuiltIn.BaseClue) return InstancePlacer.ClueClass(region, "Base", 0x11D);
        var death = DeathClasses(region);
        return death.FirstOrDefault(o => o.Class == _deathClass) ?? death.FirstOrDefault(o => o.ClassName == "FallToDeath") ?? death.FirstOrDefault();
    }

    /// <summary>The Death Clue class last picked; a drag makes one of it.</summary>
    private static uint? _deathClass;

    /// <summary>The region's Clue classes that kill (ClueClasses.Hazard: Death, FallToDeath, DirectionalFallToDeath, FallFar).</summary>
    private static List<ClassOption> DeathClasses(EntityRegion region) =>
        [.. region.ClueClassOptions().Where(o => o.ClassName is { } n && ClueClasses.Hazard(n) == ClueHazard.Death)
            .OrderBy(o => o.ClassName, StringComparer.OrdinalIgnoreCase)];

    private static GameplayController? FxTemplate(EntityRegion region)
    {
        var game = LunaWindow.Instance.Level?.GameDefinition?.Id;
        return region.Controllers.Where(c => c.Settings.Length >= 4).GroupBy(c => c.Class).Select(g => g.First())
            .FirstOrDefault(c => string.Equals(c.ClassName ?? ClassFields.ClassName(game, c.Class), "FxController", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Makes <paramref name="item"/> at <paramref name="point"/> in the region of the selection and selects it.
    /// The Controller item has no single class and is made from its menu instead.</summary>
    public static void Create(BuiltIn item, View3D view, Vector3 point)
    {
        if (!InstancePlacer.Available || InstancePlacer.TargetRegion() is not { } region) return;
        var rotation = view.MoonRotation(point);
        switch (item)
        {
            case BuiltIn.BaseClue or BuiltIn.DeathClue:
                if (ClueClass(item, region) is { } option) InstancePlacer.CreateClue(option, point, rotation);
                break;
            case BuiltIn.FxController:
                if (FxTemplate(region) is { } fx) InstancePlacer.CreateController(fx, point, rotation);
                break;
            case BuiltIn.VerticalFog:
                // The fog's volume is the controller's first Volume reference, +0x14 on A Crack in Time.
                if (InstancePlacer.ControllerTemplate(region, LevelWaterView.VerticalFogControllerClass) is { } fog)
                    InstancePlacer.CreateControllerWithVolume(fog, 0x14, point, rotation);
                break;
            case BuiltIn.LocationVolume:
                if (PropertyInspectorFrame.CanLinkLocation(region) && InstancePlacer.CreateVolume(VolumeShape.Box, point, rotation) is EntityVolume volume)
                    PropertyInspectorFrame.EditLocation(volume);
                break;
            case BuiltIn.Path:
                InstancePlacer.CreatePath(point, view.CentrePlacement().Right);
                break;
            case BuiltIn.Volume:
                InstancePlacer.CreateVolume(VolumeShape.Box, point, rotation);
                break;
        }
    }

    private static void DrawBuiltInTile(BuiltIn item, string icon, Vector2 size, View3D? view, bool enabled)
    {
        ImGui.PushID((int)item);
        var origin = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton("##tile", size);
        bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        string name = LM.Get($"GUI_ObjectsLibrary_{item}");

        // The Controller and Death Clue tiles pick their class from a menu; the others make theirs on a double-click.
        bool menu = item is BuiltIn.Controller or BuiltIn.DeathClue;
        if (enabled && menu && clicked) ImGui.OpenPopup("##classes");
        if (enabled && !menu && hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) Create(item, view!, view!.CentrePlacement().Point);
        if (enabled && item != BuiltIn.Controller)
        {
            if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.None))
            {
                var payload = new Payload { Kind = BuiltInKind, Id = (ulong)item };
                unsafe { ImGui.SetDragDropPayload(InstancePlacer.PayloadType, &payload, (nuint)sizeof(Payload)); }
                ImGui.TextUnformatted($"{icon}  {name}");
                ImGui.EndDragDropSource();
            }
        }
        if (view != null && ImGui.BeginPopup("##classes"))
        {
            if (item == BuiltIn.Controller) CreateMenuDraw.ControllerItems(view);
            else if (InstancePlacer.TargetRegion() is { } region)
                foreach (var option in DeathClasses(region))
                    if (ImGui.MenuItem(option.ClassName ?? $"0x{option.Class:X}", "", option.Class == ClueClass(item, region)?.Class))
                    {
                        _deathClass = option.Class;
                        Create(item, view, view.CentrePlacement().Point);
                    }
            ImGui.EndPopup();
        }

        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(origin, origin + size, ImGui.GetColorU32(hovered && enabled ? ImGuiCol.FrameBgHovered : ImGuiCol.FrameBg), 4f);
        var imageMin = origin + new Vector2(Pad);
        DrawGlyph(dl, icon, imageMin, imageMin + new Vector2(ThumbSize), ImGui.GetColorU32(enabled ? ImGuiCol.Text : ImGuiCol.TextDisabled));
        dl.AddText(origin + new Vector2(Pad, Pad * 2f + ThumbSize), ImGui.GetColorU32(enabled ? ImGuiCol.Text : ImGuiCol.TextDisabled), Fit(name, ThumbSize));
        if (hovered && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            ImGui.SetTooltip(enabled ? $"{name}\n{LM.Get($"GUI_ObjectsLibrary_{item}Tip")}"
                : $"{name}\n{LM.Get(view == null ? "GUI_ObjectsLibrary_NeedsView"
                    : item == BuiltIn.LocationVolume ? "GUI_ObjectsLibrary_LocationUnavailable" : "GUI_ObjectsLibrary_Unavailable")}");
        ImGui.PopID();
    }

    /// <summary>A glyph scaled up to fill the box, centred.</summary>
    public static void DrawGlyph(ImDrawListPtr dl, string glyph, Vector2 min, Vector2 max, uint colour)
    {
        float scale = Math.Clamp((max.X - min.X) / 32f, 1f, 3f);
        float size = ImGui.GetFontSize() * scale;
        var glyphSize = ImGui.CalcTextSize(glyph) * scale;
        unsafe { dl.AddText(ImGui.GetFont(), size, (min + max - glyphSize) * 0.5f, colour, glyph); }
    }

    // --- The grid -----------------------------------------------------------------------------------

    private void DrawGrid(PlaceableKind kind, List<Item> items, bool placeable)
    {
        var shown = items.Where(i => (_search.Length == 0 || i.Name.Contains(_search, StringComparison.OrdinalIgnoreCase))
                                     && (!_favouritesOnly || IsFavourite(kind, i.Id))).ToList();
        // Favourites first.
        var sorted = shown.Where(i => IsFavourite(kind, i.Id)).Concat(shown.Where(i => !IsFavourite(kind, i.Id))).ToList();

        if (!ImGui.BeginChild($"##grid_{kind}", ImGui.GetContentRegionAvail(), ImGuiChildFlags.None)) { ImGui.EndChild(); return; }
        if (sorted.Count == 0)
        {
            ImGui.TextDisabled(LM.Get("GUI_ObjectsLibrary_None"));
            ImGui.EndChild();
            return;
        }

        var spacing = ImGui.GetStyle().ItemSpacing;
        float tileWidth = ThumbSize + Pad * 2f;
        float tileHeight = ThumbSize + Pad * 2f + ImGui.GetTextLineHeight();
        int columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing.X) / (tileWidth + spacing.X)));
        int rows = (sorted.Count + columns - 1) / columns;
        // Only the rows on screen are drawn, so only their thumbnails are asked for.
        var clipper = new ImGuiListClipper();
        clipper.Begin(rows, tileHeight + spacing.Y);
        while (clipper.Step())
            for (int row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
                for (int column = 0; column < columns && row * columns + column < sorted.Count; column++)
                {
                    if (column > 0) ImGui.SameLine();
                    DrawTile(kind, sorted[row * columns + column], new Vector2(tileWidth, tileHeight), placeable);
                }
        clipper.End();
        ImGui.EndChild();
    }

    private static void DrawTile(PlaceableKind kind, Item item, Vector2 size, bool placeable)
    {
        ImGui.PushID(unchecked((int)item.Id));
        var origin = ImGui.GetCursorScreenPos();
        ImGui.SetNextItemAllowOverlap();
        ImGui.InvisibleButton("##tile", size);
        bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        var pendingRegion = kind == PlaceableKind.Tie ? ModelImportSession.PendingRegion(EntityManager.Singleton.Regions, item.Id) : null;
        if (ImGui.BeginPopupContextItem("##tile_menu"))
        {
            bool quick = IsQuick(kind, item.Id);
            if (ImGui.MenuItem(LM.Get(quick ? "GUI_ObjectsLibrary_QuickRemove" : "GUI_ObjectsLibrary_QuickAdd")))
                Toggle(Program.Settings.QuickAccess, kind, item.Id);
            if (pendingRegion != null)
            {
                bool used = ModelImportSession.IsPlaced(pendingRegion, item.Id);
                if (ImGui.MenuItem(LM.Get("GUI_ObjectsLibrary_Remove"), "", false, !used)) RemoveImported(pendingRegion, item.Id);
                if (used && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get("GUI_ObjectsLibrary_RemoveUsed"));
            }
            ImGui.EndPopup();
        }
        // The drag source is the tile itself: the payload says what it is, the tip under the cursor its name.
        if (placeable && ImGui.BeginDragDropSource(ImGuiDragDropFlags.None))
        {
            var payload = new Payload { Kind = (int)kind, Id = item.Id };
            unsafe { ImGui.SetDragDropPayload(InstancePlacer.PayloadType, &payload, (nuint)sizeof(Payload)); }
            ImGui.TextUnformatted(item.Name);
            ImGui.EndDragDropSource();
        }

        // The star sits over the tile's corner and is its own button.
        var starSize = new Vector2(20f);
        ImGui.SetCursorScreenPos(origin + new Vector2(size.X - starSize.X - 2f, 2f));
        if (ImGui.InvisibleButton("##star", starSize)) Toggle(Program.Settings.AssetFavourites, kind, item.Id);
        bool starHovered = ImGui.IsItemHovered();
        if (starHovered) ImGui.SetTooltip(LM.Get("GUI_ObjectsLibrary_FavouriteTip"));
        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(size);

        var dl = ImGui.GetWindowDrawList();
        var min = origin;
        var max = origin + size;
        dl.AddRectFilled(min, max, ImGui.GetColorU32(hovered && !starHovered ? ImGuiCol.FrameBgHovered : ImGuiCol.FrameBg), 4f);
        var imageMin = origin + new Vector2(Pad);
        var imageMax = imageMin + new Vector2(ThumbSize);
        if (AssetThumbnails.Singleton.Get(kind == PlaceableKind.Tie, item.Id) is { } texture)
            dl.AddImage(texture, imageMin, imageMax);
        else
        {
            string glyph = AssetThumbnails.Singleton.Failed(kind == PlaceableKind.Tie, item.Id)
                ? (kind == PlaceableKind.Tie ? Icons.Cubes : Icons.Cube) : Icons.Refresh;
            var glyphSize = ImGui.CalcTextSize(glyph);
            dl.AddText((imageMin + imageMax - glyphSize) * 0.5f, ImGui.GetColorU32(ImGuiCol.TextDisabled), glyph);
        }
        dl.AddText(origin + new Vector2(Pad, Pad * 2f + ThumbSize), ImGui.GetColorU32(ImGuiCol.Text), Fit(item.Name, ThumbSize));
        bool favourite = IsFavourite(kind, item.Id);
        if (favourite || hovered)
            dl.AddText(origin + new Vector2(size.X - starSize.X + 2f, 4f),
                ImGui.ColorConvertFloat4ToU32(favourite ? Gold : new Vector4(1f, 1f, 1f, starHovered ? 0.9f : 0.4f)), Icons.Star);

        if (pendingRegion != null)
            dl.AddText(imageMin + new Vector2(2f), ImGui.GetColorU32(Gold), "*");
        if (hovered && !starHovered && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            ImGui.SetTooltip(pendingRegion != null ? $"{item.Name}\n{LM.Get("GUI_ObjectsLibrary_Imported")}" : item.Name);
        ImGui.PopID();
    }

    private static void RemoveImported(EntityRegion region, ulong tuid)
    {
        var window = LunaWindow.Instance;
        if (window.Reader is not { } reader || !ModelImportSession.Remove(region, tuid, reader, window.AssetManager)) return;
        ImportRecords.Forget(ProjectSession.Current, tuid);
        AssetThumbnails.Singleton.Forget(true, tuid);
        EntityManager.StructureVersion++;
    }

    /// <summary>The name cut to fit <paramref name="width"/>, with an ellipsis.</summary>
    private static string Fit(string name, float width)
    {
        if (ImGui.CalcTextSize(name).X <= width) return name;
        int length = name.Length;
        while (length > 1 && ImGui.CalcTextSize(name[..length] + "...").X > width) length--;
        return name[..length] + "...";
    }
}

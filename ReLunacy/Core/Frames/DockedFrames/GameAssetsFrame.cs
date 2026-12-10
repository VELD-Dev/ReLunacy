using System.Numerics;
using ReLunacy.Core.Placement;
using ReLunacy.Engine.Assets.Browser;
using ReLunacy.Engine.Games;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Packing;
using ReLunacy.Engine.Scene;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>
/// Every Moby and Tie class of the game's levels (<see cref="GameAssetCatalog"/>, read on a task and cached per level), and "Add to
/// level": the class is copied from its level with what this level lacks (<see cref="AssetCopier"/>), queued in the target region and
/// listed in the Assets Browser, ready to place. The save writes it into the level's asset files.
/// </summary>
public sealed class GameAssetsFrame : Frame
{
    protected override ImGuiWindowFlags WindowFlags { get; set; } = ImGuiWindowFlags.None;

    public static bool Available => LunaWindow.Instance is { Level.GameDefinition.Id: GameId.ACrackInTime or GameId.All4One or GameId.IntoTheNexus, Reader: not null, fileManager: not null }
        && EntityManager.Singleton.Regions.Count > 0;

    public static void Open()
    {
        var window = LunaWindow.Instance;
        if (window.GetFirstFrame<GameAssetsFrame>() is { } frame) frame.Focus();
        else if (Available) window.AddFrame(new GameAssetsFrame());
    }

    private static string CacheRoot(GameId game) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReLunacy", "cache", "game_assets", game.ToString());

    private readonly string _levelName;
    private readonly IReadOnlyList<LevelArchive> _levels;
    private readonly Task<GameAssetCatalog> _scan;
    private volatile string _scanning = "";
    private volatile int _scanIndex;
    private Task<AssetCopy>? _copy;
    private GameAsset? _copying;
    private string _search = "";
    private int _level = -1, _kind;
    private string? _status;
    private bool _statusIsProblem;

    private GameAssetsFrame()
    {
        FrameName = LM.Get("GUI_GameAssets_Title");
        var window = LunaWindow.Instance;
        string source = window.fileManager!.SourcePath;
        _levels = LevelArchive.Siblings(source);
        string full = Path.GetFullPath(source);
        _levelName = Path.GetFileName((File.Exists(full) ? Path.GetDirectoryName(full)! : full).TrimEnd('/', '\\'));
        string cache = CacheRoot(window.Level!.GameDefinition!.Id);
        _scan = Task.Run(() => GameAssetCatalog.Build(_levels, cache, (name, i, _) => { _scanning = name; _scanIndex = i; }));
    }

    protected override void Render(double deltaTime)
    {
        if (!_scan.IsCompleted)
        {
            ImGui.TextUnformatted(LM.Get("GUI_GameAssets_Reading", _scanning));
            ImGui.ProgressBar(_levels.Count == 0 ? 0f : _scanIndex / (float)_levels.Count, new Vector2(-1f, 0f));
            return;
        }
        if (_scan.IsFaulted)
        {
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), _scan.Exception?.InnerException?.Message ?? "");
            return;
        }
        FinishCopy();
        var catalog = _scan.Result;

        ImGui.SetNextItemWidth(MathF.Min(260f, ImGui.GetContentRegionAvail().X * 0.5f));
        ImGui.InputTextWithHint("##game_assets_search", $"{Icons.Search}  {LM.Get("GUI_AssetsBrowser_Search")}", ref _search, 128);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        string[] kinds = [LM.Get("GUI_AssetsBrowser_AllKinds"), "Mobys", "Ties"];
        ImGui.Combo("##game_assets_kind", ref _kind, kinds, kinds.Length);

        float bottom = ImGui.GetFrameHeightWithSpacing() + (_status != null ? ImGui.GetTextLineHeightWithSpacing() : 0f);
        float height = MathF.Max(120f, ImGui.GetContentRegionAvail().Y - bottom);
        if (ImGui.BeginChild("##game_assets_levels", new Vector2(180f, height), ImGuiChildFlags.Borders))
        {
            if (ImGui.Selectable(LM.Get("GUI_GameAssets_AllLevels"), _level < 0)) _level = -1;
            for (int i = 0; i < catalog.Levels.Count; i++)
            {
                var l = catalog.Levels[i];
                bool own = l.Level.Equals(_levelName, StringComparison.OrdinalIgnoreCase);
                if (own) ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
                if (ImGui.Selectable($"{l.Level}  ({l.Assets.Count})##lvl{i}", _level == i)) _level = i;
                if (own) ImGui.PopStyleColor();
            }
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##game_assets_list", new Vector2(0f, height), ImGuiChildFlags.Borders))
            DrawAssets(catalog);
        ImGui.EndChild();

        if (_status != null)
        {
            if (_statusIsProblem) ImGui.TextColored(new Vector4(1f, 0.5f, 0.4f, 1f), _status);
            else ImGui.TextDisabled(_status);
        }
        if (_copy != null) ImGui.TextDisabled(LM.Get("GUI_GameAssets_Copying", _copying?.Name ?? ""));
        else ImGui.TextDisabled(LM.Get("GUI_GameAssets_Hint"));
    }

    private void DrawAssets(GameAssetCatalog catalog)
    {
        var level = LunaWindow.Instance.Level;
        var rows = new List<(GameAsset Asset, string From, int Levels)>();
        var seen = new Dictionary<(GameAssetKind, ulong), int>();
        for (int i = 0; i < catalog.Levels.Count; i++)
        {
            if (_level >= 0 && i != _level) continue;
            var l = catalog.Levels[i];
            bool own = l.Level.Equals(_levelName, StringComparison.OrdinalIgnoreCase);
            foreach (var a in l.Assets)
            {
                if (_kind == 1 && a.Kind != GameAssetKind.Moby || _kind == 2 && a.Kind != GameAssetKind.Tie) continue;
                if (_search.Length > 0 && !a.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) && !a.Path.Contains(_search, StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.TryGetValue((a.Kind, a.Tuid), out int row))
                {
                    var r = rows[row];
                    rows[row] = (r.Asset, r.From, r.Levels + 1);
                    continue;
                }
                if (own && _level < 0) continue;
                seen[(a.Kind, a.Tuid)] = rows.Count;
                rows.Add((a, l.Level, 1));
            }
        }

        if (!ImGui.BeginTable("##game_assets_table", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn(LM.Get("GUI_GameAssets_Name"), ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn(LM.Get("GUI_GameAssets_Kind"), ImGuiTableColumnFlags.WidthFixed, 60f);
        ImGui.TableSetupColumn(LM.Get("GUI_GameAssets_From"), ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 70f);
        ImGui.TableHeadersRow();

        var clipper = new ImGuiListClipper();
        clipper.Begin(rows.Count);
        while (clipper.Step())
            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                var (a, from, levels) = rows[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{(a.Kind == GameAssetKind.Moby ? Icons.Cube : Icons.Globe)} {a.Name}");
                if (ImGui.IsItemHovered() && a.Path.Length > 0) ImGui.SetTooltip(a.Path);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(a.Kind == GameAssetKind.Moby ? "Moby" : "Tie");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(levels > 1 ? LM.Get("GUI_GameAssets_FromMany", from, levels - 1) : from);
                ImGui.TableNextColumn();
                bool inLevel = level != null && (a.Kind == GameAssetKind.Moby ? level.MobyLibrary.Contains(a.Tuid) || level.MobyLibrary.IsPending(a.Tuid)
                    : level.TieLibrary.Contains(a.Tuid));
                if (inLevel) ImGui.TextDisabled(LM.Get("GUI_GameAssets_InLevel"));
                else
                {
                    ImGui.BeginDisabled(_copy != null);
                    if (ImGui.SmallButton($"{LM.Get("GUI_GameAssets_Add")}##add{i}")) StartCopy(a, from);
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get("GUI_GameAssets_AddTip"));
                }
            }
        clipper.End();
        ImGui.EndTable();
    }

    private void StartCopy(GameAsset asset, string from)
    {
        var source = _levels.FirstOrDefault(l => l.Name == from);
        var files = LunaWindow.Instance.fileManager;
        if (source == null || files == null) return;
        var regions = EntityManager.Singleton.Regions;
        var target = new CopyTarget
        {
            Read = files.ReadOriginal,
            PendingShaders = [.. regions.SelectMany(r => r.PendingShaders)],
            PendingClasses = [.. regions.SelectMany(r => r.PendingMobyClasses.Select(c => c.Tuid)), .. regions.SelectMany(r => r.PendingTieClasses.Select(c => c.Tuid))],
        };
        var takenTies = regions.SelectMany(r => r.PendingTieClasses.Select(c => c.Tuid)).ToList();
        _copying = asset;
        _status = null;
        _copy = Task.Run(() => asset.Kind == GameAssetKind.Moby
            ? AssetCopier.CopyMoby(source, asset.Tuid, target, asset.Class, asset.DefaultBlock)
            : AssetCopier.CopyTie(source, asset.Tuid, target, takenTies));
    }

    /// <summary>Queues a finished copy on the UI thread (it stages shaders and builds the render model).</summary>
    private void FinishCopy()
    {
        if (_copy is not { IsCompleted: true } task) return;
        _copy = null;
        var window = LunaWindow.Instance;
        var copy = task.IsFaulted ? new AssetCopy { Problem = task.Exception?.InnerException?.Message } : task.Result;
        var region = InstancePlacer.TargetRegion();
        object? added = copy.Problem == null && region != null && window.Reader != null
            ? AssetCopier.Queue(copy, region, window.Reader, window.AssetManager) : null;
        if (added == null)
        {
            _status = LM.Get("GUI_GameAssets_NotAdded", _copying?.Name ?? "", copy.Problem ?? LM.Get("GUI_GameAssets_NotQueued"));
            _statusIsProblem = true;
            return;
        }
        EntityManager.StructureVersion++;
        var key = added is Engine.Assets.Mobys.Moby moby ? new AssetKey(AssetKind.Moby, moby.Id) : new AssetKey(AssetKind.Tie, ((Engine.Assets.Ties.Tie)added).Id);
        AssetsBrowserFrame.Reveal(key);
        _status = LM.Get("GUI_GameAssets_Added", _copying?.Name ?? "", region!.RegionName)
            + (copy.Notes.Count > 0 ? $" ({string.Join("; ", copy.Notes)})" : "");
        _statusIsProblem = false;
    }

    public override void RenderAsWindow(double deltaTime)
    {
        ImGui.SetNextWindowSize(new Vector2(760f, 520f), ImGuiCond.FirstUseEver);
        base.RenderAsWindow(deltaTime);
    }
}

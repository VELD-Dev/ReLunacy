using System.Numerics;
using ReLunacy.Engine.Assets.Browser;
using ReLunacy.Engine.Games;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Packing;
using ReLunacy.Engine.Scene;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Placement;

/// <summary>
/// The game's other levels' Mobys and Ties for the open level: their catalog (<see cref="GameAssetCatalog"/>, read on a task once per
/// level opened, cached per level on disk) and copies into this level (<see cref="AssetCopier"/>), one at a time on a task, queued in the
/// target region on the UI thread by <see cref="Pump"/>. A copy started from a drop is placed where it was dropped.
/// </summary>
public static class GameAssetCopies
{
    public static bool Available => LunaWindow.Instance is
        { Level.GameDefinition.Id: GameId.ACrackInTime or GameId.All4One or GameId.IntoTheNexus, Reader: not null, fileManager: not null }
        && EntityManager.Singleton.Regions.Count > 0;

    /// <summary>Drag payload kinds (ObjectsLibraryFrame.Payload) of another level's Moby and Tie, by TUID.</summary>
    public const int MobyPayload = -2, TiePayload = -3;

    /// <summary>Copies the dropped class (its Assets Browser entry) and places it at <paramref name="position"/>.</summary>
    public static bool StartDrop(int payloadKind, ulong tuid, Vector3 position, Quaternion? rotation)
    {
        var key = new AssetKey(payloadKind == TiePayload ? AssetKind.Tie : AssetKind.Moby, tuid);
        return Frames.DockedFrames.AssetsBrowserFrame.Shared?.Get(key)?.Tag is GameAssetRef source
            && Start(source.Asset, source.Level, position, rotation);
    }

    private static string? _scanFor;
    private static Task<GameAssetCatalog>? _scan;
    private static volatile string _scanning = "";
    private static volatile int _scanIndex;

    public static IReadOnlyList<LevelArchive> Levels { get; private set; } = [];

    /// <summary>The open level's folder name.</summary>
    public static string LevelName { get; private set; } = "";

    public static string Scanning => _scanning;
    public static float ScanProgress => Levels.Count == 0 ? 0f : _scanIndex / (float)Levels.Count;

    private static Task<AssetCopy>? _copy;
    private static (Vector3 Position, Quaternion? Rotation)? _placeAt;

    /// <summary>The class being copied, null when none is.</summary>
    public static GameAsset? Copying { get; private set; }

    /// <summary>The last copy's outcome.</summary>
    public static (string Text, bool Problem)? Status { get; private set; }

    /// <summary>The catalog for the open level, its scan started on first call; null where copies are not available.</summary>
    public static Task<GameAssetCatalog>? Catalog()
    {
        if (!Available) return null;
        var window = LunaWindow.Instance;
        string source = window.fileManager!.SourcePath;
        if (_scanFor == source && _scan != null) return _scan;
        _scanFor = source;
        Levels = LevelArchive.Siblings(source);
        string full = Path.GetFullPath(source);
        LevelName = Path.GetFileName((File.Exists(full) ? Path.GetDirectoryName(full)! : full).TrimEnd('/', '\\'));
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReLunacy", "cache",
            "game_assets", window.Level!.GameDefinition!.Id.ToString());
        var levels = Levels;
        _scanIndex = 0;
        _scan = Task.Run(() => GameAssetCatalog.Build(levels, cache, (name, i, _) => { _scanning = name; _scanIndex = i; }));
        return _scan;
    }

    /// <summary>Starts copying <paramref name="asset"/> from level <paramref name="from"/>; with <paramref name="placeAt"/>, an instance
    /// of it is placed there once it is in. False while another copy runs.</summary>
    public static bool Start(GameAsset asset, string from, Vector3? placeAt = null, Quaternion? rotation = null)
    {
        // Once per class: a copy already in the level is not made again.
        if (_copy != null || Frames.DockedFrames.AssetsBrowserFrame.EnsureIndex()?.Holds(asset) == true) return false;
        var source = Levels.FirstOrDefault(l => l.Name == from);
        var files = LunaWindow.Instance.fileManager;
        if (source == null || files == null) return false;
        var regions = EntityManager.Singleton.Regions;
        var target = new CopyTarget
        {
            Read = files.ReadOriginal,
            PendingShaders = [.. regions.SelectMany(r => r.PendingShaders)],
            PendingClasses = [.. regions.SelectMany(r => r.PendingMobyClasses.Select(c => c.Tuid)), .. regions.SelectMany(r => r.PendingTieClasses.Select(c => c.Tuid))],
            PendingTextureIds = [.. regions.SelectMany(r => r.PendingTextures.Select(t => t.Id))],
        };
        var takenTies = regions.SelectMany(r => r.PendingTieClasses.Select(c => c.Tuid)).ToList();
        Copying = asset;
        Status = null;
        _placeAt = placeAt is { } p ? (p, rotation) : null;
        _copy = Task.Run(() => asset.Kind == GameAssetKind.Moby
            ? AssetCopier.CopyMoby(source, asset.Tuid, target, asset.Class, asset.DefaultBlock)
            : AssetCopier.CopyTie(source, asset.Tuid, target, takenTies));
        return true;
    }

    /// <summary>Queues a finished copy (it stages shaders and builds the render model, so on the UI thread) and places it when asked.</summary>
    public static void Pump()
    {
        if (_copy is not { IsCompleted: true } task) return;
        _copy = null;
        string name = Copying?.Name ?? "";
        Copying = null;
        var window = LunaWindow.Instance;
        var copy = task.IsFaulted ? new AssetCopy { Problem = task.Exception?.InnerException?.Message } : task.Result;
        var region = InstancePlacer.TargetRegion();
        object? added = copy.Problem == null && region != null && window.Reader != null
            ? AssetCopier.Queue(copy, region, window.Reader, window.AssetManager) : null;
        if (added == null)
        {
            Status = (LM.Get("GUI_GameAssets_NotAdded", name, copy.Problem ?? LM.Get("GUI_GameAssets_NotQueued")), true);
            LunaLog.LogWarn(Status.Value.Text);
            return;
        }
        EntityManager.StructureVersion++;
        var dragged = added is Engine.Assets.Mobys.Moby moby ? new DraggedAsset(PlaceableKind.Moby, moby.Id)
            : new DraggedAsset(PlaceableKind.Tie, ((Engine.Assets.Ties.Tie)added).Id);
        Status = (LM.Get("GUI_GameAssets_Added", name, region!.RegionName) + (copy.Notes.Count > 0 ? $" ({string.Join("; ", copy.Notes)})" : ""), false);
        LunaLog.LogInfo(Status.Value.Text);
        if (_placeAt is { } at) InstancePlacer.PlaceNew(dragged, at.Position, at.Rotation);
        else Frames.DockedFrames.AssetsBrowserFrame.Reveal(new AssetKey(dragged.Kind == PlaceableKind.Moby ? AssetKind.Moby : AssetKind.Tie, dragged.Id));
    }
}

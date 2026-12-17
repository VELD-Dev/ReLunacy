using ReLunacy.Core.Project;
using ReLunacy.Engine.Games;

namespace ReLunacy.Core;

/// <summary>Which games each game-specific feature works on. Menus hide what the loaded game lacks, and frames that
/// implement <see cref="IGameFeatureFrame"/> close when a level of another game loads.</summary>
public static class GameFeatures
{
    public static GameId? Game => ProjectSession.Game;

    private static bool NewEngine => LunaWindow.Instance.Level is { IsOldEngine: false };

    /// <summary>The hero's inventory in the running game.</summary>
    public static bool Inventory => Game == GameId.ACrackInTime && Live.LiveLink.IsSupported(Game);

    /// <summary>Following the running game in RPCS3.</summary>
    public static bool LiveLink => LunaWindow.Instance.Level != null && Live.LiveLink.IsSupported(Game);

    /// <summary>Fall of Man's ps3script.dat node graphs.</summary>
    public static bool ScriptGraph => Game == GameId.RFallOfMan;

    /// <summary>The games whose sound banks are read.</summary>
    public static bool SoundBanks => Game is GameId.RFallOfMan or GameId.ToolsOfDestruction or GameId.QuestForBooty or GameId.ACrackInTime;

    /// <summary>Pods: gameplay groups of new-engine levels.</summary>
    public static bool Pods => NewEngine;

    /// <summary>Moon editing: A Crack in Time's space sectors.</summary>
    public static bool Moons => LunaWindow.IsSpaceSector;
}

/// <summary>A frame that only works on some games: closed when a level loads that it does not fit.</summary>
public interface IGameFeatureFrame
{
    bool FitsLoadedGame { get; }
}

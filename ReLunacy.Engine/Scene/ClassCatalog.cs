using ReLunacy.Engine.Assets.LevelElements;
using ReLunacy.Engine.Games;
using ReLunacy.Engine.Loading.Readers;

namespace ReLunacy.Engine.Scene;

/// <summary>
/// Every Clue and controller class of a game, from its class registry (<see cref="ClassRegistry"/>, read from the
/// decrypted EBOOT): the Clues are ClueBase (0x11D on A Crack in Time) and what derives from it, the controllers what
/// derives from ControllerBaseUpdate (0xCF), and the cameras the classes named CamArg... (CamArgBlendable derives from
/// MobyBaseUpdate, not from the controller base). Empty without the registry.
/// </summary>
public static class ClassCatalog
{
    private static readonly object Lock = new();
    private static (ClassRegistry Registry, GameId? Game, List<uint> Clues, List<uint> Controllers)? _cache;

    public static IReadOnlyList<uint> Clues(GameId? game) => Build(game)?.Clues ?? [];
    public static IReadOnlyList<uint> Controllers(GameId? game) => Build(game)?.Controllers ?? [];

    /// <summary>A camera class: named CamArg..., as the level reader tells cameras.</summary>
    public static bool IsCamera(GameId? game, uint cls) => ClassFields.ClassName(game, cls)?.StartsWith("CamArg", StringComparison.Ordinal) == true;

    private static (ClassRegistry Registry, GameId? Game, List<uint> Clues, List<uint> Controllers)? Build(GameId? game)
    {
        if (ClassRegistry.Find(game) is not { } registry) return null;
        lock (Lock)
        {
            if (_cache is { } c && ReferenceEquals(c.Registry, registry) && c.Game == game) return c;
            var all = registry.Sizes.Keys.ToList();
            uint clueRoot = Root(game, all, "ClueBase", 0x11D), controllerRoot = Root(game, all, "ControllerBaseUpdate", 0xCF);
            var clues = all.Where(cls => registry.Chain(cls).Contains(clueRoot)).Order().ToList();
            var controllers = all.Where(cls => cls != controllerRoot && !clues.Contains(cls)
                && (registry.Chain(cls).Contains(controllerRoot) || IsCamera(game, cls))).Order().ToList();
            _cache = (registry, game, clues, controllers);
            return _cache;
        }
    }

    private static uint Root(GameId? game, List<uint> classes, string name, uint fallback) =>
        classes.FirstOrDefault(cls => ClassFields.ClassName(game, cls) == name, fallback);
}

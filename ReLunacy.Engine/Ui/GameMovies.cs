using LibreFios;
using ReLunacy.Engine.Games;

namespace ReLunacy.Engine.Ui;

/// <summary>A Scaleform movie in one of the game's archives.</summary>
public sealed record GameMovieRef(string ArchivePath, string EntryPath)
{
    public string Name => Path.GetFileName(EntryPath);
}

/// <summary>Finds the menu movies (*.swf, *.gfx) in a game's packed/game archives: scaleform/ in A Crack in Time,
/// ui/screens/ in All 4 One and Into the Nexus. Reads go through the open project, which may hold an edited movie.</summary>
public static class GameMovies
{
    /// <summary>Games whose menus are Anark presentations rather than Scaleform movies.</summary>
    public static bool UsesAnark(GameId game) => game is GameId.RFallOfMan or GameId.ToolsOfDestruction or GameId.QuestForBooty;

    public static List<GameMovieRef> List(string gameFolder)
    {
        var list = new List<GameMovieRef>();
        if (!Directory.Exists(gameFolder)) return list;
        foreach (string archive in Directory.EnumerateFiles(gameFolder, "*.psarc").Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var psarc = new PSARC(File.OpenRead(archive));
                foreach (string path in psarc.Manifest.Keys)
                    if (path.EndsWith(".swf", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".gfx", StringComparison.OrdinalIgnoreCase))
                        list.Add(new GameMovieRef(archive, path));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static byte[] Read(GameMovieRef movie) =>
        Projects.GameFileOverlay.ReadEntry(movie.ArchivePath, movie.EntryPath) ?? throw new FileNotFoundException(movie.EntryPath);

    /// <summary>A file next to the movie in its archive (an external .tga), or null.</summary>
    public static byte[]? ReadBeside(GameMovieRef movie, string fileName)
    {
        string dir = movie.EntryPath.Contains('/') ? movie.EntryPath[..(movie.EntryPath.LastIndexOf('/') + 1)] : "";
        try { return Projects.GameFileOverlay.ReadEntry(movie.ArchivePath, dir + fileName); }
        catch (Exception e) when (e is IOException or InvalidDataException or KeyNotFoundException) { return null; }
    }

    /// <summary>Decodes an image file (.tga, .png...) to RGBA8.</summary>
    public static SwfBitmap? Decode(byte[]? file)
    {
        if (file == null) return null;
        try
        {
            var image = StbImageSharp.ImageResult.FromMemory(file, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            return new SwfBitmap(image.Width, image.Height, image.Data);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IndexOutOfRangeException) { return null; }
    }
}

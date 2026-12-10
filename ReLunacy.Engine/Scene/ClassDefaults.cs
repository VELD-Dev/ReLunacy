using System.Buffers.Binary;
using System.Globalization;
using ReLunacy.Engine.Assets.Geometry;
using ReLunacy.Engine.Assets.Interfaces;
using ReLunacy.Engine.Assets.LevelElements;
using ReLunacy.Engine.Assets.Levels;

namespace ReLunacy.Engine.Scene;

/// <summary>
/// A region's class-default settings: the block gp_prius keeps once per (kind, class) in 0x25030 and shares between
/// every instance of the class that was not edited away from it. A new Clue, controller or Moby starts from it, so it
/// does not carry another instance's values. Read once at load, from the instances whose settings block lies in that
/// section (<see cref="PlacedInstance{TAsset}.SharedSettings"/>, <see cref="VolumeClue.SharedSettings"/>,
/// <see cref="GameplayController.SharedSettings"/>), and kept as copies: editing an instance does not change them.
/// A class with no shared block in the region has no default (see <see cref="Moby"/>, <see cref="Clue"/>,
/// <see cref="Controller"/>), and a new instance of it falls back to a clone of another instance with its
/// references cleared. A Moby's class is its asset id; a Clue's and a controller's the class word of its settings.
/// </summary>
public sealed class ClassDefaults
{
    /// <param name="Settings">The class struct, as an instance's settings hold it.</param>
    /// <param name="References">The words of it naming instances (none in a retail default).</param>
    public sealed record Default(byte[] Settings, IReadOnlyList<ClueReference> References)
    {
        /// <summary>A copy for a new instance to own.</summary>
        public byte[] CloneSettings() => (byte[])Settings.Clone();
    }

    public static readonly ClassDefaults None = new([], [], []);

    private readonly Dictionary<ulong, Default> _mobys;
    private readonly Dictionary<uint, Default> _clues;
    private readonly Dictionary<uint, Default> _controllers;

    private ClassDefaults(Dictionary<ulong, Default> mobys, Dictionary<uint, Default> clues, Dictionary<uint, Default> controllers)
    {
        _mobys = mobys;
        _clues = clues;
        _controllers = controllers;
    }

    public static ClassDefaults From(Region region)
    {
        var mobys = new Dictionary<ulong, Default>();
        var clues = new Dictionary<uint, Default>();
        var controllers = new Dictionary<uint, Default>();
        foreach (var moby in region.MobyInstances.OfType<PlacedInstance<IMoby>>())
            if (moby.SharedSettings && moby.Settings.Length > 0)
                mobys.TryAdd(moby.Asset.Id, Copy(moby.Settings, moby.References));
        foreach (var clue in region.Volumes.Select(v => v.Clue))
            if (clue is { SharedSettings: true, Settings.Length: > 0 })
                clues.TryAdd(clue.Class, Copy(clue.Settings, clue.References));
        foreach (var controller in region.Controllers)
            if (controller is { SharedSettings: true, Settings.Length: > 0 })
                controllers.TryAdd(controller.Class, Copy(controller.Settings, controller.References));
        return new ClassDefaults(mobys, clues, controllers);
    }

    private static Default Copy(byte[] settings, IReadOnlyList<ClueReference> references) =>
        new((byte[])settings.Clone(), [.. references.Where(r => !r.InList)]);

    /// <summary>The default of the Moby class with this asset id, or null.</summary>
    public Default? Moby(ulong assetId) => _mobys.GetValueOrDefault(assetId);
    public Default? Clue(uint cls) => _clues.GetValueOrDefault(cls);
    public Default? Controller(uint cls) => _controllers.GetValueOrDefault(cls);

    /// <summary>
    /// A new Clue's or controller's settings when the region has no default for the class: the class's struct, its size
    /// from the game's class registry (<see cref="Loading.Readers.ClassRegistry"/>), zero but for the class number at +0
    /// and each field's default from the class fields file (<see cref="ClassField.Default"/>). Null without the registry,
    /// and on All 4 One and Into the Nexus, whose settings block is not the bare struct (a block of sections and a pool).
    /// </summary>
    public static Default? Fresh(Games.GameId? game, uint cls)
    {
        if (game is Games.GameId.All4One or Games.GameId.IntoTheNexus) return null;
        if (Loading.Readers.ClassRegistry.Find(game) is not { } registry || !registry.Sizes.TryGetValue(cls, out int size) || size < 8) return null;
        var settings = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(settings, cls);
        foreach (var field in ClassFields.Of(game, cls))
            if (field.Default is { } text && field.Offset >= 4 && field.Offset + field.Length <= size)
                WriteDefault(game, settings.AsSpan(field.Offset, field.Length), field, text);
        return new Default(settings, []);
    }

    private static void WriteDefault(Games.GameId? game, Span<byte> at, ClassField field, string text)
    {
        if (field.Kind == ClassFieldKind.F32)
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) BinaryPrimitives.WriteSingleBigEndian(at, f);
            return;
        }
        long value;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { if (!long.TryParse(text[2..], NumberStyles.HexNumber, null, out value)) return; }
        else if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            if (ClassFields.Enum(game, field.TypeName)?.Entries.FirstOrDefault(e => e.Name == text) is not { Name: not null } entry) return;
            value = entry.Value;
        }
        switch (at.Length)
        {
            case 1: at[0] = (byte)value; break;
            case 2: BinaryPrimitives.WriteUInt16BigEndian(at, (ushort)value); break;
            case >= 4: BinaryPrimitives.WriteUInt32BigEndian(at, (uint)value); break;
        }
    }

    public IReadOnlyCollection<ulong> MobyClassIds => _mobys.Keys;
    public IReadOnlyCollection<uint> ClueClassIds => _clues.Keys;
    public IReadOnlyCollection<uint> ControllerClassIds => _controllers.Keys;
}

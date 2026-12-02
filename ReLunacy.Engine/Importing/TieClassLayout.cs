using System.Buffers.Binary;
using ReLunacy.Engine.Games;
using ReLunacy.Engine.Loading.Readers;
using ReLunacy.Engine.Packing;

namespace ReLunacy.Engine.Importing;

/// <summary>
/// Where a new-engine game keeps the Tie class fields the importer reads and writes (measured on great_clock_a, polar_sea,
/// clank_puzzles and bryce_canyon_multiplayer: 135, 72, 38 and 69 classes).
///   - A Crack in Time: 0x3400 is 0x80, +0x74 FFFFFFFF; primitive slot +0x21 / +0x2A, feature mask +0x24, fades s16 x4 at +0x30;
///     a single-LOD primitive repeats its range in the four +0x10 slots.
///   - QForce (All 4 One, Into the Nexus, Full Frontal Assault): 0x3400 is 0x90 and +0x74 is a fixed-up pointer to 0x3900, the
///     two-layer table {u16 material, u16 second material} per primitive, repeated for 1 + (+0x7C high half) material sets (110 of
///     110: set 0 = primitive +0x26, the sets equal); slot +0x26 (+0x27 FF), mask +0x20, fades s16 x4 at +0x30.
///   - Resistance 2: 0x3400 is 0x80, +0x74 a packed word of the class (copied from the template, OPEN) and +0x78 / +0x7C zero;
///     the old engine's primitive fields: slot u16 +0x28 and byte +0x3E (+0x2A, +0x2B, +0x3F FF), mask +0x2C, distances u16 at
///     +0x20 (0), +0x22 (reflection), +0x24 (normal map), +0x26 (detail, 8), and the floats the Tie vertex shader takes:
///     +0x30 = -2.5 / normal distance (1273 of 1273), +0x34 = 2.5, +0x38 = 1 / detail distance; unused LOD ranges are zero.
/// </summary>
public sealed class TieClassLayout
{
    public enum Kinds { CrackInTime, QForce, Resistance2 }

    public Kinds Kind { get; private init; }
    public int DefinitionSize => Kind == Kinds.QForce ? 0x90 : 0x80;
    /// <summary>The class carries the 0x3900 two-layer table.</summary>
    public bool TwoLayerTable => Kind == Kinds.QForce;
    /// <summary>Overlay (two-layer) primitives can be written.</summary>
    public bool Overlays => Kind == Kinds.CrackInTime;

    public static readonly TieClassLayout CrackInTime = new() { Kind = Kinds.CrackInTime };
    public static readonly TieClassLayout QForce = new() { Kind = Kinds.QForce };
    public static readonly TieClassLayout Resistance2 = new() { Kind = Kinds.Resistance2 };

    /// <summary>The layout of a game, null when its Tie classes can not be written.</summary>
    public static TieClassLayout? For(GameId game) => game switch
    {
        GameId.ACrackInTime => CrackInTime,
        GameId.All4One or GameId.IntoTheNexus or GameId.FullFrontalAssault => QForce,
        GameId.Resistance2 => Resistance2,
        _ => null,
    };

    public static TieClassLayout? For(LevelData? level) => level?.GameDefinition is { } g ? For(g.Id) : null;

    /// <summary>The sections a template class has, in order.</summary>
    public uint[] SectionIds => Kind == Kinds.QForce
        ? [0x5600, 0x5B00, 0x3000, 0x3200, 0x3F00, 0x3300, 0x3900, 0x3500, 0x3410, 0x3400]
        : [0x5600, 0x5B00, 0x3000, 0x3200, 0x3F00, 0x3300, 0x3500, 0x3410, 0x3400];

    /// <summary>Material slot, feature mask and the four fades of a primitive record (the fades as <see cref="TieShaderCandidate.Fades"/>
    /// holds them: normal map, reflection, detail, last).</summary>
    public (int Slot, byte Mask, short[] Fades) ReadPrimitive(ReadOnlySpan<byte> p) => Kind switch
    {
        Kinds.QForce => (p[0x26], p[0x20], Fades(p, 0x30, 0x32, 0x34, 0x36)),
        Kinds.Resistance2 => (BinaryPrimitives.ReadUInt16BigEndian(p[0x28..]), p[0x2C], Fades(p, 0x24, 0x22, 0x26, 0x20)),
        _ => (p[0x2A], p[0x24], Fades(p, 0x30, 0x32, 0x34, 0x36)),
    };

    /// <summary>The second material of a primitive (FFFF single layer) and its blend mask; Resistance 2 has none known.</summary>
    public (ushort Second, ushort Blend) ReadLayers(ReadOnlySpan<byte> p) => Kind switch
    {
        Kinds.CrackInTime => (BinaryPrimitives.ReadUInt16BigEndian(p[0x22..]), BinaryPrimitives.ReadUInt16BigEndian(p[0x0A..])),
        _ => (0xFFFF, BinaryPrimitives.ReadUInt16BigEndian(p[0x0A..])),
    };

    private static short[] Fades(ReadOnlySpan<byte> p, int a, int b, int c, int d) =>
        [BinaryPrimitives.ReadInt16BigEndian(p[a..]), BinaryPrimitives.ReadInt16BigEndian(p[b..]),
         BinaryPrimitives.ReadInt16BigEndian(p[c..]), BinaryPrimitives.ReadInt16BigEndian(p[d..])];

    /// <summary>Writes the slot, mask, fades and the single LOD range <c>(0, indexCount)</c> of a single-layer primitive.</summary>
    public void WritePrimitive(Span<byte> a, byte slot, byte mask, short[] fades, int indexCount)
    {
        int ranges = Kind == Kinds.Resistance2 ? 1 : 4;
        for (int r = 0; r < ranges; r++) BinaryPrimitives.WriteUInt16BigEndian(a[(0x12 + 4 * r)..], (ushort)indexCount);
        switch (Kind)
        {
            case Kinds.QForce:
                a[0x20] = mask;
                a[0x26] = slot; a[0x27] = 0xFF;
                for (int k = 0; k < 4; k++) BinaryPrimitives.WriteInt16BigEndian(a[(0x30 + 2 * k)..], fades[k]);
                break;
            case Kinds.Resistance2:
            {
                short normal = fades[0] > 0 ? fades[0] : (short)100, detail = fades[2] > 0 ? fades[2] : (short)8;
                BinaryPrimitives.WriteInt16BigEndian(a[0x20..], fades[3]);
                BinaryPrimitives.WriteInt16BigEndian(a[0x22..], fades[1]);
                BinaryPrimitives.WriteInt16BigEndian(a[0x24..], normal);
                BinaryPrimitives.WriteInt16BigEndian(a[0x26..], detail);
                BinaryPrimitives.WriteUInt16BigEndian(a[0x28..], slot);
                a[0x2A] = 0xFF; a[0x2B] = 0xFF;
                a[0x2C] = mask;
                BinaryPrimitives.WriteSingleBigEndian(a[0x30..], -2.5f / normal);
                BinaryPrimitives.WriteSingleBigEndian(a[0x34..], 2.5f);
                BinaryPrimitives.WriteSingleBigEndian(a[0x38..], 1f / detail);
                a[0x3E] = slot; a[0x3F] = 0xFF;
                break;
            }
            default:
                a[0x21] = slot; a[0x2A] = slot; a[0x2B] = 0xFF;
                BinaryPrimitives.WriteUInt16BigEndian(a[0x22..], 0xFFFF);
                BinaryPrimitives.WriteUInt16BigEndian(a[0x28..], 0xFFFF);
                a[0x24] = mask;
                for (int k = 0; k < 4; k++) BinaryPrimitives.WriteInt16BigEndian(a[(0x30 + 2 * k)..], fades[k]);
                break;
        }
    }

    /// <summary>Null when <paramref name="template"/> has this layout's header and sections, else what is not.</summary>
    public string? CheckTemplate(byte[] template)
    {
        try
        {
            var sections = IghwRelayout.Sections(template);
            uint[] ids = SectionIds;
            if (sections.Count != ids.Length || sections.Select(s => s.Id).Zip(ids).Any(p => p.First != p.Second))
                return "the template class does not have the plain section layout";
            var def = IghwRelayout.Find(sections, 0x3400)!;
            if (def.Size != DefinitionSize) return $"the template's 0x3400 is not 0x{DefinitionSize:X} bytes";
            uint Word(int at) => BinaryPrimitives.ReadUInt32BigEndian(template.AsSpan(def.Offset + at));
            switch (Kind)
            {
                case Kinds.CrackInTime:
                    if (Word(0x74) != 0xFFFFFFFF) return "the template has an auxiliary block (+0x74)";
                    break;
                case Kinds.QForce:
                    if (Word(0x74) != IghwRelayout.Find(sections, 0x3900)!.Offset) return "the template's +0x74 does not point at 0x3900";
                    int sets = 1 + (int)(Word(0x7C) >> 16);
                    if (IghwRelayout.Find(sections, 0x3900)!.Size != 4 * sets * template[def.Offset + 0x0F]) return "the template's 0x3900 is not one entry per primitive and set";
                    break;
                case Kinds.Resistance2:
                    if (Word(0x78) != 0 || Word(0x7C) != 0) return "the template's +0x78 / +0x7C are not zero";
                    break;
            }
            if (Word(0x00) != IghwRelayout.Find(sections, 0x3300)!.Offset || Word(0x04) != IghwRelayout.Find(sections, 0x3F00)!.Offset
                || Word(0x64) != IghwRelayout.Find(sections, 0x3410)!.Offset)
                return "the template's 0x3400 pointers do not point at 0x3300 / 0x3F00 / 0x3410";
            return null;
        }
        catch (InvalidDataException e) { return e.Message; }
    }
}

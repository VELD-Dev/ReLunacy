using ReLunacy.Engine.Games;

namespace ReLunacy.Engine.Live;

/// <summary>Where one game version keeps what the live link reads, as PS3 addresses.</summary>
/// <param name="Checks">EBOOT instruction words at their addresses: the running game must hold all of them.</param>
/// <param name="MobyTable">Global: word 0 = Moby array (<see cref="MobySize"/> bytes each), +0x18 = last index (s32).</param>
/// <param name="LevelCurrent">Global: the current level number (u32).</param>
/// <param name="LayerSlots">u16 per gameplay layer (0x400 of them): the slot of its id in the <paramref name="LayerIds"/> array.</param>
/// <param name="LayerIds">Global: pointer to the u32 layer ids by slot.</param>
/// <param name="LayerTable">Global: word 0 = table of loaded layers (<see cref="LayerEntrySize"/> bytes each), +0xC = last index.</param>
public sealed record LiveProfile(GameId Game, string Version, (uint Address, uint Word)[] Checks,
    uint MobyTable, uint LevelCurrent, uint LayerSlots, uint LayerIds, uint LayerTable)
{
    public const int MobySize = 0x180;
    public const int LayerEntrySize = 0xD0;
    public const int LayerCount = 0x400;

    /// <summary>A Crack in Time, NPUA80966 01.20. Static analysis of the EBOOT, 2026-12-15:
    /// Lua get_pos/set_pos (0x4FAC14, 0x4FC5FC) read and write the Moby's position at +0x30; Moby::CommitTransform
    /// (0x645144) keeps the matrix at +0x00..+0x3F; 0x525810 copies a pure rotation into rows 0-2 and the uniform
    /// scale to +0xD0; Handle_FixUp (0x6134F4) and LayerTable_LookupHandle (0x61BA50) turn a level reference
    /// (layer, kind, index in layer) into a live handle. Moby_Table, Level_Current and the base checks are LunaSDK's
    /// verified symbols (symbols/acit/NPUA80966-01.20.yaml).</summary>
    public static readonly LiveProfile CrackInTime = new(GameId.ACrackInTime, "NPUA80966 01.20",
    [
        // Hero_Get
        (0x16ACA8, 0xF821FF71), (0x16ACAC, 0x7CA802A6), (0x16ACB0, 0xFBA10078), (0x16ACB4, 0x7C7D1B78), (0x16ACB8, 0xF8A100A0),
        // Moby_FromHandle
        (0x4F950C, 0xFBC1FFF0), (0x4F9514, 0x81430000), (0x4F9518, 0x794B0420),
        // GameStates_Update
        (0x669840, 0xF821FF71), (0x669844, 0x7C0802A6), (0x669848, 0xFBC10080), (0x66984C, 0xF80100A0), (0x669850, 0x81030018),
        // Level_GetCurrent
        (0x299EB8, 0xFBC1FFF0), (0x299EC4, 0xEBC1FFF0), (0x299ECC, 0x4E800020), (0x299ED0, 0xFBC1FFF0),
    ],
        MobyTable: 0xF5CE00, LevelCurrent: 0xEF7D90, LayerSlots: 0xF5C3D4, LayerIds: 0xF5C3BC, LayerTable: 0xF5C700);

    public static readonly IReadOnlyList<LiveProfile> All = [CrackInTime];

    public static LiveProfile? For(GameId? game) => All.FirstOrDefault(p => p.Game == game);
}

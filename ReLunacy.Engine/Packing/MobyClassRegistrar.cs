namespace ReLunacy.Engine.Packing;

/// <summary>A Moby class of another level of the game (<see cref="AssetCopier.CopyMoby"/>) that is not in this level's files yet.
/// <see cref="MobyClassRegistrar.Register"/> writes it at the next save, after the shaders it needs and before the Mobys that place it.</summary>
public sealed class PendingMobyClass
{
    public required ulong Tuid { get; init; }
    public required string Name { get; init; }
    /// <summary>The class's container, as the source level's mobys.dat holds it (self-contained, so copied as it is).</summary>
    public required byte[] Container { get; init; }
    /// <summary>The animset it names (0xD100 +0x50), 0 for none.</summary>
    public ulong AnimsetTuid { get; init; }
    /// <summary>The animset's container when the level does not have it, else null.</summary>
    public byte[]? Animset { get; init; }
    /// <summary>Its material slots (0x5600): each must be in the level or among the pending shaders.</summary>
    public required IReadOnlyList<ulong> ShaderTuids { get; init; }
    /// <summary>Its gameplay class (the settings' class word) in the levels that place it, 0 when none does.</summary>
    public uint Class { get; init; }
    /// <summary>The class-default settings block of the level it came from (gp_prius 0x25030, wrapped or bare as stored), or null.</summary>
    public byte[]? DefaultBlock { get; init; }
    /// <summary>The struct of <see cref="DefaultBlock"/> (its 0x2501C chunk when wrapped), what a new Moby of the class starts with.</summary>
    public byte[] DefaultStruct => DefaultBlock == null ? []
        : GpPriusDocument.InnerStruct(DefaultBlock) is { } s ? DefaultBlock.AsSpan(s.Offset, s.Length).ToArray() : (byte[])DefaultBlock.Clone();

    /// <summary>The block a Moby of the class saves with <paramref name="settings"/> as its struct: the source block with its struct
    /// replaced (it keeps the block's own fix-ups), or the struct alone.</summary>
    public byte[] BlockWith(byte[] settings)
    {
        if (DefaultBlock != null && GpPriusDocument.InnerStruct(DefaultBlock) is { } s && s.Length == settings.Length)
        {
            var block = (byte[])DefaultBlock.Clone();
            settings.CopyTo(block, s.Offset);
            return block;
        }
        return settings;
    }
    public required string SourceLevel { get; init; }
    /// <summary>The regions whose region.dat 0x1C600 lists it.</summary>
    public List<string> Regions { get; init; } = ["default"];
}

public sealed class MobyClassRegistration
{
    /// <summary>Archive path -> new bytes, changed files only (mobys.dat, animsets.dat, assetlookup.dat, assetstats.dat,
    /// level_cached.toc, each region's region.dat).</summary>
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Changes { get; } = [];
    public List<string> Problems { get; } = [];
    public List<ulong> Registered { get; } = [];
    public List<(PendingMobyClass Class, string Reason)> Refused { get; } = [];
}

/// <summary>
/// Puts Moby classes of other levels into a new-engine level. Per class: the container at the end of mobys.dat (0x80 aligned);
/// assetlookup 0x1D600 {TUID, offset, length} and 0x1D601 (the regions' bits), inserted where the TUID sorts (sorted on every
/// retail level); each target region's region.dat 0x1C600 with the TUID appended (that table is not sorted, and gp_prius Mobys
/// index it, so nothing may move); its animset the same way when the level lacks it (animsets.dat, 0x1D700 / 0x1D701, region
/// 0x1C700 sorted); assetstats 0x9800 +0x24 Moby and +0x20 animset peaks (each the largest region list), +0x08 the largest
/// region.dat, +0x00 grown by mobys.dat and animsets.dat; and level_cached.toc. Refused when a shader of the class is not in
/// assetlookup 0x1D100 (the shaders go first: <see cref="ShaderRegistrar"/>); one that is but is missing from a target region's
/// 0x1C100 is added there.
/// </summary>
public static class MobyClassRegistrar
{
    public static MobyClassRegistration Register(Func<string, byte[]?> read, IReadOnlyList<PendingMobyClass> classes) =>
        TieAppender.RegisterMobyClasses(read, classes);
}

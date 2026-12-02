using System.Buffers.Binary;

namespace ReLunacy.Engine.Packing;

public sealed partial class GpPriusDocument
{
    /// <summary>
    /// All 4 One / Into the Nexus: a settings block (its own IGHW 0.2) with its class struct made <paramref name="wanted"/>,
    /// the editor's form of it, where a reference field holds a handle word (GameplayGroupReader.SettingsForm) and the file
    /// the offset of an entry (TUID, kind, 0) of the block's pool 0x25022, listed in its fix-ups. Every field naming an entry
    /// has one of its own (no shipped block shares one; all 135 regions of both games):
    ///   - a field naming another instance gets its entry rewritten;
    ///   - a field set to 0 ("none", which an unset field holds without a fix-up) loses its fix-up and its entry;
    ///   - a field that named nothing and now holds a handle gets an entry and a fix-up, and the block a pool if it had none;
    ///   - any other word is copied; a pointer field (a list's) is not changed.
    /// The block is laid out again (<see cref="Ighw02"/>), so it can grow or shrink; with nothing changed the bytes come back as
    /// they were. <paramref name="resolve"/> gives the (TUID, kind) a handle names, null for none.
    /// </summary>
    public static byte[] WritePooledStruct(byte[] block, ReadOnlySpan<byte> wanted, Func<uint, (ulong Tuid, uint Kind)?> resolve,
        List<string> problems)
    {
        var g = Ighw02.Parse(block);
        var structure = g.Chunks.Find(c => c.Id == 0x2501C) ?? throw new InvalidDataException("the block has no class struct");
        if (structure.Data.Length != wanted.Length)
            throw new InvalidDataException($"the struct is {wanted.Length} bytes against the file's {structure.Data.Length}");
        var pool = g.Chunks.Find(c => c.Id == ReferencePool);
        var entriesBefore = pool == null ? [] : g.Pointers.Where(p => p.Target == pool).Select(p => p.TargetAt).ToHashSet();

        for (int w = 0; w + 4 <= wanted.Length; w += 4)
        {
            uint want = Word(wanted, w), held = Word(structure.Data, w);
            var pointer = g.PointerAt(structure, w);
            if (pointer != null && pointer.Target != pool)
            {
                if (want != held) problems.Add($"+0x{w:X} is a list pointer, not written");
                continue;
            }
            if (pointer != null)
            {
                if (want == held) continue;
                if (want == 0)
                {
                    g.RemovePointer(pointer);
                    BinaryPrimitives.WriteUInt32BigEndian(structure.Data.AsSpan(w), 0);
                    continue;
                }
                if (resolve(want) is not { } target)
                {
                    problems.Add($"+0x{w:X}: 0x{want:X8} names no instance with a TUID of its own, not written");
                    continue;
                }
                if (EntryNames(pool!.Data, pointer.TargetAt, target)) continue;
                if (g.Pointers.Count(p => p.Target == pool && p.TargetAt == pointer.TargetAt) > 1)
                    g.SetPointer(structure, w, pool, AppendEntry(g, ref pool, target));
                else WriteEntry(pool.Data, pointer.TargetAt, target);
                continue;
            }
            if (want == held) continue;
            if (resolve(want) is { } named)
            {
                int entry = AppendEntry(g, ref pool, named);
                g.SetPointer(structure, w, pool!, entry);
                continue;
            }
            BinaryPrimitives.WriteUInt32BigEndian(structure.Data.AsSpan(w), want);
        }

        // Entries no field names any more go, last first; a pool left empty goes with them.
        if (pool != null)
        {
            var named = g.Pointers.Where(p => p.Target == pool).Select(p => p.TargetAt).ToHashSet();
            foreach (int entry in entriesBefore.Where(e => !named.Contains(e)).OrderDescending())
                g.Splice(pool, entry, 0x10, []);
            if (pool.Data.Length == 0 && !g.Pointers.Any(p => p.Target == pool)) g.Chunks.Remove(pool);
        }
        return g.Serialize();
    }

    private static bool EntryNames(byte[] pool, int entry, (ulong Tuid, uint Kind) target) =>
        BinaryPrimitives.ReadUInt64BigEndian(pool.AsSpan(entry)) == target.Tuid && Word(pool, entry + 8) == target.Kind;

    private static void WriteEntry(byte[] pool, int entry, (ulong Tuid, uint Kind) target)
    {
        BinaryPrimitives.WriteUInt64BigEndian(pool.AsSpan(entry), target.Tuid);
        BinaryPrimitives.WriteUInt32BigEndian(pool.AsSpan(entry + 8), target.Kind);
        BinaryPrimitives.WriteUInt32BigEndian(pool.AsSpan(entry + 12), 0);
    }

    /// <summary>A new entry at the end of the block's pool (made, last in the table, when there is none): its offset.</summary>
    private static int AppendEntry(Ighw02 g, ref Ighw02.Chunk? pool, (ulong Tuid, uint Kind) target)
    {
        pool ??= g.Insert(g.Chunks.Count, ReferencePool, []);
        int entry = pool.Data.Length;
        g.Grow(pool, 0x10);
        WriteEntry(pool.Data, entry, target);
        return entry;
    }

    /// <summary>
    /// Replaces the settings block <paramref name="holder"/>'s record names with <paramref name="now"/>, in place: what
    /// follows it in its section moves, and every record using the block (a shared one has several) holds the new size.
    /// </summary>
    public void ReplaceSettings(GpInstance holder, byte[] now)
    {
        var (block, size) = SettingsOf(holder);
        if (block == null || block.TargetAt + size > block.Target.Data.Length) throw new InvalidOperationException($"{holder.Kind} {Name(holder)} has no settings block");
        var (section, at) = (block.Target, block.TargetAt);
        var users = new List<(GpSection Records, int Field)>();
        foreach (var kind in new[] { GpKind.Moby, GpKind.Clue, GpKind.Controller })
            for (int i = 0; i < Count(kind); i++)
            {
                var (b, s) = SettingsOf(new GpInstance(kind, i));
                if (b == null || b.Target != section || b.TargetAt != at || s != size) continue;
                users.Add((RecordsOf(kind)!, RecordAt(new GpInstance(kind, i)) + kind switch { GpKind.Moby => 0x10, GpKind.Clue => 0x08, _ => 0x04 }));
            }
        Splice(section, at, size, now);
        foreach (var (records, field) in users) PutWord(records, field, (uint)now.Length);
    }

    /// <summary>Sets pooled reference fields of settings blocks to "none" (0): each field's fix-up and pool entry go and the
    /// block is laid out again (<see cref="WritePooledStruct"/>). <paramref name="fields"/> are offsets in the block.</summary>
    private void ClearPooledFields(Dictionary<GpInstance, List<int>> fields)
    {
        foreach (var (holder, offsets) in fields)
        {
            var (block, size) = SettingsOf(holder);
            if (block == null || block.TargetAt + size > block.Target.Data.Length) continue;
            byte[] data = block.Target.Data.AsSpan(block.TargetAt, size).ToArray();
            var structure = InnerSections(data).FirstOrDefault(s => s.Id == 0x2501C);
            if (structure.Length == 0) continue;
            byte[] wanted = data.AsSpan(structure.Offset, structure.Length).ToArray();
            foreach (int at in offsets)
                if (at >= structure.Offset && at + 4 <= structure.Offset + structure.Length) Array.Clear(wanted, at - structure.Offset, 4);
            var problems = new List<string>();
            byte[] now = WritePooledStruct(data, wanted, _ => null, problems);
            if (problems.Count > 0) throw new InvalidOperationException($"{holder.Kind} {Name(holder)}: {string.Join("; ", problems)}");
            if (!now.AsSpan().SequenceEqual(data)) ReplaceSettings(holder, now);
        }
    }
}

using System.Numerics;

namespace ReLunacy.Engine.Packing;

public static partial class PlanetOcclusion
{
    /// <summary>
    /// A version 6 grid (Resistance 2) with the far distances of its cells grown: each of <paramref name="placed"/> with
    /// <see cref="Placed.Reach"/> is reached from every cell it is not hidden from. The sets are not touched (their bits are
    /// shared); <see cref="Placed.Bit"/> is not read.
    /// </summary>
    public static byte[] GrowFar(Grid grid, IReadOnlyList<Placed> placed)
    {
        if (!grid.Shared) throw new InvalidOperationException("only a version 6 grid has its far distances grown alone");
        byte[] payload = (byte[])grid.Payload.Clone();
        var reaching = placed.Where(p => p.Reach).ToList();
        if (reaching.Count == 0) return payload;
        foreach (var (i, cell) in grid.Cells())
        {
            var reach = reaching.Where(p => p.HiddenFrom == null || !p.HiddenFrom.Contains(i)).Select(p => p.Sphere).ToList();
            if (reach.Count == 0) continue;
            ulong far = Reach(grid, cell, grid.Far(i), reach);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(grid.FarAt(i)), far);
        }
        return payload;
    }

    /// <summary>A version 6 grid's bits as columns: for each bit, the cell records whose set holds it (bit c in word c / 64).</summary>
    public static ulong[][] Columns(Grid grid)
    {
        int words = (grid.Records + 63) / 64;
        var columns = new ulong[grid.Bits][];
        for (int b = 0; b < columns.Length; b++) columns[b] = new ulong[words];
        for (int c = 0; c < grid.Records; c++)
        {
            var set = grid.Payload.AsSpan(grid.StreamOffset + grid.DataOffset(c), grid.SetBytes);
            for (int k = 0; k < set.Length; k++)
                for (uint v = set[k]; v != 0; v &= v - 1)
                {
                    int b = 8 * k + BitOperations.TrailingZeroCount(v);
                    if (b < columns.Length) columns[b][c >> 6] |= 1UL << (c & 63);
                }
        }
        return columns;
    }

    /// <summary>
    /// Frees <paramref name="count"/> bits of a version 6 grid by merging pairs: each pair's bits become one holding the
    /// cells both hide from (only ever shown more), chosen cheapest first, no bit in two pairs. A merge costs, per bit, its
    /// objects (<paramref name="users"/>) times the cells it stops hiding them from; bits of <paramref name="kept"/> are not
    /// merged. Returns (kept bit, freed bit) pairs, fewer when the bits run out. Cheap on retail: many groups hide from almost
    /// every cell (bryce_canyon_multiplayer: the 10 cheapest disjoint merges lose 5 to 60 cells of one object).
    /// </summary>
    public static List<(int Keep, int Freed)> CheapestMerges(ulong[][] columns, int[] users, IReadOnlySet<int> kept, int count)
    {
        var merges = new List<(int, int)>();
        if (count <= 0) return merges;
        var candidates = Enumerable.Range(0, columns.Length).Where(b => !kept.Contains(b)).ToArray();
        var size = columns.Select(c => c.Sum(w => BitOperations.PopCount(w))).ToArray();
        var pairs = new List<(long Cost, int A, int B)>(candidates.Length * (candidates.Length - 1) / 2);
        for (int x = 0; x < candidates.Length; x++)
            for (int y = x + 1; y < candidates.Length; y++)
            {
                int a = candidates[x], b = candidates[y], both = 0;
                var ca = columns[a];
                var cb = columns[b];
                for (int w = 0; w < ca.Length; w++) both += BitOperations.PopCount(ca[w] & cb[w]);
                pairs.Add(((long)users[a] * (size[a] - both) + (long)users[b] * (size[b] - both), a, b));
            }
        pairs.Sort();
        var taken = new HashSet<int>();
        foreach (var (_, a, b) in pairs)
        {
            if (taken.Contains(a) || taken.Contains(b)) continue;
            taken.Add(a);
            taken.Add(b);
            merges.Add((a, b));
            if (merges.Count == count) break;
        }
        return merges;
    }

    /// <summary>A version 6 grid's payload with its sets made <paramref name="columns"/> (as <see cref="Columns"/> gives
    /// them); the tree and far distances are <paramref name="grid"/>'s.</summary>
    public static byte[] WithColumns(Grid grid, ulong[][] columns)
    {
        if (!grid.Shared) throw new InvalidOperationException("only a version 6 grid holds whole sets");
        byte[] payload = (byte[])grid.Payload.Clone();
        payload.AsSpan(grid.StreamOffset, grid.SetBytes * grid.Records).Clear();
        for (int b = 0; b < columns.Length; b++)
            for (int w = 0; w < columns[b].Length; w++)
                for (ulong v = columns[b][w]; v != 0; v &= v - 1)
                {
                    int c = 64 * w + BitOperations.TrailingZeroCount(v);
                    if (c < grid.Records) payload[grid.StreamOffset + grid.DataOffset(c) + (b >> 3)] |= (byte)(1 << (b & 7));
                }
        return payload;
    }
}

using System.Buffers.Binary;
using System.Numerics;

namespace ReLunacy.Engine.Live;

/// <summary>One Moby of the running game.</summary>
/// <param name="Index">Its slot in the Moby table (the handle's low 16 bits).</param>
/// <param name="Address">PS3 address of the Moby (0x180 bytes).</param>
/// <param name="Object">PS3 address of its update object (Moby +0x40): the class's settings, used in place.</param>
/// <param name="Class">The update object's class number (object +4); 0 without one.</param>
/// <param name="World">Scale (+0xD0) times the Moby's matrix (+0x00, rows 0-2 rotation, row 3 position).</param>
/// <param name="Flags">Moby +0x64: bit 0 set by Moby_Hide, bit 2 by Moby_Activate. Bit 0 is set on most drawn Mobys, so
/// it does not mean hidden.</param>
/// <param name="Bangles">Moby +0x118: bit n shows file bangle n. Set from the class and instance masks at spawn, then
/// by scripts (bangle_on/off, 0x228334/0x228274) and class code.</param>
/// <param name="BangleSet">Moby +0x170: the bangle set drawn (instance record +0x32).</param>
public readonly record struct LiveMoby(int Index, uint Handle, uint Address, uint Object, uint Class, Matrix4x4 World,
    float Scale, uint Flags, ulong Bangles, byte BangleSet)
{
    public Vector3 Position => World.Translation;
}

/// <summary>What one poll read.</summary>
public sealed class LiveSnapshot
{
    public required long Sequence { get; init; }
    public required uint Level { get; init; }
    public required IReadOnlyList<LiveMoby> Mobys { get; init; }
    public required IReadOnlyDictionary<uint, LiveMoby> ByHandle { get; init; }
    /// <summary>Live handles of the wanted layers' Mobys, by index in the layer (0 = none).</summary>
    public required IReadOnlyDictionary<ushort, uint[]> LayerMobys { get; init; }

    /// <summary>The live Moby a level instance became: its gameplay layer and index in that layer.</summary>
    public LiveMoby? Find(ushort layer, int index) =>
        LayerMobys.TryGetValue(layer, out var handles) && index >= 0 && index < handles.Length
        && ByHandle.TryGetValue(handles[index], out var moby) ? moby : null;
}

/// <summary>Reads the running game's Mobys a few dozen times a second on a thread of its own. Read-only: it never
/// writes the game's memory.</summary>
public sealed class LiveSession : IDisposable
{
    public LiveProfile Profile { get; }
    public Rpcs3Memory Memory { get; }

    /// <summary>The latest poll; null before the first.</summary>
    public LiveSnapshot? Snapshot => Volatile.Read(ref _snapshot);
    /// <summary>Why polling stopped (the game closed); null while it runs.</summary>
    public string? Error => Volatile.Read(ref _error);
    public bool Running => _thread.IsAlive;

    public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(33);

    private LiveSnapshot? _snapshot;
    private string? _error;
    private IReadOnlyDictionary<ushort, int> _wanted = new Dictionary<ushort, int>();
    private readonly Thread _thread;
    private readonly CancellationTokenSource _stop = new();
    private long _sequence;

    private LiveSession(LiveProfile profile, Rpcs3Memory memory)
    {
        Profile = profile;
        Memory = memory;
        _thread = new Thread(Run) { IsBackground = true, Name = "Live link" };
        _thread.Start();
    }

    /// <summary>Attaches to RPCS3 (the only rpcs3 process, or <paramref name="pid"/>).</summary>
    public static LiveSession Attach(LiveProfile profile, int? pid = null)
    {
        if (pid == null)
        {
            var pids = Rpcs3Memory.FindProcesses();
            if (pids.Count == 0) throw new LiveMemoryException("RPCS3 is not running.");
            if (pids.Count > 1) throw new LiveMemoryException($"Several RPCS3 processes run ({string.Join(", ", pids)}).");
            pid = pids[0];
        }
        return new LiveSession(profile, Rpcs3Memory.Open(pid.Value, profile.Checks));
    }

    /// <summary>The layers whose Moby handles each poll resolves, with how many Mobys each has.</summary>
    public void SetWanted(IReadOnlyDictionary<ushort, int> mobysPerLayer) => Volatile.Write(ref _wanted, mobysPerLayer);

    private void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Volatile.Write(ref _snapshot, Poll());
            }
            catch (Exception e) when (e is LiveMemoryException or IOException)
            {
                if (!Memory.IsAlive)
                {
                    Volatile.Write(ref _error, "RPCS3 closed.");
                    return;
                }
                // Between levels the tables are torn down and rebuilt: try again on the next tick.
            }
            _stop.Token.WaitHandle.WaitOne(Interval);
        }
    }

    private LiveSnapshot Poll()
    {
        var p = Profile;
        var mem = Memory;
        uint level = mem.U32(p.LevelCurrent);

        var mobys = new List<LiveMoby>();
        var byHandle = new Dictionary<uint, LiveMoby>();
        uint array = mem.U32(p.MobyTable);
        int last = mem.S32(p.MobyTable + 0x18);
        if (array != 0 && last >= 0 && last < 0x10000
            && mem.TryRead(array, (last + 1) * LiveProfile.MobySize) is { } raw)
        {
            for (int i = 0; i <= last; i++)
            {
                var m = raw.AsSpan(i * LiveProfile.MobySize, LiveProfile.MobySize);
                uint obj = BinaryPrimitives.ReadUInt32BigEndian(m[0x40..]);
                uint handle = BinaryPrimitives.ReadUInt32BigEndian(m[0x44..]);
                // A slot in use holds its own index in its handle; +0x50 is -1 in an unused one.
                if ((handle & 0xFFFF) != i || BinaryPrimitives.ReadInt16BigEndian(m[0x50..]) == -1) continue;
                uint cls = 0;
                Span<byte> word = stackalloc byte[4];
                if (obj != 0 && mem.TryRead(obj + 4, word)) cls = BinaryPrimitives.ReadUInt32BigEndian(word);
                var moby = new LiveMoby(i, handle, array + (uint)(i * LiveProfile.MobySize), obj, cls, World(m),
                    F32(m, 0xD0), BinaryPrimitives.ReadUInt32BigEndian(m[0x64..]),
                    BinaryPrimitives.ReadUInt64BigEndian(m[0x118..]), m[0x170]);
                mobys.Add(moby);
                byHandle[handle] = moby;
            }
        }

        var layers = new Dictionary<ushort, uint[]>();
        var wanted = Volatile.Read(ref _wanted);
        if (wanted.Count > 0 && mem.TryRead(p.LayerSlots, LiveProfile.LayerCount * 2) is { } slots)
        {
            uint ids = mem.U32(p.LayerIds);
            uint table = mem.U32(p.LayerTable);
            int lastEntry = mem.S32(p.LayerTable + 0xC);
            foreach (var (layer, count) in wanted)
            {
                if (layer >= LiveProfile.LayerCount || count <= 0) continue;
                if (LayerHandles(mem, slots, ids, table, lastEntry, layer, kind: 0, count) is { } handles)
                    layers[layer] = handles;
            }
        }

        return new LiveSnapshot
        {
            Sequence = Interlocked.Increment(ref _sequence), Level = level, Mobys = mobys, ByHandle = byHandle,
            LayerMobys = layers,
        };
    }

    /// <summary>LayerTable_LookupHandle (0x61BA50) for every index of one layer and kind: the layer's id by its slot,
    /// its entry in the table of loaded layers (which must hold the same id at +0x80), then the kind's handle array
    /// (entry + 4 + kind * 0x10). Null while the layer is not loaded.</summary>
    private static uint[]? LayerHandles(Rpcs3Memory mem, byte[] slots, uint ids, uint table, int lastEntry, ushort layer,
        int kind, int count)
    {
        ushort slot = BinaryPrimitives.ReadUInt16BigEndian(slots.AsSpan(layer * 2));
        Span<byte> word = stackalloc byte[4];
        if (!mem.TryRead(ids + slot * 4u, word)) return null;
        uint id = BinaryPrimitives.ReadUInt32BigEndian(word);
        if ((id & 0xFFF) > lastEntry) return null;
        uint entry = table + (id & 0xFFF) * LiveProfile.LayerEntrySize;
        if (!mem.TryRead(entry + 0x80, word) || BinaryPrimitives.ReadUInt32BigEndian(word) != id) return null;
        if (!mem.TryRead(entry + 4 + (uint)kind * 0x10, word)) return null;
        uint array = BinaryPrimitives.ReadUInt32BigEndian(word);
        if (array == 0 || mem.TryRead(array, count * 4) is not { } raw) return null;
        var handles = new uint[count];
        for (int i = 0; i < count; i++) handles[i] = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(i * 4));
        return handles;
    }

    private static float F32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadSingleBigEndian(b[at..]);

    /// <summary>Row-vector world matrix, as System.Numerics composes them: scale, then the Moby's rotation rows and position.</summary>
    private static Matrix4x4 World(ReadOnlySpan<byte> m)
    {
        var rows = new Matrix4x4(
            F32(m, 0x00), F32(m, 0x04), F32(m, 0x08), 0f,
            F32(m, 0x10), F32(m, 0x14), F32(m, 0x18), 0f,
            F32(m, 0x20), F32(m, 0x24), F32(m, 0x28), 0f,
            F32(m, 0x30), F32(m, 0x34), F32(m, 0x38), 1f);
        float scale = F32(m, 0xD0);
        return float.IsFinite(scale) && scale != 0f ? Matrix4x4.CreateScale(scale) * rows : rows;
    }

    /// <summary>Bytes of the running game (an update object's fields); null when unreadable.</summary>
    public byte[]? Read(uint address, int length) => Memory.TryRead(address, length);

    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join(500);
        Memory.Dispose();
        _stop.Dispose();
    }
}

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
/// <param name="ClassTuid">The Moby class's asset TUID: Moby +0x54 points at the class's 0x100-byte header as loaded
/// (Moby_InitForClass 0x644DE8), which keeps the file's TUID at +0xB0. 0 when unreadable.</param>
/// <param name="Deactivated">Moby +0x68 bit 1, set by Moby_Deactivate (0x5238B4): spawned objects the game keeps but
/// does not use (collected bolts, gadgets not out).</param>
public readonly record struct LiveMoby(int Index, uint Handle, uint Address, uint Object, uint Class, Matrix4x4 World,
    float Scale, uint Flags, ulong Bangles, byte BangleSet, ulong ClassTuid, bool Deactivated)
{
    public Vector3 Position => World.Translation;
}

/// <summary>The animation a live Moby plays: its clip (an F000 record of the Moby's animset) and how far into it.</summary>
/// <param name="Name">The clip's name.</param>
/// <param name="LocalIndex">The clip's index in its animset (F000 +0x00).</param>
/// <param name="Frames">The clip's frame count (F000 +0x06).</param>
/// <param name="Frame">The current frame, fractional.</param>
/// <param name="Partials">Partial clips played over it, one per partial group, each with its weight (0-1).</param>
public readonly record struct LiveAnimation(string Name, int LocalIndex, int Frames, float Frame,
    IReadOnlyList<LivePartial> Partials);

/// <summary>A partial clip a live Moby plays in one of its partial layers.</summary>
/// <param name="Group">The partial group (index in the player's group table).</param>
/// <param name="Weight">The layer's fade weight, 0 to 1 (track +0x48).</param>
public readonly record struct LivePartial(int Group, string Name, int LocalIndex, int Frames, float Frame, float Weight);

/// <summary>What one poll read.</summary>
public sealed class LiveSnapshot
{
    public required long Sequence { get; init; }
    public required uint Level { get; init; }
    public required IReadOnlyList<LiveMoby> Mobys { get; init; }
    public required IReadOnlyDictionary<uint, LiveMoby> ByHandle { get; init; }
    /// <summary>Live handles of the wanted layers' Mobys, by index in the layer (0 = none).</summary>
    public required IReadOnlyDictionary<ushort, uint[]> LayerMobys { get; init; }
    /// <summary>What each active Moby plays, by handle; absent when nothing plays.</summary>
    public required IReadOnlyDictionary<uint, LiveAnimation> Animations { get; init; }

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
    /// <summary>Clip records already read, by PS3 address: name, local index, frame count. Cleared on a level change.</summary>
    private readonly Dictionary<uint, (string Name, int Index, int Frames)> _clips = [];
    private uint _clipsLevel = uint.MaxValue;
    /// <summary>Class TUIDs by class header address. Cleared on a level change.</summary>
    private readonly Dictionary<uint, ulong> _classTuids = [];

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
        if (level != _clipsLevel) { _clips.Clear(); _classTuids.Clear(); _clipsLevel = level; }

        var mobys = new List<LiveMoby>();
        var byHandle = new Dictionary<uint, LiveMoby>();
        uint array = mem.U32(p.MobyTable);
        int last = mem.S32(p.MobyTable + 0x18);
        if (array != 0 && last >= 0 && last < 0x10000
            && mem.TryRead(array, (last + 1) * LiveProfile.MobySize) is { } raw)
        {
            Span<byte> word = stackalloc byte[4];
            Span<byte> tuid = stackalloc byte[8];
            for (int i = 0; i <= last; i++)
            {
                var m = raw.AsSpan(i * LiveProfile.MobySize, LiveProfile.MobySize);
                uint obj = BinaryPrimitives.ReadUInt32BigEndian(m[0x40..]);
                uint handle = BinaryPrimitives.ReadUInt32BigEndian(m[0x44..]);
                // A slot in use holds its own index in its handle; +0x50 is -1 in an unused one.
                if ((handle & 0xFFFF) != i || BinaryPrimitives.ReadInt16BigEndian(m[0x50..]) == -1) continue;
                uint cls = 0;
                if (obj != 0 && mem.TryRead(obj + 4, word)) cls = BinaryPrimitives.ReadUInt32BigEndian(word);
                uint header = BinaryPrimitives.ReadUInt32BigEndian(m[0x54..]);
                if (!_classTuids.TryGetValue(header, out ulong classTuid))
                {
                    classTuid = header != 0 && mem.TryRead(header + 0xB0, tuid) ? BinaryPrimitives.ReadUInt64BigEndian(tuid) : 0;
                    _classTuids[header] = classTuid;
                }
                var moby = new LiveMoby(i, handle, array + (uint)(i * LiveProfile.MobySize), obj, cls, World(m),
                    F32(m, 0xD0), BinaryPrimitives.ReadUInt32BigEndian(m[0x64..]),
                    BinaryPrimitives.ReadUInt64BigEndian(m[0x118..]), m[0x170], classTuid,
                    (BinaryPrimitives.ReadUInt32BigEndian(m[0x68..]) & 2) != 0);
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

        // Every active Moby's, the spawned ones as well as the wanted layers'.
        var animations = new Dictionary<uint, LiveAnimation>();
        foreach (var moby in mobys)
            if (!moby.Deactivated && Animation(mem, moby.Address) is { } animation)
                animations[moby.Handle] = animation;

        return new LiveSnapshot
        {
            Sequence = Interlocked.Increment(ref _sequence), Level = level, Mobys = mobys, ByHandle = byHandle,
            LayerMobys = layers, Animations = animations,
        };
    }

    /// <summary>The clip on the Moby's main track. Static analysis of the EBOOT, checked on the running game 2026-12-16:
    /// Moby +0x94 is its animation player; 0x56FB54 finds the main track's slot (player +0x2E8 → +0x98 → +0xAC →
    /// +0x44 → +0xA0, 0x2FFFF for none) and its node (*(player + slot * 8 + 0x1D0) + 0x98); 0x56AB14 puts the
    /// sequence at node +0x00; the sequence's F000 record is at +0x40 (0x56C354 tests its flags there). Node +0x2B8
    /// is the current frame. Partial layers (0x56BC98): player +0x50 holds one track slot per group (32, 0x2FFFF for
    /// none); that track's node is at +0x98 like the main one, and its fade weight at +0x48 (0x572A30).</summary>
    private LiveAnimation? Animation(Rpcs3Memory mem, uint moby)
    {
        var word = new byte[4];
        uint U(uint address) => address != 0 && mem.TryRead(address, word) ? BinaryPrimitives.ReadUInt32BigEndian(word) : 0;

        uint player = U(moby + 0x94);
        uint main = U(player + 0x2E8);
        if (main == 0) return null;
        uint slot = U(U(U(U(main + 0x98) + 0xAC) + 0x44) + 0xA0);
        if (slot == 0x2FFFF) return null;
        uint node = U(U(player + (slot & 0xFFFF) * 8 + 0x1D0) + 0x98);
        if (Clip(mem, node) is not { } clip) return null;

        var partials = new List<LivePartial>();
        if (mem.TryRead(player + 0x50, PartialGroups * 4) is { } groups)
        {
            for (int group = 0; group < PartialGroups; group++)
            {
                uint groupSlot = BinaryPrimitives.ReadUInt32BigEndian(groups.AsSpan(group * 4));
                if (groupSlot == 0x2FFFF) continue;
                uint track = U(player + (groupSlot & 0xFFFF) * 8 + 0x1D0);
                if (track == 0 || Clip(mem, U(track + 0x98)) is not { } partial) continue;
                float weight = mem.TryRead(track + 0x48, word) ? BinaryPrimitives.ReadSingleBigEndian(word) : 0f;
                partials.Add(new LivePartial(group, partial.Name, partial.Index, partial.Frames, partial.Frame,
                    float.IsFinite(weight) ? Math.Clamp(weight, 0f, 1f) : 0f));
            }
        }
        return new LiveAnimation(clip.Name, clip.Index, clip.Frames, clip.Frame, partials);
    }

    private const int PartialGroups = 32;

    /// <summary>The clip on an animation node (sequence at +0x00, its F000 record at +0x40) and its frame (+0x2B8).</summary>
    private (string Name, int Index, int Frames, float Frame)? Clip(Rpcs3Memory mem, uint node)
    {
        var word = new byte[4];
        if (node == 0 || !mem.TryRead(node, word)) return null;
        uint sequence = BinaryPrimitives.ReadUInt32BigEndian(word);
        if (sequence == 0 || !mem.TryRead(sequence + 0x40, word)) return null;
        uint record = BinaryPrimitives.ReadUInt32BigEndian(word);
        if (record == 0) return null;

        if (!_clips.TryGetValue(record, out var clip))
        {
            if (mem.TryRead(record, 0x0C) is not { } head) return null;
            uint name = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(8));
            string text = string.Empty;
            if (name != 0 && mem.TryRead(name, 64) is { } bytes)
            {
                int end = Array.IndexOf(bytes, (byte)0);
                text = System.Text.Encoding.ASCII.GetString(bytes, 0, end < 0 ? bytes.Length : end);
            }
            clip = (text, BinaryPrimitives.ReadUInt16BigEndian(head), BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(6)));
            _clips[record] = clip;
        }
        if (!mem.TryRead(node + 0x2B8, word)) return null;
        float frame = BinaryPrimitives.ReadSingleBigEndian(word);
        return (clip.Name, clip.Index, clip.Frames, float.IsFinite(frame) ? frame : 0f);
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

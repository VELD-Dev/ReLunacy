using System.Buffers.Binary;
using System.Globalization;
using Microsoft.Win32.SafeHandles;

namespace ReLunacy.Engine.Live;

/// <summary>A live-link failure, worded for the user.</summary>
public sealed class LiveMemoryException(string message) : Exception(message);

/// <summary>The PS3 memory of a game running in RPCS3, read from outside the emulator, never written.
///
/// Linux only: it reads /proc/&lt;pid&gt;/mem, which needs the same user and kernel.yama.ptrace_scope = 0 (the
/// Flatpak RPCS3 too). RPCS3 maps the 32-bit PS3 address space as one 4 GiB-aligned host block; the block is found
/// by checking instruction words of the game's EBOOT at their PS3 addresses (<see cref="LiveProfile.Checks"/>),
/// which also proves the running game is that version. Same method as LunaSDK's tools/ps3mem.</summary>
public sealed class Rpcs3Memory : IDisposable
{
    public const long GuestSpan = 0x1_0000_0000;

    public int Pid { get; }
    /// <summary>Host address of PS3 address 0.</summary>
    public long Base { get; }

    private readonly SafeFileHandle _mem;

    public static bool IsSupported => OperatingSystem.IsLinux();

    private Rpcs3Memory(int pid, SafeFileHandle mem, long @base)
    {
        Pid = pid;
        _mem = mem;
        Base = @base;
    }

    /// <summary>Every running process named rpcs3.</summary>
    public static List<int> FindProcesses()
    {
        var pids = new List<int>();
        if (!IsSupported) return pids;
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out int pid)) continue;
            try
            {
                if (File.ReadAllText(Path.Combine(dir, "comm")).Trim() == "rpcs3") pids.Add(pid);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return pids;
    }

    /// <summary>Opens the process and finds the PS3 memory whose words match <paramref name="checks"/>.</summary>
    public static Rpcs3Memory Open(int pid, IReadOnlyList<(uint Address, uint Word)> checks)
    {
        if (!IsSupported) throw new LiveMemoryException("Reading RPCS3's memory works on Linux only.");
        if (checks.Count == 0) throw new LiveMemoryException("No instruction words to recognise the game by.");
        SafeFileHandle mem;
        string maps;
        try
        {
            mem = File.OpenHandle($"/proc/{pid}/mem", FileMode.Open, FileAccess.Read);
            maps = File.ReadAllText($"/proc/{pid}/maps");
        }
        catch (UnauthorizedAccessException)
        {
            throw new LiveMemoryException($"Cannot read process {pid}: run as the same user, with kernel.yama.ptrace_scope = 0.");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new LiveMemoryException($"No process {pid}.");
        }
        catch (IOException e)
        {
            throw new LiveMemoryException($"Cannot read process {pid}: {e.Message}");
        }

        Span<byte> word = stackalloc byte[4];
        foreach (long candidate in BaseCandidates(ParseMaps(maps)))
        {
            bool ok = true;
            foreach (var (address, expected) in checks)
            {
                if (!ReadHost(mem, candidate + address, word) || BinaryPrimitives.ReadUInt32BigEndian(word) != expected)
                {
                    ok = false;
                    break;
                }
            }
            if (ok) return new Rpcs3Memory(pid, mem, candidate);
        }
        mem.Dispose();
        throw new LiveMemoryException("RPCS3 is not running this game version (no PS3 memory holds its EBOOT).");
    }

    /// <summary>(start, end, readable) of each line of /proc/&lt;pid&gt;/maps.</summary>
    internal static List<(long Start, long End, bool Readable)> ParseMaps(string text)
    {
        var list = new List<(long, long, bool)>();
        foreach (var line in text.Split('\n'))
        {
            int dash = line.IndexOf('-'), space = line.IndexOf(' ');
            if (dash <= 0 || space <= dash) continue;
            if (!long.TryParse(line.AsSpan(0, dash), NumberStyles.HexNumber, null, out long start)
                || !long.TryParse(line.AsSpan(dash + 1, space - dash - 1), NumberStyles.HexNumber, null, out long end)) continue;
            list.Add((start, end, space + 1 < line.Length && line[space + 1] == 'r'));
        }
        return list;
    }

    /// <summary>4 GiB-aligned host addresses whose next 4 GiB hold a readable mapping.</summary>
    internal static List<long> BaseCandidates(List<(long Start, long End, bool Readable)> maps)
    {
        var bases = new SortedSet<long>();
        foreach (var (start, end, readable) in maps)
        {
            if (!readable) continue;
            for (long b = start & ~(GuestSpan - 1); b < end; b += GuestSpan)
                if (b != 0 && Math.Max(start, b) < Math.Min(end, b + GuestSpan)) bases.Add(b);
        }
        return [.. bases];
    }

    private static bool ReadHost(SafeFileHandle mem, long address, Span<byte> buffer)
    {
        try
        {
            return RandomAccess.Read(mem, buffer, address) == buffer.Length;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Reads PS3 memory; false when it is not mapped.</summary>
    public bool TryRead(uint address, Span<byte> buffer) =>
        address + (long)buffer.Length <= GuestSpan && ReadHost(_mem, Base + address, buffer);

    public byte[]? TryRead(uint address, int length)
    {
        var buffer = new byte[length];
        return TryRead(address, buffer) ? buffer : null;
    }

    public uint U32(uint address)
    {
        Span<byte> b = stackalloc byte[4];
        if (!TryRead(address, b)) throw new LiveMemoryException($"PS3 address 0x{address:X8} is not readable.");
        return BinaryPrimitives.ReadUInt32BigEndian(b);
    }

    public int S32(uint address) => (int)U32(address);

    /// <summary>The process still exists.</summary>
    public bool IsAlive => Directory.Exists($"/proc/{Pid}");

    public void Dispose() => _mem.Dispose();
}

using System.Buffers.Binary;
using ReLunacy.Engine.Loading.IO;
using ReLunacy.Engine.Loading.Textures;
using ReLunacy.Engine.Rendering;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// A set of UI textures A Crack in Time keeps beside its menus: built/tuids/&lt;abc&gt;/&lt;tuid&gt;/header.dat (section
/// 0x5200 descriptors, and 0x5C00: shorts turning the code's icon numbers into textures) with texel.dat. The game
/// hands them to the movies by name (UI_RegisterEngineTexture), which load them as img://name.
/// </summary>
public sealed class UiTextureSet
{
    private readonly List<Texture> _textures = [];
    private readonly byte[] _texels;
    private readonly short[] _icons = [];
    private readonly Dictionary<int, SwfBitmap?> _decoded = [];

    public int Count => _textures.Count;

    public UiTextureSet(byte[] header, byte[] texels)
    {
        // The texel file is a container too: section 0x5300 is the pixels.
        int start = 0;
        for (int at = 0x20; at < 0x20 + 16 * BinaryPrimitives.ReadInt32BigEndian(texels.AsSpan(8)); at += 16)
            if (BinaryPrimitives.ReadInt32BigEndian(texels.AsSpan(at)) == 0x5300) start = BinaryPrimitives.ReadInt32BigEndian(texels.AsSpan(at + 4));
        _texels = texels[start..];
        var stream = new StreamHelper(new MemoryStream(header), StreamHelper.Endianness.Big);
        for (int s = 0, sections = (int)Word(8); s < sections; s++)
        {
            int at = 0x20 + s * 16, offset = (int)Word(at + 4), count = (int)(Word(at + 8) & 0x0FFFFFFF);
            if (Word(at) == TextureMetadataOld.ID)
                for (int i = 0; i < count; i++)
                {
                    stream.Seek(offset + i * TextureMetadataOld.Size);
                    _textures.Add(new Texture(stream, old: true));
                }
            else if (Word(at) == 0x5C00)
            {
                _icons = new short[count];
                for (int i = 0; i < count; i++) _icons[i] = BinaryPrimitives.ReadInt16BigEndian(header.AsSpan(offset + i * 2));
            }
        }

        uint Word(int o) => BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(o));
    }

    /// <summary>The texture of an icon number, or null.</summary>
    public SwfBitmap? Icon(int number) => number < _icons.Length && _icons[number] >= 0 && Decode(_icons[number]) is { } icon ? Stencil(icon) : null;

    /// <summary>An opaque grey icon is a stencil the menus colour: white, as opaque as it is bright. Told by its pixels.</summary>
    private static SwfBitmap Stencil(SwfBitmap icon)
    {
        byte[] rgba = icon.Rgba;
        for (int i = 0; i < rgba.Length; i += 4)
            if (rgba[i + 3] != 255 || Math.Abs(rgba[i] - rgba[i + 1]) > 24 || Math.Abs(rgba[i + 2] - rgba[i + 1]) > 24) return icon;
        var white = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            white[i] = white[i + 1] = white[i + 2] = 255;
            white[i + 3] = rgba[i + 1];
        }
        return new SwfBitmap(icon.Width, icon.Height, white);
    }

    public SwfBitmap? Decode(int index)
    {
        if (index < 0 || index >= _textures.Count) return null;
        lock (_decoded)
        {
            if (_decoded.TryGetValue(index, out var done)) return done;
            SwfBitmap? bitmap = null;
            try
            {
                var t = _textures[index];
                t.ReadTexture(new StreamHelper(new MemoryStream(_texels), StreamHelper.Endianness.Big));
                if (TextureUtils.DecodePhysicalToRgba8888(Enum.Parse<Assets.Interfaces.TextureFormat>(t.TexFormat.ToString()), t.data, (int)t.Width, (int)t.Height) is { } rgba)
                    bitmap = new SwfBitmap((int)t.Width, (int)t.Height, rgba);
                t.data = [];
            }
            catch (Exception e) when (e is IOException or InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException) { }
            return _decoded[index] = bitmap;
        }
    }
}

using System.Buffers.Binary;
using System.Numerics;
using ReLunacy.Core.Live;
using ReLunacy.Core.Selection;
using ReLunacy.Engine.Assets.LevelElements;
using ReLunacy.Engine.Scene;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

public partial class PropertyInspectorFrame
{
    /// <summary>The running game's copy of a Moby while the live link follows it: where it is, its bangles, and its
    /// class fields beside the level file's. Read-only.</summary>
    /// <summary>A small button after the class line that opens Edit class info.</summary>
    private static void ClassInfoButton(uint cls)
    {
        ImGui.SameLine();
        ImGui.PushID($"classinfo{cls}");
        if (ImGui.SmallButton("...")) ClassInfoEditor.Open(cls, "inspector");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_Frame_EntityExplorer_EditClassInfo"));
        ImGui.PopID();
    }

    private static void RenderLive(EntityMoby moby)
    {
        var link = LiveLink.Singleton;
        if (link.Session is not { } session) return;
        ImGui.SeparatorText(LM.Get("GUI_Live_Category"));
        if (link.Of(moby) is not { } live)
        {
            ImGui.TextDisabled(LM.Get("GUI_Live_NotFollowed"));
            return;
        }

        ImGui.TextUnformatted(LM.Get("GUI_Live_Bangles", $"{live.Bangles:X16}", $"{moby.Bangles:X16}"));
        ImGui.TextDisabled($"0x{live.Handle:X8}  Moby 0x{live.Address:X8}  object 0x{live.Object:X8}");
        if (live.Object != 0 && LunaWindow.Instance.Level?.GameDefinition?.Id is { } classGame)
        {
            ImGui.TextDisabled(LM.Get("GUI_Live_Class", ClassFields.ClassName(classGame, live.Class) ?? "?", $"0x{live.Class:X}"));
            ClassInfoButton(live.Class);
        }

        // A Moby the game spawned has no file struct: only the game's column.
        if (live.Object == 0 || (moby.Settings.Length < 4 && !moby.Runtime)) return;
        var game = LunaWindow.Instance.Level?.GameDefinition?.Id;
        var registry = Engine.Loading.Readers.ClassRegistry.Find(game);
        var fields = ClassFields.Of(game, live.Class);
        int length = moby.Settings.Length;
        if (registry != null && registry.Sizes.TryGetValue(live.Class, out int classSize)) length = Math.Max(length, classSize);
        foreach (var f in fields) length = Math.Max(length, f.Offset + f.Length);
        if (length == 0 || LiveFields(session, live.Object, length) is not { } bytes) return;
        var region = RegionOf(moby);

        ImGui.Checkbox(LM.Get("GUI_Live_Undocumented"), ref _liveUndocumented);
        ImGui.SameLine();
        ImGui.Checkbox(LM.Get("GUI_Live_ChangingOnly"), ref _liveChangingOnly);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_Live_ChangingOnlyHint"));
        ImGui.SameLine();
        ImGui.Checkbox(LM.Get("GUI_Live_DiffersOnly"), ref _liveDiffersOnly);
        if (_liveObject != live.Object)
        {
            _liveObject = live.Object;
            _liveSeen.Clear();
        }

        if (!ImGui.BeginTable("##live", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn(LM.Get("GUI_Live_Field"));
        ImGui.TableSetupColumn(LM.Get("GUI_Live_Game"));
        ImGui.TableSetupColumn(LM.Get("GUI_Live_File"));
        ImGui.TableHeadersRow();
        double now = ImGui.GetTime();
        foreach (var (offset, size, field) in ClassFields.Layout(fields, bytes.Length))
        {
            if (field == null && !_liveUndocumented) continue;
            if (field?.Kind == ClassFieldKind.Component) continue;
            string value = field != null ? Format(bytes, field) : Raw(bytes, offset, size);
            bool inFile = offset + size <= moby.Settings.Length && field?.RunTime != true;
            string file = !inFile ? "" : field != null ? Format(moby.Settings, field) : Raw(moby.Settings, offset, size);

            // When each word last changed in the game: a field found by watching it change.
            if (!_liveSeen.TryGetValue(offset, out var seen) || seen.Value != value)
                _liveSeen[offset] = seen = (value, seen.Value == null ? double.NegativeInfinity : now);
            bool changing = now - seen.Changed < 1.0;
            bool everChanged = !double.IsNegativeInfinity(seen.Changed);
            if (_liveChangingOnly && !everChanged) continue;
            if (_liveDiffersOnly && value == file) continue;

            ImGui.PushID(offset);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (game is { } g && ImGui.SmallButton(field != null ? "..." : "+"))
            {
                uint owner = field?.Owner ?? registry?.Owner(live.Class, offset) ?? live.Class;
                string type = size == 1 ? "u8" : size == 2 ? "u16"
                    : GuessType(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset))) == SettingType.Float ? "float" : "u32";
                EditField(field, owner, offset, type);
                // Past the level file's struct, the game writes it: run-time unless told otherwise.
                if (field == null && !inFile && _fieldEdit2 is { } e) _fieldEdit2 = e with { RunTime = true };
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get(field != null ? "GUI_Frame_InstanceInspector_FieldEdit" : "GUI_Frame_InstanceInspector_FieldDocument"));
            ImGui.SameLine();
            string name = field is { Name.Length: > 0 } ? field.Name : $"+0x{offset:X}";
            if (field == null) ImGui.TextDisabled(name);
            else ImGui.TextUnformatted(name);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"+0x{offset:X}  {field?.TypeText ?? $"{size} bytes"}" + (field?.Description is { Length: > 0 } d ? "\n" + d : ""));
            ImGui.TableNextColumn();
            if (changing) ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(new Vector4(1f, 0.85f, 0.3f, 0.18f)));
            if (field != null && Linked(field))
            {
                ImGui.PushID("game");
                LiveLinked(game, region, link, bytes, field, null, file: false);
                ImGui.PopID();
            }
            else
            {
                string shown = field != null ? Display(game, bytes, field) : value;
                if (changing) ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f), shown);
                else ImGui.TextUnformatted(shown);
                Bits(game, bytes, offset, size, field);
            }
            ImGui.TableNextColumn();
            if (inFile && field != null && Linked(field))
            {
                ImGui.PushID("file");
                LiveLinked(game, region, null, moby.Settings, field, moby.References, file: true);
                ImGui.PopID();
            }
            else if (inFile)
            {
                ImGui.TextDisabled(field != null ? Display(game, moby.Settings, field) : file);
                Bits(game, moby.Settings, offset, size, field);
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
        // The field editor is drawn by the file's settings; a Moby without them (spawned by the game) draws it here.
        if (moby.Settings.Length < 4 && game is { } id) RenderFieldEditors(id, live.Class, ClassFields.Chain(id, live.Class));
    }

    private static bool _liveUndocumented, _liveChangingOnly, _liveDiffersOnly;
    private static byte[]? _liveBytes;
    private static uint _liveBytesObject;
    private static double _liveBytesAt = double.NegativeInfinity;

    /// <summary>The update object's bytes, read again once the fields refresh interval has passed.</summary>
    private static byte[]? LiveFields(Engine.Live.LiveSession session, uint address, int length)
    {
        double now = ImGui.GetTime();
        if (_liveBytes == null || _liveBytesObject != address || _liveBytes.Length != length
            || (now - _liveBytesAt) * 1000.0 >= Program.Settings.LiveFieldsIntervalMs)
        {
            _liveBytes = session.Read(address, length);
            _liveBytesObject = address;
            _liveBytesAt = now;
        }
        return _liveBytes;
    }

    /// <summary>A reference word: the instance it names as a link. In the game, a word that is a live Moby's handle
    /// links to the level Moby drawn from it.</summary>
    private static void LiveReference(EntityRegion? region, LiveLink? link, uint word, bool file)
    {
        if (word == 0)
        {
            ImGui.TextDisabled(LM.Get("GUI_Frame_InstanceInspector_ReferenceNone"));
            return;
        }
        if (region?.References?.Decode(word) is { } named)
        {
            ReferenceLink(region, named.Kind, named.Name, named.Index);
            return;
        }
        if (link?.MobyOf(word) is { } target)
        {
            string label = $"Moby {target.Name}";
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.45f, 0.75f, 1f, 1f));
            bool clicked = ImGui.Selectable($"{label}##live_{word:X8}", false, ImGuiSelectableFlags.None, ImGui.CalcTextSize(label));
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{LM.Get("GUI_Frame_InstanceInspector_ReferenceSelect")}\n0x{word:X8}");
            if (clicked) SelectionManager.Singleton.Select(target);
            return;
        }
        if (file) ImGui.TextDisabled($"0x{word:X8}");
        else ImGui.TextUnformatted($"0x{word:X8}");
    }

    /// <summary>A field shown by what it names rather than as a number.</summary>
    private static bool Linked(ClassField f) => f.Length == 4 && f.Kind is ClassFieldKind.Reference or ClassFieldKind.TextId
        or ClassFieldKind.Sound or ClassFieldKind.MobyClass or ClassFieldKind.Effect or ClassFieldKind.ReferenceList;

    /// <summary>A reference, text, sound, Moby class or effect field, read-only: its number, then what it names.</summary>
    private static void LiveLinked(Engine.Games.GameId? game, EntityRegion? region, LiveLink? link, byte[] b, ClassField f,
        IReadOnlyList<ClueReference>? references, bool file)
    {
        if (f.Offset + 4 > b.Length) return;
        uint word = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(f.Offset));
        void Number(string text)
        {
            if (file) ImGui.TextDisabled(text);
            else ImGui.TextUnformatted(text);
        }
        switch (f.Kind)
        {
            case ClassFieldKind.Reference:
                LiveReference(region, link, word, file);
                break;
            case ClassFieldKind.ReferenceList:
            {
                // The file's list, kept outside the struct; in the game the word is a pointer to it.
                var entries = references?.Where(r => r.InList && r.Offset == f.Offset).OrderBy(r => r.Item).ToList();
                if (entries == null) { Number($"0x{word:X8}"); break; }
                ImGui.BeginGroup();
                if (entries.Count == 0) ImGui.TextDisabled(LM.Get("GUI_Frame_InstanceInspector_ReferenceNone"));
                for (int i = 0; i < entries.Count; i++)
                {
                    ImGui.PushID(i);
                    ReferenceLink(region, entries[i].Kind, entries[i].Name, entries[i].Index);
                    ImGui.PopID();
                }
                ImGui.EndGroup();
                break;
            }
            case ClassFieldKind.TextId:
            {
                int id = (int)word;
                Number(id.ToString());
                string? folder = string.IsNullOrEmpty(Program.ProvidedPath) ? null : Engine.Config.GameConfigs.GameFolderFor(Program.ProvidedPath);
                if (id == 0 || folder == null || Engine.Text.GameText.Reference(folder) is not { } text) break;
                ImGui.SameLine();
                RenderTextFieldLink(id, id > 0 && id < text.Entries.Count ? text.Entries[id].Text : null, Engine.Text.GameText.TagName(game, id));
                break;
            }
            case ClassFieldKind.Sound:
                Number(((int)word).ToString());
                SoundEditor((int)word, true, _ => { });
                break;
            case ClassFieldKind.MobyClass:
                Number(word.ToString());
                MobyClassEditor(word, true, _ => { });
                break;
            case ClassFieldKind.Effect:
                Number(word.ToString());
                EffectEditor(word, true, _ => { });
                break;
        }
    }

    /// <summary>A documented field as shown: an enum by its entry's name, the raw value beside it.</summary>
    private static string Display(Engine.Games.GameId? game, byte[] b, ClassField f)
    {
        if (f.Kind != ClassFieldKind.Enum || f.Offset + f.Length > b.Length) return Format(b, f);
        long value = Value(b, f.Offset, f.Length);
        string raw = Hex(value, f.Length);
        var list = ClassFields.Enum(game, f.TypeName);
        if (list == null) return raw;
        if (list.Flags)
        {
            if (value == 0) return $"- ({raw})";
            var names = list.Entries.Where(e => e.Value != 0 && (value & e.Value) == e.Value).Select(e => e.Name).ToList();
            return names.Count == 0 ? raw : $"{string.Join(" | ", names)} ({raw})";
        }
        return list.Entries.FirstOrDefault(e => e.Value == value) is { Name: { } name } ? $"{name} ({raw})" : $"? ({raw})";
    }

    /// <summary>With Alt held over a flags enum or an undocumented integer, its set bits, named where the enum names them.</summary>
    private static void Bits(Engine.Games.GameId? game, byte[] b, int offset, int size, ClassField? f)
    {
        if (!ImGui.IsItemHovered() || offset + size > b.Length) return;
        var list = f is { Kind: ClassFieldKind.Enum } ? ClassFields.Enum(game, f.TypeName) : null;
        if (f != null && list is not { Flags: true }) return;
        if (f == null && size == 4 && GuessType(BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(offset))) == SettingType.Float) return;
        if (!ImGui.GetIO().KeyAlt)
        {
            ImGui.SetTooltip(LM.Get("GUI_Live_BitsHint"));
            return;
        }
        long value = Value(b, offset, size);
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(Binary(value, size * 8));
        // A flags enum's named bits under it, the set ones lit.
        if (list != null)
        {
            ImGui.Separator();
            for (int bit = 0; bit < size * 8; bit++)
            {
                if (list.Entries.FirstOrDefault(e => e.Value == 1L << bit).Name is not { } name) continue;
                string line = $"bit {bit,2}  {name}";
                if ((value >> bit & 1) != 0) ImGui.TextUnformatted(line);
                else ImGui.TextDisabled(line);
            }
        }
        ImGui.EndTooltip();
    }

    /// <summary>0b0000_0000_0000_0000, most significant bit first, a line per 16 bits.</summary>
    private static string Binary(long value, int bits)
    {
        var text = new System.Text.StringBuilder("0b");
        for (int bit = bits - 1; bit >= 0; bit--)
        {
            text.Append((value >> bit & 1) != 0 ? '1' : '0');
            if (bit == 0) break;
            if (bit % 16 == 0) text.Append("_\n  ");
            else if (bit % 4 == 0) text.Append('_');
        }
        return text.ToString();
    }

    private static long Value(byte[] b, int offset, int size) => size switch
    {
        1 => b[offset],
        2 => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(offset)),
        _ => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(offset)),
    };

    private static string Hex(long value, int size) => size switch
    {
        1 => $"0x{value:X2}",
        2 => $"0x{value:X4}",
        _ => $"0x{value:X8}",
    };
    private static uint _liveObject;
    private static readonly Dictionary<int, (string? Value, double Changed)> _liveSeen = [];

    /// <summary>An undocumented word as a number: a float when it reads as one, else hex.</summary>
    private static string Raw(byte[] b, int offset, int size)
    {
        if (offset + size > b.Length) return "";
        if (size == 1) return $"0x{b[offset]:X2}";
        if (size == 2) return $"0x{BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(offset)):X4}";
        uint word = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(offset));
        return GuessType(word) == SettingType.Float
            ? $"{BitConverter.UInt32BitsToSingle(word):0.###}  (0x{word:X8})"
            : $"0x{word:X8}";
    }

    private static string Format(byte[] b, ClassField f)
    {
        var s = b.AsSpan(f.Offset);
        return f.Kind switch
        {
            ClassFieldKind.F32 => BinaryPrimitives.ReadSingleBigEndian(s).ToString("0.###"),
            ClassFieldKind.S32 => BinaryPrimitives.ReadInt32BigEndian(s).ToString(),
            ClassFieldKind.U8 => s[0].ToString(),
            ClassFieldKind.U16 => BinaryPrimitives.ReadUInt16BigEndian(s).ToString(),
            ClassFieldKind.Bool => (f.Length == 1 ? s[0] != 0 : BinaryPrimitives.ReadUInt32BigEndian(s) != 0) ? "true" : "false",
            _ => f.Length switch
            {
                1 => $"0x{s[0]:X2}",
                2 => $"0x{BinaryPrimitives.ReadUInt16BigEndian(s):X4}",
                _ => $"0x{BinaryPrimitives.ReadUInt32BigEndian(s):X8}",
            },
        };
    }
}

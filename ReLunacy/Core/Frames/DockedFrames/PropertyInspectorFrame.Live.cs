using System.Buffers.Binary;
using System.Numerics;
using ReLunacy.Core.Live;
using ReLunacy.Engine.Assets.LevelElements;
using ReLunacy.Engine.Scene;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

public partial class PropertyInspectorFrame
{
    /// <summary>The running game's copy of a Moby while the live link follows it: where it is, its bangles, and its
    /// class fields beside the level file's. Read-only.</summary>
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

        var p = live.Position;
        ImGui.TextUnformatted(LM.Get("GUI_Live_Position", $"{p.X:0.###}, {p.Y:0.###}, {p.Z:0.###}"));
        ImGui.TextUnformatted(LM.Get("GUI_Live_Bangles", $"{live.Bangles:X16}", $"{moby.Bangles:X16}"));
        if (live.Hidden) ImGui.TextDisabled(LM.Get("GUI_Live_Hidden"));
        ImGui.TextDisabled($"0x{live.Handle:X8}  Moby 0x{live.Address:X8}  object 0x{live.Object:X8}");

        if (live.Object == 0 || moby.Settings.Length < 4) return;
        var game = LunaWindow.Instance.Level?.GameDefinition?.Id;
        var registry = Engine.Loading.Readers.ClassRegistry.Find(game);
        var fields = ClassFields.Of(game, live.Class);
        int length = moby.Settings.Length;
        if (registry != null && registry.Sizes.TryGetValue(live.Class, out int classSize)) length = Math.Max(length, classSize);
        foreach (var f in fields) length = Math.Max(length, f.Offset + f.Length);
        if (session.Read(live.Object, length) is not { } bytes) return;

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
            if (changing) ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f), value);
            else ImGui.TextUnformatted(value);
            ImGui.TableNextColumn();
            ImGui.TextDisabled(file);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private static bool _liveUndocumented, _liveChangingOnly, _liveDiffersOnly;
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

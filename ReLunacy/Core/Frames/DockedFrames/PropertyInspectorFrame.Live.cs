using System.Buffers.Binary;
using System.Numerics;
using ReLunacy.Core.Live;
using ReLunacy.Engine.Assets.LevelElements;
using ReLunacy.Engine.Scene;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

public partial class PropertyInspectorFrame
{
    private static bool _liveChangedOnly = true;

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
        if (registry != null && registry.Sizes.TryGetValue(live.Class, out int size)) length = Math.Max(length, size);
        foreach (var f in fields) length = Math.Max(length, f.Offset + f.Length);
        if (session.Read(live.Object, length) is not { } bytes) return;

        ImGui.Checkbox(LM.Get("GUI_Live_ChangedOnly"), ref _liveChangedOnly);
        if (!ImGui.BeginTable("##live", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn(LM.Get("GUI_Live_Field"));
        ImGui.TableSetupColumn(LM.Get("GUI_Live_Game"));
        ImGui.TableSetupColumn(LM.Get("GUI_Live_File"));
        ImGui.TableHeadersRow();
        foreach (var f in fields.Where(f => f.Kind != ClassFieldKind.Component).OrderBy(f => f.Offset))
        {
            if (f.Offset + f.Length > bytes.Length) continue;
            string game_ = Format(bytes, f);
            string file = f.Offset + f.Length <= moby.Settings.Length && !f.RunTime ? Format(moby.Settings, f) : "";
            if (_liveChangedOnly && game_ == file) continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(f.Name.Length > 0 ? f.Name : $"+0x{f.Offset:X}");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"+0x{f.Offset:X}  {f.TypeText}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(game_);
            ImGui.TableNextColumn();
            ImGui.TextDisabled(file);
        }
        ImGui.EndTable();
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

using System.Buffers.Binary;
using System.Numerics;
using ReLunacy.Core.Live;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>View > Inventory: A Crack in Time's hero inventory read from the running game while hooked. Read-only.
/// Layout from static analysis of the EBOOT: Hero_Inventory 0xE249F0 (HeroCharacter +0x1908 points at it).</summary>
public sealed class InventoryFrame : DockedFrame, IGameFeatureFrame
{
    protected override ImGuiCond DockingConditions { get; set; } = ImGuiCond.Appearing;
    protected override Vector2 DefaultPosition { get; set; } = ImGui.GetWorkCenter(ImGui.GetMainViewport());
    protected override ImGuiWindowFlags WindowFlags { get; set; } = ImGuiWindowFlags.None;

    private const uint InventoryAddress = 0xE249F0;
    private const int InventorySize = 0x5E8;
    private const int WeaponCount = 23, WeaponSize = 0x18;
    private const int ObjectCounts = 0x430, ObjectCountsEnd = 0x574;
    private const uint ZoniAddress = 0xE36704;
    private const uint InfiniteAmmoAddress = 0xEE4500;

    private byte[]? _inventory;
    private uint _zoni;
    private bool _infiniteAmmo;
    private long _readAt;
    private bool _ownedOnly = true;

    public bool FitsLoadedGame => GameFeatures.Inventory;

    public InventoryFrame()
    {
        FrameName = LM.Get("GUI_Frame_Inventory");
    }

    protected override void Render(double deltaTime)
    {
        var session = LiveLink.Singleton.Session;
        if (session == null)
        {
            _inventory = null;
            ImGui.TextDisabled(LM.Get("GUI_Inventory_NotHooked"));
            return;
        }

        // Ten reads a second is plenty for counters.
        long now = Environment.TickCount64;
        if (now - _readAt >= 100)
        {
            _readAt = now;
            _inventory = session.Read(InventoryAddress, InventorySize) ?? _inventory;
            if (session.Read(ZoniAddress, 4) is { } zoni) _zoni = BinaryPrimitives.ReadUInt32BigEndian(zoni);
            if (session.Read(InfiniteAmmoAddress, 1) is { } infinite) _infiniteAmmo = infinite[0] != 0;
        }
        if (_inventory is not { } inv)
        {
            ImGui.TextDisabled(LM.Get("GUI_Inventory_Unreadable"));
            return;
        }

        DrawSummary(inv);
        ImGui.Separator();
        DrawWeapons(inv);
        DrawObjectCounts(inv);
    }

    private static uint U32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
    private static float F32(byte[] data, int offset) => BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(offset));

    private void DrawSummary(byte[] inv)
    {
        if (!ImGui.BeginTable("inventory_summary", 2, ImGuiTableFlags.SizingFixedFit)) return;
        Row(LM.Get("GUI_Inventory_Bolts"), U32(inv, 0x578).ToString("N0"));
        Row(LM.Get("GUI_Inventory_XP"), U32(inv, 0x574).ToString("N0"));
        Row(LM.Get("GUI_Inventory_BoltMultiplier"), $"x{F32(inv, 0x584):0.##}");
        Row(LM.Get("GUI_Inventory_Equipped"), U32(inv, 0x588).ToString());
        Row(LM.Get("GUI_Inventory_Armor"), U32(inv, 0x5BC).ToString());
        Row(LM.Get("GUI_Inventory_Radio"), U32(inv, 0x5E4).ToString());
        Row(LM.Get("GUI_Inventory_Zoni"), _zoni.ToString());
        Row(LM.Get("GUI_Inventory_InfiniteAmmo"), _infiniteAmmo ? LM.Get("GUI_Inventory_On") : LM.Get("GUI_Inventory_Off"));
        ImGui.EndTable();
    }

    private static void Row(string label, string value)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextDisabled(label);
        ImGui.TableNextColumn();
        ImGui.Text(value);
    }

    private void DrawWeapons(byte[] inv)
    {
        if (!ImGui.CollapsingHeader(LM.Get("GUI_Inventory_Weapons"), ImGuiTreeNodeFlags.DefaultOpen)) return;
        ImGui.Checkbox(LM.Get("GUI_Inventory_OwnedOnly"), ref _ownedOnly);
        if (!ImGui.BeginTable("inventory_weapons", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit)) return;
        ImGui.TableSetupColumn(LM.Get("GUI_Inventory_Slot"));
        ImGui.TableSetupColumn(LM.Get("GUI_Inventory_Id"));
        ImGui.TableSetupColumn(LM.Get("GUI_Inventory_Owned"));
        ImGui.TableSetupColumn(LM.Get("GUI_Inventory_Level"));
        ImGui.TableSetupColumn(LM.Get("GUI_Inventory_Ammo"));
        ImGui.TableHeadersRow();
        uint equipped = U32(inv, 0x588);
        for (int i = 0; i < WeaponCount; i++)
        {
            int at = i * WeaponSize;
            bool owned = inv[at + 0x15] != 0;
            if (_ownedOnly && !owned) continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (i == equipped) ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f), $"{i}");
            else ImGui.Text($"{i}");
            ImGui.TableNextColumn();
            ImGui.Text($"{U32(inv, at)}");
            ImGui.TableNextColumn();
            ImGui.Text(owned ? LM.Get("GUI_Inventory_Yes") : "");
            ImGui.TableNextColumn();
            ImGui.Text($"{inv[at + 0x16]}");
            ImGui.TableNextColumn();
            ImGui.Text($"{F32(inv, at + 8):0.##}");
        }
        ImGui.EndTable();
    }

    private static void DrawObjectCounts(byte[] inv)
    {
        if (!ImGui.CollapsingHeader(LM.Get("GUI_Inventory_Objects"))) return;
        if (!ImGui.BeginTable("inventory_objects", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit)) return;
        ImGui.TableSetupColumn(LM.Get("GUI_Inventory_Index"));
        ImGui.TableSetupColumn(LM.Get("GUI_Inventory_Count"));
        ImGui.TableHeadersRow();
        for (int at = ObjectCounts, i = 0; at < ObjectCountsEnd; at += 4, i++)
        {
            uint count = U32(inv, at);
            if (count == 0) continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Text($"{i}");
            ImGui.TableNextColumn();
            ImGui.Text($"{count}");
        }
        ImGui.EndTable();
    }
}

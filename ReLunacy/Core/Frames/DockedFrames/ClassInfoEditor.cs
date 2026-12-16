using System.Numerics;
using ReLunacy.Engine.Assets.LevelElements;
using ReLunacy.Engine.Scene;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>Edit class info: a class's name in the game's class fields table, which the hierarchy, the inspector and
/// the Clue labels show. Opened from the hierarchy and the inspector; each draws it where it was opened.</summary>
internal static class ClassInfoEditor
{
    private static uint? _class;
    private static string _owner = "";
    private static string _name = "";
    private static bool _open;

    /// <summary>Bumped when a class is renamed.</summary>
    public static int Version { get; private set; }

    private static Engine.Games.GameId? Game => LunaWindow.Instance.Level?.GameDefinition?.Id;

    /// <summary>Opens the editor for <paramref name="cls"/>; the window <paramref name="owner"/> draws it.</summary>
    public static void Open(uint cls, string owner)
    {
        if (Game is not { } game) return;
        _class = cls;
        _owner = owner;
        _name = ClassFields.ClassName(game, cls) ?? "";
        _open = true;
    }

    /// <summary>A menu item opening the editor.</summary>
    public static void MenuItem(uint cls, string owner)
    {
        if (ImGui.MenuItem(LM.Get("GUI_Frame_EntityExplorer_EditClassInfo"))) Open(cls, owner);
    }

    public static void Draw(string owner)
    {
        if (_class is not { } cls || _owner != owner || Game is not { } game) return;
        if (_open) { ImGui.OpenPopup("##class_info"); _open = false; }
        bool open = true;
        ImGui.SetNextWindowSize(new Vector2(320f, 0f), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal($"{LM.Get("GUI_Frame_EntityExplorer_ClassInfo")}###class_info", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (!open) _class = null;
            return;
        }
        var registry = Engine.Loading.Readers.ClassRegistry.Find(game);
        int? parent = registry != null && registry.Parents.TryGetValue(cls, out int p) && p >= 0 ? p : null;
        ImGui.TextDisabled(LM.Get("GUI_Frame_EntityExplorer_ClassInfoNumber", $"0x{cls:X}"));
        if (parent is { } up)
            ImGui.TextDisabled(LM.Get("GUI_Frame_EntityExplorer_ClassInfoParent",
                ClassFields.ClassName(game, (uint)up) is { } upName ? $"{upName} (0x{up:X})" : $"0x{up:X}"));
        if (registry != null && registry.Sizes.TryGetValue(cls, out int size))
            ImGui.TextDisabled(LM.Get("GUI_Frame_EntityExplorer_ClassInfoSize", $"0x{size:X}"));
        ImGui.Spacing();
        // A name from the game itself is not the user's to replace.
        bool gameName = ClassFields.HasGameName(game, cls);
        if (ImGui.IsWindowAppearing() && !gameName) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1f);
        bool enter = ImGui.InputTextWithHint("##class_name", LM.Get("GUI_Frame_InstanceInspector_ClassName"), ref _name, 64,
            ImGuiInputTextFlags.EnterReturnsTrue | (gameName ? ImGuiInputTextFlags.ReadOnly : ImGuiInputTextFlags.None));
        if (gameName && ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_Frame_InstanceInspector_ClassNameFromGame"));
        ImGui.BeginDisabled(gameName);
        if (ImGui.Button(LM.Get("GUI_Frame_InstanceInspector_FieldSave")) || (enter && !gameName))
        {
            Rename(game, cls, _name.Trim(), parent);
            _class = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(LM.Get("GUI_Frame_InstanceInspector_FieldCancel")) || ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            _class = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    /// <summary>Writes the name to the class fields table and relabels the class's Clues (Controllers read it live).</summary>
    private static void Rename(Engine.Games.GameId game, uint cls, string name, int? parent)
    {
        ClassFields.SetClassName(game, cls, name, parent);
        foreach (var region in EntityManager.Singleton.Regions)
        {
            var clues = region.Volumes.Entities.OfType<EntityVolume>().Select(v => v.BaseVolume.Clue).Where(c => c?.Class == cls).ToList();
            string label = ClueClasses.Name(cls, clues.Select(c => c!.Name), game);
            foreach (var clue in clues) clue!.ClassName = label;
        }
        Version++;
    }
}

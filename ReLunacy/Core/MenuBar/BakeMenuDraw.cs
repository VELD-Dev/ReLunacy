using ReLunacy.Core;
using ReLunacy.Core.Frames.Modals;
using ReLunacy.Utility.Localization;

namespace ReLunacy.MenuBar;

/// <summary>
/// The Bake menu: work the editor precomputes for the level and keeps in the project: planet occlusion (new and moved Ties
/// and UFrags) and lightmaps (new and moved lit Ties, with the bake lights); prelight bakes are to join it.
/// </summary>
internal static class BakeMenuDraw
{
    internal static void Menu()
    {
        if (!ImGui.BeginMenu(LM.Get("GUI_Menu_Bake"))) return;
        bool occlusion = OcclusionSurveys.Current is { Regions.Count: > 0 };
        if (LunaWindow.Instance.Level is { IsOldEngine: false }
            && ImGui.MenuItem(LM.Get("GUI_Bake_Occlusion"), "", false, occlusion)) BakeOcclusionModal.Open();
        if (ImGui.MenuItem(LM.Get("GUI_Bake_Lightmaps"), "", false, BakeLightmapsModal.Available)) BakeLightmapsModal.Open();
        ImGui.EndMenu();
    }
}

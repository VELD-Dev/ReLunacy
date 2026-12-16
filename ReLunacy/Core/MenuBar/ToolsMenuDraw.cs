using Hexa.NET.ImGuizmo;
using ReLunacy.Core;
using ReLunacy.Core.Frames.DockedFrames;
using ReLunacy.Utility;
using ReLunacy.Utility.Localization;

namespace ReLunacy.MenuBar;

internal static class ToolsMenuDraw
{
    private static View3D? GetView3D()
    {
        return !LunaWindow.Instance.IsAnyFrameOpened<View3D>() ? null : LunaWindow.Instance.GetFirstFrame<View3D>();
    }

    internal static void TranslationTool()
    {
        var view = GetView3D();
        bool isActive = view?.GizmoController.CurrentOperation == ImGuizmoOperation.Translate;
        if (!ImGui.MenuItem(LM.Get("GUI_TransformTools_Translation"), "W", isActive, true)) return;

        if (view != null) view.GizmoController.CurrentOperation = ImGuizmoOperation.Translate;
    }

    internal static void RotationTool()
    {
        var view = GetView3D();
        bool isActive = view?.GizmoController.CurrentOperation == ImGuizmoOperation.Rotate;
        if (!ImGui.MenuItem(LM.Get("GUI_TransformTools_Rotation"), "E", isActive, true)) return;

        if (view != null) view.GizmoController.CurrentOperation = ImGuizmoOperation.Rotate;
    }

    internal static void ScaleTool()
    {
        var view = GetView3D();
        bool isActive = view?.GizmoController.CurrentOperation == ImGuizmoOperation.Scale;
        if (!ImGui.MenuItem(LM.Get("GUI_TransformTools_Scale"), "R", isActive, true)) return;

        if (view != null) view.GizmoController.CurrentOperation = ImGuizmoOperation.Scale;
    }

    internal static void LocalSpace()
    {
        var view = GetView3D();
        bool isActive = Program.Settings.GizmoLocal;
        if (!ImGui.MenuItem(LM.Get("GUI_TransformTools_LocalSpace"), "X", isActive, view != null)) return;

        view?.GizmoController.ToggleLocal();
    }

    internal static void LiveLink()
    {
        var link = Core.Live.LiveLink.Singleton;
        bool supported = LunaWindow.Instance.Level != null && Core.Live.LiveLink.IsSupported(Core.Project.ProjectSession.Game);
        if (ImGui.MenuItem(LM.Get("GUI_Live_Follow"), "", link.Attached, supported || link.Attached))
        {
            if (link.Attached) link.Detach();
            else link.Attach();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get("GUI_Live_FollowHint"));
        if (link.Attached)
            ImGui.TextDisabled(LM.Get("GUI_Live_Status", link.Following, link.LiveMobys)
                + (Core.Live.LiveSpawns.Count > 0 ? "  " + LM.Get("GUI_Live_Spawned", Core.Live.LiveSpawns.Count) : "")
                + (link.Mismatched > 0 ? "  " + LM.Get("GUI_Live_Mismatched", link.Mismatched) : ""));
        else if (link.Error != null)
            ImGui.TextColored(new System.Numerics.Vector4(1f, 0.55f, 0.4f, 1f), link.Error);
    }

    internal static void MoonSpace()
    {
        var view = GetView3D();
        bool active = view?.GizmoController.InMoonSpace == true;
        if (!ImGui.MenuItem(LM.Get("GUI_TransformTools_MoonSpace"), "X", active, view != null && Core.Moon.MoonMode.Active)) return;

        view!.GizmoController.SetMoonSpace(!active);
    }

    internal static void DeselectObject()
    {
        if (!ImGui.MenuItem(LM.Get("GUI_MenuItem_DeselectObjects"), "ESC", false, true)) return;

        var view = GetView3D();
        if (view != null) view.SelectedEntity = null;

        LunaLog.LogInfo("Deselecting all objects");
    }
}

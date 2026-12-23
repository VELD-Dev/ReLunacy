using ReLunacy.Core;
using ReLunacy.Core.Frames;
using ReLunacy.Core.Frames.DockedFrames;
using ReLunacy.Core.Frames.Modals;
using ReLunacy.Core.Project;
using ReLunacy.Utility.Localization;

namespace ReLunacy.MenuBar;

internal static class FileMenuDraw
{
    internal static void OpenLevelMenuItem()
    {
        if (!ImGui.MenuItem(LM.Get("GUI_Frame_OpenLevel"), "CTRL+O"))
            return;

        LunaWindow.Instance.AddFrame(new FileSelectionDialog());
    }

    /// <summary>New, Open, Recent Projects, the project's levels and Close Project.</summary>
    internal static void ProjectMenuItems()
    {
        if (ImGui.MenuItem(LM.Get("GUI_Project_New")))
            LunaWindow.Instance.AddFrame(new NewProjectModal(saveAfter: false));
        if (ImGui.MenuItem(LM.Get("GUI_Project_Open")))
            LunaWindow.Instance.AddFrame(new OpenProjectModal());

        var recent = LunaWindow.Instance.EditorSettings.RecentProjects;
        if (ImGui.BeginMenu(LM.Get("GUI_Project_Recent"), recent.Count > 0))
        {
            foreach (string path in recent.ToList())
            {
                bool clicked = ImGui.MenuItem(Path.GetFileNameWithoutExtension(path) + "##" + path);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(path);
                if (clicked && ProjectSession.OpenFile(path) == null && Program.ProvidedPath == string.Empty)
                    LunaWindow.Instance.AddFrame(new ProjectLevelsModal());
            }
            ImGui.EndMenu();
        }

        bool open = ProjectSession.Current != null;
        if (ImGui.MenuItem(LM.Get("GUI_Project_Levels"), "", false, open))
            LunaWindow.Instance.AddFrame(new ProjectLevelsModal());
        if (ImGui.MenuItem(LM.Get("GUI_Project_Settings"), "", false, open))
        {
            if (LunaWindow.Instance.GetFirstFrame<ProjectSettingsFrame>() is { } settings) settings.Focus();
            else LunaWindow.Instance.AddFrame(new ProjectSettingsFrame());
        }
        if (ImGui.MenuItem(LM.Get("GUI_Project_Close"), "", false, open))
            ProjectSession.Close();
    }

    internal static void SaveLevelMenuItem()
    {
        if (!ImGui.MenuItem(LM.Get("GUI_Project_Save"), "CTRL+S", false, (Program.ProvidedPath != string.Empty || ProjectSession.HasPendingFiles)))
            return;
        SaveProject();
    }

    internal static void InstallMenuItem()
    {
        if (!ImGui.MenuItem(LM.Get("GUI_Project_Install"), "", false, ProjectSession.Current != null))
            return;
        if (!LunaWindow.Instance.IsAnyFrameOpened<InstallProjectModal>())
            LunaWindow.Instance.AddFrame(new InstallProjectModal());
    }

    internal static void SaveLevelShortcut()
    {
        var io = ImGui.GetIO();
        if (!io.KeyCtrl || io.KeyAlt || !ImGui.IsKeyPressed(ImGuiKey.S, false)) return;

        var window = LunaWindow.Instance;
        if (window.GetFirstFrame<LuaEnvironmentFrame>() is { Focused: true } lua) lua.Save();
        else if (window.GetFirstFrame<TextTablesFrame>() is { Focused: true } text) text.Save();
        else if (window.GetFirstFrame<ScriptGraphFrame>() is { Focused: true } scripts) scripts.Save();
        else if (window.GetFirstFrame<UiEditorFrame>() is { Focused: true } ui) ui.Save();
        else if (!io.WantTextInput && !window.IsAnyFrameOpened<SaveLevelModal>()
                 && (Program.ProvidedPath.Length > 0 || ProjectSession.HasPendingFiles)) SaveProject();
    }

    internal static void SaveProject(Action? afterSave = null)
    {
        if (!ProjectSession.SavePendingFiles()) return;
        if (Program.ProvidedPath.Length == 0
            || (!ProjectSession.HasUnsavedEdits && afterSave != null))
        {
            afterSave?.Invoke();
            return;
        }
        if (afterSave == null) OpenSaveLevel();
        else LunaWindow.Instance.AddFrame(new SaveLevelModal(afterSave));
    }

    /// <summary>The Save dialog; without a project, New Project first, which then opens it.</summary>
    private static void OpenSaveLevel()
    {
        if (ProjectSession.Current == null)
        {
            if (!LunaWindow.Instance.IsAnyFrameOpened<NewProjectModal>())
                LunaWindow.Instance.AddFrame(new NewProjectModal(saveAfter: true));
            return;
        }
        if (!LunaWindow.Instance.IsAnyFrameOpened<SaveLevelModal>())
            LunaWindow.Instance.AddFrame(new SaveLevelModal());
    }

    internal static void OpenSaveLevelAfterProject() => OpenSaveLevel();

    internal static void UninstallModsMenuItem()
    {
        if (ImGui.MenuItem(LM.Get("GUI_Project_Uninstall")) && !LunaWindow.Instance.IsAnyFrameOpened<UninstallModsModal>())
            LunaWindow.Instance.AddFrame(new UninstallModsModal());
    }

    internal static void ExportLevelMenuItem()
    {
        if (!ImGui.MenuItem(LM.Get("GUI_MenuItem_ExportLevel"), "", false, Program.ProvidedPath != string.Empty))
            return;

        LunaWindow.Instance.AddFrame(new LevelExportModal());
    }

    internal static void ImportMenu()
    {
        if (!ImGui.BeginMenu(LM.Get("GUI_MenuItem_Import"), LunaWindow.Instance.Level != null)) return;
        bool available = ImportModelModal.Available;
        if (ImGui.MenuItem(LM.Get("GUI_MenuItem_ImportModel"), "", false, available)) ImportModelModal.Choose();
        if (!available && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get("GUI_ImportModel_ACiTOnly"));
        bool materials = MaterialAuthoringModal.Available;
        if (ImGui.MenuItem(LM.Get("GUI_MenuItem_ImportTexture"), "", false, materials)) MaterialAuthoringModal.Open(shader: false);
        if (!materials && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get("GUI_MaterialAuthoring_ACiTOnly"));
        if (ImGui.MenuItem(LM.Get("GUI_MenuItem_CreateShader"), "", false, materials)) MaterialAuthoringModal.Open(shader: true);
        if (!materials && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(LM.Get("GUI_MaterialAuthoring_ACiTOnly"));
        ImGui.EndMenu();
    }

    internal static void OpenGameBrowserMenuItem()
    {
        bool frameAlreadyOpen = LunaWindow.Instance.IsAnyFrameOpened<GameBrowserFrame>();
        if (!ImGui.MenuItem(LM.Get("GUI_Frame_GameBrowser"), "", frameAlreadyOpen, true))
            return;

        if (frameAlreadyOpen)
            LunaWindow.Instance.TryCloseFirstFrame<GameBrowserFrame>();
        else
            LunaWindow.Instance.AddFrame(new GameBrowserFrame());
    }

    internal static void CloseLevelMenuItem()
    {
        if (!ImGui.MenuItem(LM.Get("GUI_MenuItem_CloseLevel"), "CTRL+P", false, Program.ProvidedPath != string.Empty))
            return;

        ProjectSession.Guard(() => LunaWindow.Instance.TryWipeLevel());
    }
}

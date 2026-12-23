using System.Numerics;
using ReLunacy.Core.Project;
using ReLunacy.Engine.Projects;
using ReLunacy.Engine.Ui;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

/// <summary>
/// File > Project Settings: the open project's own settings, one tab per subject (<see cref="_pages"/>). A field is
/// saved into the project once it is left.
/// </summary>
internal sealed class ProjectSettingsFrame : Frame
{
    private const float FieldWidth = 380;

    protected override ImGuiWindowFlags WindowFlags { get; set; } = ImGuiWindowFlags.NoDocking;

    /// <summary>The tabs, in order: a title's locale key and what draws it. A new subject is a line here.</summary>
    private readonly (string Title, Action Draw)[] _pages;

    private LunaProject? _project;
    private string _name = "", _version = "", _author = "", _description = "";
    /// <summary>What the project's mod says now, shown in the fields left empty.</summary>
    private UiModInfo? _mod;
    private bool _changed;
    private string? _error;

    public ProjectSettingsFrame()
    {
        FrameName = LM.Get("GUI_Project_SettingsTitle");
        _pages = [("GUI_Project_General", DrawGeneral)];
    }

    protected override void Render(double deltaTime)
    {
        if (ImGui.BeginTabBar("##project_settings"))
        {
            foreach (var (title, draw) in _pages)
                if (ImGui.BeginTabItem(LM.Get(title)))
                {
                    ImGui.Spacing();
                    draw();
                    ImGui.EndTabItem();
                }
            ImGui.EndTabBar();
        }
        if (_error != null) ImGui.TextColored(new Vector4(1f, 0.45f, 0.4f, 1f), _error);
    }

    private void DrawGeneral()
    {
        Field("GUI_Project_Name", ref _name, ProjectInfo.NameMax, null, "GUI_Project_NameTip");
        if (_name.Trim().Length == 0) Problem("GUI_Project_NoName");
        Field("GUI_Project_Version", ref _version, ProjectInfo.VersionMax, _mod?.Version, "GUI_Project_InfoTip");
        if (_version.Trim() is { Length: > 0 } version && !ProjectInfo.IsVersion(version)) Problem("GUI_Project_BadVersion");
        Field("GUI_Project_Author", ref _author, ProjectInfo.NameMax, _mod?.Author, "GUI_Project_InfoTip");

        var at = ImGui.GetCursorScreenPos();
        _changed |= ImGui.InputTextMultiline(LM.Get("GUI_Project_Description"), ref _description, ProjectInfo.DescriptionMax,
            new Vector2(FieldWidth, ImGui.GetTextLineHeight() * 5), ImGuiInputTextFlags.WordWrap);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_Project_InfoTip"));
        // A field of several lines has no hint of its own.
        if (_description.Length == 0 && !ImGui.IsItemActive() && _mod?.Description is { Length: > 0 } hint)
        {
            var padding = ImGui.GetStyle().FramePadding;
            unsafe { ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), at + padding, ImGui.GetColorU32(ImGuiCol.TextDisabled), hint, FieldWidth - padding.X * 2); }
        }
    }

    private void Field(string label, ref string value, int max, string? hint, string tip)
    {
        ImGui.SetNextItemWidth(FieldWidth);
        _changed |= ImGui.InputTextWithHint(LM.Get(label), hint ?? "", ref value, (nuint)max);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get(tip));
    }

    private static void Problem(string key) => ImGui.TextColored(new Vector4(1f, 0.7f, 0.3f, 1f), LM.Get(key));

    private void Read(LunaProject project)
    {
        _project = project;
        (_name, _version, _author, _description) = project.Info;
        _mod = project.UiMod.Folder is { Length: > 0 } folder ? UiModInfo.Read(folder) : null;
        _changed = false;
        _error = null;
    }

    /// <summary>Saves the fields; one that can't be saved leaves the project's as it was.</summary>
    private void Commit()
    {
        if (_project == null || !_changed) return;
        _changed = false;
        var now = _project.Info;
        string name = _name.Trim(), version = _version.Trim();
        try
        {
            _project.Info = new ProjectInfo(name.Length > 0 ? name : now.Name,
                version.Length == 0 || ProjectInfo.IsVersion(version) ? version : now.Version, _author.Trim(), _description.Trim());
            _error = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _error = e.Message; }
    }

    public override void RenderAsWindow(double deltaTime)
    {
        if (!ReferenceEquals(_project, ProjectSession.Current))
        {
            Commit();
            if (ProjectSession.Current is not { } project) { isOpen = false; return; }
            Read(project);
        }
        ImGui.SetNextWindowPos(ImGui.GetWorkCenter(ImGui.GetMainViewport()), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(520, 280), ImGuiCond.Appearing);
        base.RenderAsWindow(deltaTime);
        if (!isOpen || !ImGui.IsAnyItemActive()) Commit();
    }
}

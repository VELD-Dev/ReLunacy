using System.Numerics;
using ReLunacy.Engine.Packing;
using ReLunacy.Engine.Scene;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.Modals;

/// <summary>
/// Bake > Bake lightmaps: the new and moved lit Ties of the level (<see cref="LightmapBakeJob.Survey"/>), baked on a task
/// with the bake lights, the region's sun and ambient, with a progress bar and a Cancel (what finished is kept). The bakes
/// go to the project; a save writes them.
/// </summary>
public sealed class BakeLightmapsModal : Modal
{
    protected override ImGuiWindowFlags WindowFlags { get; set; } = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoDocking;

    public static bool Available => LunaWindow.Instance.Level is { IsOldEngine: false } level && Engine.Importing.TieClassLayout.For(level) != null;

    public static void Open()
    {
        if (LunaWindow.Instance.IsAnyFrameOpened<BakeLightmapsModal>() || LunaWindow.Instance.fileManager is not { } files) return;
        if (LightmapBakeJob.Survey(files, EntityManager.Singleton.Regions.ToList()) is { } job)
            LunaWindow.Instance.AddFrame(new BakeLightmapsModal(job));
    }

    private readonly LightmapBakeJob _job;
    private bool _all;
    private CancellationTokenSource? _cancel;
    private Task? _task;
    private volatile int _done, _failed, _total;
    private volatile string? _current, _error;
    private float _share;
    private bool _cancelling;

    private BakeLightmapsModal(LightmapBakeJob job)
    {
        FrameName = LM.Get("GUI_BakeLightmaps_Title");
        _job = job;
    }

    private bool Running => _task != null && !_task.IsCompleted;

    private List<LightmapBakeItem> Chosen => _all ? _job.Items : [.. _job.Items.Where(i => !i.Baked)];

    private void Start()
    {
        var items = Chosen;
        _total = items.Count;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        _task = Task.Run(() =>
        {
            try
            {
                foreach (var item in items)
                {
                    if (token.IsCancellationRequested) break;
                    _current = item.Tie.Name;
                    _share = 0f;
                    if (_job.Bake(item, p => _share = p, token)) _done++;
                    else if (!token.IsCancellationRequested) _failed++;
                }
            }
            catch (Exception e) { _error = e.Message; }
        });
    }

    protected override void Render(double deltaTime)
    {
        if (_task == null) RenderIntro();
        else if (Running) RenderRunning();
        else RenderDone();
    }

    private void RenderIntro()
    {
        int pending = _job.Items.Count(i => !i.Baked);
        if (_job.Items.Count == 0) ImGui.TextUnformatted(LM.Get("GUI_BakeLightmaps_Nothing"));
        else ImGui.TextUnformatted(LM.Get("GUI_BakeLightmaps_Count", _job.Items.Count, pending));
        if (_job.Unsaved > 0) ImGui.TextDisabled(LM.Get("GUI_BakeLightmaps_Unsaved", _job.Unsaved));
        if (_job.Unlit > 0) ImGui.TextDisabled(LM.Get("GUI_BakeLightmaps_Unlit", _job.Unlit));
        int lights = EntityManager.Singleton.Regions.Sum(r => r.BakeLights.Count(l => l.allowRender));
        ImGui.TextUnformatted(LM.Get("GUI_BakeLightmaps_Lights", lights));
        ImGui.Spacing();
        bool sun = _job.IncludeSun, ambient = _job.IncludeAmbient;
        if (ImGui.Checkbox(LM.Get("GUI_BakeLightmaps_Sun"), ref sun)) _job.IncludeSun = sun;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_BakeLightmaps_SunTip"));
        if (ImGui.Checkbox(LM.Get("GUI_BakeLightmaps_Ambient"), ref ambient)) _job.IncludeAmbient = ambient;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_BakeLightmaps_AmbientTip"));
        ImGui.BeginDisabled(pending == _job.Items.Count);
        ImGui.Checkbox(LM.Get("GUI_BakeLightmaps_All"), ref _all);
        ImGui.EndDisabled();
        ImGui.Spacing();
        ImGui.BeginDisabled(Chosen.Count == 0);
        if (ImGui.Button(LM.Get("GUI_Bake_Start"))) Start();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(LM.Get("GUI_Common_CancelWord"))) isOpen = false;
        if (_job.Items.Any(i => i.Baked))
        {
            ImGui.SameLine();
            if (ImGui.Button(LM.Get("GUI_BakeLightmaps_Forget")))
            {
                BakeLights.Forget(_job.Level);
                isOpen = false;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_BakeLightmaps_ForgetTip"));
        }
    }

    private void RenderRunning()
    {
        int done = _done + _failed, total = _total;
        ImGui.ProgressBar(total > 0 ? (done + _share) / total : 0f, new Vector2(420f, 0f), $"{done} / {total}");
        if (_current != null) ImGui.TextDisabled(_current);
        ImGui.Spacing();
        ImGui.BeginDisabled(_cancelling);
        if (ImGui.Button(LM.Get("GUI_Common_CancelWord")))
        {
            _cancelling = true;
            _cancel?.Cancel();
        }
        ImGui.EndDisabled();
    }

    private void RenderDone()
    {
        if (_error != null) ImGui.TextColored(new Vector4(1f, 0.45f, 0.4f, 1f), LM.Get("GUI_Bake_Error", _error));
        else ImGui.TextUnformatted(LM.Get(_cancelling ? "GUI_Bake_Cancelled" : "GUI_Bake_Done", _done, _failed));
        if (_done > 0) ImGui.TextDisabled(LM.Get("GUI_BakeLightmaps_SaveHint"));
        ImGui.Spacing();
        if (ImGui.Button(LM.Get("GUI_Common_CloseWord"))) isOpen = false;
    }

    public override void RenderAsWindow(double deltaTime)
    {
        ImGui.SetNextWindowPos(ImGui.GetWorkCenter(ImGui.GetMainViewport()), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        if (Running)
        {
            if (ImGui.BeginPopupModal(frameName, WindowFlags))
            {
                Render(deltaTime);
                ImGui.EndPopup();
            }
            return;
        }
        base.RenderAsWindow(deltaTime);
    }
}

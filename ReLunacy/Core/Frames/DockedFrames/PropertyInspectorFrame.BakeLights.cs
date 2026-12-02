using System.Numerics;
using ReLunacy.Core.Undo;
using ReLunacy.Engine.Scene;
using ReLunacy.Utility.Localization;

namespace ReLunacy.Core.Frames.DockedFrames;

public partial class PropertyInspectorFrame
{
    private sealed record BakeLightState(BakeLightKind Kind, Vector3 Colour, float Intensity, float Radius, float Inner, float Outer, float Falloff, string? Layer);

    private static BakeLightState Capture(EntityBakeLight l) => new(l.Kind, l.Colour, l.Intensity, l.Radius, l.InnerAngle, l.OuterAngle, l.Falloff, l.Layer);

    private static void Apply(EntityBakeLight l, BakeLightState s)
    {
        l.Kind = s.Kind; l.Colour = s.Colour; l.Intensity = s.Intensity; l.Radius = s.Radius;
        l.InnerAngle = s.Inner; l.OuterAngle = s.Outer; l.Falloff = s.Falloff;
        if (l.Layer != s.Layer) { l.Layer = s.Layer; EntityManager.StructureVersion++; }
    }

    private static BakeLightState? _bakeLightBefore;

    /// <summary>Opens an undo step when the field just drawn is clicked into, and records it when it is left changed.</summary>
    private static void TrackLight(EntityBakeLight light, BakeLightState before)
    {
        if (ImGui.IsItemActivated()) _bakeLightBefore = before;
        if (!ImGui.IsItemDeactivated() || _bakeLightBefore is not { } from) return;
        _bakeLightBefore = null;
        var to = Capture(light);
        if (to == from) return;
        UndoManager.Singleton.Push(LM.Get("GUI_Undo_BakeLight"), () => Apply(light, from), () => Apply(light, to));
    }

    /// <summary>A one-click change (combo, button) as its own undo step.</summary>
    private static void PushLight(EntityBakeLight light, BakeLightState before)
    {
        var to = Capture(light);
        if (to == before) return;
        UndoManager.Singleton.Push(LM.Get("GUI_Undo_BakeLight"), () => Apply(light, before), () => Apply(light, to));
    }

    /// <summary>A bake light's settings: what it is, its colour, how bright and how far it reaches, its cone, its layer.</summary>
    private static void RenderBakeLight(EntityBakeLight light)
    {
        ImGui.TextDisabled(LM.Get("GUI_BakeLight_Note"));
        var before = Capture(light);

        int kind = (int)light.Kind;
        string[] kinds = [LM.Get("GUI_BakeLight_Point"), LM.Get("GUI_BakeLight_Spot"), LM.Get("GUI_BakeLight_Directional")];
        if (ImGui.Combo(LM.Get("GUI_BakeLight_Kind"), ref kind, kinds, kinds.Length))
        {
            light.Kind = (BakeLightKind)kind;
            PushLight(light, before);
        }

        var colour = light.Colour;
        if (ImGui.ColorEdit3(LM.Get("GUI_BakeLight_Colour"), ref colour, ImGuiColorEditFlags.Float)) light.Colour = Vector3.Clamp(colour, Vector3.Zero, Vector3.One);
        TrackLight(light, before);

        float intensity = light.Intensity;
        if (ImGui.DragFloat(LM.Get("GUI_BakeLight_Intensity"), ref intensity, 0.05f, 0f, 10000f, "%.2f")) light.Intensity = MathF.Max(0f, intensity);
        TrackLight(light, before);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get(light.Kind == BakeLightKind.Directional ? "GUI_BakeLight_IntensityTipSun" : "GUI_BakeLight_IntensityTip"));

        if (light.Kind != BakeLightKind.Directional)
        {
            float radius = light.Radius;
            if (ImGui.DragFloat(LM.Get("GUI_BakeLight_Radius"), ref radius, 0.1f, 0.1f, 5000f, "%.1f")) light.Radius = MathF.Max(0.1f, radius);
            TrackLight(light, before);

            float falloff = light.Falloff;
            if (ImGui.DragFloat(LM.Get("GUI_BakeLight_Falloff"), ref falloff, 0.01f, 0f, 4f, "%.2f")) light.Falloff = Math.Clamp(falloff, 0f, 4f);
            TrackLight(light, before);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(LM.Get("GUI_BakeLight_FalloffTip"));
            if (light.Falloff != EntityBakeLight.DefaultFalloff)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton(LM.Get("GUI_BakeLight_Reset")))
                {
                    light.Falloff = EntityBakeLight.DefaultFalloff;
                    PushLight(light, before);
                }
            }
        }

        if (light.Kind == BakeLightKind.Spot)
        {
            float inner = light.InnerAngle, outer = light.OuterAngle;
            if (ImGui.DragFloat(LM.Get("GUI_BakeLight_Inner"), ref inner, 0.2f, 0f, 89.9f, "%.1f°")) light.InnerAngle = Math.Clamp(inner, 0f, light.OuterAngle);
            TrackLight(light, before);
            if (ImGui.DragFloat(LM.Get("GUI_BakeLight_Outer"), ref outer, 0.2f, 0.1f, 89.9f, "%.1f°"))
            {
                light.OuterAngle = Math.Clamp(outer, 0.1f, 89.9f);
                light.InnerAngle = MathF.Min(light.InnerAngle, light.OuterAngle);
            }
            TrackLight(light, before);
        }

        // Its layer: hiding the layer leaves the light out of bakes and the preview.
        var region = EntityManager.Singleton.Regions.FirstOrDefault(r => r.BakeLights.Contains(light));
        if (region != null)
        {
            string none = LM.Get("GUI_BakeLight_NoLayer");
            void SetLayer(string? layer)
            {
                if (light.Layer == layer) return;
                light.Layer = layer;
                EntityManager.StructureVersion++;
                PushLight(light, before);
            }
            if (ImGui.BeginCombo(LM.Get("GUI_BakeLight_Layer"), light.Layer ?? none))
            {
                if (ImGui.Selectable(none, light.Layer == null)) SetLayer(null);
                foreach (string layer in region.Layers)
                    if (ImGui.Selectable(layer, light.Layer == layer)) SetLayer(layer);
                ImGui.EndCombo();
            }
        }
    }
}

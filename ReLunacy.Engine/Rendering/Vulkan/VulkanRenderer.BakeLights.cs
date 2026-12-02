using System.Numerics;
using ReLunacy.Engine.Scene;

namespace ReLunacy.Engine.Rendering.Vulkan;

/// <summary>
/// The live preview of the editor's bake lights (<see cref="EntityBakeLight"/>): the visible lights go in the light uniform each
/// frame, and the draws of the Ties a lightmap bake would take (<see cref="EntityTie.TakesBakeLights"/>) add them, unshadowed,
/// on the generic shader (VkInstanceLight.Layers.y; the retail translations have no place for the term).
/// </summary>
public sealed unsafe partial class VulkanRenderer
{
    private bool[] _instBakePreview = [];
    private bool _bakePreviewOn;

    private bool BakePreviewed(int instance) => _bakePreviewOn && instance < _instBakePreview.Length && _instBakePreview[instance];

    private void WriteBakeLights(ref LightData light)
    {
        int n = 0;
        if (light.OldEngineMode < 0.5f)
            foreach (var region in EntityManager.Singleton.Regions)
            {
                if (!region.allowRender) continue;
                foreach (var l in region.BakeLights)
                {
                    if (!l.allowRender || n == BakeLightTable.Lights) continue;
                    var d = l.Direction;
                    light.BakeLights[4 * n] = new Vector4(l.Transform.Translation, (float)l.Kind);
                    light.BakeLights[4 * n + 1] = new Vector4(l.Colour * l.Intensity, l.Radius);
                    light.BakeLights[4 * n + 2] = new Vector4(d, l.Falloff);
                    float outer = Math.Clamp(l.OuterAngle, 0.1f, 89.9f), inner = Math.Clamp(MathF.Min(l.InnerAngle, outer), 0f, 89.9f);
                    light.BakeLights[4 * n + 3] = new Vector4(MathF.Cos(float.DegreesToRadians(inner)), MathF.Cos(float.DegreesToRadians(outer)), 0f, 0f);
                    n++;
                }
            }
        light.BakeLightInfo = new Vector4(n, 0f, 0f, 0f);
        MarkBakePreview(n > 0);
    }

    /// <summary>Flags the draws of the Ties that take the lights (and clears them when the last light goes).</summary>
    private void MarkBakePreview(bool on)
    {
        if (!on && !_bakePreviewOn) return;
        _bakePreviewOn = on;
        if (_ilMapped == null) return;
        if (_instBakePreview.Length != _instanceCount) _instBakePreview = new bool[_instanceCount];
        var lights = (VkInstanceLight*)_ilMapped;
        foreach (var (owner, draws) in _ownerInstances)
        {
            if (owner is not EntityTie tie) continue;
            bool takes = on && tie.TakesBakeLights;
            foreach (int i in draws)
            {
                if (_instBakePreview[i] == takes) continue;
                _instBakePreview[i] = takes;
                lights[i].Layers.Y = takes ? 1f : 0f;
            }
        }
    }
}

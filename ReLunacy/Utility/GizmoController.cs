using System.Numerics;
using ReLunacy.Engine.Rendering.Resources;
using Hexa.NET.ImGuizmo;
using ReLunacy.Core;
using ReLunacy.Engine.Scene;

namespace ReLunacy.Utility;

public enum GizmoSpace { World, Local, Moon }

public class GizmoController
{
    public ImGuizmoOperation CurrentOperation { get; set; } = ImGuizmoOperation.Translate;
    // Moon space is not saved: it only exists while moon mode does.
    private bool _moonSpace;

    /// <summary>The gizmo works in the tangent frame of the moon being edited (see <see cref="Core.Moon.MoonMode"/>).</summary>
    public bool InMoonSpace => _moonSpace && Core.Moon.MoonMode.Active;

    // Moon space is drawn Local, in a frame that is the tangent frame instead of the object's own.
    public ImGuizmoMode CurrentMode => InMoonSpace || Program.Settings.GizmoLocal ? ImGuizmoMode.Local : ImGuizmoMode.World;

    /// <summary>The space the gizmo works in now.</summary>
    public GizmoSpace Space => InMoonSpace ? GizmoSpace.Moon : Program.Settings.GizmoLocal ? GizmoSpace.Local : GizmoSpace.World;

    public void SetSpace(GizmoSpace space)
    {
        if (space == GizmoSpace.Moon) { if (Core.Moon.MoonMode.Active) _moonSpace = true; return; }
        _moonSpace = false;
        Program.Settings.GizmoLocal = space == GizmoSpace.Local;
        Program.Settings.SaveSettingsToFile();
    }

    public void ToggleLocal()
    {
        _moonSpace = false;
        Program.Settings.GizmoLocal = !Program.Settings.GizmoLocal;
        Program.Settings.SaveSettingsToFile();
    }

    public void SetMoonSpace(bool on)
    {
        _moonSpace = on && Core.Moon.MoonMode.Active;
        if (!_moonSpace) { Program.Settings.GizmoLocal = false; Program.Settings.SaveSettingsToFile(); }
    }

    /// <summary>World, Local and, in moon mode, Moon, in turn.</summary>
    public void CycleSpace()
    {
        if (!Core.Moon.MoonMode.Active) { ToggleLocal(); return; }
        if (InMoonSpace) { _moonSpace = false; Program.Settings.GizmoLocal = false; }
        else if (Program.Settings.GizmoLocal) _moonSpace = true;
        else Program.Settings.GizmoLocal = true;
        Program.Settings.SaveSettingsToFile();
    }

    public bool IsUsing => ImGuizmo.IsUsingAny() || _surfaceDrag != null;

    /// <summary>
    /// True while the cursor is over a gizmo handle. Gated on _manipulatedThisFrame since
    /// ImGuizmo.IsOver() reflects stale state from the last Manipulate() call otherwise.
    /// </summary>
    public bool IsOver => _manipulatedThisFrame && (ImGuizmo.IsOver() || _surfaceHover);

    /// <summary>The surface under a point of the viewport (pixels from its top-left), the given entities' own collision
    /// left out: its point and its normal, facing the camera. Set by the viewport; Alt-drags need it.</summary>
    public Func<Vector2, IReadOnlyList<Entity>, (Vector3 Point, Vector3 Normal)?>? SurfaceUnder { get; set; }

    // Alt-drag of the centre handle: the pivot follows the surface under the cursor; with Ctrl the object's own
    // lowest point along the surface normal rests on it instead. The points are the active entity's, relative to its
    // pivot in its unrotated, unscaled frame, gathered when the drag starts.
    private bool _surfaceHover;
    private Vector3[]? _surfaceDrag;
    // The active entity's rotation when the drag started, which Align turns to each new surface.
    private Quaternion _surfaceStartRotation;
    private const float CentreHandlePixels = 10f;

    // Absolute snapping: the matrix before the drag (which values it changed) and the unsnapped one the drag carries, so
    // a step's worth of motion builds up under the snapped result instead of being rounded away each frame.
    private Matrix4x4 _dragStart;
    private Matrix4x4? _rawMatrix;

    private bool _initialized;
    private bool _manipulatedThisFrame;

    // Undo: the selection's state taken while the cursor is over a handle (so it is the state before the drag's
    // first frame moves it), opened as a step when a drag starts and committed when it ends.
    private bool _wasUsing;
    private Core.Undo.UndoManager.Session? _hovered;
    private Core.Undo.UndoManager.Session? _drag;

    // Moon space: the handle under the cursor when the drag began (which of east / up / north it may move along), and
    // the frame carried along the drag by the smallest turn between radials, so it never flips near a pole.
    private Vector3 _moonAxes = Vector3.One;
    private Quaternion? _moonDragFrame;
    private Vector3 _moonDragUp;

    private void EnsureInitialized()
    {
        if (_initialized) return;
        _initialized = true;
        ImGuizmo.SetImGuiContext(ImGui.GetCurrentContext());
        ImGuizmo.Enable(true);
        ImGuizmo.SetOrthographic(false);
    }

    /// <summary>Draws the gizmo on <paramref name="entity"/> (the active one) and applies a drag to it and,
    /// relative to it, to <paramref name="others"/>, as one rigid group about the active entity's pivot.
    /// Returns whether anything moved.</summary>
    /// <summary>A Moby's scale is one number in its file (MobyInstanceNew +0x2C), so a scale drag on one axis scales
    /// all three: the axis that moved furthest from <paramref name="before"/> gives the value.</summary>
    private static Vector3 Uniform(Entity entity, Vector3 scale, Vector3 before)
    {
        if (entity is not EntityMoby) return scale;
        var change = Vector3.Abs(scale - before);
        float value = change.X >= change.Y && change.X >= change.Z ? scale.X : change.Y >= change.Z ? scale.Y : scale.Z;
        return new Vector3(value);
    }

    private void EndDrag()
    {
        _wasUsing = false;
        if (_drag == null) return;
        _hovered = null;
        _drag.Commit(Utility.Localization.LM.Get(CurrentOperation switch
        {
            ImGuizmoOperation.Rotate => "GUI_Undo_Rotate",
            ImGuizmoOperation.Scale => "GUI_Undo_Scale",
            _ => "GUI_Undo_Move",
        }));
        _drag = null;
    }

    public bool Render(Engine.Rendering.EditorCamera camera, Entity? entity, IReadOnlyList<Entity> others, Vector2 viewportPos, Vector2 viewportSize)
    {
        EnsureInitialized();
        ImGuizmo.BeginFrame();

        // Read-only kinds (shrubs) get no gizmo, and are not carried along by a multiple selection.
        if (entity is { IsReadOnly: true }) entity = null;
        if (others.Any(o => o.IsReadOnly)) others = [.. others.Where(o => !o.IsReadOnly)];

        _manipulatedThisFrame = entity != null;
        _surfaceHover = false;
        if (entity == null)
        {
            _surfaceDrag = null;
            EndDrag();
            _hovered = null;
            return false;
        }
        // Hooked on the game, the gizmo shows where the game has the entity and takes no input.
        if (Core.Live.LiveLink.Locked)
        {
            _surfaceDrag = null;
            EndDrag();
            _hovered = null;
            _wasUsing = false;
            ImGuizmo.SetDrawlist();
            ImGuizmo.SetRect(viewportPos.X, viewportPos.Y, viewportSize.X, viewportSize.Y);
            ImGuizmo.SetGizmoSizeClipSpace(Program.Settings.ToolsGizmoSize);
            var lockedView = camera.GetView();
            var lockedProjection = camera.GetProjection();
            var shown = entity is EntityMoby { LiveWorld: { } live } ? live
                : entity is EntityVolume shownVolume ? shownVolume.FillMatrix : entity.Transform.GetMatrix();
            ImGuizmo.Enable(false);
            ImGuizmo.Manipulate(ref lockedView, ref lockedProjection, CurrentOperation, CurrentMode, ref shown);
            ImGuizmo.Enable(true);
            _manipulatedThisFrame = false;
            return false;
        }
        if (!_wasUsing) _moonAxes = HoveredAxes();
        if (!_wasUsing && ImGuizmo.IsOver())
            _hovered ??= Core.Undo.UndoManager.Singleton.Begin([entity, .. others]);
        else if (!_wasUsing)
            _hovered = null;

        ImGuizmo.SetDrawlist();
        ImGuizmo.SetRect(viewportPos.X, viewportPos.Y, viewportSize.X, viewportSize.Y);
        // Clip-space size, so the gizmo keeps its on-screen scale at any distance. Pushed per frame
        // rather than in EnsureInitialized so the Editor Settings slider takes effect live.
        ImGuizmo.SetGizmoSizeClipSpace(Program.Settings.ToolsGizmoSize);

        var view = camera.GetView();
        var projection = camera.GetProjection();

        var transform = entity.Transform;
        // A volume is handled through its whole matrix, size included (EntityVolume.SetMatrix), so a scale drag
        // changes its size and never its Transform's scale, which would thicken its wireframe.
        var matrix = entity is EntityVolume volume
            ? volume.FillMatrix
            : Matrix4x4.CreateScale(transform.Scale)
              * Matrix4x4.CreateFromQuaternion(transform.Rotation)
              * Matrix4x4.CreateTranslation(transform.Translation);

        // A path part's gizmo is oriented along the path in Local mode; the edit stays a pure translation.
        var pathPart = entity as EntityPathPoint;
        if (pathPart != null && CurrentMode == ImGuizmoMode.Local)
            matrix = Matrix4x4.CreateFromQuaternion(pathPart.Frame()) * Matrix4x4.CreateTranslation(transform.Translation);

        // In Moon space the frame is the tangent frame at the object (east, up, north), with no scale; the rotate handles turn
        // about any of its three axes.
        bool moon = InMoonSpace && (CurrentOperation == ImGuizmoOperation.Translate || (pathPart == null && CurrentOperation == ImGuizmoOperation.Rotate));
        var operation = CurrentOperation;
        Quaternion moonFrame = default;
        if (moon)
        {
            moonFrame = _wasUsing && _moonDragFrame is { } carried ? Carry(carried, _moonDragUp, transform.Translation) : Core.Moon.MoonMode.TangentFrame(transform.Translation);
            _moonDragFrame = moonFrame;
            _moonDragUp = Core.Moon.MoonMode.Radial(transform.Translation);
            matrix = Matrix4x4.CreateFromQuaternion(moonFrame) * Matrix4x4.CreateTranslation(transform.Translation);
        }

        if (SurfaceMode(camera, entity, others, matrix.Translation, view * projection, viewportPos, viewportSize))
        {
            // The gizmo is drawn but takes no input, so its own centre drag does not start under the Alt one.
            var shown = matrix;
            ImGuizmo.Enable(false);
            ImGuizmo.Manipulate(ref view, ref projection, operation, CurrentMode, ref shown);
            ImGuizmo.Enable(true);
            return _surfaceDrag != null && DragOnSurface(entity, others, viewportPos);
        }

        // The same composition the drag ends in, so the delta below holds only the drag.
        var before = matrix;
        var settings = Program.Settings;
        // Ctrl snaps for this drag as the Snap button would.
        bool snapping = settings.GizmoSnapEnabled || ImGui.GetIO().KeyCtrl;
        bool absolute = snapping && settings.GizmoSnapAbsolute && !moon;
        if (!_wasUsing) _dragStart = before;
        if (absolute && _wasUsing && _rawMatrix is { } raw) matrix = raw;
        if (snapping && !absolute)
        {
            // Translate and scale read a step per axis.
            var snap = new Vector3(StepFor(CurrentOperation));
            ImGuizmo.Manipulate(ref view, ref projection, operation, CurrentMode, ref matrix, ref snap.X);
        }
        else
        {
            ImGuizmo.Manipulate(ref view, ref projection, operation, CurrentMode, ref matrix);
        }

        bool using_ = ImGuizmo.IsUsingAny();
        if (using_ && !_wasUsing) _drag = _hovered ?? Core.Undo.UndoManager.Singleton.Begin([entity, .. others]);
        _wasUsing = using_;
        if (!using_) { EndDrag(); _moonDragFrame = null; }
        _rawMatrix = using_ && absolute ? matrix : null;
        if (using_ && absolute) matrix = SnapAbsolute(matrix, _dragStart, CurrentOperation, CurrentMode == ImGuizmoMode.Local);
        if (!using_ || !Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation))
            return false;
        if (moon) return ApplyMoon(entity, others, transform.Translation, moonFrame, rotation, translation, CurrentOperation == ImGuizmoOperation.Rotate, _moonAxes);
        if (pathPart != null) translation = matrix.Translation;
        if (pathPart != null) { rotation = Quaternion.Identity; scale = Vector3.One; matrix = Matrix4x4.CreateTranslation(translation); before = Matrix4x4.CreateTranslation(transform.Translation); }
        if (entity is EntityVolume active) active.SetMatrix(matrix);
        else entity.Transform = new Transform { Translation = translation, Rotation = rotation, Scale = Uniform(entity, scale, transform.Scale) };
        if (others.Count == 0 || !Matrix4x4.Invert(before, out var inverse)) return true;

        // What the drag did to the active entity, applied to the rest: world' = world * before^-1 * after.
        var delta = inverse * matrix;
        if (delta.IsIdentity) return true;
        foreach (var other in others)
        {
            if (ReferenceEquals(other, entity)) continue;
            if (other is EntityVolume otherVolume) { otherVolume.SetMatrix(otherVolume.FillMatrix * delta); continue; }
            if (Matrix4x4.Decompose(other.Transform.GetMatrix() * delta, out var s, out var r, out var t))
                other.Transform = new Transform { Translation = t, Rotation = r, Scale = Uniform(other, s, other.Transform.Scale) };
        }
        return true;
    }

    /// <summary>A drag in Moon space. The tangent axes carry the object over the sphere and the radial one changes its
    /// altitude: one rotation about the moon's centre (which keeps every object's orientation to the surface) and a radial
    /// shift. A turn is about the object's pivot, on any axis of the tangent frame. Both apply to the rest of the selection.</summary>
    private static bool ApplyMoon(Entity entity, IReadOnlyList<Entity> others, Vector3 position, Quaternion frame, Quaternion draggedFrame, Vector3 draggedPosition, bool rotating, Vector3 axes)
    {
        var moonRotation = Quaternion.Identity;
        var pivot = Core.Moon.MoonMode.Centre;
        float altitude = 0f;
        if (rotating)
        {
            // The world turn the gizmo made: the frame undone, then the dragged frame.
            moonRotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(frame), draggedFrame));
            if (moonRotation.W < 0f) moonRotation = Quaternion.Negate(moonRotation);
            if (moonRotation.W > 1f - 1e-9f) return false;
            pivot = position;
        }
        else
        {
            var up = Core.Moon.MoonMode.Radial(position);
            var delta = draggedPosition - position;
            var east = Vector3.Transform(Vector3.UnitX, frame);
            var north = Vector3.Transform(Vector3.UnitZ, frame);
            // ImGuizmo keeps a plane drag on the plane it started on, which leaves the sphere: only the handle's axes count.
            float de = Vector3.Dot(delta, east) * axes.X, dn = Vector3.Dot(delta, north) * axes.Z;
            altitude = Vector3.Dot(delta, up) * axes.Y;
            float along = MathF.Sqrt(de * de + dn * dn);
            float radius = (position - Core.Moon.MoonMode.Centre).Length();
            if (along > 1e-6f && radius > 1e-3f)
            {
                var direction = (east * de + north * dn) / along;
                moonRotation = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(up, direction)), along / radius);
            }
        }
        if (moonRotation.IsIdentity && altitude == 0f) return false;

        var turnAbout = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromQuaternion(moonRotation) * Matrix4x4.CreateTranslation(pivot);
        foreach (var target in new[] { entity }.Concat(others).Distinct())
        {
            var matrix = target is EntityVolume volume ? volume.FillMatrix : target.Transform.GetMatrix();
            var moved = matrix * turnAbout;
            if (altitude != 0f)
                moved.Translation += Core.Moon.MoonMode.Radial(moved.Translation) * altitude;
            if (target is EntityVolume v) { v.SetMatrix(moved); continue; }
            // A path key or handle is only a place.
            if (target is EntityPathPoint) { target.Transform = new Transform { Translation = moved.Translation, Rotation = Quaternion.Identity, Scale = Vector3.One }; continue; }
            if (Matrix4x4.Decompose(moved, out var s, out var r, out var t))
                target.Transform = new Transform { Translation = t, Rotation = r, Scale = Uniform(target, s, target.Transform.Scale) };
        }
        return true;
    }

    private static float StepFor(ImGuizmoOperation operation) => operation switch
    {
        ImGuizmoOperation.Translate => Program.Settings.GizmoSnapTranslation,
        ImGuizmoOperation.Rotate => Program.Settings.GizmoSnapRotation,
        ImGuizmoOperation.Scale => Program.Settings.GizmoSnapScale,
        _ => 1f,
    };

    /// <summary><paramref name="matrix"/> with the values the drag changed since <paramref name="start"/> rounded to multiples of
    /// the step: positions along the gizmo's axes, Euler angles, scale per axis.</summary>
    private static Matrix4x4 SnapAbsolute(Matrix4x4 matrix, Matrix4x4 start, ImGuizmoOperation operation, bool local)
    {
        float step = StepFor(operation);
        if (step <= 0f || !Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation)
            || !Matrix4x4.Decompose(start, out var scale0, out var rotation0, out var translation0))
            return matrix;
        static float Round(float value, float was, float step) => MathF.Abs(value - was) > 1e-4f * MathF.Max(1f, MathF.Abs(was)) ? MathF.Round(value / step) * step : value;
        static Vector3 RoundChanged(Vector3 v, Vector3 was, float step) =>
            new(Round(v.X, was.X, step), Round(v.Y, was.Y, step), Round(v.Z, was.Z, step));
        switch (operation)
        {
            case ImGuizmoOperation.Translate:
            {
                var frame = local ? rotation0 : Quaternion.Identity;
                var undo = Quaternion.Inverse(frame);
                var snapped = RoundChanged(Vector3.Transform(translation, undo), Vector3.Transform(translation0, undo), step);
                translation = Vector3.Transform(snapped, frame);
                break;
            }
            case ImGuizmoOperation.Rotate:
            {
                float radians = step * MathF.PI / 180f;
                rotation = RoundChanged(rotation.ToEuler(), rotation0.ToEuler(), radians).QuaternionFromEuler();
                break;
            }
            case ImGuizmoOperation.Scale:
                scale = RoundChanged(scale, scale0, step);
                scale = Vector3.Max(scale, new Vector3(step));
                break;
        }
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    /// <summary>Whether an Alt-drag of the centre handle is under way or about to start (Alt held over the centre).
    /// Starts it on a press there.</summary>
    private bool SurfaceMode(Engine.Rendering.EditorCamera camera, Entity entity, IReadOnlyList<Entity> others, Vector3 pivot,
        Matrix4x4 viewProjection, Vector2 viewportPos, Vector2 viewportSize)
    {
        if (_surfaceDrag != null)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return true;
            _surfaceDrag = null;
            EndDrag();
            return false;
        }
        var io = ImGui.GetIO();
        if (_wasUsing || !io.KeyAlt || CurrentOperation != ImGuizmoOperation.Translate || SurfaceUnder == null) return false;
        if (!ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows)) return false;

        var clip = Vector4.Transform(new Vector4(pivot, 1f), viewProjection);
        if (clip.W <= 1e-6f) return false;
        var screen = viewportPos + new Vector2(clip.X / clip.W * 0.5f + 0.5f, 0.5f - clip.Y / clip.W * 0.5f) * viewportSize;
        var offset = io.MousePos - screen;
        if (MathF.Abs(offset.X) > CentreHandlePixels || MathF.Abs(offset.Y) > CentreHandlePixels) return false;

        _surfaceHover = true;
        ImGui.GetWindowDrawList().AddCircle(screen, CentreHandlePixels + 3f, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.85f, 0.2f, 1f)), 24, 2f);
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return true;
        _surfaceDrag = ContactPoints(entity);
        _surfaceStartRotation = entity.Transform.Rotation;
        _hovered = null;
        _drag = Core.Undo.UndoManager.Singleton.Begin([entity, .. others]);
        _wasUsing = true;
        return true;
    }

    /// <summary>One frame of an Alt-drag: the selection moved, as one, so the pivot lands on the surface under the cursor.
    /// With Ctrl the object rests on it instead: its lowest point along its up touches the surface, its up kept upright
    /// or, with Align on, turned to the triangle's normal. Returns whether anything moved.</summary>
    private bool DragOnSurface(Entity entity, IReadOnlyList<Entity> others, Vector2 viewportPos)
    {
        var selection = new[] { entity }.Concat(others).Distinct().ToList();
        if (SurfaceUnder?.Invoke(ImGui.GetIO().MousePos - viewportPos, selection) is not { } hit) return false;

        var transform = entity.Transform;
        var pivot = transform.Translation;
        var target = hit.Point;
        var turn = Quaternion.Identity;
        if (ImGui.GetIO().KeyCtrl && _surfaceDrag is { Length: > 0 } points)
        {
            var up = hit.Normal;
            var rotation = transform.Rotation;
            if (Program.Settings.GizmoSurfaceAlign)
            {
                var objectUp = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, _surfaceStartRotation));
                rotation = Quaternion.Normalize(Quaternion.Concatenate(_surfaceStartRotation, FromTo(objectUp, hit.Normal)));
                turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(transform.Rotation), rotation));
            }
            else
                up = Core.Moon.MoonMode.Active ? Core.Moon.MoonMode.Radial(hit.Point) : Vector3.UnitY;
            var frame = Matrix4x4.CreateScale(transform.Scale) * Matrix4x4.CreateFromQuaternion(rotation);
            float lowest = float.MaxValue;
            foreach (var point in points)
                lowest = MathF.Min(lowest, Vector3.Dot(Vector3.Transform(point, frame), up));
            target -= up * lowest;
        }
        if ((target - pivot).LengthSquared() < 1e-12f && turn.W > 1f - 1e-9f) return false;

        // About the active pivot: turned, then carried to the target.
        var move = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(target);
        foreach (var item in selection)
        {
            if (item is EntityVolume volume) { volume.SetMatrix(volume.FillMatrix * move); continue; }
            var t = item.Transform;
            if (item is EntityPathPoint)
            {
                item.Transform = new Transform { Translation = Vector3.Transform(t.Translation, move), Rotation = t.Rotation, Scale = t.Scale };
                continue;
            }
            item.Transform = new Transform
            {
                Translation = Vector3.Transform(t.Translation, move),
                Rotation = Quaternion.Normalize(Quaternion.Concatenate(t.Rotation, turn)),
                Scale = t.Scale,
            };
        }
        return true;
    }

    /// <summary>The smallest rotation taking <paramref name="from"/> to <paramref name="to"/> (both unit length).</summary>
    private static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        float cos = Vector3.Dot(from, to);
        if (cos > 1f - 1e-7f) return Quaternion.Identity;
        if (cos < -1f + 1e-7f)
        {
            var side = Vector3.Cross(from, MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(side), MathF.PI);
        }
        var axis = Vector3.Cross(from, to);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(cos)));
    }

    /// <summary>Points of <paramref name="entity"/>'s shape about its pivot, before its rotation and scale: its mesh
    /// vertices (a few thousand at most), a volume's box corners, else its bounding sphere's extremes.</summary>
    private static Vector3[] ContactPoints(Entity entity)
    {
        IEnumerable<Engine.Assets.Interfaces.IMesh> meshes = entity switch
        {
            EntityMoby moby => moby.BaseMoby.Bangles.SelectMany(b => b.Meshes),
            EntityTie tie => tie.BaseTie.Meshes,
            _ => [],
        };
        var points = new List<Vector3>();
        foreach (var mesh in meshes)
        {
            float[] p;
            try { p = mesh.Geometry.GetVertexPositions(); }
            catch { continue; }
            if (p == null) continue;
            int count = p.Length / 3;
            int step = Math.Max(1, count / 4096);
            for (int i = 0; i < count; i += step)
                points.Add(new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]));
        }
        if (points.Count > 0) return [.. points];

        if (entity is EntityVolume volume)
        {
            // The box the game tests, about the pivot, taken back out of the volume's rotation and scale.
            var transform = volume.Transform;
            if (Matrix4x4.Invert(Matrix4x4.CreateScale(transform.Scale) * Matrix4x4.CreateFromQuaternion(transform.Rotation), out var undo))
            {
                var shape = volume.ShapeMatrix;
                shape.Translation = Vector3.Zero;
                var corners = new Vector3[8];
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f);
                    corners[i] = Vector3.Transform(Vector3.Transform(corner, shape), undo);
                }
                return corners;
            }
        }

        var sphere = entity.BoundingSphere;
        if (sphere.W <= 0f) return [];
        var centre = new Vector3(sphere.X, sphere.Y, sphere.Z);
        return [centre + Vector3.UnitX * sphere.W, centre - Vector3.UnitX * sphere.W, centre + Vector3.UnitY * sphere.W,
            centre - Vector3.UnitY * sphere.W, centre + Vector3.UnitZ * sphere.W, centre - Vector3.UnitZ * sphere.W];
    }

    /// <summary>The frame axes (east, up, north) the translate handle under the cursor moves along. The centre square moves
    /// over the surface.</summary>
    private static Vector3 HoveredAxes()
    {
        if (ImGuizmo.IsOver(ImGuizmoOperation.TranslateX)) return Vector3.UnitX;
        if (ImGuizmo.IsOver(ImGuizmoOperation.TranslateY)) return Vector3.UnitY;
        if (ImGuizmo.IsOver(ImGuizmoOperation.TranslateZ)) return Vector3.UnitZ;
        // No single axis is hovered, so a two-axis test can only be its plane.
        if (ImGuizmo.IsOver(ImGuizmoOperation.TranslateX | ImGuizmoOperation.TranslateY)) return new Vector3(1f, 1f, 0f);
        if (ImGuizmo.IsOver(ImGuizmoOperation.TranslateY | ImGuizmoOperation.TranslateZ)) return new Vector3(0f, 1f, 1f);
        return new Vector3(1f, 0f, 1f);
    }

    /// <summary><paramref name="frame"/> turned by the smallest rotation from <paramref name="up"/> to the radial at <paramref name="point"/>.</summary>
    private static Quaternion Carry(Quaternion frame, Vector3 up, Vector3 point)
    {
        var to = Core.Moon.MoonMode.Radial(point);
        var axis = Vector3.Cross(up, to);
        float sin = axis.Length(), cos = Vector3.Dot(up, to);
        if (sin < 1e-7f) return frame;
        return Quaternion.Normalize(Quaternion.Concatenate(frame, Quaternion.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, cos))));
    }
}

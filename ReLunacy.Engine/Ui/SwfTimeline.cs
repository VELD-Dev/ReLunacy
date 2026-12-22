using System.Numerics;

namespace ReLunacy.Engine.Ui;

/// <summary>What a timeline animates of an object it placed.</summary>
public readonly record struct SwfPose(SwfMatrix Matrix, SwfColorTransform Color, int Ratio);

/// <summary>A keyframe, and how the object gets from it to the next one.</summary>
public sealed class SwfKey
{
    public int Frame;
    public SwfPose Pose;
    /// <summary>Moves to the next key; otherwise stays until it.</summary>
    public bool Tween;
    /// <summary>Flash's ease: -1 starts slow, 1 ends slow.</summary>
    public float Ease;
    /// <summary>The point of the object that moves straight while it turns, in its own space. Null when it doesn't matter.</summary>
    public Vector2? Pivot;

    /// <summary>The way to the next key as the movie holds it, good for as long as neither end changes.</summary>
    internal sealed record Stretch(SwfPose From, SwfPose? To, bool Tween, float Ease, SwfPose[] Poses);
    internal Stretch? Stored;
}

/// <summary>One object on a depth, from the frame that places it to the one that takes it off.</summary>
public sealed class SwfSpan
{
    public int Depth { get; internal init; }
    public int CharacterId { get; internal init; }
    public string? Name { get; internal set; }
    public int? ClipDepth { get; internal set; }
    public int Start { get; internal set; }
    /// <summary>The first frame without it.</summary>
    public int End { get; internal set; }
    public List<SwfKey> Keys { get; internal set; } = [];
    /// <summary>It takes the place of the object before it, or is replaced by the one after: that edge is theirs both.</summary>
    public bool StartTied { get; internal set; }
    public bool EndTied { get; internal set; }

    /// <summary>The tag that puts it there.</summary>
    public SwfTag Placement { get; internal set; } = null!;
    internal readonly List<(int Frame, SwfTag Tag)> Moves = [];
    internal SwfTag? Removal;
    internal List<SwfPose> Poses = [];
    internal SwfSpan? Next;

    public SwfKey KeyAt(int frame) => Keys.FindLast(k => k.Frame <= frame) ?? Keys[0];
}

/// <summary>
/// A timeline as keyframes. A published movie holds the result of its tweens, a move on every frame, so the keyframes
/// are found again: the longest stretches Flash's own easing explains. Edits work on those and write the moves back.
/// <para>Keys the motion doesn't show (one on a straight line) are kept in <see cref="Pins"/>, by depth.</para>
/// </summary>
public sealed class SwfTimeline
{
    public readonly List<SwfTag> Tags;
    public readonly Dictionary<int, (int Frame, bool Tween)[]> Pins;
    public readonly List<SwfSpan> Spans = [];
    public int Frames { get; private set; }

    public SwfTimeline(List<SwfTag> tags, Dictionary<int, (int Frame, bool Tween)[]> pins)
    {
        Tags = tags;
        Pins = pins;
        Read();
    }

    public SwfSpan? At(int depth, int frame) => Spans.Find(s => s.Depth == depth && s.Start <= frame && frame < s.End);

    // ---- Reading ------------------------------------------------------------------------------------------------

    private void Read()
    {
        Spans.Clear();
        Frames = SwfLibrary.FrameCount(Tags);
        var on = new Dictionary<int, SwfSpan>();
        int frame = 0;
        void Reach(SwfSpan s, int to) { while (s.Poses.Count < to - s.Start) s.Poses.Add(s.Poses[^1]); }
        void Finish(SwfSpan s, SwfTag? removal, SwfSpan? next)
        {
            Reach(s, frame);
            s.End = frame;
            s.Removal = removal;
            s.Next = next;
            s.EndTied = next != null;
            on.Remove(s.Depth);
        }
        foreach (var t in Tags)
        {
            if (t.Kind == SwfTagCode.ShowFrame) { if (++frame >= Frames) break; continue; }
            if (t.Kind is SwfTagCode.RemoveObject or SwfTagCode.RemoveObject2) { if (on.TryGetValue(RemovedDepth(t), out var gone)) Finish(gone, t, null); continue; }
            if (!SwfPlace.IsPlace(t)) continue;
            var p = SwfPlace.Parse(t);
            on.TryGetValue(p.Depth, out var s);
            if (p.CharacterId is { } id && (s == null || !p.Move || s.CharacterId != id))
            {
                var pose = s != null && p.Move ? s.Poses[^1] : new SwfPose(SwfMatrix.Identity, SwfColorTransform.Identity, 0);
                var fresh = new SwfSpan
                {
                    Depth = p.Depth, CharacterId = id, Name = p.Name ?? (p.Move ? s?.Name : null), ClipDepth = p.ClipDepth ?? (p.Move ? s?.ClipDepth : null),
                    Start = frame, Placement = t, StartTied = s != null,
                };
                fresh.Poses.Add(With(pose, p));
                if (s != null) Finish(s, null, fresh);
                on[p.Depth] = fresh;
                Spans.Add(fresh);
                continue;
            }
            if (s == null) continue;
            Reach(s, frame + 1);
            s.Poses[frame - s.Start] = With(s.Poses[frame - s.Start], p);
            s.Moves.Add((frame, t));
            s.Name = p.Name ?? s.Name;
            s.ClipDepth = p.ClipDepth ?? s.ClipDepth;
        }
        frame = Frames;
        foreach (var s in on.Values.ToList()) Finish(s, null, null);
        Spans.RemoveAll(s => s.End <= s.Start);
        foreach (var depth in Spans.GroupBy(s => s.Depth))
        {
            var pins = Pins.GetValueOrDefault(depth.Key, []);
            foreach (var s in depth)
            {
                s.Keys = Recover(s, pins);
                for (int i = 0; i < s.Keys.Count; i++)
                {
                    var (key, to) = (s.Keys[i], i + 1 < s.Keys.Count ? s.Keys[i + 1] : null);
                    key.Stored = new(key.Pose, to?.Pose, key.Tween, key.Ease, [.. s.Poses.GetRange(key.Frame - s.Start, (to?.Frame ?? s.End) - key.Frame)]);
                }
            }
            Pin(depth.Key);
        }
    }

    private void Pin(int depth) => Pins[depth] = [.. Spans.Where(s => s.Depth == depth).SelectMany(s => s.Keys).Select(k => (k.Frame, k.Tween)).OrderBy(k => k.Frame)];

    private static int RemovedDepth(SwfTag t) { int o = t.Kind == SwfTagCode.RemoveObject ? 2 : 0; return t.Body[o] | t.Body[o + 1] << 8; }
    private static SwfPose With(SwfPose pose, SwfPlace p) => new(p.Matrix ?? pose.Matrix, p.ColorTransform ?? pose.Color, p.Ratio ?? pose.Ratio);

    // ---- Finding keyframes -------------------------------------------------------------------------------------------

    private static List<SwfKey> Recover(SwfSpan s, (int Frame, bool Tween)[] pins)
    {
        var poses = s.Poses;
        var keys = new List<SwfKey>();
        int last = poses.Count - 1;
        var stops = pins.Where(p => p.Frame > s.Start && p.Frame < s.End).Select(p => p.Frame - s.Start).Append(0).Distinct().Order().ToList();
        for (int n = 0; n < stops.Count; n++)
        {
            int from = stops[n], to = n + 1 < stops.Count ? stops[n + 1] : -1;
            bool tween = pins.Any(p => p.Frame == s.Start + from && p.Tween);
            if (to < 0) { Find(from, last, true); continue; }
            int still = from;
            while (still < to && poses[still + 1] == poses[from]) still++;
            if (still >= to - 1) Add(from, tween && (still >= to || to == from + 1), 0, null);
            else if (Fit(poses, from, to) is { } fit) Add(from, true, fit.Ease, fit.Pivot);
            else Find(from, to, false);
        }
        return keys;

        void Add(int at, bool tween, float ease, Vector2? pivot) => keys.Add(new SwfKey { Frame = s.Start + at, Pose = poses[at], Tween = tween, Ease = ease, Pivot = pivot });

        // The keys from one frame to another; the one at the end is only added when nothing else will.
        void Find(int i, int end, bool closing)
        {
            while (i < end)
            {
                int still = i;
                while (still < end && poses[still + 1] == poses[i]) still++;
                if (still == end) { Add(i, false, 0, null); return; }
                var (reach, fit) = Reach(i, end);
                if (still > i)
                {
                    var (after, _) = Reach(still, end);
                    // An eased start may round to no movement for a few frames.
                    if (reach <= still + 1 || after >= reach) { Add(i, false, 0, null); i = after > still + 1 ? still : still + 1; continue; }
                }
                Add(i, reach > i + 1, fit.Ease, fit.Pivot);
                i = reach;
            }
            if (closing) Add(i, false, 0, null);
        }

        (int To, (float Ease, Vector2? Pivot) Fit) Reach(int i, int end)
        {
            (int, (float, Vector2?)) best = (i + 1, (0, null));
            for (int j = i + 2, failed = 0; j <= end && failed < 8; j++)
                if (Fit(poses, i, j) is { } fit) { best = (j, fit); failed = 0; }
                else failed++;
            return best;
        }
    }

    private readonly record struct Parts(double X, double Y, double Sx, double Sy, double Ax, double Ay);

    private static Parts Split(SwfMatrix m)
    {
        double sx = Math.Sqrt((double)m.ScaleX * m.ScaleX + (double)m.Skew0 * m.Skew0), sy = Math.Sqrt((double)m.ScaleY * m.ScaleY + (double)m.Skew1 * m.Skew1);
        double ax = Math.Atan2(m.Skew0, m.ScaleX), ay = Math.Atan2(-m.Skew1, m.ScaleY);
        if (sx < 1e-4) ax = ay;
        if (sy < 1e-4) ay = ax;
        return new(m.TranslateX, m.TranslateY, sx, sy, ax, ay);
    }

    private static double Wrap(double a) => a - Math.Round(a / Math.Tau) * Math.Tau;
    private static double Ease(double t, double ease) => t + ease * t * (1 - t);
    private static double Lerp(double a, double b, double s) => a + (b - a) * s;

    /// <summary>The two mirror each other: a tween between them goes through flat, not around.</summary>
    private static bool Mirrored(SwfMatrix a, SwfMatrix b) => a.ToMatrix3x2().GetDeterminant() * b.ToMatrix3x2().GetDeterminant() < 0;

    /// <summary>A pose on the way between two others, as precise as the file keeps it.</summary>
    private static SwfPose Between(SwfPose a, SwfPose b, double s, Vector2? pivot)
    {
        double m11, m12, m21, m22;
        if (Mirrored(a.Matrix, b.Matrix))
        {
            m11 = Lerp(a.Matrix.ScaleX, b.Matrix.ScaleX, s);
            m12 = Lerp(a.Matrix.Skew0, b.Matrix.Skew0, s);
            m21 = Lerp(a.Matrix.Skew1, b.Matrix.Skew1, s);
            m22 = Lerp(a.Matrix.ScaleY, b.Matrix.ScaleY, s);
        }
        else
        {
            Parts p = Split(a.Matrix), q = Split(b.Matrix);
            double turn = Wrap(q.Ax - p.Ax), lean = turn + Wrap(q.Ay - p.Ay - turn);
            double ax = p.Ax + turn * s, ay = p.Ay + lean * s, sx = Lerp(p.Sx, q.Sx, s), sy = Lerp(p.Sy, q.Sy, s);
            (m11, m12, m21, m22) = (Math.Cos(ax) * sx, Math.Sin(ax) * sx, -Math.Sin(ay) * sy, Math.Cos(ay) * sy);
        }
        double x = Lerp(a.Matrix.TranslateX, b.Matrix.TranslateX, s), y = Lerp(a.Matrix.TranslateY, b.Matrix.TranslateY, s);
        if (pivot is { } v)
        {
            x += v.X * (Lerp(a.Matrix.ScaleX, b.Matrix.ScaleX, s) - m11) + v.Y * (Lerp(a.Matrix.Skew1, b.Matrix.Skew1, s) - m21);
            y += v.X * (Lerp(a.Matrix.Skew0, b.Matrix.Skew0, s) - m12) + v.Y * (Lerp(a.Matrix.ScaleY, b.Matrix.ScaleY, s) - m22);
        }
        static float Fixed(double d) => (float)(Math.Round(d * 65536) / 65536);
        int I(int from, int to) => (int)Math.Round(Lerp(from, to, s));
        SwfColorTransform c = a.Color, d = b.Color;
        return new(new SwfMatrix(Fixed(m11), Fixed(m22), Fixed(m12), Fixed(m21), (int)Math.Round(x), (int)Math.Round(y)),
            new(I(c.MulR, d.MulR), I(c.MulG, d.MulG), I(c.MulB, d.MulB), I(c.MulA, d.MulA), I(c.AddR, d.AddR), I(c.AddG, d.AddG), I(c.AddB, d.AddB), I(c.AddA, d.AddA)), I(a.Ratio, b.Ratio));
    }

    private const double ScaleSlack = 0.0025, MoveSlack = 1.6, ColourSlack = 2.1;

    /// <summary>The ease and pivot that explain every frame between two; null when no tween does.</summary>
    private static (float Ease, Vector2? Pivot)? Fit(List<SwfPose> poses, int i, int j)
    {
        SwfPose a = poses[i], b = poses[j];
        int n = j - i;
        Parts p = Split(a.Matrix), q = Split(b.Matrix);
        double turn = Wrap(q.Ax - p.Ax);
        bool turns = Math.Abs(turn) > 0.01 && !Mirrored(a.Matrix, b.Matrix);

        // How far along each frame is, by what changes most for how finely it is stored.
        Func<SwfPose, double>? by = null;
        double best = 0;
        void Try(Func<SwfPose, double> value, double slack) { double d = Math.Abs(value(b) - value(a)) / slack; if (d > best) (best, by) = (d, value); }
        if (turns) Try(o => Wrap(Split(o.Matrix).Ax - p.Ax), ScaleSlack);
        else
        {
            Try(o => o.Matrix.TranslateX, MoveSlack);
            Try(o => o.Matrix.TranslateY, MoveSlack);
            Try(o => o.Matrix.ScaleX, ScaleSlack);
            Try(o => o.Matrix.ScaleY, ScaleSlack);
            Try(o => o.Matrix.Skew0, ScaleSlack);
            Try(o => o.Matrix.Skew1, ScaleSlack);
        }
        Try(o => o.Color.MulA, ColourSlack);
        Try(o => o.Color.MulR, ColourSlack);
        Try(o => o.Color.MulG, ColourSlack);
        Try(o => o.Color.MulB, ColourSlack);
        Try(o => o.Color.AddA, ColourSlack);
        Try(o => o.Color.AddR, ColourSlack);
        Try(o => o.Color.AddG, ColourSlack);
        Try(o => o.Color.AddB, ColourSlack);
        Try(o => o.Ratio, 1);
        if (by == null) return null;
        double v0 = by(a), range = by(b) - v0, top = 0, bottom = 0;
        for (int f = 1; f < n; f++)
        {
            double t = f / (double)n, g = t * (1 - t);
            top += ((by(poses[i + f]) - v0) / range - t) * g;
            bottom += g * g;
        }
        float ease = (float)Math.Clamp(top / bottom, -1, 1);
        if (Test(0) is { } straight) return straight;
        return Test(ease);

        (float, Vector2?)? Test(float e)
        {
            var pivot = turns ? Pivot(e) : null;
            for (int f = 1; f < n; f++)
                if (!Close(poses[i + f], Between(a, b, Ease(f / (double)n, e), pivot))) return null;
            return (e, pivot);
        }

        // The point that goes straight while the rest turns around it: least squares over the frames between.
        Vector2? Pivot(float e)
        {
            double xx = 0, xy = 0, yy = 0, rx = 0, ry = 0;
            for (int f = 1; f < n; f++)
            {
                double s = Ease(f / (double)n, e);
                SwfMatrix m = poses[i + f].Matrix, l = a.Matrix, r = b.Matrix;
                double c11 = Lerp(l.ScaleX, r.ScaleX, s) - m.ScaleX, c21 = Lerp(l.Skew1, r.Skew1, s) - m.Skew1, c12 = Lerp(l.Skew0, r.Skew0, s) - m.Skew0, c22 = Lerp(l.ScaleY, r.ScaleY, s) - m.ScaleY;
                double dx = m.TranslateX - Lerp(l.TranslateX, r.TranslateX, s), dy = m.TranslateY - Lerp(l.TranslateY, r.TranslateY, s);
                xx += c11 * c11 + c12 * c12;
                xy += c11 * c21 + c12 * c22;
                yy += c21 * c21 + c22 * c22;
                rx += c11 * dx + c12 * dy;
                ry += c21 * dx + c22 * dy;
            }
            double det = xx * yy - xy * xy;
            // Too little of a turn to tell.
            if (det < 1e-9) return null;
            var at = new Vector2((float)((rx * yy - ry * xy) / det), (float)((ry * xx - rx * xy) / det));
            return at.Length() < 200000 ? at : null;
        }
    }

    private static bool Close(SwfPose a, SwfPose b)
    {
        SwfMatrix m = a.Matrix, n = b.Matrix;
        SwfColorTransform c = a.Color, d = b.Color;
        return Math.Abs(m.TranslateX - n.TranslateX) <= MoveSlack && Math.Abs(m.TranslateY - n.TranslateY) <= MoveSlack
            && Math.Abs(m.ScaleX - n.ScaleX) <= ScaleSlack && Math.Abs(m.ScaleY - n.ScaleY) <= ScaleSlack && Math.Abs(m.Skew0 - n.Skew0) <= ScaleSlack && Math.Abs(m.Skew1 - n.Skew1) <= ScaleSlack
            && Math.Abs(c.MulR - d.MulR) <= ColourSlack && Math.Abs(c.MulG - d.MulG) <= ColourSlack && Math.Abs(c.MulB - d.MulB) <= ColourSlack && Math.Abs(c.MulA - d.MulA) <= ColourSlack
            && Math.Abs(c.AddR - d.AddR) <= ColourSlack && Math.Abs(c.AddG - d.AddG) <= ColourSlack && Math.Abs(c.AddB - d.AddB) <= ColourSlack && Math.Abs(c.AddA - d.AddA) <= ColourSlack
            && Math.Abs(a.Ratio - b.Ratio) <= 1;
    }

    // ---- Keyframes ----------------------------------------------------------------------------------------------------

    /// <summary>Changes an object as it is on a frame: its keyframe there or the one it stays from, or in the middle of a
    /// tween a new one.</summary>
    /// <param name="centre">What it turns around when a tween starts turning it, in its own space.</param>
    public void SetPose(SwfSpan s, int frame, Func<SwfPose, SwfPose> change, Vector2? centre = null)
    {
        var key = s.KeyAt(frame);
        if (key.Frame != frame && key.Tween) key = Insert(s, frame);
        key.Pose = change(key.Pose);
        Write(s, centre);
    }

    /// <summary>Adds a keyframe where there is none; the object moves to it from the one before.</summary>
    public void AddKey(SwfSpan s, int frame)
    {
        if (frame < s.Start || frame >= s.End || s.Keys.Any(k => k.Frame == frame)) return;
        Insert(s, frame);
        Write(s, null);
    }

    private static SwfKey Insert(SwfSpan s, int frame)
    {
        int at = s.Keys.FindLastIndex(k => k.Frame < frame);
        var before = s.Keys[at];
        var key = new SwfKey { Frame = frame, Pose = s.Poses[frame - s.Start], Pivot = before.Pivot };
        if (before.Tween && at + 1 < s.Keys.Count)
        {
            // Both halves together go as the whole did.
            float u = (frame - before.Frame) / (float)(s.Keys[at + 1].Frame - before.Frame), e = before.Ease, first = u + e * u * (1 - u);
            key.Tween = true;
            key.Ease = first < 1 ? Math.Clamp(e * (1 - u) * (1 - u) / (1 - first), -1, 1) : 0;
            before.Ease = first > 0 ? Math.Clamp(e * u * u / first, -1, 1) : 0;
        }
        else (before.Tween, before.Ease, before.Pivot, key.Pivot) = (true, 0, null, null);
        s.Keys.Insert(at + 1, key);
        return key;
    }

    /// <summary>Takes a keyframe away, not an object's first.</summary>
    public void RemoveKey(SwfSpan s, int frame)
    {
        int at = s.Keys.FindIndex(k => k.Frame == frame);
        if (at < 1) return;
        if (at == s.Keys.Count - 1) s.Keys[at - 1].Tween = false;
        else s.Keys[at - 1].Tween |= s.Keys[at].Tween;
        s.Keys.RemoveAt(at);
        Write(s, null);
    }

    /// <summary>The frames a keyframe can go to: between its neighbours. An object's first one takes its start along.</summary>
    public (int From, int To) Room(SwfSpan s, int frame)
    {
        int at = s.Keys.FindIndex(k => k.Frame == frame);
        if (at < 0 || at == 0 && s.StartTied) return (frame, frame);
        int from = at > 0 ? s.Keys[at - 1].Frame + 1 : Spans.Where(o => o.Depth == s.Depth && o.End <= s.Start).Select(o => o.End).DefaultIfEmpty(0).Max();
        return (from, (at + 1 < s.Keys.Count ? s.Keys[at + 1].Frame : s.End) - 1);
    }

    public int MoveKey(SwfSpan s, int frame, int to)
    {
        var (from, until) = Room(s, frame);
        to = Math.Clamp(to, from, until);
        if (to == frame) return frame;
        s.Keys.Find(k => k.Frame == frame)!.Frame = to;
        Write(s, null);
        return to;
    }

    /// <summary>The first frames without the object it can have.</summary>
    public (int From, int To) EndRoom(SwfSpan s) =>
        s.EndTied ? (s.End, s.End) : (s.Keys[^1].Frame + 1, Spans.Where(o => o.Depth == s.Depth && o.Start >= s.End).Select(o => o.Start).DefaultIfEmpty(Frames).Min());

    public void SetEnd(SwfSpan s, int end)
    {
        var (from, to) = EndRoom(s);
        end = Math.Clamp(end, from, to);
        if (end == s.End) return;
        s.End = end;
        Write(s, null);
    }

    public void SetTween(SwfSpan s, SwfKey key, bool tween, float ease, Vector2? centre)
    {
        key.Tween = tween;
        key.Ease = Math.Clamp(ease, -1, 1);
        Write(s, centre);
    }

    // ---- Writing ----------------------------------------------------------------------------------------------------------

    /// <summary>Writes an object's keyframes back as the moves of every frame, touching only the frames that change.</summary>
    private void Write(SwfSpan s, Vector2? centre)
    {
        if (s.Next is { } next && SwfPlace.Parse(next.Placement) is { Move: true } follows && next.Poses.Count > 0)
        {
            // It starts from where this one ends unless told otherwise.
            follows.Matrix ??= next.Poses[0].Matrix;
            follows.ColorTransform ??= next.Poses[0].Color;
            follows.WriteInto(next.Placement);
        }
        s.Start = s.Keys[0].Frame;
        var poses = new List<SwfPose>();
        for (int i = 0; i < s.Keys.Count; i++)
        {
            var key = s.Keys[i];
            int until = i + 1 < s.Keys.Count ? s.Keys[i + 1].Frame : s.End;
            var to = i + 1 < s.Keys.Count ? s.Keys[i + 1] : null;
            var pivot = key.Pivot ?? centre;
            // As stored where neither end changed, rather than nearly so.
            if (key.Stored is { } stored && stored.From == key.Pose && stored.To == to?.Pose && stored.Tween == key.Tween && stored.Ease == key.Ease && (stored.Poses.Length == until - key.Frame || !key.Tween && stored.Poses.All(o => o == key.Pose)))
            {
                for (int f = 0; f < until - key.Frame; f++) poses.Add(stored.Poses[Math.Min(f, stored.Poses.Length - 1)]);
                continue;
            }
            for (int f = key.Frame; f < until; f++)
                poses.Add(key.Tween && to != null ? Between(key.Pose, to.Pose, Ease((f - key.Frame) / (double)(until - key.Frame), key.Ease), pivot) : key.Pose);
        }

        // The tags that put it there and took it off.
        if (FrameOf(s.Placement) != s.Start)
        {
            Tags.Remove(s.Placement);
            Tags.Insert(SwfLibrary.FrameEnd(Tags, s.Start), s.Placement);
        }
        if (s.Next == null)
        {
            if (s.Removal != null && FrameOf(s.Removal) != s.End) { Tags.Remove(s.Removal); s.Removal = null; }
            if (s.Removal == null && s.End < Frames)
                Tags.Insert(s.End == 0 ? 0 : SwfLibrary.FrameEnd(Tags, s.End - 1) + 1, s.Removal = new SwfTag { Code = (int)SwfTagCode.RemoveObject2, Body = [(byte)s.Depth, (byte)(s.Depth >> 8)] });
        }

        var pose = poses[0];
        var place = SwfPlace.Parse(s.Placement);
        // Before, for what a placement leaves out.
        var bare = place.Move && s.StartTied ? s.Poses[0] : new SwfPose(SwfMatrix.Identity, SwfColorTransform.Identity, 0);
        if (With(bare, place) != pose)
        {
            if ((place.Matrix ?? bare.Matrix) != pose.Matrix) place.Matrix = pose.Matrix;
            if ((place.ColorTransform ?? bare.Color) != pose.Color) place.ColorTransform = pose.Color;
            if ((place.Ratio ?? bare.Ratio) != pose.Ratio) place.Ratio = pose.Ratio;
            place.WriteInto(s.Placement);
        }
        var moves = s.Moves.ToLookup(m => m.Frame, m => m.Tag);
        foreach (var (f, tag) in s.Moves) if (f < s.Start || f >= s.End) Tags.Remove(tag);
        for (int f = s.Start; f < s.End; f++)
        {
            var wanted = poses[f - s.Start];
            foreach (var tag in moves[f])
            {
                var p = SwfPlace.Parse(tag);
                if (With(pose, p) != wanted)
                {
                    p.Matrix = pose.Matrix != wanted.Matrix ? wanted.Matrix : null;
                    p.ColorTransform = pose.Color != wanted.Color ? wanted.Color : null;
                    p.Ratio = pose.Ratio != wanted.Ratio ? wanted.Ratio : null;
                    if (p.Matrix == null && p.ColorTransform == null && p.Ratio == null && p.CharacterId == null && p.Name == null && p.ClipDepth == null && p.ClassName == null && !p.HasClipActions && p.Flags3 == 0) { Tags.Remove(tag); continue; }
                    p.WriteInto(tag);
                }
                pose = wanted;
            }
            if (pose == wanted) continue;
            var move = new SwfPlace { Move = true, Depth = s.Depth };
            if (pose.Matrix != wanted.Matrix) move.Matrix = wanted.Matrix;
            if (pose.Color != wanted.Color) move.ColorTransform = wanted.Color;
            if (pose.Ratio != wanted.Ratio) move.Ratio = wanted.Ratio;
            Tags.Insert(SwfLibrary.FrameEnd(Tags, f), move.ToTag());
            pose = wanted;
        }
        Pin(s.Depth);
        Read();
    }

    private int FrameOf(SwfTag tag)
    {
        int frame = 0;
        foreach (var t in Tags) { if (ReferenceEquals(t, tag)) return frame; if (t.Kind == SwfTagCode.ShowFrame) frame++; }
        return -1;
    }

    // ---- Frames --------------------------------------------------------------------------------------------------------------

    /// <summary>Makes a frame last one more: what comes after moves along, tweens across it stretch.</summary>
    public void InsertFrame(int frame)
    {
        var keys = Spans.Select(s => (s.Depth, Start: s.Start > frame ? s.Start + 1 : s.Start, s.Keys)).ToList();
        Tags.Insert(SwfLibrary.FrameEnd(Tags, frame) + 1, new SwfTag { Code = (int)SwfTagCode.ShowFrame });
        foreach (int depth in Pins.Keys.ToList()) Pins[depth] = [.. Pins[depth].Select(p => p.Frame > frame ? (p.Frame + 1, p.Tween) : p)];
        foreach (var (_, _, all) in keys) foreach (var k in all) if (k.Frame > frame) k.Frame++;
        Restretch(keys);
    }

    /// <summary>Takes a frame out: what starts on it starts on the next one, the timeline's last goes with all it does.</summary>
    public void RemoveFrame(int frame)
    {
        if (Frames < 2) return;
        if (frame >= Frames - 1)
        {
            int end = SwfLibrary.FrameEnd(Tags, frame), start = end;
            while (start > 0 && Tags[start - 1].Kind != SwfTagCode.ShowFrame) start--;
            for (int i = end; i >= start; i--)
                if (SwfPlace.IsPlace(Tags[i]) || Tags[i].Kind is SwfTagCode.ShowFrame or SwfTagCode.RemoveObject or SwfTagCode.RemoveObject2 or SwfTagCode.DoAction or SwfTagCode.FrameLabel) Tags.RemoveAt(i);
            Read();
            return;
        }
        var keys = new List<(int Depth, int Start, List<SwfKey> Keys)>();
        foreach (var s in Spans)
        {
            // Gone with its only frame.
            if (s.Start == frame && s.End == frame + 1)
            {
                if (s.Next != null || s.StartTied) continue;
                Tags.Remove(s.Placement);
                foreach (var (_, tag) in s.Moves) Tags.Remove(tag);
                if (s.Removal != null) Tags.Remove(s.Removal);
                continue;
            }
            if (s.Keys.Any(k => k.Frame == frame + 1)) s.Keys.RemoveAll(k => k.Frame == frame);
            foreach (var k in s.Keys) if (k.Frame > frame) k.Frame--;
            keys.Add((s.Depth, s.Start > frame ? s.Start - 1 : s.Start, s.Keys));
        }
        Tags.RemoveAt(SwfLibrary.FrameEnd(Tags, frame));
        foreach (int depth in Pins.Keys.ToList())
            Pins[depth] = [.. Pins[depth].Where(p => p.Frame != frame || !Pins[depth].Any(o => o.Frame == frame + 1)).Select(p => p.Frame > frame ? (p.Frame - 1, p.Tween) : p)];
        Restretch(keys);
    }

    private void Restretch(List<(int Depth, int Start, List<SwfKey> Keys)> all)
    {
        Read();
        foreach (var (depth, start, keys) in all)
        {
            if (!keys.Any(k => k.Tween) || Spans.Find(s => s.Depth == depth && s.Start == start) is not { } s || keys[0].Frame != start || keys[^1].Frame >= s.End) continue;
            s.Keys = keys;
            Write(s, null);
        }
    }

    public string? Label(int frame) => SwfLibrary.Labels(Tags).Where(l => l.Frame == frame).Select(l => l.Label).FirstOrDefault();

    /// <summary>Names a frame, for gotoAndPlay; null or empty takes the name away.</summary>
    public void SetLabel(int frame, string? label)
    {
        int end = SwfLibrary.FrameEnd(Tags, frame), at = end;
        while (at > 0 && Tags[at - 1].Kind != SwfTagCode.ShowFrame) at--;
        for (int i = end - 1; i >= at; i--) if (Tags[i].Kind == SwfTagCode.FrameLabel) { Tags.RemoveAt(i); end--; }
        if (string.IsNullOrWhiteSpace(label)) return;
        var w = new SwfWriter();
        w.CString(label);
        Tags.Insert(end, new SwfTag { Code = (int)SwfTagCode.FrameLabel, Body = w.ToArray() });
    }
}

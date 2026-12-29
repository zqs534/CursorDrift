using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using CursorDrift.Physics;

namespace CursorDrift.Overlay;

// All geometry is expressed in desktop pixels. Pens, including the opacity
// ramps, are immutable and shared by every display.
internal static class EffectPainter
{
    private const int Levels = 48;
    private static readonly Pen[][] Ice = Ribbon(0x2463ff, 0x41e7ff);
    private static readonly Pen[][] Spring = Ribbon(0x7234e8, 0xf09aff);
    private static readonly Pen[][] Gravity = Ribbon(0xff3658, 0xffac46);
    private static readonly Pen[] Wire =
    [
        Stroke(0x442469, 0.42, 4.6), Stroke(0xc57aff, 0.9, 2.5),
        Stroke(0xfffaff, 1, 1.05)
    ];
    private static readonly Pen[] Fire = Ramp(t => Stroke(Mix(0xff531e, 0xffed97, t), t, 0.8 + 1.6 * t));
    private static readonly Pen[] FireGlow = Ramp(t => Stroke(0xff7718, t * 0.32, 1.8 + 3 * t));
    private static readonly Brush Flash = Halo(0xfffaac, 0xff6c00);
    private static readonly Brush Target = Halo(0xffddff, 0x8100ff);
    private static readonly Brush WellHalo = Halo(0x8864ff, 0x261a5e);
    private static readonly Brush WellCore = Solid(0x080b14, 0.90);
    private static readonly Brush WellMote = Solid(0xdcf6ff, 0.85);
    private static readonly Pen WellPhotonRing = Stroke(0xf2e6ff, 0.86, 1.1);
    private static readonly Pen WellArcOuter = Stroke(0xa88cff, 0.60, 1.5);
    private static readonly Pen WellArcInner = Stroke(0x5be0ff, 0.40, 1.1);
    private static readonly Brush WhiteHalo = Halo(0xffd27d, 0xff7b29);
    private static readonly Brush WhiteCore = Solid(0xfff8e8, 0.92);
    private static readonly Pen WhiteRim = Stroke(0xffd68a, 0.90, 1.4);
    private static readonly Pen WhiteWave = Stroke(0xffca7a, 0.56, 1.2);
    private static readonly Pen OrbitRing = Stroke(0x7beeff, 0.72, 1.3);
    private static readonly Brush OrbitLabel = Solid(0xe6f8ff, 0.90);
    private static readonly Brush ComboText = Solid(0xdcf8ff, 0.95);
    private static readonly Brush ComboPill = Solid(0x111728, 0.58);
    private static readonly Pen ComboBorder = Stroke(0x41e7ff, 0.52, 0.9);
    private static readonly Typeface HudTypeface = new("Consolas");
    private static readonly Pen[] EdgeRim = Ramp(t => Stroke(0x5de8ff, t * 0.24, 1.6));
    private static readonly Pen[] EdgeGlow = Ramp(t => Stroke(0x41e7ff, t * 0.46, 5.5 + 3.5 * t));
    private static readonly Pen[] EdgeCore = Ramp(t => Stroke(0xfff4cf, t * 0.95, 1.4 + 1.2 * t));
    private static readonly Brush PortalBlueHalo = Halo(0x68ebff, 0x165cd8);
    private static readonly Brush PortalBlueCore = Solid(0x07182c, 0.28);
    private static readonly Pen PortalBlueRim = Stroke(0x7beeff, 0.88, 1.8);
    private static readonly Pen PortalBlueArcOuter = Stroke(0x3baeff, 0.65, 1.5);
    private static readonly Pen PortalBlueArcInner = Stroke(0xbcf6ff, 0.55, 1.0);
    private static readonly Brush PortalBlueMote = Solid(0xdbf8ff, 0.90);
    private static readonly Pen PortalBlueRipple = Stroke(0x68ebff, 0.78, 1.7);
    private static readonly Brush PortalOrangeHalo = Halo(0xffd274, 0xd85312);
    private static readonly Brush PortalOrangeCore = Solid(0x281006, 0.28);
    private static readonly Pen PortalOrangeRim = Stroke(0xffc970, 0.88, 1.8);
    private static readonly Pen PortalOrangeArcOuter = Stroke(0xff7f2e, 0.65, 1.5);
    private static readonly Pen PortalOrangeArcInner = Stroke(0xfff0c8, 0.55, 1.0);
    private static readonly Brush PortalOrangeMote = Solid(0xfff2d2, 0.90);
    private static readonly Pen PortalOrangeRipple = Stroke(0xffa04d, 0.78, 1.7);
    private static readonly Pen[] CrackGlow = Ramp(t => Stroke(0xbbeeff, t * 0.24, 2.3));
    private static readonly Pen[] CrackPrimary = Ramp(t => Stroke(0xf4fbff, t * 0.68, 1.05));
    private static readonly Pen[] CrackSecondary = Ramp(t => Stroke(0xe2f5ff, t * 0.50, 0.7));
    private static readonly Pen[] TypePulsePens = Ramp(t => Stroke(0x82eaff, t * 0.32, 1.05));

    private static readonly Brush[] MoonHalos =
        [Halo(0x91fcff, 0x208eff), Halo(0xf1aaff, 0x8228fc), Halo(0xffe985, 0xff7230)];
    private static readonly Pen[] MoonTails =
        [Stroke(0x66eaff, 0.68, 2), Stroke(0xd48cff, 0.68, 2), Stroke(0xffbc68, 0.68, 2)];

    private static void DrawSatellite(DrawingContext dc, Satellite body, int index)
    {
        var p = PointAt(body.Position);
        var tail = body.Velocity * (23f / (245f + body.Velocity.Length()));
        dc.DrawLine(MoonTails[index], PointAt(body.Position - tail), p);
        dc.DrawEllipse(MoonHalos[index], null, p, 13, 13);
        dc.DrawEllipse(Brushes.White, MoonTails[index], p, 2.4, 2.4);
    }

    internal static void Draw(DrawingContext dc, EffectScene scene, double now)
    {
        if (scene.Sandbox.Board is { Enabled: true } board)
            foreach (var piece in board.Pieces)
                SandboxPainter.DrawPiece(dc, piece.Shape(scene.Sandbox.Seconds));
        DrawForeground(dc, scene, now);
    }

    internal static void DrawForeground(DrawingContext dc, EffectScene scene, double now)
    {
        SandboxPainter.DrawDraft(dc, scene.Sandbox);
        foreach (ref readonly GlassCrack crack in scene.GlassCracks)
            DrawGlassCrack(dc, crack, now);
        foreach (ref readonly GravityWell well in scene.Wells)
            DrawGravityWell(dc, well, now);
        if (scene.Portals.Blue is { } blue)
            DrawPortal(dc, blue, scene.Portals.Radius, now);
        if (scene.Portals.Orange is { } orange)
            DrawPortal(dc, orange, scene.Portals.Radius, now);
        foreach (ref readonly PortalRipple ripple in scene.PortalRipples)
            DrawPortalRipple(dc, ripple, now);
        foreach (ref readonly EdgeFlash flash in scene.EdgeFlashes)
            DrawEdgeFlash(dc, flash, now);
        foreach (ref readonly TypePulseRing ring in scene.TypePulseRings)
            DrawTypePulseRing(dc, ring, now);
        if (!scene.Trail.IsEmpty)
        {
            var palette = scene.Kind switch
            {
                ModeKind.SpringCursor => Spring,
                ModeKind.GravityBounce => Gravity,
                _ => Ice
            };
            DrawTrail(dc, scene.Trail, palette, now, scene.TrailBoost);
        }
        if (scene.Satellites is { } moons)
        {
            DrawSatellite(dc, moons.Cyan, 0);
            DrawSatellite(dc, moons.Violet, 1);
            DrawSatellite(dc, moons.Gold, 2);
        }
        if (scene.Anchor is { } hand) DrawWire(dc, scene.Position, hand);
        foreach (ref readonly Spark spark in scene.Sparks) DrawSpark(dc, spark, now);
        foreach (ref readonly OrbitCue cue in scene.OrbitCues) DrawOrbitCue(dc, cue, now);
        if (scene.TryGetCombo(now, out var combo)) DrawComboBadge(dc, combo);
    }

    private static void DrawPortal(DrawingContext dc, in PortalNode portal, float radius, double now)
    {
        double age = Math.Max(0.0, now - portal.BirthTime);
        double birth = Math.Clamp(age / 0.22, 0.0, 1.0);
        double scale = 0.28 + 0.72 * (1.0 - Math.Pow(1.0 - birth, 3.0));
        double r = Math.Clamp(radius, PortalTransit.MinRadius, PortalTransit.MaxRadius) * scale;
        double angle = age * (portal.Kind == PortalKind.Blue ? 58.0 : -58.0);
        Point center = PointAt(portal.Position);

        bool blue = portal.Kind == PortalKind.Blue;
        var halo = blue ? PortalBlueHalo : PortalOrangeHalo;
        var core = blue ? PortalBlueCore : PortalOrangeCore;
        var rim = blue ? PortalBlueRim : PortalOrangeRim;
        var arcOuter = blue ? PortalBlueArcOuter : PortalOrangeArcOuter;
        var arcInner = blue ? PortalBlueArcInner : PortalOrangeArcInner;
        var mote = blue ? PortalBlueMote : PortalOrangeMote;

        dc.PushOpacity(0.32 + 0.68 * birth);
        dc.DrawEllipse(halo, null, center, r * 1.38, r * 1.38);
        dc.DrawEllipse(core, rim, center, r, r);

        dc.PushTransform(new RotateTransform(angle, center.X, center.Y));
        dc.DrawEllipse(null, arcOuter, center, r * 0.90, r * 0.64);
        dc.Pop();

        dc.PushTransform(new RotateTransform(-angle * 1.35 + 48.0, center.X, center.Y));
        dc.DrawEllipse(null, arcInner, center, r * 0.74, r * 0.48);
        dc.Pop();

        for (int i = 0; i < 2; i++)
        {
            double theta = age * (blue ? 2.8 : -2.8) + i * Math.PI;
            double mx = center.X + Math.Cos(theta) * r * 0.94;
            double my = center.Y + Math.Sin(theta) * r * 0.94;
            dc.DrawEllipse(mote, null, new Point(mx, my), 1.8, 1.8);
        }
        dc.Pop();
    }

    private static void DrawPortalRipple(DrawingContext dc, in PortalRipple ripple, double now)
    {
        double t = Math.Clamp((now - ripple.Birth) / ripple.Lifetime, 0.0, 1.0);
        double fade = (1.0 - t) * (1.0 - t);
        if (fade <= 0.01) return;

        double r = ripple.Radius * (0.95 + 0.85 * (1.0 - (1.0 - t) * (1.0 - t)));
        var entryPen = ripple.EntryKind == PortalKind.Blue ? PortalBlueRipple : PortalOrangeRipple;
        var exitPen = ripple.EntryKind == PortalKind.Blue ? PortalOrangeRipple : PortalBlueRipple;
        dc.PushOpacity(fade * 0.85);
        dc.DrawEllipse(null, entryPen, PointAt(ripple.Entry), r, r);
        dc.DrawEllipse(null, exitPen, PointAt(ripple.Exit), r, r);
        dc.Pop();
    }

    private static void DrawGlassCrack(DrawingContext dc, in GlassCrack crack, double now)
    {
        float reach = crack.VisibleReach(now);
        float opacity = crack.Opacity(now);
        if (reach <= 0.01f || opacity <= 0.01f) return;

        int glowLevel = Index(opacity);
        int primaryLevel = Index(opacity);
        int secondaryLevel = Index(opacity);
        foreach (ref readonly var seg in crack.Segments)
        {
            if (reach <= seg.NormalizedStart) continue;
            Vector2 end = seg.End;
            if (reach < seg.NormalizedEnd)
            {
                float span = seg.NormalizedEnd - seg.NormalizedStart;
                float u = span > 1e-5f ? Math.Clamp((reach - seg.NormalizedStart) / span, 0f, 1f) : 0f;
                end = Vector2.Lerp(seg.Start, seg.End, u);
            }
            Point p0 = PointAt(seg.Start);
            Point p1 = PointAt(end);
            if (seg.IsPrimary)
            {
                dc.DrawLine(CrackGlow[glowLevel], p0, p1);
                dc.DrawLine(CrackPrimary[primaryLevel], p0, p1);
            }
            else
            {
                dc.DrawLine(CrackSecondary[secondaryLevel], p0, p1);
            }
        }
    }

    private static void DrawTypePulseRing(DrawingContext dc, in TypePulseRing ring, double now)
    {
        float t = Math.Clamp((float)((now - ring.Birth) / ring.Lifetime), 0f, 1f);
        float fade = (1f - t) * (1f - t);
        if (fade <= 0.01f) return;

        float ease = 1f - (1f - t) * (1f - t);
        double r = 8.0 + (26.0 + 14.0 * Math.Clamp(ring.Intensity, 0f, 1f)) * ease;
        float strength = fade * (0.55f + 0.45f * Math.Clamp(ring.Intensity, 0f, 1f));
        dc.DrawEllipse(null, TypePulsePens[Index(strength)], PointAt(ring.Position), r, r);
    }

    private static void DrawGravityWell(DrawingContext dc, in GravityWell well, double now)
    {
        double age = Math.Max(0.0, now - well.BirthTime);
        double birth = Math.Clamp(age / 0.25, 0.0, 1.0);
        double scale = 0.25 + 0.75 * (1.0 - Math.Pow(1.0 - birth, 3.0));
        double angle = age * 46.0;
        Point center = PointAt(well.Position);

        if (well.IsRepulsive)
        {
            dc.PushOpacity(0.28 + 0.72 * birth);
            dc.DrawEllipse(WhiteHalo, null, center, 44 * scale, 44 * scale);
            for (int k = 0; k < 2; k++)
            {
                double phase = (age * 0.85 + k * 0.5) % 1.0;
                double r = (10.0 + 30.0 * phase) * scale;
                dc.PushOpacity((1.0 - phase) * 0.65);
                dc.DrawEllipse(null, WhiteWave, center, r, r);
                dc.Pop();
            }
            dc.DrawEllipse(WhiteCore, WhiteRim, center, 9.0 * scale, 9.0 * scale);
            dc.Pop();
            return;
        }

        dc.PushOpacity(0.30 + 0.70 * birth);
        dc.DrawEllipse(WellHalo, null, center, 44 * scale, 44 * scale);

        dc.PushTransform(new RotateTransform(angle * 0.65, center.X, center.Y));
        dc.DrawEllipse(null, WellArcOuter, center, 25 * scale, 10.5 * scale);
        dc.Pop();

        dc.PushTransform(new RotateTransform(-angle * 1.1 + 52.0, center.X, center.Y));
        dc.DrawEllipse(null, WellArcInner, center, 21 * scale, 8.5 * scale);
        dc.Pop();

        for (int i = 0; i < 3; i++)
        {
            double theta = age * 2.4 + i * (Math.PI * 2.0 / 3.0);
            double mx = center.X + Math.Cos(theta) * 28.0 * scale;
            double my = center.Y + Math.Sin(theta) * 14.0 * scale;
            dc.DrawEllipse(WellMote, null, new Point(mx, my), 1.4, 1.4);
        }

        dc.DrawEllipse(WellCore, WellPhotonRing, center, 9.5 * scale, 9.5 * scale);
        dc.Pop();
    }

    private static void DrawOrbitCue(DrawingContext dc, in OrbitCue cue, double now)
    {
        double t = Math.Clamp((now - cue.Birth) / cue.Lifetime, 0.0, 1.0);
        double fade = (1.0 - t) * (1.0 - t);
        if (fade <= 0.01) return;

        Point center = PointAt(cue.Position);
        double radius = 14.0 + 22.0 * (1.0 - (1.0 - t) * (1.0 - t));
        dc.PushOpacity(0.72 * fade);
        dc.DrawEllipse(null, OrbitRing, center, radius, radius);
        var label = new FormattedText("ORBIT", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            HudTypeface, 10, OrbitLabel, 1);
        dc.DrawText(label, new Point(center.X - label.Width * 0.5, center.Y - radius - label.Height - 2));
        dc.Pop();
    }

    private static void DrawComboBadge(DrawingContext dc, in ComboBadge badge)
    {
        var text = new FormattedText($"x{badge.Count}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            HudTypeface, 13 * badge.Scale, ComboText, 1);
        double x = badge.Anchor.X + 12;
        double y = badge.Anchor.Y - 26;
        var rect = new Rect(x - 6, y - 2, text.Width + 12, text.Height + 4);
        dc.PushOpacity(badge.Opacity);
        dc.DrawRoundedRectangle(ComboPill, ComboBorder, rect, 6, 6);
        dc.DrawText(text, new Point(x, y));
        dc.Pop();
    }

    private static void DrawEdgeFlash(DrawingContext dc, in EdgeFlash flash, double now)
    {
        float age = MathF.Max(0f, (float)(now - flash.Birth));
        float left = Math.Clamp(1f - age / flash.Lifetime, 0f, 1f);
        float fade = left * left;
        if (fade <= 0f) return;

        Vector2 delta = flash.End - flash.Start;
        float edgeLen = delta.Length();
        if (edgeLen < 1f) return;

        int rimLevel = Index(fade * (0.45f + 0.55f * flash.Strength));
        dc.DrawLine(EdgeRim[rimLevel], PointAt(flash.Start), PointAt(flash.End));

        Vector2 dir = delta / edgeLen;
        float contactDist = Math.Clamp(Vector2.Dot(flash.Contact - flash.Start, dir), 0f, edgeLen);
        float halfSpan = MathF.Min(edgeLen * 0.5f, (110f + 220f * flash.Strength) * 0.5f);
        float segStart = MathF.Max(0f, contactDist - halfSpan);
        float segEnd = MathF.Min(edgeLen, contactDist + halfSpan);
        Point p0 = PointAt(flash.Start + dir * segStart);
        Point p1 = PointAt(flash.Start + dir * segEnd);

        int level = Index(fade * (0.6f + 0.4f * flash.Strength));
        dc.DrawLine(EdgeGlow[level], p0, p1);
        dc.DrawLine(EdgeCore[level], p0, p1);
    }

    private static void DrawTrail(DrawingContext dc, ReadOnlySpan<MotionSample> trail,
        Pen[][] palette, double now, float trailBoost = 0f)
    {
        const float maxLength = 360;
        foreach (var layer in palette)
        {
            float distance = 0;
            for (int i = trail.Length - 1; i >= 0 && distance < maxLength; i--)
            {
                ref readonly var segment = ref trail[i];
                float length = Vector2.Distance(segment.From, segment.To);
                float energy = Math.Clamp((segment.Speed - 160) / 2400 + trailBoost * 0.35f, 0, 1);
                float age = (float)(now - segment.Time);
                int slices = Math.Clamp((int)MathF.Ceiling(length / 9), 1, 8);
                Vector2 from = segment.To;
                for (int k = 1; k <= slices && distance < maxLength; k++)
                {
                    float u = (float)k / slices;
                    Vector2 to = Vector2.Lerp(segment.To, segment.From, u);
                    float fade = 1 - (age + u * (float)FixedStepClock.Step) / EffectScene.TrailLifetime;
                    float strength = MathF.Min(fade, 1 - distance / maxLength) * MathF.Sqrt(energy);
                    if (strength > 0)
                        dc.DrawLine(layer[Index(strength)], PointAt(from), PointAt(to));
                    distance += length / slices;
                    from = to;
                }
            }
        }
    }

    private static void DrawWire(DrawingContext dc, Vector2 cursor, Vector2 hand)
    {
        float length = Vector2.Distance(cursor, hand);
        var along = (hand - cursor) / length;
        var across = new Vector2(-along.Y, along.X);
        float lead = MathF.Min(length * 0.28f, 11);
        const int turns = 9;
        float pitch = (length - 2 * lead) / turns;
        float amplitude = Math.Clamp((length - 58) * 0.067f, 0, 6);
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(PointAt(cursor), false, false);
            Vector2 start = cursor + along * lead;
            g.LineTo(PointAt(start), true, true);
            if (amplitude > 0)
            {
                for (int i = 0; i < turns * 2; i++)
                {
                    Vector2 end = start + along * (pitch * 0.5f);
                    Vector2 lift = across * (amplitude * (i % 2 == 0 ? 1.33f : -1.33f));
                    g.BezierTo(PointAt(start + lift + along * (pitch * 0.14f)),
                        PointAt(end + lift - along * (pitch * 0.14f)), PointAt(end), true, true);
                    start = end;
                }
            }
            g.LineTo(PointAt(hand), true, true);
        }
        path.Freeze();
        dc.PushOpacity(Math.Clamp((length - 8) / 20, 0, 1));
        foreach (Pen pen in Wire) dc.DrawGeometry(null, pen, path);
        Point center = PointAt(hand);
        dc.DrawEllipse(Target, null, center, 15, 15);
        foreach (Pen pen in Wire) dc.DrawEllipse(null, pen, center, 5.5, 5.5);
        dc.DrawEllipse(Brushes.White, null, center, 1.8, 1.8);
        dc.Pop();
    }

    private static void DrawSpark(DrawingContext dc, in Spark spark, double now)
    {
        float age = MathF.Max(0, (float)(now - spark.Birth));
        float left = Math.Clamp(1 - age / spark.Lifetime, 0, 1);
        if (spark.Flash)
        {
            double r = spark.Size * (1.3 - left * 0.5);
            dc.PushOpacity(left);
            dc.DrawEllipse(Flash, null, PointAt(spark.Origin), r, r);
            dc.Pop();
            return;
        }
        Point head = PointAt(spark.At(age));
        Point tail = PointAt(spark.At(MathF.Max(0, age - 0.026f * spark.Size)));
        int level = Index(spark.Size * MathF.Sqrt(left));
        dc.DrawLine(FireGlow[level], tail, head);
        dc.DrawLine(Fire[level], tail, head);
        if (level > 26) dc.DrawEllipse(Brushes.LightYellow, null, head, 0.9, 0.9);
    }

    private static Point PointAt(Vector2 p) => new(p.X, p.Y);
    private static int Index(float t) => Math.Clamp((int)(t * Levels), 0, Levels - 1);
    private static Pen[] Ramp(Func<double, Pen> create) =>
        Enumerable.Range(1, Levels).Select(i => create((double)i / Levels)).ToArray();

    private static Pen[][] Ribbon(int tail, int head) =>
    [
        Ramp(t => Stroke(tail, t * 0.14, 2 + 14 * t, false)),
        Ramp(t => Stroke(Mix(tail, head, t), t * 0.8, 1 + 6.5 * t, false)),
        Ramp(t => Stroke(0xffffff, t * t, 0.6 + 1.9 * t))
    ];

    private static int Mix(int first, int last, double t)
    {
        int Channel(int shift) => (int)Math.Round(((first >> shift) & 255) * (1 - t)
            + ((last >> shift) & 255) * t);
        return (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
    }

    private static Color ColorOf(int rgb, double alpha) =>
        Color.FromArgb((byte)(alpha * 255), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static SolidColorBrush Solid(int rgb, double opacity)
    {
        var brush = new SolidColorBrush(ColorOf(rgb, opacity));
        brush.Freeze();
        return brush;
    }

    private static Pen Stroke(int rgb, double opacity, double width, bool round = true)
    {
        var pen = new Pen(new SolidColorBrush(ColorOf(rgb, opacity)), width);
        if (round) pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
        pen.Freeze();
        return pen;
    }

    private static RadialGradientBrush Halo(int center, int edge)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new(ColorOf(center, 1), 0));
        brush.GradientStops.Add(new(ColorOf(edge, 0.58), 0.29));
        brush.GradientStops.Add(new(ColorOf(edge, 0), 1));
        brush.Freeze();
        return brush;
    }
}

using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CursorDrift.Core;
using CursorDrift.Overlay;
using CursorDrift.Physics;

namespace CursorDrift.Tests;

internal static class WindowColliderTests
{
    private static readonly MonitorBounds Box = new(new MonitorRect(0, 0, 800, 600));

    public static void Run()
    {
        ExternalReboundAllFaces();
        CornerAndGrazing();
        SweptBoundsAndReflectedFields();
        InsideWindowPassthroughAndAntiStuck();
        FilterRules();
        FloorSupportAndPinballEdgeOverlay();
        GravityBounceSettlesOnWindowTopWithoutJitter();
        PinballComboAndHudToggle();
        RandomizedStress();
    }

    private static void ExternalReboundAllFaces()
    {
        var window = new WindowRect(200, 150, 500, 400);
        ReadOnlySpan<WindowRect> obs = [window];
        var hits = new List<WallImpact>();

        // Left face
        var v = new Vector2(40, 0);
        var p = WindowCollider.Move(Box, obs, new(180, 250), new(40, 0), ref v, 0.5f, hits.Add);
        Check.Near(190f, p.X, 0.001f, "Left face rebound X");
        Check.Near(250f, p.Y, 0.001f, "Left face rebound Y");
        Check.Near(-20f, v.X, 0.001f, "Left face rebound VX");
        Check.True(hits is [{ Position.X: 200, HasWindowEdge: true }] &&
            hits[0].Inward == -Vector2.UnitX &&
            hits[0].EdgeStart == new Vector2(200, 150) &&
            hits[0].EdgeEnd == new Vector2(200, 400), "Left face edge metadata");

        // Right face
        hits.Clear();
        v = new Vector2(-40, 0);
        p = WindowCollider.Move(Box, obs, new(520, 250), new(-40, 0), ref v, 0.5f, hits.Add);
        Check.Near(510f, p.X, 0.001f, "Right face rebound X");
        Check.Near(20f, v.X, 0.001f, "Right face rebound VX");
        Check.True(hits is [{ Position.X: 500, HasWindowEdge: true }] &&
            hits[0].Inward == Vector2.UnitX, "Right face edge metadata");

        // Top face
        hits.Clear();
        v = new Vector2(0, 40);
        p = WindowCollider.Move(Box, obs, new(300, 130), new(0, 40), ref v, 0.5f, hits.Add);
        Check.Near(140f, p.Y, 0.001f, "Top face rebound Y");
        Check.Near(-20f, v.Y, 0.001f, "Top face rebound VY");
        Check.True(hits is [{ Position.Y: 150, HasWindowEdge: true }] &&
            hits[0].Inward == -Vector2.UnitY &&
            hits[0].EdgeStart == new Vector2(200, 150) &&
            hits[0].EdgeEnd == new Vector2(500, 150), "Top face edge metadata");

        // Bottom face
        hits.Clear();
        v = new Vector2(0, -40);
        p = WindowCollider.Move(Box, obs, new(300, 420), new(0, -40), ref v, 0.5f, hits.Add);
        Check.Near(410f, p.Y, 0.001f, "Bottom face rebound Y");
        Check.Near(20f, v.Y, 0.001f, "Bottom face rebound VY");
        Check.True(hits is [{ Position.Y: 400, HasWindowEdge: true }] &&
            hits[0].Inward == Vector2.UnitY, "Bottom face edge metadata");
    }

    private static void CornerAndGrazing()
    {
        var window = new WindowRect(200, 200, 400, 400);
        ReadOnlySpan<WindowRect> obs = [window];
        var hits = new List<WallImpact>();

        var v = new Vector2(20, 20);
        var p = WindowCollider.Move(Box, obs, new(190, 190), new(20, 20), ref v, 1f, hits.Add);
        Check.Near(190f, p.X, 0.001f, "Window corner X");
        Check.Near(190f, p.Y, 0.001f, "Window corner Y");
        Check.Near(-20f, v.X, 0.001f, "Window corner VX");
        Check.Near(-20f, v.Y, 0.001f, "Window corner VY");
        Check.True(hits.Count == 1 && hits[0].HasWindowEdge && hits[0].Inward.X < 0 && hits[0].Inward.Y < 0,
            "Exact corner impact emits diagonal outward normal");

        // Sliding parallel along the exterior top edge does not bounce.
        hits.Clear();
        v = new Vector2(50, 0);
        p = WindowCollider.Move(Box, obs, new(220, 200), new(50, 0), ref v, 1f, hits.Add);
        Check.True(hits.Count == 0 && p == new Vector2(270, 200), "Parallel slide along window edge");

        // Moving away from an edge already sitting on the boundary does not bounce.
        hits.Clear();
        v = new Vector2(-30, 0);
        p = WindowCollider.Move(Box, obs, new(200, 250), new(-30, 0), ref v, 1f, hits.Add);
        Check.True(hits.Count == 0 && p == new Vector2(170, 250), "Departing from window boundary");
    }

    private static void SweptBoundsAndReflectedFields()
    {
        var strip = new WindowRect(760, 80, 772, 120, Tool: SandboxTool.Slow);
        var velocity = new Vector2(7200, 0);
        WindowCollider.Move(Box, [strip], new(790, 100), new(60, 0), ref velocity, 1);
        Check.Near(-7200 * MathF.Exp(-10f / 600), velocity.X, 0.01f,
            "The reflected leg can pass through a field behind the starting point");

        // Across x=0 the endpoint rounds just short of the face, but the
        // precise sweep's (face - start) / displacement still rounds to 1.
        var wide = new MonitorBounds(new MonitorRect(-800, 0, 800, 600));
        velocity = new(7200, 0);
        var end = WindowCollider.Move(wide, [new(31, 80, 90, 120)],
            new(MathF.BitDecrement(-29f), 100), new(60, 0), ref velocity, 1);
        Check.True(end.X == 31 && velocity.X < 0, "Rounding at a step endpoint preserves contact");
    }

    private static void InsideWindowPassthroughAndAntiStuck()
    {
        var bg = new WindowRect(100, 100, 600, 500);
        var fg = new WindowRect(350, 200, 450, 350);
        var hits = new List<WallImpact>();

        // Cursor starts strictly inside the window and exits cleanly without inward reflection.
        var v = new Vector2(-200, 0);
        var p = WindowCollider.Move(Box, [bg], new(200, 300), new(-150, 0), ref v, 0.9f, hits.Add);
        Check.Near(50f, p.X, 0.001f, "Inside-start exits freely");
        Check.Near(-200f, v.X, 0.001f, "Inside-start preserves velocity");
        Check.True(hits.Count == 0, "Inside-start emits no inward impact");

        // Once outside, reversing back hits the exterior left face and bounces!
        v = new Vector2(200, 0);
        p = WindowCollider.Move(Box, [bg], p, new(100, 0), ref v, 0.8f, hits.Add);
        Check.Near(60f, p.X, 0.001f, "Re-entry from outside rebounds off left face");
        Check.Near(-160f, v.X, 0.001f, "Re-entry reverses X velocity");
        Check.True(hits.Count == 1 && hits[0].Position.X == 100, "Exterior impact recorded after exit");

        // Starting inside background window A while outside foreground window B still hits B.
        hits.Clear();
        v = new Vector2(100, 0);
        p = WindowCollider.Move(Box, [bg, fg], new(300, 250), new(100, 0), ref v, 0.5f, hits.Add);
        Check.Near(325f, p.X, 0.001f, "Bounces off foreground window while inside background window");
        Check.Near(-50f, v.X, 0.001f, "Foreground bounce reverses X");
        Check.True(hits.Count == 1 && hits[0].Position.X == 350, "Foreground edge reported");

        // Pinched crack between monitor left wall (x=0) and window left face (x=0) terminates cleanly.
        var flush = new WindowRect(0, 0, 200, 400);
        var edge = new WindowRect(1, 0, 200, 400);
        v = new Vector2(-50, 0);
        p = WindowCollider.Move(Box, [flush, edge], new(0.5f, 100), new(-50, 0), ref v, 1f);
        Check.True(float.IsFinite(p.X) && float.IsFinite(p.Y) &&
            float.IsFinite(v.X) && float.IsFinite(v.Y) &&
            Box.Clamp(p) == p, "Pinched crack stays finite and inside monitor bounds");
    }

    private static void FilterRules()
    {
        const uint self = 4242;
        var valid = new WindowCandidate(
            ProcessId: 9001,
            Visible: true,
            Minimized: false,
            Style: 0,
            ExStyle: 0,
            Cloaked: 0,
            ClassName: "Notepad",
            Bounds: new WindowRect(100, 100, 500, 400));

        Check.True(WindowFilter.ShouldInclude(valid, self), "Valid external window included");
        Check.True(!WindowFilter.ShouldInclude(valid with { ProcessId = self }, self), "Self PID excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { ProcessId = 0 }, self), "Zero PID excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { Visible = false }, self), "Hidden excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { Minimized = true }, self), "Minimized excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { Style = NativeMethods.WS_CHILD }, self), "Child excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { ExStyle = NativeMethods.WS_EX_TRANSPARENT }, self), "Transparent click-through excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { Cloaked = 1 }, self), "Cloaked UWP excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { Bounds = new(0, 0, 0, 0) }, self), "Zero-size excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { Bounds = new(10, 10, 20, 300) }, self), "Too-narrow excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { ClassName = "Shell_TrayWnd" }, self), "Taskbar excluded");
        Check.True(!WindowFilter.ShouldInclude(valid with { ClassName = "Progman" }, self), "Desktop excluded");
    }

    private static void FloorSupportAndPinballEdgeOverlay()
    {
        var window = new WindowRect(100, 200, 300, 350);
        ReadOnlySpan<WindowRect> obs = [window];
        Check.True(WindowCollider.HasFloorSupport(Box, obs, new(200, 200), 0.125f), "Window top supports ball");
        Check.True(!WindowCollider.HasFloorSupport(Box, obs, new(50, 200), 0.125f), "Outside window top has no floor");

        var trace = new MotionTrace(ModeKind.IceDrift, Box, new(150, 200));
        trace.BeginStep(1.0);
        trace.OnImpact(new WallImpact(
            new(200, 200), -Vector2.UnitY, new(0, 1400), new(100, 200), new(300, 200)));
        var scene = new EffectScene(7);
        scene.Update(trace, 1.02);
        Check.True(scene.EdgeFlashes.Length == 1 && scene.Visible, "Window impact creates edge flash");

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) EffectPainter.Draw(dc, scene, 1.02);
        var bmp = new RenderTargetBitmap(400, 300, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var pixels = new int[400 * 300];
        bmp.CopyPixels(pixels, 400 * 4, 0);
        Check.True(pixels[200 * 400 + 200] != 0, "Window edge highlight draws at contact point");

        scene.Update(trace, 1.5);
        Check.True(scene.EdgeFlashes.IsEmpty, "Window edge flash expires cleanly");
    }

    private static void GravityBounceSettlesOnWindowTopWithoutJitter()
    {
        var window = new WindowRect(150, 320, 550, 500);
        ReadOnlySpan<WindowRect> obs = [window];
        var ball = new GravityBounce();
        var pinball = PhysicsPreset.Pinball.Settings;
        ball.Reset(new Vector2(350, window.Top - 120));

        const float dt = 1f / 120f;
        bool bounced = false;
        for (int i = 0; i < 4800; i++)
        {
            ball.Step(Vector2.Zero, dt, pinball, Box, obstacles: obs);
            bounced |= ball.Velocity.Y < 0f;
        }
        Check.True(bounced, "Pinball bounces off window top edge");

        var impacts = new List<WallImpact>();
        for (int i = 0; i < 120; i++)
        {
            ball.Step(Vector2.Zero, dt, pinball, Box, impacts.Add, obstacles: obs);
            Check.Near(window.Top, ball.Position.Y, 0.001f, "Pinball settles exactly on window top");
            Check.True(ball.Velocity == Vector2.Zero && impacts.Count == 0,
                "Pinball stays at rest on window top without jitter");
        }
    }

    private static void PinballComboAndHudToggle()
    {
        var tracker = new PinballComboTracker();
        tracker.RecordWindowHit(101, new(100, 100), 1.0);
        Check.True(!tracker.TryGetBadge(1.1, out _), "Single window hit shows no combo badge");

        // Same window repeated does not increment.
        tracker.RecordWindowHit(101, new(100, 120), 1.4);
        Check.True(!tracker.TryGetBadge(1.5, out _), "Same window hit does not increment combo");

        // Different windows increment x2 -> x3.
        tracker.RecordWindowHit(202, new(300, 150), 1.8);
        Check.True(tracker.TryGetBadge(2.0, out var c2) && c2.Count == 2 && c2.Opacity > 0.5f,
            "Two distinct windows show x2 combo");
        tracker.RecordWindowHit(303, new(450, 220), 2.5);
        Check.True(tracker.TryGetBadge(3.0, out var c3) && c3.Count == 3,
            "Three distinct windows show x3 combo");

        // Fades after 2s and expires at 2.45s.
        Check.True(tracker.TryGetBadge(4.7, out var fading) && fading.Opacity > 0f && fading.Opacity < PinballComboTracker.MaxOpacity,
            "Combo fades cleanly after 2s hold");
        Check.True(!tracker.TryGetBadge(5.0, out _), "Combo expires after hold + fade");

        // New hit after timeout restarts from 1.
        tracker.RecordWindowHit(404, new(200, 200), 6.0);
        Check.True(!tracker.TryGetBadge(6.1, out _), "Combo restarts after timeout");

        // EffectScene respects hudEnabled flag and rasterizes combo badge when enabled.
        var trace = new MotionTrace(ModeKind.IceDrift, Box, new(150, 200));
        trace.BeginStep(1.2);
        trace.OnImpact(new WallImpact(new(200, 200), -Vector2.UnitY, new(0, 1400), new(100, 200), new(300, 200), 11));
        trace.BeginStep(1.4);
        trace.OnImpact(new WallImpact(new(400, 200), -Vector2.UnitY, new(0, 1400), new(320, 200), new(520, 200), 22));
        var scene = new EffectScene(15);
        scene.Update(trace, 1.5, hudEnabled: false);
        Check.True(!scene.TryGetCombo(1.5, out _), "HUD disabled hides combo badge");
        scene.Update(trace, 1.5, hudEnabled: true);
        Check.True(scene.TryGetCombo(1.5, out var live) && live.Count == 2, "HUD enabled exposes x2 badge");

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) EffectPainter.Draw(dc, scene, 1.5);
        var bmp = new RenderTargetBitmap(600, 300, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var pixels = new int[600 * 300];
        bmp.CopyPixels(pixels, 600 * 4, 0);
        Check.True(pixels.Count(p => p != 0) > 100, "Combo badge renders cleanly");
    }

    private static void RandomizedStress()
    {
        WindowRect[] obs =
        [
            new(80, 70, 260, 240),
            new(380, 140, 620, 420),
            new(200, 340, 460, 520)
        ];
        var rng = new Random(2026);
        var pos = new Vector2(40, 40);
        for (int i = 0; i < 2000; i++)
        {
            var delta = new Vector2(rng.Next(-220, 221), rng.Next(-220, 221));
            var vel = delta;
            pos = WindowCollider.Move(Box, obs, pos, delta, ref vel, 0.9f);
            Check.True(float.IsFinite(pos.X) && float.IsFinite(pos.Y) &&
                float.IsFinite(vel.X) && float.IsFinite(vel.Y), "Stress stays finite");
            Check.True(Box.Clamp(pos) == pos, "Stress stays inside monitor bounds");
            Check.True(vel.LengthSquared() <= delta.LengthSquared() + 0.01f, "No collision energy gain");
        }
    }
}

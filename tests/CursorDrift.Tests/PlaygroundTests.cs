using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CursorDrift.Core;
using CursorDrift.Overlay;
using CursorDrift.Physics;

namespace CursorDrift.Tests;

internal static class PlaygroundTests
{
    private static readonly MonitorBounds Box = new(new MonitorRect(-800, -200, 800, 600));

    internal static void Run()
    {
        OrbitAndTransit();
        SandboxEditing();
        RetainedDrawing();
        ObstacleUpdates();
        SweepSurfaces();
        FieldsAndPortals();
        PlaygroundStress();
    }

    private static void SandboxEditing()
    {
        var blade = new SandboxBoard([], SandboxTool.Spinner).Place(new(0, 0)).Place(new(120, 0), 22);
        Check.Near(0, blade.Pieces[0].Shape(22).Angle, 0.0001f, "New blade matches preview even on an old board");
        var board = SandboxBoard.Empty;
        var scene = new EffectScene();
        foreach (var type in Enum.GetValues<SandboxTool>())
        {
            var start = (board with { Tool = type }).Place(new(-120, 100));
            Check.True(start.Undo().Start is null && start.Pieces.Length == board.Pieces.Length,
                "Undo cancels draft before touching completed pieces");
            scene.Update(null, 0, sandbox: new(start, new(-40, 160), 0));
            Check.True(scene.Visible, "Placement preview remains visible while paused");
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) EffectPainter.Draw(dc, scene, 0);
            Check.True(!visual.ContentBounds.IsEmpty, "Draft draws on a negative-coordinate screen");
            board = start.Place(new(-40, 160));
            Check.True(board.Start is null && board.Pieces[^1].Tool == type, "Second mark commits selected tool");
        }
        Check.True(board.RemoveAt(new(-120, 100), 0).Pieces.Length == board.Pieces.Length - 1,
            "Remove only topmost covering piece");
        var copy = board;
        for (int i = 0; i < 40; i++) board = board.Place(new(0, 0)).Place(new(100, 100));
        Check.True(board.Pieces.Length == SandboxBoard.Limit && copy.Pieces.Length == 7,
            "Placement stays bounded and leaves earlier snapshots alone");
        Check.True(board.Undo().Pieces.Length == SandboxBoard.Limit - 1, "Undo works at capacity");
    }

    private static void RetainedDrawing()
    {
        var scene = new EffectScene();
        var drawing = new OverlayDrawing();
        var wall = new SandboxPiece(SandboxTool.Wall, 30, 40, 130, 80);
        var board = new SandboxBoard([wall]);
        int changes = 0;
        drawing.Root.Changed += (_, _) => changes++;

        System.Windows.Rect Update(SandboxBoard layout, double time, Vector2 cursor = default)
        {
            scene.Update(null, time, sandbox: new(layout, cursor, time));
            return drawing.Update(scene, time);
        }

        var original = Update(board, 0);
        changes = 0;
        Check.True(!original.IsEmpty && Update(board, 1) == original && changes == 0,
            "Advancing time alone leaves static drawings untouched");
        var draft = board.Place(new(150, 90));
        Check.True(Update(draft, 1, new(220, 100)).Right > 220 &&
            Update(draft, 1, new(260, 100)).Right > 260 && Update(draft.Undo(), 1) == original,
            "A paused draft follows the pointer and cancellation clears only the foreground");
        Check.True(Update(board with { Enabled = false }, 2).IsEmpty && !scene.Visible &&
            Update(board, 2) == original, "Disable and re-enable the same pieces without stale pixels");

        var blade = new SandboxPiece(SandboxTool.Spinner, 100, 80, 170, 80) { PlacedAt = 2 };
        var spinning = new SandboxBoard([blade]);
        var horizontal = Update(spinning, 2);
        changes = 0;
        Check.True(horizontal.Width > horizontal.Height && Update(spinning, 2) == horizontal && changes == 0,
            "Replacing a wall with a paused paddle keeps its initial angle");
        var vertical = Update(spinning, 2 + Math.PI / (2 * SandboxPiece.Spin));
        Check.True(vertical.Height > vertical.Width && changes > 0, "The retained paddle rotates on resume");

        static int[] Pixels(Drawing group)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawDrawing(group);
            var image = new RenderTargetBitmap(200, 160, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            var pixels = new int[200 * 160];
            image.CopyPixels(pixels, 200 * 4, 0);
            return pixels;
        }
        var layered = new SandboxBoard([wall, blade, new(SandboxTool.Slow, 80, 60, 150, 110)]);
        Update(layered, 2);
        var reference = new DrawingGroup();
        using (var dc = reference.Open()) EffectPainter.Draw(dc, scene, 2);
        Check.True(Pixels(drawing.Root).SequenceEqual(Pixels(reference)),
            "Overlapping pieces retain placement order around a spinner");
        Check.True(Update(SandboxBoard.Empty, 3).IsEmpty, "Clearing the last piece clears the overlay");
    }

    private static void ObstacleUpdates()
    {
        WindowRect[] windows = [];
        var engine = new PhysicsEngine(() => { }, readObstacles: () => windows);
        var near = new SandboxBoard([new(SandboxTool.Wall, 20, 0, 40, 100)]);
        var far = new SandboxBoard([new(SandboxTool.Wall, 200, 0, 220, 100)]);
        float Throw(SandboxBoard board)
        {
            engine.Sandbox = board;
            engine.Activate(ModeKind.IceDrift, Box, new(0, 50));
            engine.AddInput(800, 0);
            engine.Advance(1);
            return engine.Latest!.Velocity.X;
        }
        Check.True(Throw(near) < 0 && Throw(far) > 0,
            "Same-size board replacements invalidate cached obstacles");
        windows = [new(20, 0, 40, 100)];
        Check.True(Throw(far) < 0, "New desktop windows join the cached board");
        windows = [new(250, 0, 270, 100)];
        Check.True(Throw(far) > 0 && Throw(near) < 0, "Moved windows refresh independently of pieces");
        Check.True(Throw(near with { Enabled = false }) > 0 && Throw(near) < 0,
            "Toggling the board suspends and restores collisions");

        var blade = new SandboxPiece(SandboxTool.Spinner, 0, 0, 100, 0) { PlacedAt = engine.SandboxSeconds };
        engine.Sandbox = new([blade]);
        engine.Activate(ModeKind.IceDrift, Box, new(90, 16));
        engine.Advance(6);
        Check.True(engine.Latest!.Velocity.Y > 0, "Paddle advances during each catch-up substep");
    }

    private static void SweepSurfaces()
    {
        static Vector2 Move(SandboxTool tool, Vector2 p, Vector2 d, out Vector2 v)
        {
            var shape = new SandboxPiece(tool, 0, 0, 100, 0).Shape(0);
            v = d * 120;
            return WindowCollider.Move(Box, [shape], p, d, ref v, 0.6f);
        }
        var down = new Vector2(0, 50);
        var start = new Vector2(50, -25);
        Check.True(Move(SandboxTool.Wall, start, down, out var v).Y < -6 && v.Y < 0,
            "Thin wall stops a high-speed throw");
        Move(SandboxTool.Spring, start, down, out v);
        Check.True(v.Y < -6000 && v.Length() <= 7200, "Superelastic rebound remains capped");
        Check.True(Move(SandboxTool.Platform, start, down, out v).Y < 0 && v.Y < 0 &&
            Move(SandboxTool.Platform, start + down, -down, out v).Y < 0 && v.Y == -6000,
            "One-way ledge only blocks downward movement");
        Check.True(Move(SandboxTool.Wall, new(50, 0), down, out v).Y == 50,
            "Starting inside a barrier never traps the pointer");
        Move(SandboxTool.Bumper, new(-120, 30), new(50, 0), out v);
        Check.True(v.X < 0 && v.Y > 0, "Disk reflects radially");
        Move(SandboxTool.Spinner, new(90, 10), default, out v);
        Check.True(v.Y > 0, "Moving paddle launches a stationary cursor");
        var block = new SandboxPiece(SandboxTool.Wall, 750, 0, 760, 200).Shape(0);
        v = new(7200, 0);
        int hits = 0;
        var after = WindowCollider.Move(Box, [block], new(790, 100), new(60, 0), ref v, 1, _ => hits++);
        Check.True(hits == 2 && after.X > 760 && v.X > 0, "A desktop rebound cannot skip a second obstacle");
    }

    private static void FieldsAndPortals()
    {
        static float Travel(SandboxTool type, bool enabled)
        {
            var sim = new PhysicsEngine(() => { })
            {
                Sandbox = new([new(type, -100, 0, 100, 0)], Enabled: enabled)
            };
            sim.Activate(ModeKind.IceDrift, Box, Vector2.Zero);
            sim.AddInput(80, 0);
            sim.Advance(1, 1);
            sim.Advance(4, 1.04);
            return sim.Latest!.Velocity.X;
        }
        float baseline = Travel(SandboxTool.Slow, false);
        Check.True(Travel(SandboxTool.Slow, true) < baseline && Travel(SandboxTool.Boost, true) > baseline,
            "Active fields change velocity and disabled layouts do not");
        var v = new Vector2(7200, 0);
        var strip = new SandboxPiece(SandboxTool.Slow, 0, 0, 0, 100).Shape(0);
        WindowCollider.Move(Box, [strip], new(-30, 30), new(60, 0), ref v, 0.9f);
        Check.Near(7200 * MathF.Exp(-10f / 600), v.X, 0.01f,
            "Travel through a 12 px strip in a 60 px step applies exactly 1/5 step of damping");
        var pair = new PortalState(new PortalNode(new(-300, 100), PortalKind.Blue, 0),
            new PortalNode(new(300, 100), PortalKind.Orange, 0));
        double last = double.NegativeInfinity;
        var disk = new SandboxPiece(SandboxTool.Bumper, 300, 100, 420, 100).Shape(0);
        Check.True(!PortalTransit.TryTeleport(new(-400, 100), new(-300, 100), new(1000, 0),
            pair, Box, 1, ref last, out _, [disk]), "Blocked portal cannot eject into a bumper");
        Check.True(PortalTransit.TryTeleport(new(-400, 100), new(-300, 100), new(1000, 0),
            pair, Box, 1, ref last, out _, [disk with { Tool = SandboxTool.Slow }]),
            "Passable fields do not block exits");
    }

    private static void PlaygroundStress()
    {
        var board = new SandboxBoard(Enum.GetValues<SandboxTool>().Select((tool, i) =>
            new SandboxPiece(tool, -550 + 155 * i, 180, -460 + 155 * i, 220)).ToArray());
        var sim = new PhysicsEngine(() => { }, readObstacles: () => [new(-120, 100, 0, 180)])
        { OrbitalsEnabled = true, Sandbox = board };
        var random = new Random(511);
        foreach (var mode in Enum.GetValues<ModeKind>())
        {
            sim.Activate(mode, Box, new(-500, 90));
            for (int i = 0; i < 1200; i++)
            {
                if (i % 12 == 0) sim.AddInput(random.Next(-550, 551), random.Next(-550, 551));
                sim.Advance(1);
                var frame = sim.Latest!;
                Check.True(Box.Clamp(frame.Position) == frame.Position && frame.Velocity.Length() <= 7200.01f,
                    "Mixed sandbox stays on desktop and within speed limit");
            }
        }
    }

    private static void OrbitAndTransit()
    {
        var engine = new PhysicsEngine(() => { }) { OrbitalsEnabled = true };
        var reference = new PhysicsEngine(() => { });
        foreach (var sim in new[] { engine, reference })
        {
            sim.Activate(ModeKind.IceDrift, Box, new(-420, 200));
            sim.CyclePortal(new(-300, 200));
            sim.CyclePortal(new(450, 200));
            sim.ToggleWell(new(300, 80));
        }
        var scene = new EffectScene(12);
        for (int i = 0; i < 600; i++)
        {
            foreach (var sim in new[] { engine, reference })
            {
                if (i == 20) sim.AddInput(400, 0);
                sim.Advance(1, i / 120d);
            }
            Check.True(engine.Latest == reference.Latest, "Followers never steer the system pointer");
            var frame = engine.Trace!.Satellites!;
            foreach (var moon in new[] { frame.Cyan, frame.Gold, frame.Violet })
                Check.True(Box.Clamp(moon.Position) == moon.Position && float.IsFinite(moon.Velocity.Length()),
                    "Satellite stays finite on a negative-coordinate desktop");
            if (i == 26) Check.True(frame.Cyan.Position.X > 0 && frame.Gold.Position.X < 0,
                "Followers cross portals in sequence");
        }
        scene.Update(engine.Trace, 5);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) EffectPainter.Draw(dc, scene, 5);
        Check.True(scene.Satellites is not null && !visual.ContentBounds.IsEmpty, "Orbitals render after settling");
        engine.OrbitalsEnabled = false;
        engine.Advance(1, 5.01);
        Check.True(engine.Trace!.Satellites is null, "Disable clears published frame");
        engine.Pause();
        scene.Update(engine.Trace, 5.02);
        Check.True(!scene.Visible, "Pause clears followers");
    }
}

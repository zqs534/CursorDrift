using System.Numerics;
using CursorDrift.Core;
using CursorDrift.Physics;

namespace CursorDrift.Tests;

internal static class EngineTests
{
    private static readonly MonitorBounds Bounds = new(new MonitorRect(-800, 0, 1200, 900));
    private static readonly Vector2 Origin = new(-200, 300);

    public static void Run()
    {
        ClockAccumulatesAndClamps();
        MousePairsAreAtomic();
        SessionsDiscardStaleWork();
        IdleAndPausedAllocations();
        PortalThenImpactInOneBatch();
        TimerRunsAndStops();
    }

    private static void ClockAccumulatesAndClamps()
    {
        var clock = new FixedStepClock();
        const double dt = FixedStepClock.Step;
        Check.True(clock.Advance(-1) == 0 && clock.Advance(0) == 0, "No reverse or empty step");
        Check.True(clock.Advance(dt / 2) == 0, "Sub-step work accumulates");
        Check.Near((float)(dt / 2), (float)clock.UntilNext, 1e-7f, "Partial step deadline");
        Check.True(clock.Advance(5) == 6, "A stall contributes at most 50 ms");
        Check.True(clock.Advance(dt * 0.6) == 1, "A stall preserves the preceding fraction");
        Check.True(clock.Advance(0) == 0, "Catch-up leaves no backlog");

        foreach (int rate in new[] { 30, 60, 90, 120, 144, 240, 1000 })
        {
            clock = new FixedStepClock();
            clock.Advance(dt * 0.25); // Stay off an exact floating-point step boundary.
            int steps = 0;
            for (int i = 0; i < rate; i++)
                steps += clock.Advance(1d / rate);
            Check.True(steps == 120, $"One second at {rate} Hz advances 120 steps");
            Check.Near((float)(dt * 0.75), (float)clock.UntilNext, 1e-7f, "Fraction retained");
        }
    }

    private static void MousePairsAreAtomic()
    {
        var delta = new MouseDelta();
        delta.Add(-16, 7);
        delta.Add(17, -9);
        Check.True(delta.Drain() == new Vector2(1, -2), "Signed axes have no carry between them");
        Check.True(delta.Drain() == Vector2.Zero, "Counts drain only once");

        const int packets = 50_000;
        void Write(int dx)
        {
            for (int i = 0; i < packets; i++)
                delta.Add(dx, -2 * dx);
        }

        var writers = Task.WhenAll(Task.Run(() => Write(7)), Task.Run(() => Write(-3)));
        Vector2 total = default;
        bool paired = true;
        while (!writers.IsCompleted)
        {
            Vector2 sample = delta.Drain();
            paired &= sample.Y == -2 * sample.X;
            total += sample;
            Thread.Yield();
        }
        writers.GetAwaiter().GetResult();
        total += delta.Drain();
        Check.True(paired, "Concurrent reads do not tear X/Y pairs");
        Check.True(total == new Vector2(4, -8) * packets, "All concurrent counts accounted for");
    }

    private static void SessionsDiscardStaleWork()
    {
        int notifications = 0;
        var engine = new PhysicsEngine(() => notifications++);
        using var stop = engine.StopSignal;
        try
        {
            engine.Activate(ModeKind.IceDrift, Bounds, Origin);
            engine.AddInput(90, -30);
            engine.Advance(0);
            Check.True(engine.Latest is null, "Zero steps leave work pending");
            engine.Advance(3);
            var expected = new IceDrift();
            expected.Reset(Origin);
            for (int i = 0; i < 3; i++)
                expected.Step(new Vector2(30, -10), (float)FixedStepClock.Step,
                    PhysicsSettings.Default, Bounds);
            Check.True(engine.Latest?.Position == expected.Position && notifications == 1,
                "Catch-up spreads input across steps and publishes one final frame");
            Check.True(engine.TryTakePosition(out var pixel) && pixel.X > Origin.X && pixel.Y < Origin.Y,
                "Negative desktop coordinates survive output");
            Check.True(!engine.TryTakePosition(out _), "A pixel is not sent twice");

            engine.Advance(1);
            engine.AddInput(999, 999);
            engine.Pause();
            engine.AddInput(999, 999);
            engine.Advance(6);
            Check.True(!engine.Active && engine.Latest is null && !engine.TryTakePosition(out _),
                "Pause invalidates pending output");
            var resumed = new Vector2(230, 450);
            engine.Activate(ModeKind.IceDrift, Bounds, resumed);
            engine.Advance(2);
            Check.True(engine.Latest == new PhysicsFrame(resumed, Vector2.Zero, null),
                "Resume starts at the new cursor without stale counts or velocity");

            engine.AddInput(90, 20);
            engine.Advance(1);
            engine.AddInput(-700, 500);
            engine.Activate(ModeKind.SpringCursor, Bounds, Origin);
            Check.True(!engine.TryTakePosition(out _), "Mode switch discards queued old output");
            engine.Advance(1);
            Check.True(engine.Latest == new PhysicsFrame(Origin, Vector2.Zero, Origin),
                "Mode switch resets the anchor and discards unconsumed input");

            engine.Activate(ModeKind.GravityBounce, Bounds, resumed);
            engine.Advance(6);
            Check.True(engine.Latest?.Position.Y > resumed.Y, "Gravity generates a pending frame");
            int beforeStop = notifications;
            engine.RequestStop();
            engine.Activate(ModeKind.IceDrift, Bounds, Origin);
            engine.AddInput(400, -90);
            engine.Advance(6);
            Check.True(engine.Stopped && !engine.Active && stop.WaitOne(0), "Stop is terminal");
            Check.True(engine.Latest is null && !engine.TryTakePosition(out _) &&
                notifications == beforeStop, "Stop suppresses queued and future output");
        }
        finally
        {
            engine.RequestStop();
        }
    }

    private static void IdleAndPausedAllocations()
    {
        static long Measure(PhysicsEngine engine)
        {
            for (int i = 0; i < 256; i++) engine.Advance(1);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4096; i++) engine.Advance(1);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        var engine = new PhysicsEngine(() => { });
        using var stop = engine.StopSignal;
        using var ready = engine.Ready;
        engine.Activate(ModeKind.IceDrift, Bounds, Origin);
        Check.True(Measure(engine) == 0, "Idle physics reuses the impact callback and frame");
        engine.CyclePortal(new(100, 200));
        engine.CyclePortal(new(500, 200));
        engine.Sandbox = new([new(SandboxTool.Wall, 100, 50, 300, 90)]);
        Check.True(Measure(engine) == 0, "Idle portal and sandbox checks allocate nothing");
        engine.Pause();
        Check.True(Measure(engine) == 0, "Paused ticks allocate nothing");
    }

    private static void PortalThenImpactInOneBatch()
    {
        var impacts = new List<WallImpact>();
        var hops = new List<PortalEvent>();
        WindowRect[] windows = [new(50, 200, 75, 400)];
        var engine = new PhysicsEngine(() => { }, impacts.Add, () => windows, hops.Add);
        using var stop = engine.StopSignal;
        using var ready = engine.Ready;
        engine.SetTargetSettings(new(0, 1, 220), immediate: true);
        engine.Activate(ModeKind.IceDrift, Bounds, new(1169, 300));
        engine.CyclePortal(new(1199, 300), 0, 24);
        engine.CyclePortal(new(0, 300), 0);
        engine.AddInput(1800, 0);
        engine.Advance(2, 10);

        Check.True(hops is [{ EntryKind: PortalKind.Blue, ExitPosition.X: 28 }] &&
            hops[0].Time == 10 - FixedStepClock.Step, "First substep crosses before the screen edge");
        Check.True(impacts is [{ Position.X: 50, Incoming.X: > 0 }] && engine.Latest!.Velocity.X < 0,
            "The abandoned impact is suppressed, but the next substep rebounds normally");
        int teleports = 0, rebounds = 0;
        while (engine.Trace!.TryRead(out var sample))
        {
            if (sample.IsTeleport) teleports++;
            if (sample.HasWindowEdge && sample.Time == 10) rebounds++;
        }
        Check.True(teleports == 1 && rebounds == 1, "Trace and callbacks agree across substeps");
    }

    private static void TimerRunsAndStops()
    {
        using var ready = new ManualResetEventSlim();
        var engine = new PhysicsEngine(ready.Set);
        using var stop = engine.StopSignal;
        engine.Activate(ModeKind.GravityBounce, Bounds, Origin);
        // Exercise the Win32 waitable timer only. No input manager or cursor output.
        var worker = Task.Factory.StartNew(engine.Run, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Check.True(ready.Wait(TimeSpan.FromSeconds(5)), "Timer delivers a changed pixel");
            Check.True(engine.Heartbeat != 0 && engine.Latest is not null, "Worker publishes state");
        }
        finally
        {
            engine.RequestStop();
            Check.True(worker.Wait(TimeSpan.FromSeconds(5)), "Stop wakes and joins timer thread");
        }
        Check.True(!engine.TryTakePosition(out _), "No output after worker exits");
    }
}

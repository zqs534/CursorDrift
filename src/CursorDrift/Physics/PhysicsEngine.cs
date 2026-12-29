using System.Diagnostics;
using System.Numerics;
using CursorDrift.Core;

namespace CursorDrift.Physics;

internal struct FixedStepClock
{
    internal const double Step = 1.0 / 120;
    private double _remainder;

    internal double UntilNext => Step - _remainder;

    internal int Advance(double elapsed)
    {
        _remainder += Math.Clamp(elapsed, 0, 0.05);
        int steps = (int)(_remainder / Step);
        _remainder -= steps * Step;
        return steps;
    }
}

// A complete (dx,dy) pair is drained once, even if a packet arrives mid-step.
internal sealed class MouseDelta
{
    private long _counts;

    internal void Add(int dx, int dy)
    {
        long before, after;
        do
        {
            before = Interlocked.Read(ref _counts);
            int x = unchecked((int)before + dx);
            int y = unchecked((int)(before >> 32) + dy);
            after = ((long)y << 32) | (uint)x;
        } while (Interlocked.CompareExchange(ref _counts, after, before) != before);
    }

    internal Vector2 Drain()
    {
        long counts = Interlocked.Exchange(ref _counts, 0);
        return new((int)counts, (int)(counts >> 32));
    }
}

internal sealed record PhysicsFrame(Vector2 Position, Vector2 Velocity, Vector2? Anchor);

internal sealed class PhysicsEngine(
    Action frameReady,
    Action<WallImpact>? onImpact = null,
    Func<WindowRect[]>? readObstacles = null,
    Action<PortalEvent>? onPortal = null)
{
    // Replacing a session also discards its pending deltas, velocity and output.
    // Only the physics thread touches Mode after the initial publication.
    private sealed class Session(PhysicsEngine engine, ModeKind kind, MonitorBounds bounds, Vector2 position)
    {
        internal readonly MonitorBounds Bounds = bounds;
        internal readonly MouseDelta Input = new();
        internal readonly IPhysicsMode Mode = CreateMode(kind, position);
        internal readonly MotionTrace Trace = new(kind, bounds, position);
        internal Orbitals? Followers;
        internal long SeenPulse;
        internal TypePulseCadence Cadence;
        internal volatile PhysicsFrame? Latest;

        // Mode.Step delivers impacts synchronously on the physics thread. Keep
        // its callback and scratch state here instead of capturing every tick.
        private Action<WallImpact>? _impactHandler;
        private WindowRect[] _obstacles = [];
        private PortalState _portals;
        private double _stepTime;
        private Vector2 _segmentStart, _incoming;
        private PortalTransitResult? _transit;

        internal PortalTransitResult? Step(Vector2 input, PhysicsSettings settings, double time,
            WindowRect[] obstacles, GravityWell[] wells, in PortalState portals)
        {
            _obstacles = obstacles;
            _portals = portals;
            _stepTime = time;
            _segmentStart = Mode.Position;
            _transit = null;
            Trace.BeginStep(time);
            Mode.Step(input, (float)FixedStepClock.Step, settings, Bounds,
                _impactHandler ??= HandleImpact, obstacles, wells);
            CheckSegment(Mode.Position, Mode.Velocity);
            if (_transit is { } hop)
            {
                Mode.Teleport(hop.ExitPosition, hop.ExitVelocity);
                Trace.OnTeleport(hop.EntryContact, hop.ExitPosition, hop.EntryKind,
                    _incoming, hop.ExitVelocity, Mode.Anchor);
                engine._onPortal?.Invoke(new PortalEvent(time, hop.EntryContact, hop.ExitPosition,
                    hop.EntryKind, hop.ExitVelocity.Length()));
            }
            else Trace.FinishStep(Mode);
            return _transit;
        }

        // A reflection starts a new segment. Once a leg crosses a portal,
        // discard any later impacts computed for the abandoned path.
        private void CheckSegment(Vector2 end, Vector2 velocity)
        {
            if (!_portals.IsPairActive || _transit.HasValue) return;
            if (!PortalTransit.TryTeleport(_segmentStart, end, velocity, _portals, Bounds, _stepTime,
                ref engine._lastPortalTime, out var hop, _obstacles)) return;
            _incoming = velocity;
            _transit = hop;
        }

        private void HandleImpact(WallImpact hit)
        {
            CheckSegment(hit.Position, hit.Incoming);
            if (_transit.HasValue) return;
            _segmentStart = hit.Position;
            Trace.OnImpact(hit);
            engine._onImpact?.Invoke(hit);
        }

        private static IPhysicsMode CreateMode(ModeKind kind, Vector2 position)
        {
            IPhysicsMode mode = kind switch
            {
                ModeKind.IceDrift => new IceDrift(),
                ModeKind.SpringCursor => new SpringCursor(),
                ModeKind.GravityBounce => new GravityBounce(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            mode.Reset(position);
            return mode;
        }
    }

    private const float SettingsBlendRate = 8f;
    private static readonly float BlendAlpha = 1f - MathF.Exp(-SettingsBlendRate * (float)FixedStepClock.Step);
    private readonly Action<WallImpact>? _onImpact = onImpact;
    private readonly Action<PortalEvent>? _onPortal = onPortal;
    private readonly object _stateGate = new();
    private volatile Session? _session;
    private volatile bool _stopped;
    private volatile GravityWell[] _wells = [];
    private PortalState _portals;
    private long _typePulseSequence;
    private volatile bool _typePulseEnabled;
    private double _lastPortalTime = double.NegativeInfinity;
    private PhysicsSettings _currentSettings = PhysicsSettings.Default;
    private PhysicsSettings _targetSettings = PhysicsSettings.Default;
    private long _heartbeat;
    private int _nextWellId;
    private (int X, int Y) _lastOutput;

    internal readonly ManualResetEvent StopSignal = new(false);
    internal readonly ManualResetEvent Ready = new(false);
    internal volatile bool OrbitalsEnabled;
    internal volatile SandboxBoard Sandbox = SandboxBoard.Empty;
    // Physics-thread only. Board edits publish a new pieces array, even for
    // replacements that leave the obstacle count unchanged.
    private SandboxPiece[] _cachedPieces = [];
    private readonly List<(int Index, WindowRect Initial)> _spinners = [];
    private WindowRect[] _merged = [];
    private double _sandboxSeconds;
    internal double SandboxSeconds => Volatile.Read(ref _sandboxSeconds);
    internal bool Stopped => _stopped;
    internal bool Active => !_stopped && _session is not null;
    internal long Heartbeat => Interlocked.Read(ref _heartbeat);
    internal PhysicsFrame? Latest => _stopped ? null : _session?.Latest;
    internal MotionTrace? Trace => _stopped ? null : _session?.Trace;
    internal GravityWell[] Wells => _stopped ? [] : _wells;
    internal PortalState Portals { get { lock (_stateGate) return _stopped ? default : _portals; } }
    internal long TypePulseSequence => Interlocked.Read(ref _typePulseSequence);
    internal void SetTypePulseEnabled(bool enabled) => _typePulseEnabled = enabled;
    internal void RecordTypePulse()
    {
        if (Active && _typePulseEnabled) Interlocked.Increment(ref _typePulseSequence);
    }
    internal PhysicsSettings CurrentSettings { get { lock (_stateGate) return _currentSettings; } }
    internal PhysicsSettings TargetSettings { get { lock (_stateGate) return _targetSettings; } }

    internal void SetTargetSettings(PhysicsSettings target, bool immediate = false)
    {
        var clamped = new PhysicsSettings(
            Math.Clamp(target.Friction, 0f, 12f),
            Math.Clamp(target.Elasticity, 0f, 1f),
            Math.Clamp(target.Stiffness, 0f, 1600f));
        lock (_stateGate)
        {
            _targetSettings = clamped;
            if (immediate) _currentSettings = clamped;
        }
    }

    internal int ToggleWell(Vector2 position, double? now = null, WellPolarity polarity = WellPolarity.BlackHole)
    {
        if (_stopped) return 0;
        lock (_stateGate)
        {
            var current = _wells;
            float mergeSq = GravityWellField.MergeRadius * GravityWellField.MergeRadius;
            for (int i = 0; i < current.Length; i++)
            {
                if (Vector2.DistanceSquared(current[i].Position, position) > mergeSq) continue;
                if (current.Length == 1)
                {
                    _wells = [];
                    return 0;
                }
                var removed = new GravityWell[current.Length - 1];
                if (i > 0) Array.Copy(current, 0, removed, 0, i);
                if (i < current.Length - 1) Array.Copy(current, i + 1, removed, i, current.Length - i - 1);
                _wells = removed;
                return removed.Length;
            }

            if (current.Length >= GravityWellField.MaxWells)
            {
                _wells = [];
                return 0;
            }

            var next = new GravityWell[current.Length + 1];
            Array.Copy(current, next, current.Length);
            next[^1] = new GravityWell(position, now ?? MotionTrace.Now, polarity, ++_nextWellId);
            _wells = next;
            return next.Length;
        }
    }

    internal void ClearWells()
    {
        lock (_stateGate) _wells = [];
    }

    internal int CyclePortal(Vector2 position, double? now = null, float radius = PortalTransit.DefaultRadius)
    {
        if (_stopped) return 0;
        float clampedRadius = float.IsFinite(radius)
            ? Math.Clamp(radius, PortalTransit.MinRadius, PortalTransit.MaxRadius)
            : PortalTransit.DefaultRadius;
        double birth = now ?? MotionTrace.Now;
        lock (_stateGate)
        {
            if (!_portals.Blue.HasValue)
            {
                _portals = new PortalState(new PortalNode(position, PortalKind.Blue, birth), null, clampedRadius);
                return 1;
            }
            if (!_portals.Orange.HasValue)
            {
                _portals = new PortalState(_portals.Blue, new PortalNode(position, PortalKind.Orange, birth), _portals.Radius);
                return 2;
            }
            _portals = default;
            return 0;
        }
    }

    internal void ClearPortals()
    {
        lock (_stateGate) _portals = default;
    }

    internal void Activate(ModeKind kind, MonitorBounds bounds, Vector2 position)
    {
        if (_stopped) return;
        position = bounds.Clamp(position);
        _lastOutput = Pixels(position);
        _session = new Session(this, kind, bounds, position) { SeenPulse = TypePulseSequence };
    }

    internal void AddInput(int x, int y) => _session?.Input.Add(x, y);
    internal void Pause() => _session = null;

    internal void RequestStop()
    {
        _stopped = true;
        StopSignal.Set();
    }

    // Runs on the input thread, serialized with pause, resume and mode changes.
    // Even delayed notifications can only output the current session's last frame.
    internal bool TryTakePosition(out (int X, int Y) pixels)
    {
        var frame = Latest;
        pixels = frame is null ? default : Pixels(frame.Position);
        if (frame is null || _lastOutput == pixels) return false;
        _lastOutput = pixels;
        return !_stopped;
    }

    private static (int, int) Pixels(Vector2 p) => ((int)MathF.Round(p.X), (int)MathF.Round(p.Y));

    internal void Advance(int steps) => Advance(steps, MotionTrace.Now);

    internal void Advance(int steps, double now)
    {
        var session = _session;
        if (session is null || steps <= 0 || _stopped) return;

        var mode = session.Mode;
        Vector2 before = mode.Position;
        Vector2 input = session.Input.Drain() / steps;
        WindowRect[] windows = readObstacles?.Invoke() ?? [];
        var board = Sandbox;
        SandboxPiece[] pieces = board.Enabled ? board.Pieces : [];
        WindowRect[] obstacles = windows;
        if (pieces.Length != 0)
        {
            int length = pieces.Length + windows.Length;
            if (_cachedPieces != pieces || _merged.Length != length)
            {
                if (_merged.Length != length) _merged = new WindowRect[length];
                _cachedPieces = pieces;
                _spinners.Clear();
                for (int j = 0; j < pieces.Length; j++)
                {
                    var piece = pieces[j];
                    _merged[j] = piece.Shape(piece.PlacedAt);
                    if (piece.Tool == SandboxTool.Spinner) _spinners.Add((j, _merged[j]));
                }
            }
            windows.CopyTo(_merged, pieces.Length);
            obstacles = _merged;
        }
        GravityWell[] wells = _wells;
        PortalState portals;
        lock (_stateGate) portals = _portals;

        long seq = Interlocked.Read(ref _typePulseSequence);
        int newPulses = seq > session.SeenPulse ? (int)Math.Min(seq - session.SeenPulse, 16) : 0;
        session.SeenPulse = seq;
        bool typePulseEnabled = _typePulseEnabled;
        if (!typePulseEnabled)
        {
            session.Cadence.Reset();
            newPulses = 0;
        }

        for (int i = 0; i < steps; i++)
        {
            if (_stopped || _session != session) return;
            PhysicsSettings settings;
            lock (_stateGate)
            {
                if (!_currentSettings.NearlyEquals(_targetSettings))
                {
                    var blended = PhysicsSettings.Lerp(_currentSettings, _targetSettings, BlendAlpha);
                    _currentSettings = blended.NearlyEquals(_targetSettings) ? _targetSettings : blended;
                }
                settings = _currentSettings;
            }
            double stepTime = now - (steps - 1 - i) * FixedStepClock.Step;
            if (pieces.Length > 0)
            {
                foreach (var (j, initial) in _spinners)
                    obstacles[j] = initial with { Angle = initial.Angle + pieces[j].Rotation(_sandboxSeconds) };
                Volatile.Write(ref _sandboxSeconds, _sandboxSeconds + FixedStepClock.Step);
            }
            if (typePulseEnabled)
            {
                int pulseNow = i == 0 ? newPulses : 0;
                float pulseIntensity = session.Cadence.Step(pulseNow, (float)FixedStepClock.Step);
                if (pulseNow > 0)
                {
                    Vector2 nudge = TypePulseCadence.ComputeNudge(mode.Velocity, pulseNow, pulseIntensity);
                    if (nudge != Vector2.Zero) mode.ApplyImpulse(nudge);
                }
            }
            var transit = session.Step(input, settings, stepTime, obstacles, wells, portals);
            if (OrbitalsEnabled)
            {
                session.Followers ??= new Orbitals();
                session.Trace.Satellites = session.Followers.Step(mode.Position, session.Bounds,
                    obstacles, wells, transit);
            }
            else if (session.Followers is not null)
            {
                session.Followers = null;
                session.Trace.Satellites = null;
            }
        }
        if (session.Latest is { } previous && before == mode.Position &&
            previous.Velocity == mode.Velocity && previous.Anchor == mode.Anchor) return;

        session.Latest = new PhysicsFrame(mode.Position, mode.Velocity, mode.Anchor);
        if (!_stopped && _session == session && Pixels(before) != Pixels(mode.Position))
            frameReady();
    }

    internal void Run()
    {
        using var timer = new HighResolutionTimer();
        WaitHandle[] handles = [StopSignal, timer];
        var clock = new FixedStepClock();
        long last = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _heartbeat, Environment.TickCount64);
        Ready.Set();
        while (!_stopped)
        {
            long now = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _heartbeat, Environment.TickCount64);
            int steps = clock.Advance(Stopwatch.GetElapsedTime(last, now).TotalSeconds);
            last = now;
            Advance(steps);
            double remaining = clock.UntilNext - Stopwatch.GetElapsedTime(now).TotalSeconds;
            if (remaining <= 0) continue;
            timer.Arm(remaining);
            if (WaitHandle.WaitAny(handles) == 0) break;
        }
    }
}

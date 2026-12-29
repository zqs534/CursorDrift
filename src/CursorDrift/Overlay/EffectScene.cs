using System.Numerics;
using CursorDrift.Physics;

namespace CursorDrift.Overlay;

// Particles are evaluated at their actual age, so skipped render frames do not
// slow down a burst or give it a longer lifetime.
internal readonly record struct Spark(double Birth, Vector2 Origin, Vector2 Velocity,
    float Lifetime, float Size, bool Flash)
{
    internal Vector2 At(float age)
    {
        const float drag = 3.4f;
        return Origin + Velocity * ((1 - MathF.Exp(-drag * age)) / drag)
            + new Vector2(0, 280 * age * age);
    }
}

internal readonly record struct EdgeFlash(double Birth, Vector2 Start, Vector2 End,
    Vector2 Contact, float Strength, float Lifetime);

internal readonly record struct PortalRipple(double Birth, Vector2 Entry, Vector2 Exit,
    PortalKind EntryKind, float Radius, float Lifetime);

internal readonly record struct TypePulseRing(double Birth, Vector2 Position,
    float Lifetime, float Intensity);

internal sealed class EffectScene
{
    internal const float TrailLifetime = 0.115f;
    internal const int SparkCapacity = 192;
    internal const int EdgeFlashCapacity = 16;
    internal const float EdgeFlashLifetime = 0.22f;
    internal const int PortalRippleCapacity = 8;
    internal const float PortalRippleLifetime = 0.34f;
    internal const int TypePulseRingCapacity = 6;
    internal const float TypePulseRingLifetime = 0.48f;
    private const double MinTypeRingInterval = 0.065;
    private const int OrbitCueCapacity = 4;
    private const float MinHitSpeed = 160;
    private readonly MotionSample[] _trail = new MotionSample[32];
    private readonly Spark[] _sparks = new Spark[SparkCapacity];
    private readonly EdgeFlash[] _edgeFlashes = new EdgeFlash[EdgeFlashCapacity];
    private readonly OrbitCue[] _orbitCues = new OrbitCue[OrbitCueCapacity];
    private readonly PortalRipple[] _portalRipples = new PortalRipple[PortalRippleCapacity];
    private readonly GlassCrack[] _cracks = new GlassCrack[GlassCrackGenerator.MaxCracks];
    private readonly TypePulseRing[] _typeRings = new TypePulseRing[TypePulseRingCapacity];
    private readonly PinballComboTracker _combo = new();
    private readonly OrbitTracker _orbit = new();
    private readonly Random _random;
    private MotionTrace? _source;
    private GravityWell[] _wells = [];
    private PortalState _portals;
    private TypePulseCadence _typeCadence;
    private long _seenTypePulse;
    private double _lastUpdateTime = double.NegativeInfinity;
    private double _lastTypeRingTime = double.NegativeInfinity;
    private int _segments, _particles, _edgeCount, _orbitCueCount, _portalRippleCount, _crackCount, _typeRingCount;
    private bool _hudEnabled = true;
    private bool _glassCrackEnabled;
    private bool _typePulseEnabled;
    private bool _hasActiveCombo;

    internal EffectScene(int? seed = null) => _random = seed is int n ? new Random(n) : new Random();

    internal ModeKind Kind => _source?.Kind ?? ModeKind.IceDrift;
    internal ReadOnlySpan<MotionSample> Trail => _trail.AsSpan(0, _segments);
    internal ReadOnlySpan<Spark> Sparks => _sparks.AsSpan(0, _particles);
    internal ReadOnlySpan<EdgeFlash> EdgeFlashes => _edgeFlashes.AsSpan(0, _edgeCount);
    internal ReadOnlySpan<GravityWell> Wells => _wells;
    internal PortalState Portals => _portals;
    internal ReadOnlySpan<PortalRipple> PortalRipples => _portalRipples.AsSpan(0, _portalRippleCount);
    internal ReadOnlySpan<GlassCrack> GlassCracks => _glassCrackEnabled ? _cracks.AsSpan(0, _crackCount) : ReadOnlySpan<GlassCrack>.Empty;
    internal ReadOnlySpan<TypePulseRing> TypePulseRings => _typePulseEnabled ? _typeRings.AsSpan(0, _typeRingCount) : ReadOnlySpan<TypePulseRing>.Empty;
    internal ReadOnlySpan<OrbitCue> OrbitCues => _hudEnabled ? _orbitCues.AsSpan(0, _orbitCueCount) : ReadOnlySpan<OrbitCue>.Empty;
    internal bool HudEnabled => _hudEnabled;
    internal float TrailBoost => _typePulseEnabled ? _typeCadence.Intensity : 0f;
    internal Vector2 Position { get; private set; }
    internal Vector2? Anchor { get; private set; }
    internal OrbitalFrame? Satellites { get; private set; }
    internal SandboxView Sandbox { get; private set; }
    internal bool Visible => Sandbox.Board is { Enabled: true, Pieces.Length: > 0 } || HasForeground;
    internal bool HasForeground => Sandbox.Board is { Enabled: true, Start: not null } ||
        Satellites is not null || _segments != 0 || _particles != 0 || _edgeCount != 0 || _wells.Length != 0 ||
        _portals.Count != 0 || _portalRippleCount != 0 ||
        (_glassCrackEnabled && _crackCount != 0) ||
        (_typePulseEnabled && _typeRingCount != 0) ||
        (_hudEnabled && (_hasActiveCombo || _orbitCueCount != 0)) || Anchor.HasValue;

    internal bool TryGetCombo(double now, out ComboBadge badge)
    {
        if (!_hudEnabled)
        {
            badge = default;
            return false;
        }
        return _combo.TryGetBadge(now, out badge);
    }

    internal void Update(
        MotionTrace? source,
        double now,
        GravityWell[]? wells = null,
        bool hudEnabled = true,
        PortalState portals = default,
        bool glassCrackEnabled = false,
        bool typePulseEnabled = false,
        long typePulseSequence = 0,
        SandboxView sandbox = default)
    {
        Sandbox = sandbox;
        Satellites = source?.Satellites;
        _hudEnabled = hudEnabled;
        _glassCrackEnabled = glassCrackEnabled;
        _typePulseEnabled = typePulseEnabled;
        if (source != _source)
        {
            _source = source;
            _segments = _particles = _edgeCount = _orbitCueCount = _portalRippleCount = _typeRingCount = 0;
            TruncateCracks(0);
            _hasActiveCombo = false;
            _combo.Reset();
            _orbit.Reset();
            _typeCadence.Reset();
            _seenTypePulse = typePulseSequence;
            _lastUpdateTime = now;
            _lastTypeRingTime = double.NegativeInfinity;
            Position = source?.StartPosition ?? default;
            Anchor = null;
        }
        if (source is null)
        {
            _wells = [];
            _portals = default;
            _hasActiveCombo = false;
            _orbitCueCount = _portalRippleCount = _typeRingCount = 0;
            TruncateCracks(0);
            _combo.Reset();
            _orbit.Reset();
            _typeCadence.Reset();
            _seenTypePulse = typePulseSequence;
            return;
        }
        _wells = wells ?? [];
        _portals = portals;
        if (_wells.Length == 0) _orbit.Reset();
        if (!_glassCrackEnabled) TruncateCracks(0);
        if (!_typePulseEnabled)
        {
            _typeCadence.Reset();
            _typeRingCount = 0;
            _seenTypePulse = typePulseSequence;
        }

        int alive = 0;
        foreach (ref readonly var segment in Trail)
            if (now - segment.Time < TrailLifetime) _trail[alive++] = segment;
        _segments = alive;
        alive = 0;
        foreach (ref readonly var spark in Sparks)
            if (now - spark.Birth < spark.Lifetime) _sparks[alive++] = spark;
        _particles = alive;
        alive = 0;
        foreach (ref readonly var flash in EdgeFlashes)
            if (now - flash.Birth < flash.Lifetime) _edgeFlashes[alive++] = flash;
        _edgeCount = alive;
        alive = 0;
        foreach (ref readonly var cue in _orbitCues.AsSpan(0, _orbitCueCount))
            if (now - cue.Birth < cue.Lifetime) _orbitCues[alive++] = cue;
        _orbitCueCount = alive;
        alive = 0;
        foreach (ref readonly var ripple in _portalRipples.AsSpan(0, _portalRippleCount))
            if (now - ripple.Birth < ripple.Lifetime) _portalRipples[alive++] = ripple;
        _portalRippleCount = alive;
        alive = 0;
        foreach (ref readonly var crack in _cracks.AsSpan(0, _crackCount))
            if (now - crack.Birth < crack.Lifetime) _cracks[alive++] = crack;
        TruncateCracks(alive);
        alive = 0;
        foreach (ref readonly var ring in _typeRings.AsSpan(0, _typeRingCount))
            if (now - ring.Birth < ring.Lifetime) _typeRings[alive++] = ring;
        _typeRingCount = alive;

        for (int i = 0; i < MotionTrace.Capacity && source.TryRead(out var sample); i++)
        {
            Position = sample.To;
            Anchor = sample.Anchor is { } hand && Vector2.DistanceSquared(hand, Position) > 64
                ? hand : null;
            double age = now - sample.Time;
            if (sample.IsTeleport)
            {
                if (age < PortalRippleLifetime)
                {
                    MakeRoom(_portalRipples, ref _portalRippleCount, 1);
                    _portalRipples[_portalRippleCount++] = new PortalRipple(
                        sample.Time, sample.From, sample.To, sample.PortalEntry, _portals.Radius, PortalRippleLifetime);
                }
                continue;
            }
            if (sample.Speed >= 170 && sample.From != sample.To && age < TrailLifetime)
            {
                MakeRoom(_trail, ref _segments, 1);
                _trail[_segments++] = sample;
            }
            if (sample.ImpactSpeed >= MinHitSpeed && age < 0.45)
            {
                Burst(sample, age);
                if (_glassCrackEnabled && GlassCrackGenerator.ShouldTrigger(sample.ImpactSpeed) &&
                    age < GlassCrackGenerator.MaxLifetime)
                {
                    MakeRoom(_cracks, ref _crackCount, 1);
                    _cracks[_crackCount++] = GlassCrackGenerator.Create(
                        sample.To, sample.Inward, sample.ImpactSpeed, sample.Time, _random);
                }
                if (sample.HasWindowEdge)
                {
                    _combo.RecordWindowHit(sample.WindowId, sample.To, sample.Time);
                    if (age < EdgeFlashLifetime)
                    {
                        float strength = MathF.Sqrt(Math.Clamp((sample.ImpactSpeed - MinHitSpeed) / 4200, 0, 1));
                        MakeRoom(_edgeFlashes, ref _edgeCount, 1);
                        _edgeFlashes[_edgeCount++] = new EdgeFlash(
                            sample.Time, sample.EdgeStart, sample.EdgeEnd, sample.To, strength, EdgeFlashLifetime);
                    }
                }
            }
            if (_wells.Length > 0 && _orbit.Update(sample.To, sample.Time, _wells, out var orbitCue) &&
                now - orbitCue.Birth < orbitCue.Lifetime)
            {
                MakeRoom(_orbitCues, ref _orbitCueCount, 1);
                _orbitCues[_orbitCueCount++] = orbitCue;
            }
        }

        if (_typePulseEnabled)
        {
            double dt = double.IsFinite(_lastUpdateTime) && now >= _lastUpdateTime
                ? Math.Min(now - _lastUpdateTime, 0.25)
                : 1.0 / 60.0;
            _lastUpdateTime = now;
            int newPulses = typePulseSequence > _seenTypePulse
                ? (int)Math.Min(typePulseSequence - _seenTypePulse, 16)
                : 0;
            _seenTypePulse = typePulseSequence;
            float intensity = _typeCadence.Step(newPulses, (float)dt);
            if (newPulses > 0 && now - _lastTypeRingTime >= MinTypeRingInterval)
            {
                _lastTypeRingTime = now;
                MakeRoom(_typeRings, ref _typeRingCount, 1);
                _typeRings[_typeRingCount++] = new TypePulseRing(now, Position, TypePulseRingLifetime, intensity);
            }
        }
        else
        {
            _lastUpdateTime = now;
        }

        _hasActiveCombo = _hudEnabled && _combo.TryGetBadge(now, out _);
    }

    private void Burst(in MotionSample hit, double age)
    {
        float strength = MathF.Sqrt(Math.Clamp((hit.ImpactSpeed - MinHitSpeed) / 4200, 0, 1));
        int count = 5 + (int)(23 * strength);
        MakeRoom(_sparks, ref _particles, count + 1);
        if (age < 0.085f)
            _sparks[_particles++] = new(hit.Time, hit.To, default, 0.085f, 13 + 27 * strength, true);

        bool corner = hit.Inward.X != 0 && hit.Inward.Y != 0;
        var axis = corner
            ? Vector2.Normalize(new Vector2(MathF.Sign(hit.Inward.X), MathF.Sign(hit.Inward.Y)))
            : hit.Inward;
        var tangent = new Vector2(-axis.Y, axis.X);
        float spread = corner ? 0.74f : 1.36f;
        for (int i = 0; i < count; i++)
        {
            // Stratify angles across the inward half-plane, with a narrower
            // cone at a corner so both components point back into the screen.
            float angle = ((i + _random.NextSingle()) / count * 2 - 1) * spread;
            Vector2 direction = axis * MathF.Cos(angle) + tangent * MathF.Sin(angle);
            float speed = (230 + 730 * strength) * (0.23f + _random.NextSingle() * 0.77f);
            float lifetime = 0.14f + (0.12f + 0.18f * strength) * _random.NextSingle();
            if (age < lifetime)
                _sparks[_particles++] = new(hit.Time, hit.To, direction * speed,
                    lifetime, 0.45f + _random.NextSingle() * 0.55f, false);
        }
    }

    private static void MakeRoom<T>(T[] items, ref int length, int count)
    {
        int discard = length + count - items.Length;
        if (discard <= 0) return;
        length -= discard;
        Array.Copy(items, discard, items, 0, length);
    }

    private void TruncateCracks(int alive)
    {
        if (alive < _crackCount) Array.Clear(_cracks, alive, _crackCount - alive);
        _crackCount = alive;
    }
}

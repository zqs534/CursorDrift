using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CursorDrift.Core;
using CursorDrift.Physics;

namespace CursorDrift.Overlay;

internal struct FramePacer
{
    internal const double Period = 1.0 / 60;
    private double _next;

    // Advance from the deadline, not the time WPF happened to call back.
    internal readonly double Delay(double now) => Math.Max(0, _next - now);

    internal bool Due(double now)
    {
        if (now + 0.0005 < _next) return false;
        if (now - _next >= Period) _next = now;
        _next += Period;
        return true;
    }
}

internal sealed class OverlayHost : IDisposable
{
    private readonly Func<MotionTrace?> _read;
    private readonly Func<GravityWell[]>? _readWells;
    private readonly Func<bool>? _readHudEnabled;
    private readonly Func<PortalState>? _readPortals;
    private readonly Func<bool>? _readGlassCrackEnabled;
    private readonly Func<bool>? _readTypePulseEnabled;
    private readonly Func<long>? _readTypePulseSequence;
    private readonly Func<SandboxView>? _readSandbox;
    private readonly Action<Exception> _fail;
    private readonly TaskCompletionSource<DispatcherFrame> _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private volatile bool _stopping;

    internal OverlayHost(
        Func<MotionTrace?> read,
        Action<Exception> fail,
        Func<GravityWell[]>? readWells = null,
        Func<bool>? readHudEnabled = null,
        Func<PortalState>? readPortals = null,
        Func<bool>? readGlassCrackEnabled = null,
        Func<bool>? readTypePulseEnabled = null,
        Func<long>? readTypePulseSequence = null,
        Func<SandboxView>? readSandbox = null)
    {
        _read = read;
        _readWells = readWells;
        _readHudEnabled = readHudEnabled;
        _readPortals = readPortals;
        _readGlassCrackEnabled = readGlassCrackEnabled;
        _readTypePulseEnabled = readTypePulseEnabled;
        _readTypePulseSequence = readTypePulseSequence;
        _readSandbox = readSandbox;
        _fail = fail;
        _thread = new Thread(Run) { IsBackground = true, Name = "CursorDrift overlay" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    internal void Start()
    {
        _thread.Start();
        _ready.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private void Run()
    {
        try
        {
            var frame = new DispatcherFrame();
            using var renderer = new OverlayRenderer(
                _read, _readWells, _readHudEnabled,
                _readPortals, _readGlassCrackEnabled, _readTypePulseEnabled, _readTypePulseSequence, _readSandbox);
            _ready.SetResult(frame);
            if (!_stopping) Dispatcher.PushFrame(frame);
            if (!_stopping) _fail(new InvalidOperationException("覆盖层消息循环意外退出。"));
        }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
            _fail(ex);
        }
        finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
    }

    public void Dispose()
    {
        _stopping = true;
        if (_ready.Task.IsCompletedSuccessfully) _ready.Task.Result.Continue = false;
        if (_thread.IsAlive) _thread.Join(500);
    }
}

// Keep each monitor attached to the same two layers. A frame with only
// unchanged sandbox geometry needs neither new drawings nor a bounds walk.
internal sealed class OverlayDrawing
{
    private readonly SandboxPainter _sandbox = new();
    private readonly DrawingGroup _foreground = new();
    private Rect _bounds = Rect.Empty;
    internal DrawingGroup Root { get; } = new();

    internal OverlayDrawing()
    {
        Root.Children.Add(_sandbox.Drawing);
        Root.Children.Add(_foreground);
    }

    internal Rect Update(EffectScene scene, double now)
    {
        bool changed = _sandbox.Update(scene.Sandbox);
        if (scene.HasForeground)
        {
            using var dc = _foreground.Open();
            EffectPainter.DrawForeground(dc, scene, now);
        }
        else if (_foreground.Children.Count != 0) _foreground.Children.Clear();
        else if (!changed) return _bounds;

        return _bounds = Root.Bounds;
    }
}

internal sealed class OverlayRenderer : IDisposable
{
    private readonly Func<MotionTrace?> _read;
    private readonly Func<GravityWell[]>? _readWells;
    private readonly Func<bool>? _readHudEnabled;
    private readonly Func<PortalState>? _readPortals;
    private readonly Func<bool>? _readGlassCrackEnabled;
    private readonly Func<bool>? _readTypePulseEnabled;
    private readonly Func<long>? _readTypePulseSequence;
    private readonly Func<SandboxView>? _readSandbox;
    private readonly List<OverlaySurface> _surfaces = new();
    private readonly OverlayDrawing _drawing = new();
    private readonly EffectScene _scene = new();
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly HighResolutionTimer _timer = new();
    private readonly RegisteredWaitHandle _wait;
    private readonly Action _tick;
    private MonitorBounds? _layout;
    private FramePacer _pacer;
    private volatile bool _disposed;
    private bool _drawn;

    internal OverlayRenderer(
        Func<MotionTrace?> read,
        Func<GravityWell[]>? readWells = null,
        Func<bool>? readHudEnabled = null,
        Func<PortalState>? readPortals = null,
        Func<bool>? readGlassCrackEnabled = null,
        Func<bool>? readTypePulseEnabled = null,
        Func<long>? readTypePulseSequence = null,
        Func<SandboxView>? readSandbox = null)
    {
        _read = read;
        _readWells = readWells;
        _readHudEnabled = readHudEnabled;
        _readPortals = readPortals;
        _readGlassCrackEnabled = readGlassCrackEnabled;
        _readTypePulseEnabled = readTypePulseEnabled;
        _readTypePulseSequence = readTypePulseSequence;
        _readSandbox = readSandbox;
        _tick = Tick;
        try
        {
            SetLayout(NativeMethods.ReadBounds());
            _timer.Arm(FramePacer.Period);
            _wait = ThreadPool.RegisterWaitForSingleObject(_timer, Wake, null, Timeout.Infinite, false);
        }
        catch
        {
            _timer.Dispose();
            CloseSurfaces();
            throw;
        }
    }

    private void SetLayout(MonitorBounds layout)
    {
        if (layout == _layout) return;
        if (_layout is null || !layout.Screens.SequenceEqual(_layout.Screens))
        {
            CloseSurfaces();
            try
            {
                foreach (var screen in layout.Screens)
                    _surfaces.Add(new OverlaySurface(screen, _drawing.Root));
            }
            catch
            {
                CloseSurfaces();
                throw;
            }
        }
        _layout = layout;
    }

    private void Wake(object? state, bool timedOut)
    {
        if (!_disposed) _dispatcher.BeginInvoke(DispatcherPriority.Render, _tick);
    }

    private void Tick()
    {
        if (_disposed) return;
        // Rearm only after this callback reaches the dispatcher. At most one
        // frame can be pending, even when the compositor falls behind.
        double now = MotionTrace.Now;
        bool due = _pacer.Due(now);
        _timer.Arm(_pacer.Delay(now));
        if (!due) return;

        var trace = _read();
        if (trace is not null) SetLayout(trace.Bounds);
        _scene.Update(
            trace,
            now,
            _readWells?.Invoke(),
            _readHudEnabled?.Invoke() ?? true,
            _readPortals?.Invoke() ?? default,
            _readGlassCrackEnabled?.Invoke() ?? true,
            _readTypePulseEnabled?.Invoke() ?? false,
            _readTypePulseSequence?.Invoke() ?? 0,
            _readSandbox?.Invoke() ?? default);
        if (!_drawn && !_scene.Visible) return;
        _drawn = _scene.Visible;

        // Record once, then let each monitor clip to its own viewport.
        Rect content = _drawing.Update(_scene, now);
        foreach (var surface in _surfaces) surface.Present(content);
    }

    private void CloseSurfaces()
    {
        foreach (var surface in _surfaces) surface.Dispose();
        _surfaces.Clear();
    }

    public void Dispose()
    {
        _disposed = true;
        _wait.Unregister(null);
        _timer.Dispose();
        CloseSurfaces();
    }
}

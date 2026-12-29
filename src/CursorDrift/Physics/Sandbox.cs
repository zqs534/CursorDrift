using System.Numerics;
using CursorDrift.Core;

namespace CursorDrift.Physics;

internal enum SandboxTool { Wall, Spring, Platform, Bumper, Slow, Boost, Spinner }

// Two desktop points are enough to reconstruct the shape, including launch direction.
internal readonly record struct SandboxPiece(SandboxTool Tool, int X, int Y, int EndX, int EndY)
{
    internal const float Spin = 2.1f;
    internal const float HalfThickness = 9;
    // Session-relative, so a reloaded blade starts at the drawn heading.
    internal double PlacedAt { get; init; }
    internal bool Valid => Enum.IsDefined(Tool) && Math.Abs((long)X) <= 1000000 &&
        Math.Abs((long)Y) <= 1000000 && Math.Abs((long)EndX) <= 1000000 && Math.Abs((long)EndY) <= 1000000 &&
        Vector2.DistanceSquared(new(X, Y), new(EndX, EndY)) >= 12 * 12;

    internal float Rotation(double seconds) => (float)((seconds - PlacedAt) * Spin % Math.Tau);

    internal WindowRect Shape(double seconds)
    {
        var d = new Vector2(EndX - X, EndY - Y);
        float angle = MathF.Atan2(d.Y, d.X);
        if (Tool is SandboxTool.Bumper or SandboxTool.Spinner)
        {
            int radius = Math.Clamp((int)d.Length(), 18, 240);
            if (Tool == SandboxTool.Spinner) angle += Rotation(seconds);
            return new(X - radius, Y - radius, X + radius, Y + radius, Tool: Tool, Angle: angle);
        }
        int left = Math.Min(X, EndX), right = Math.Max(X, EndX);
        int top = Math.Min(Y, EndY), bottom = Math.Max(Y, EndY);
        if (right - left < 12) { left = (left + right) / 2 - 6; right = left + 12; }
        if (bottom - top < 12) { top = (top + bottom) / 2 - 6; bottom = top + 12; }
        if (Tool == SandboxTool.Platform) bottom = top + 8;
        return new(left, top, right, bottom, Tool: Tool, Angle: angle);
    }

    // Clip each leg of the trajectory against the field. A single step can
    // cross both edges of a narrow strip without any sample landing inside.
    internal static void ApplyFields(ReadOnlySpan<WindowRect> obstacles, Vector2 from, Vector2 travel,
        float seconds, ref Vector2 velocity)
    {
        foreach (ref readonly var area in obstacles)
        {
            if (!area.IsField) continue;
            float enter = 0, exit = 1;
            if (!Clip(from.X, travel.X, area.Left, area.Right, ref enter, ref exit) ||
                !Clip(from.Y, travel.Y, area.Top, area.Bottom, ref enter, ref exit)) continue;
            float dt = seconds * (exit - enter);
            velocity = area.Tool == SandboxTool.Slow
                ? velocity * MathF.Exp(-10f * dt)
                : Motion.LimitSpeed(velocity + area.Axis * (6800 * dt));
        }
    }

    private static bool Clip(float start, float delta, int min, int max, ref float enter, ref float exit)
    {
        if (delta == 0) return start > min && start < max;
        float a = (min - start) / delta, b = (max - start) / delta;
        enter = MathF.Max(enter, MathF.Min(a, b));
        exit = MathF.Min(exit, MathF.Max(a, b));
        return exit > enter;
    }
}

// Published by the input thread. Arrays are replaced on edit, never mutated.
internal sealed record SandboxBoard(SandboxPiece[] Pieces, SandboxTool Tool = SandboxTool.Wall,
    Vector2? Start = null, bool Enabled = true)
{
    internal const int Limit = 24;
    internal static readonly SandboxBoard Empty = new([]);
    internal static readonly string[] Names =
        ["普通挡板", "超弹挡板", "单向平台", "弹射圆盘", "减速区", "加速带", "旋转挡板"];

    internal SandboxPiece Draft(Vector2 p) => new(Tool, (int)Start!.Value.X, (int)Start.Value.Y, (int)p.X, (int)p.Y);

    internal SandboxBoard Place(Vector2 p, double seconds = 0)
    {
        if (Pieces.Length >= Limit) return this;
        if (Start is null) return this with { Start = p, Enabled = true };
        var item = Draft(p) with { PlacedAt = seconds };
        return this with { Pieces = item.Valid ? [.. Pieces, item] : Pieces, Start = null };
    }

    internal SandboxBoard Undo() => Start.HasValue ? this with { Start = null } :
        Pieces.Length == 0 ? this : this with { Pieces = Pieces[..^1] };

    internal SandboxBoard RemoveAt(Vector2 p, double seconds)
    {
        if (Start.HasValue) return this with { Start = null };
        for (int i = Pieces.Length - 1; i >= 0; i--)
        {
            var area = Pieces[i].Shape(seconds);
            if (!area.Covers(p, 10)) continue;
            return this with { Pieces = [.. Pieces.AsSpan(0, i), .. Pieces.AsSpan(i + 1)] };
        }
        return this;
    }
}

internal readonly record struct SandboxView(SandboxBoard? Board, Vector2 Cursor, double Seconds);

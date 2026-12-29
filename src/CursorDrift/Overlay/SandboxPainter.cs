using System.Numerics;
using System.Windows;
using System.Windows.Media;
using CursorDrift.Core;
using CursorDrift.Physics;

namespace CursorDrift.Overlay;

internal sealed class SandboxPainter
{
    private sealed class Finish
    {
        internal readonly Pen Rim, Glow;
        internal readonly Brush Fill;

        internal Finish(uint color)
        {
            SolidColorBrush Brush(byte alpha)
            {
                var b = new SolidColorBrush(Color.FromArgb(alpha, (byte)(color >> 16), (byte)(color >> 8), (byte)color));
                b.Freeze();
                return b;
            }
            Fill = Brush(32);
            Rim = new Pen(Brush(225), 1.7);
            Glow = new Pen(Brush(42), 7);
            Rim.Freeze();
            Glow.Freeze();
        }
    }

    private static readonly Finish[] Finishes = [new(0x59dfff), new(0xffaa48), new(0xb8ee74),
        new(0xff658e), new(0xbb91ff), new(0x40e8b0), new(0xffda72)];

    private SandboxPiece[] _pieces = [];
    private readonly List<(SandboxPiece Piece, float Heading, RotateTransform Rotation)> _spinners = [];
    private double _seconds;
    internal DrawingGroup Drawing { get; } = new();

    // Retain the placed pieces in edit order. Only the transforms move, so
    // a spinning paddle can still sit between two overlapping static pieces.
    internal bool Update(SandboxView view)
    {
        SandboxPiece[] pieces = view.Board is { Enabled: true } board ? board.Pieces : [];
        if (pieces != _pieces)
        {
            _pieces = pieces;
            _spinners.Clear();
            using var dc = Drawing.Open();
            foreach (var piece in pieces)
            {
                var area = piece.Shape(piece.PlacedAt);
                if (piece.Tool != SandboxTool.Spinner)
                {
                    DrawPiece(dc, area);
                    continue;
                }
                var rotation = new RotateTransform(0, piece.X, piece.Y);
                _spinners.Add((piece, area.Angle, rotation));
                dc.PushTransform(rotation);
                DrawPiece(dc, area with { Angle = 0 });
                dc.Pop();
            }
        }
        else if (_spinners.Count == 0 || _seconds == view.Seconds) return false;

        _seconds = view.Seconds;
        foreach (var (piece, heading, rotation) in _spinners)
            rotation.Angle = (heading + piece.Rotation(_seconds)) * (180.0 / Math.PI);
        return true;
    }

    internal static void DrawDraft(DrawingContext dc, SandboxView view)
    {
        if (view.Board is not { Enabled: true, Start: { } start } board) return;
        var draft = board.Draft(view.Cursor);
        var pen = Finishes[(int)board.Tool].Rim;
        dc.PushOpacity(0.65);
        if (draft.Valid) DrawPiece(dc, draft.Shape(0));
        dc.DrawLine(pen, At(start), At(view.Cursor));
        dc.Pop();
        dc.DrawEllipse(Brushes.White, pen, At(start), 4, 4);
        dc.DrawEllipse(null, pen, At(view.Cursor), 6, 6);
    }

    private static Point At(Vector2 p) => new(p.X, p.Y);

    internal static void DrawPiece(DrawingContext dc, WindowRect area)
    {
        var f = Finishes[(int)area.Tool!.Value];
        var c = area.Center;
        float radius = area.Width / 2f;
        if (area.Tool == SandboxTool.Bumper)
        {
            dc.DrawEllipse(null, f.Glow, At(c), radius, radius);
            dc.DrawEllipse(f.Fill, f.Rim, At(c), radius, radius);
            dc.DrawEllipse(null, f.Rim, At(c), radius - 7, radius - 7);
            dc.DrawEllipse(f.Rim.Brush, null, At(c), 4, 4);
            return;
        }
        if (area.Tool == SandboxTool.Spinner)
        {
            var d = area.Axis * radius;
            var side = new Vector2(-area.Axis.Y, area.Axis.X) * SandboxPiece.HalfThickness;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var end = c + d * sign;
                dc.DrawLine(f.Glow, At(c), At(end));
                dc.DrawLine(f.Rim, At(end + side), At(end - side));
                dc.DrawLine(f.Rim, At(c - d + side * sign), At(c + d + side * sign));
            }
            dc.DrawEllipse(f.Rim.Brush, f.Glow, At(c), 4, 4);
            return;
        }

        var rect = new Rect(area.Left, area.Top, area.Width, area.Height);
        dc.DrawRoundedRectangle(null, f.Glow, rect, 4, 4);
        dc.DrawRoundedRectangle(f.Fill, f.Rim, rect, 4, 4);
        switch (area.Tool)
        {
            case SandboxTool.Platform:
                dc.DrawLine(f.Rim, new(area.Left, area.Top), new(area.Right, area.Top));
                Chevron(dc, c - Vector2.UnitY * 12, -Vector2.UnitY, f.Rim);
                break;
            case SandboxTool.Boost:
                for (int i = -1; i <= 1; i++) Chevron(dc, c + area.Axis * (i * 10), area.Axis, f.Rim);
                break;
            case SandboxTool.Slow:
                for (int i = -1; i <= 1; i++)
                    dc.DrawLine(f.Rim, At(c + new Vector2(i * 6, -5)), At(c + new Vector2(i * 6, 5)));
                break;
            case SandboxTool.Spring:
                var a = area.Width >= area.Height ? Vector2.UnitX : Vector2.UnitY;
                var b = new Vector2(-a.Y, a.X);
                for (int i = -2; i < 2; i++)
                {
                    var k = b * (i % 2 == 0 ? 4 : -4);
                    dc.DrawLine(f.Rim, At(c + a * (i * 5) + k), At(c + a * ((i + 1) * 5) - k));
                }
                break;
        }
    }

    private static void Chevron(DrawingContext dc, Vector2 c, Vector2 axis, Pen pen)
    {
        var side = new Vector2(-axis.Y, axis.X) * 5;
        dc.DrawLine(pen, At(c - axis * 3 + side), At(c + axis * 3));
        dc.DrawLine(pen, At(c - axis * 3 - side), At(c + axis * 3));
    }
}

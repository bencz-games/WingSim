using Microsoft.Xna.Framework;

namespace WingSim.Engine.UI.Rendering;

/// <summary>Axis-aligned rectangle in UI design units (floating point, y down).</summary>
public readonly record struct UiRect(float X, float Y, float W, float H)
{
    public float Left => X;
    public float Top => Y;
    public float Right => X + W;
    public float Bottom => Y + H;
    public Vector2 Center => new(X + W * 0.5f, Y + H * 0.5f);
    public Vector2 Position => new(X, Y);
    public bool IsEmpty => W <= 0 || H <= 0;

    public static UiRect FromEdges(float left, float top, float right, float bottom) => new(left, top, right - left, bottom - top);

    public bool Contains(Vector2 p) => p.X >= X && p.X < X + W && p.Y >= Y && p.Y < Y + H;

    public UiRect Inflate(float d) => new(X - d, Y - d, W + 2 * d, H + 2 * d);

    public UiRect Inset(float left, float top, float right, float bottom) => new(X + left, Y + top, W - left - right, H - top - bottom);

    public UiRect Inset(float d) => Inset(d, d, d, d);

    public UiRect Offset(float dx, float dy) => new(X + dx, Y + dy, W, H);

    public UiRect Intersect(UiRect o)
    {
        float l = Math.Max(X, o.X), t = Math.Max(Y, o.Y);
        float r = Math.Min(Right, o.Right), b = Math.Min(Bottom, o.Bottom);
        return new UiRect(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
    }

    /// <summary>Slices <paramref name="size"/> off the top: (slice, remainder).</summary>
    public (UiRect Slice, UiRect Remainder) CutTop(float size, float gap = 0) =>
        (new UiRect(X, Y, W, size), new UiRect(X, Y + size + gap, W, Math.Max(0, H - size - gap)));

    public (UiRect Slice, UiRect Remainder) CutBottom(float size, float gap = 0) =>
        (new UiRect(X, Bottom - size, W, size), new UiRect(X, Y, W, Math.Max(0, H - size - gap)));

    public (UiRect Slice, UiRect Remainder) CutLeft(float size, float gap = 0) =>
        (new UiRect(X, Y, size, H), new UiRect(X + size + gap, Y, Math.Max(0, W - size - gap), H));

    public (UiRect Slice, UiRect Remainder) CutRight(float size, float gap = 0) =>
        (new UiRect(Right - size, Y, size, H), new UiRect(X, Y, Math.Max(0, W - size - gap), H));
}

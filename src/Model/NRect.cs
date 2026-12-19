using System;

namespace BackstagePass.HighwayFocus.Model;

/// <summary>
/// A rectangle in normalized viewport space (0..1, origin bottom-left), the same convention as
/// <c>Camera.rect</c>. Kept free of Unity types so the layout math can be tested offline.
/// </summary>
public readonly struct NRect : IEquatable<NRect>
{
    public readonly float X, Y, W, H;

    public NRect(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }

    public float XMax => X + W;
    public float YMax => Y + H;
    public float CenterX => X + W * 0.5f;

    public static readonly NRect Unit = new(0, 0, 1, 1);

    /// <summary>Intersection with another rect (zero size if they don't overlap).</summary>
    public NRect Intersect(NRect o)
    {
        float x0 = Math.Max(X, o.X), y0 = Math.Max(Y, o.Y);
        float x1 = Math.Min(XMax, o.XMax), y1 = Math.Min(YMax, o.YMax);
        return new NRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    public bool ApproxEquals(NRect o, float eps = 1e-5f) =>
        Math.Abs(X - o.X) <= eps && Math.Abs(Y - o.Y) <= eps && Math.Abs(W - o.W) <= eps && Math.Abs(H - o.H) <= eps;

    /// <summary>Bitwise-exact equality (used to verify that "Default" restores the game's values exactly).</summary>
    public bool Equals(NRect o) => X.Equals(o.X) && Y.Equals(o.Y) && W.Equals(o.W) && H.Equals(o.H);
    public override bool Equals(object obj) => obj is NRect r && Equals(r);
    public override int GetHashCode() => HashCode.Combine(X, Y, W, H);
    public static bool operator ==(NRect a, NRect b) => a.Equals(b);
    public static bool operator !=(NRect a, NRect b) => !a.Equals(b);

    public override string ToString() => $"({X:0.####}, {Y:0.####}, {W:0.####}, {H:0.####})";
}

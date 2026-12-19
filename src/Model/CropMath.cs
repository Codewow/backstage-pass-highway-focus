namespace BackstagePass.HighwayFocus.Model;

/// <summary>
/// Crop projection: when a highway's desired rect R extends past the screen, the camera viewport is the
/// visible part V and the projection is <c>M * P</c>, where P is the projection for R's aspect and M maps
/// R's normalized device coordinates onto V's. The camera then draws exactly the V-part of the image that
/// would fill R – nothing outside the original view becomes visible.
/// </summary>
public static class CropMath
{
    /// <summary>NDC scale/offset per axis: ndc_V = s * ndc_R + t.</summary>
    public static (float sx, float tx, float sy, float ty) Coefficients(NRect r, NRect v)
    {
        float sx = r.W / v.W;
        float tx = (2f * (r.X - v.X) + r.W - v.W) / v.W;
        float sy = r.H / v.H;
        float ty = (2f * (r.Y - v.Y) + r.H - v.H) / v.H;
        return (sx, tx, sy, ty);
    }

    /// <summary>Row-major 4x4 clip-space crop matrix M (x' = sx·x + tx·w, y' = sy·y + ty·w).</summary>
    public static float[] Matrix(NRect r, NRect v)
    {
        var (sx, tx, sy, ty) = Coefficients(r, v);
        return new float[]
        {
            sx, 0, 0, tx,
            0, sy, 0, ty,
            0, 0, 1, 0,
            0, 0, 0, 1,
        };
    }

    /// <summary>Row-major 4x4 product a·b.</summary>
    public static float[] Multiply(float[] a, float[] b)
    {
        var m = new float[16];
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
            {
                float s = 0;
                for (int k = 0; k < 4; k++) s += a[r * 4 + k] * b[k * 4 + c];
                m[r * 4 + c] = s;
            }
        return m;
    }

    /// <summary>Screen-space (normalized) x of an NDC x inside rect r.</summary>
    public static float NdcToScreen(float ndc, float rectPos, float rectSize) => rectPos + (ndc + 1f) * 0.5f * rectSize;
}

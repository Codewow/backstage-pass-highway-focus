using System;

namespace BackstagePass.HighwayFocus.Model;

/// <summary>Finds room for the preview panel beside (or above/below) the menu so it never covers it.</summary>
public static class PreviewPlacement
{
    public const float BaseW = 440, BaseH = 300, Margin = 24, MinScale = 0.55f;

    /// <summary>
    /// Screen <paramref name="vw"/>×<paramref name="vh"/>, menu rect (top-left origin). Picks the free strip (right, left,
    /// below, above) that fits the largest preview (aspect kept, scale MinScale..1), centred in that strip.
    /// Returns false if no strip fits even at MinScale.
    /// </summary>
    public static bool Place(float vw, float vh, float mx, float my, float mw, float mh, out float x, out float y, out float w, out float h)
    {
        x = y = 0; w = BaseW; h = BaseH;
        float best = 0; int side = -1;
        // free strips: (x, y, width, height)
        var strips = new (float X, float Y, float W, float H)[]
        {
            (mx + mw, 0, vw - (mx + mw), vh),   // right
            (0, 0, mx, vh),                     // left
            (0, my + mh, vw, vh - (my + mh)),   // below
            (0, 0, vw, my),                     // above
        };
        for (int i = 0; i < strips.Length; i++)
        {
            var s = strips[i];
            float scale = Math.Min(1f, Math.Min((s.W - 2 * Margin) / BaseW, (s.H - 2 * Margin) / BaseH));
            if (scale >= MinScale && scale > best + 1e-3f) { best = scale; side = i; }
        }
        if (side < 0) return false;
        var st = strips[side];
        w = BaseW * best; h = BaseH * best;
        x = st.X + (st.W - w) * 0.5f;
        y = st.Y + (st.H - h) * 0.5f;
        return true;
    }
}

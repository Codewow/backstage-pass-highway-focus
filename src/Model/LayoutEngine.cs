using System;
using System.Collections.Generic;

namespace BackstagePass.HighwayFocus.Model;

/// <summary>One highway as the game laid it out this frame.</summary>
public struct HighwayInput
{
    /// <summary>The camera rect the game computed (normalized, bottom-left origin).</summary>
    public NRect Game;
    public bool IsLocal;
    /// <summary>1..4 for local players (band order), 0 for remote.</summary>
    public int LocalSlot;
    /// <summary>Instrument group ("Guitar", "Drums", "Pad", "Other").</summary>
    public string Group;

    public HighwayInput(NRect game, bool isLocal, int localSlot = 0, string group = null)
    { Game = game; IsLocal = isLocal; LocalSlot = localSlot; Group = group; }
}

/// <summary>What to apply to one highway.</summary>
public struct HighwayOutput
{
    /// <summary>False = leave the game's values alone (Default mode).</summary>
    public bool Override;
    /// <summary>The full (possibly partly off-screen) rect the highway image should fill.</summary>
    public NRect Desired;
    /// <summary>The on-screen part of <see cref="Desired"/>; this becomes <c>Camera.rect</c>.</summary>
    public NRect Viewport;
    /// <summary>Desired extends past the screen: a crop projection is needed.</summary>
    public bool Cropped;
    /// <summary>Move/scale the per-player HUD.</summary>
    public bool MoveHud;
    /// <summary>HUD anchored position as fractions of the canvas size (x relative to the centre, y from the bottom).</summary>
    public float HudX, HudY;
    public float HudScale;
}

/// <summary>
/// Pure layout math: game rects + settings → viewport rects. Applied after the game's own layout, to the
/// rendering side only (camera viewport and HUD transform).
/// </summary>
public static class LayoutEngine
{
    /// <summary>Tolerance for "already on screen" checks, so the game's own rects pass through bit-exact.</summary>
    public const float Eps = 1e-4f;

    public static HighwayOutput[] Compute(IReadOnlyList<HighwayInput> inputs, FocusSettings s, bool cropSupported)
    {
        int n = inputs?.Count ?? 0;
        var outs = new HighwayOutput[n];
        if (n == 0) return outs;

        if (s == null || s.Mode == LayoutMode.Default)
        {
            for (int i = 0; i < n; i++)
                outs[i] = new HighwayOutput { Override = false, Desired = inputs[i].Game, Viewport = inputs[i].Game };
            return outs;
        }

        bool crop = cropSupported && s.AllowCrop;
        var views = new PlayerView[n];
        var w = new float[n];
        var h = new float[n];
        var x = new float[n];
        var y = new float[n];
        for (int i = 0; i < n; i++)
        {
            var g = inputs[i].Game;
            float scale;
            if (inputs[i].IsLocal)
            {
                views[i] = s.Get(inputs[i].LocalSlot, inputs[i].Group);
                scale = PlayerView.Clampf(views[i].Scale, FocusSettings.MinLocalScale, FocusSettings.MaxLocalScale, 1f);
            }
            else scale = PlayerView.Clampf(s.RemoteScale, FocusSettings.MinRemoteScale, FocusSettings.MaxRemoteScale, 1f);
            w[i] = scale == 1f ? g.W : g.W * scale;
            h[i] = scale == 1f ? g.H : g.H * scale;
            // In place: shrink/grow around the bottom centre of the game's column.
            x[i] = scale == 1f ? g.X : g.X + (g.W - w[i]) * 0.5f;
            y[i] = g.Y;
        }

        var locals = new List<int>();
        var remotes = new List<int>();
        for (int i = 0; i < n; i++) (inputs[i].IsLocal ? locals : remotes).Add(i);

        if (s.RemotePlacement == RemotePlacement.Sides && remotes.Count > 0)
        {
            // Remotes alternate: first half packed from the left edge, the rest from the right edge.
            int leftCount = (remotes.Count + 1) / 2;
            float left = 0, right = 1;
            for (int k = 0; k < remotes.Count; k++)
            {
                int i = remotes[k];
                if (k < leftCount) { x[i] = left; left += w[i]; }
                else { right -= w[i]; x[i] = right; }
            }
            // Right group: keep band order left-to-right.
            ReverseRightGroup(remotes, leftCount, x, w);
            PlaceRow(locals, w, x, left, right);
        }
        else if (s.RemotePlacement == RemotePlacement.BottomStrip && remotes.Count > 0)
        {
            float strip = 0;
            foreach (var i in remotes) { strip = Math.Max(strip, h[i]); y[i] = 0; }
            PlaceRow(remotes, w, x, 0, 1);
            PlaceRow(locals, w, x, 0, 1);
            foreach (var i in locals) y[i] = inputs[i].Game.Y + strip;
        }

        for (int i = 0; i < n; i++)
        {
            bool local = inputs[i].IsLocal;
            if (local)
            {
                var v = views[i];
                float ox = PlayerView.Clampf(v.OffsetX, -FocusSettings.MaxOffsetX, FocusSettings.MaxOffsetX, 0);
                float oy = PlayerView.Clampf(v.OffsetY, 0, FocusSettings.MaxOffsetY, 0);
                if (ox != 0) x[i] += ox;
                if (oy != 0) y[i] += oy;
            }

            float wi = w[i], hi = h[i], xi = x[i], yi = y[i];
            if (!crop)
            {
                // Without crop support a highway must fit on screen: limit its size, keep its bottom centre.
                float f = Math.Min(1f, Math.Min(1f / wi, 1f / hi));
                if (f < 1f)
                {
                    float cx = xi + wi * 0.5f;
                    wi *= f; hi *= f;
                    xi = cx - wi * 0.5f;
                }
            }
            ClampAxis(ref xi, wi);
            ClampAxis(ref yi, hi);

            var desired = new NRect(xi, yi, wi, hi);
            var vis = desired;
            bool cropped = xi < -Eps || yi < -Eps || xi + wi > 1 + Eps || yi + hi > 1 + Eps;
            if (cropped) vis = desired.Intersect(NRect.Unit);

            bool moveHud = local ? views[i].KeepHudAttached : s.RemoteHudFollows;
            outs[i] = new HighwayOutput
            {
                Override = true,
                Desired = desired,
                Viewport = vis,
                Cropped = cropped,
                MoveHud = moveHud,
                HudX = desired.CenterX - 0.5f,
                HudY = desired.Y,
                HudScale = Math.Min(desired.H, s.MaxHudScale),
            };
        }
        return outs;
    }

    static void ReverseRightGroup(List<int> remotes, int leftCount, float[] x, float[] w)
    {
        // The loop above filled the right group from the edge inward (first = rightmost). Re-pack so the
        // first right-group player is leftmost, matching the game's left-to-right band order.
        if (remotes.Count - leftCount < 2) return;
        float start = 1;
        for (int k = leftCount; k < remotes.Count; k++) start -= w[remotes[k]];
        for (int k = leftCount; k < remotes.Count; k++) { int i = remotes[k]; x[i] = start; start += w[i]; }
    }

    /// <summary>
    /// Places a group side by side, centred on the screen and kept inside [start, end]. If the group is wider
    /// than the space, members overlap evenly so the group spans exactly [start, end].
    /// </summary>
    internal static void PlaceRow(List<int> idx, float[] w, float[] x, float start, float end)
    {
        if (idx.Count == 0) return;
        float total = 0;
        foreach (var i in idx) total += w[i];
        float avail = end - start;
        if (total <= avail + Eps)
        {
            float x0 = 0.5f - total * 0.5f;
            x0 = Math.Max(start, Math.Min(end - total, x0));
            foreach (var i in idx) { x[i] = x0; x0 += w[i]; }
        }
        else if (idx.Count == 1)
        {
            x[idx[0]] = start + (avail - w[idx[0]]) * 0.5f;
        }
        else
        {
            int k = idx.Count;
            for (int j = 0; j < k; j++)
            {
                int i = idx[j];
                x[i] = start + (end - w[i] - start) * j / (k - 1);
            }
        }
    }

    /// <summary>
    /// Keeps a 1-D span on screen: if it fits it must lie inside [0,1]; if it is larger than the screen it must
    /// cover it. Values already within <see cref="Eps"/> are left untouched (bit-exact pass-through).
    /// </summary>
    internal static void ClampAxis(ref float pos, float size)
    {
        if (size <= 1f)
        {
            if (pos < -Eps) pos = 0;
            else if (pos + size > 1 + Eps) pos = 1 - size;
        }
        else
        {
            if (pos > Eps) pos = 0;
            else if (pos + size < 1 - Eps) pos = 1 - size;
        }
    }
}

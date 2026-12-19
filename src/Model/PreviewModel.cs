using System;
using System.Collections.Generic;

namespace BackstagePass.HighwayFocus.Model;

/// <summary>The game's own highway layout (GameplayManager.PositionTracks, decoded; see docs/research.md §3).</summary>
public static class GameLayout
{
    /// <summary>Camera rects for <paramref name="n"/> highways on a <paramref name="screenW"/>×<paramref name="screenH"/> screen.</summary>
    public static NRect[] Rects(int n, float screenW, float screenH)
    {
        if (n <= 0) return Array.Empty<NRect>();
        float min = n == 1 ? 0.92f : n == 2 ? 0.88f : 0.71f;
        float inv = 1f / n;
        float colW = screenW * inv;
        float h = screenH > 0 ? colW / (screenH * 0.835f) : min;
        if (!(min > h)) h = min;
        var r = new NRect[n];
        for (int i = 0; i < n; i++) r[i] = new NRect(i * inv, 0, inv, h);
        return r;
    }
}

/// <summary>One highway in the menu preview.</summary>
public sealed class PreviewBox
{
    public string Label;
    public bool IsLocal;
    public int LocalSlot;
    public string Group;
    /// <summary>The panel's own player (drawn highlighted).</summary>
    public bool Highlight;
    public NRect Game;
    public NRect Desired;
    public NRect Viewport;
    public bool Cropped;
    /// <summary>Approximate strikeline height (normalized screen y) inside <see cref="Desired"/>.</summary>
    public float StrikeY;
}

/// <summary>
/// Builds the schematic shown next to the native menu rows: an example band laid out with the game's formula,
/// then with <see cref="LayoutEngine"/> exactly as during a song.
/// </summary>
public static class PreviewModel
{
    /// <summary>
    /// Strikeline height as a fraction of the highway image, measured from its bottom. Approximate (the real value
    /// depends on the highway camera); only used for the schematic.
    /// </summary>
    public const float StrikelineFraction = 0.18f;

    public const int MaxLocal = 4, MaxOnline = 3;

    /// <summary>Band choices of the preview's "example band" row: (local, online) for 1–4 local × 0–3 online.</summary>
    public static readonly (int local, int online)[] BandChoices = BuildChoices();

    static (int, int)[] BuildChoices()
    {
        var l = new List<(int, int)>();
        for (int a = 1; a <= MaxLocal; a++)
            for (int b = 0; b <= MaxOnline; b++) l.Add((a, b));
        return l.ToArray();
    }

    public static string BandLabel(int local, int online) =>
        (local == 1 ? "1 local player" : $"{local} local players") + (online == 0 ? "" : online == 1 ? " + 1 online" : $" + {online} online");

    public static int BandIndex(int local, int online)
    {
        local = Math.Max(1, Math.Min(MaxLocal, local));
        online = Math.Max(0, Math.Min(MaxOnline, online));
        return (local - 1) * (MaxOnline + 1) + online;
    }

    /// <summary>The example band's inputs: local players first (P1..), then online players, in band order.</summary>
    public static List<HighwayInput> Inputs(int local, int online, IReadOnlyList<string> localGroups, float screenW, float screenH)
    {
        local = Math.Max(0, Math.Min(MaxLocal, local));
        online = Math.Max(0, Math.Min(MaxOnline, online));
        var rects = GameLayout.Rects(local + online, screenW, screenH);
        var l = new List<HighwayInput>(rects.Length);
        for (int i = 0; i < rects.Length; i++)
        {
            bool isLocal = i < local;
            string g = isLocal && localGroups != null && i < localGroups.Count ? localGroups[i] : null;
            l.Add(new HighwayInput(rects[i], isLocal, isLocal ? i + 1 : 0, isLocal ? g ?? "Guitar" : null));
        }
        return l;
    }

    public static List<PreviewBox> Build(int local, int online, IReadOnlyList<string> localGroups, float screenW, float screenH,
        FocusSettings s, bool cropSupported, int highlightSlot = 0)
    {
        var inputs = Inputs(local, online, localGroups, screenW, screenH);
        var outs = LayoutEngine.Compute(inputs, s, cropSupported);
        var boxes = new List<PreviewBox>(inputs.Count);
        for (int i = 0; i < inputs.Count; i++)
        {
            var inp = inputs[i];
            var o = outs[i];
            boxes.Add(new PreviewBox
            {
                IsLocal = inp.IsLocal,
                LocalSlot = inp.LocalSlot,
                Group = inp.Group,
                Label = inp.IsLocal ? $"P{inp.LocalSlot} {inp.Group}" : "Online",
                Highlight = inp.IsLocal && inp.LocalSlot == highlightSlot,
                Game = inp.Game,
                Desired = o.Desired,
                Viewport = o.Viewport,
                Cropped = o.Cropped,
                StrikeY = o.Desired.Y + o.Desired.H * StrikelineFraction,
            });
        }
        return boxes;
    }

    /// <summary>Smallest rect containing the screen and every highway's full (uncropped) rect.</summary>
    public static NRect Bounds(IEnumerable<PreviewBox> boxes)
    {
        float x0 = 0, y0 = 0, x1 = 1, y1 = 1;
        if (boxes != null)
            foreach (var b in boxes)
            {
                x0 = Math.Min(x0, b.Desired.X); y0 = Math.Min(y0, b.Desired.Y);
                x1 = Math.Max(x1, b.Desired.XMax); y1 = Math.Max(y1, b.Desired.YMax);
            }
        return new NRect(x0, y0, x1 - x0, y1 - y0);
    }
}

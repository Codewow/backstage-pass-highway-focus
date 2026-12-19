using System;
using System.Collections.Generic;

namespace BackstagePass.HighwayFocus.Model;

/// <summary>What the "Layout" row of the native settings shows.</summary>
public enum LayoutChoice
{
    GameDefault,
    Custom,
    Focus,
}

/// <summary>
/// Value ↔ index mapping for the rows the mod adds to the game's own menus. Every row is an integer index
/// (carousel position, toggle 0/1 or slider value); these helpers turn it into settings values and back.
/// </summary>
public static class MenuValues
{
    public static readonly string[] LayoutNames = { "Game default", "Custom", "Focus" };
    public static readonly string[] PlacementNames = { "Shrink in place", "Move to sides", "Bottom strip" };
    public static readonly string[] OnOffNames = { "Off", "On" };

    /// <summary>Online players' size row: 40–100 % in 5 % steps.</summary>
    public const int RemoteMin = 40, RemoteMax = 100, RemoteStep = 5;
    /// <summary>Local highway size row: 50–200 % in 5 % steps.</summary>
    public const int LocalMin = 50, LocalMax = 200, LocalStep = 5;
    /// <summary>Local horizontal position row: -50..+50 % of the screen width in 5 % steps.</summary>
    public const int PosMin = -50, PosMax = 50, PosStep = 5;

    /// <summary>Remote scale used by the Focus preset.</summary>
    public const float FocusRemoteScale = 0.6f;

    public static int Count(int min, int max, int step) => (max - min) / step + 1;

    /// <summary>Percent values min..max (inclusive) in steps.</summary>
    public static int[] Percents(int min, int max, int step)
    {
        var a = new int[Count(min, max, step)];
        for (int i = 0; i < a.Length; i++) a[i] = min + i * step;
        return a;
    }

    /// <summary>Index of the step nearest to <paramref name="fraction"/> (1 = 100 %), clamped to the range.</summary>
    public static int IndexOf(float fraction, int min, int max, int step)
    {
        if (float.IsNaN(fraction) || float.IsInfinity(fraction)) fraction = 1f;
        int i = (int)Math.Round((fraction * 100f - min) / step, MidpointRounding.AwayFromZero);
        return Math.Max(0, Math.Min(Count(min, max, step) - 1, i));
    }

    /// <summary>The fraction (1 = 100 %) for a step index (clamped).</summary>
    public static float FractionAt(int index, int min, int max, int step)
    {
        index = Math.Max(0, Math.Min(Count(min, max, step) - 1, index));
        return (min + index * step) / 100f;
    }

    /// <summary>A percent value snapped to the step grid and clamped (sliders report raw values).</summary>
    public static int SnapPercent(double value, int min, int max, int step)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) value = min;
        int i = (int)Math.Round((value - min) / step, MidpointRounding.AwayFromZero);
        i = Math.Max(0, Math.Min(Count(min, max, step) - 1, i));
        return min + i * step;
    }

    /// <summary>Nearest percent on the grid for a fraction.</summary>
    public static int PercentOf(float fraction, int min, int max, int step) => min + IndexOf(fraction, min, max, step) * step;

    public static string PercentLabel(int p) => p + "%";

    public static string PositionLabel(int p) => p == 0 ? "Centre" : p < 0 ? $"Left {-p}%" : $"Right {p}%";

    public static string[] Labels(int min, int max, int step, Func<int, string> label)
    {
        var p = Percents(min, max, step);
        var s = new string[p.Length];
        for (int i = 0; i < p.Length; i++) s[i] = label(p[i]);
        return s;
    }

    // ---------------------------------------------------------------- layout row

    /// <summary>Settings that look like the Focus preset (custom, online players at the sides at 60 %, HUD following).</summary>
    public static bool IsFocusLike(FocusSettings s) =>
        s.Mode == LayoutMode.Custom && s.RemotePlacement == RemotePlacement.Sides &&
        Math.Abs(s.RemoteScale - FocusRemoteScale) < 0.001f && s.RemoteHudFollows;

    public static LayoutChoice CurrentLayout(FocusSettings s) =>
        s.Mode == LayoutMode.Default ? LayoutChoice.GameDefault : IsFocusLike(s) ? LayoutChoice.Focus : LayoutChoice.Custom;

    /// <summary>
    /// Applies a choice of the Layout row. Focus applies the preset to <paramref name="locals"/> with
    /// <paramref name="focusLocalScale"/> (see <see cref="FocusSettings.FocusLocalScale"/>).
    /// </summary>
    public static void ApplyLayout(FocusSettings s, LayoutChoice c, IEnumerable<(int slot, string group)> locals, float focusLocalScale)
    {
        switch (c)
        {
            case LayoutChoice.GameDefault: s.Mode = LayoutMode.Default; break;
            case LayoutChoice.Custom: s.Mode = LayoutMode.Custom; break;
            case LayoutChoice.Focus: s.ApplyFocusPreset(locals, focusLocalScale, FocusRemoteScale); break;
        }
        s.Clamp();
    }
}

/// <summary>
/// Two-way sync between one menu widget (an integer) and the settings. Changes are edge-triggered on both
/// sides, so a widget is only overwritten when the settings really changed (e.g. from the F5 panel) and the
/// settings are only written when the player really moved the widget.
/// </summary>
public sealed class RowSync
{
    readonly Func<int> _derive;
    readonly Action<int> _apply;
    int _lastWidget, _lastModel;
    bool _init;

    public RowSync(Func<int> derive, Action<int> apply) { _derive = derive; _apply = apply; }

    /// <summary>Feed the widget's current value. Returns the value to put into the widget, or null to leave it.</summary>
    public int? Step(int widget)
    {
        if (!_init)
        {
            _init = true;
            _lastModel = _derive();
            _lastWidget = _lastModel;
            return widget == _lastModel ? null : _lastModel;
        }
        if (widget != _lastWidget)
        {
            _apply(widget);
            _lastWidget = widget;
            _lastModel = _derive();
            return null;
        }
        int m = _derive();
        if (m != _lastModel)
        {
            _lastModel = m;
            _lastWidget = m;
            return widget == m ? null : m;
        }
        return null;
    }
}

/// <summary>Maps a player in the game's four player slots to the mod's local slot numbering (P1..P4).</summary>
public static class SlotMapping
{
    /// <summary>One entry of the game's player slots (index 0..3).</summary>
    public readonly struct SlotInfo
    {
        public readonly bool Occupied, Local, HasHighway;
        public SlotInfo(bool occupied, bool local, bool hasHighway) { Occupied = occupied; Local = local; HasHighway = hasHighway; }
    }

    /// <summary>
    /// The mod numbers local highway players 1..4 in band order. Outside a song the best estimate is the rank of the
    /// player among the local players with a highway (not vocals), in slot order. Returns 0 when the player has no
    /// highway or isn't local.
    /// </summary>
    public static int LocalSlotFor(int index, IReadOnlyList<SlotInfo> slots)
    {
        if (slots == null || index < 0 || index >= slots.Count) return 0;
        var me = slots[index];
        if (!me.Occupied || !me.Local || !me.HasHighway) return 0;
        int rank = 0;
        for (int i = 0; i <= index; i++)
            if (slots[i].Occupied && slots[i].Local && slots[i].HasHighway) rank++;
        return Math.Min(rank, FocusSettings.MaxLocalSlots);
    }
}

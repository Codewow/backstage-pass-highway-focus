using System;
using System.Collections.Generic;

namespace BackstagePass.HighwayFocus.Model;

/// <summary>Rows of the per-player "Highway" panel opened from the in-song pause menu.</summary>
public enum PauseRow
{
    Size,
    LeftRight,
    UpDown,
    Layout,
    OnlineSize,
    OnlinePlacement,
}

/// <summary>Pure logic of the pause-menu integration (placement of the entry, the panel's rows and their values).</summary>
public static class PauseMenuModel
{
    public const string EntryLabel = "Highway";
    public const string ResetLabel = "Reset this player";

    /// <summary>Up/down row: 0..MaxOffsetY of the screen height in 5 % steps.</summary>
    public const int VertMin = 0, VertStep = 5;
    public static readonly int VertMax = (int)Math.Round(FocusSettings.MaxOffsetY * 100);

    /// <summary>Pause options that leave the song or change the session; "Highway" goes before the first of them.</summary>
    static readonly HashSet<string> ExitLike = new(StringComparer.Ordinal)
    {
        "ExitToMusicLibrary", "QuitTour", "LeaveParty", "LeaveGame", "SwitchToPractice", "SwitchToQuickplay", "DropOut",
    };

    static readonly HashSet<string> RestartLike = new(StringComparer.Ordinal) { "RestartSong", "ResetPracticeSection" };

    /// <summary>Pause options that open another page or panel (settings-like); "Highway" goes after them.</summary>
    static readonly HashSet<string> OpensPage = new(StringComparer.Ordinal)
    {
        "PushMenu", "PushHudPage", "QueueModal",
    };

    /// <summary>
    /// Where the "Highway" option goes among the pause options, as the index to insert before (0..n, n = after the last).
    /// <paramref name="optionMethods"/> holds, per option in display order, the method names its submit event calls
    /// (language independent). Rule: after the last page-opening option that comes before the first leaving option;
    /// else right before the first leaving option; else after the restart option; else at the end.
    /// </summary>
    public static int InsertIndex(IReadOnlyList<IReadOnlyList<string>> optionMethods)
    {
        if (optionMethods == null || optionMethods.Count == 0) return 0;
        int n = optionMethods.Count;
        int firstExit = -1;
        for (int i = 0; i < n && firstExit < 0; i++)
            if (Any(optionMethods[i], ExitLike)) firstExit = i;
        int limit = firstExit < 0 ? n : firstExit;
        int lastPage = -1;
        for (int i = 0; i < limit; i++)
            if (Any(optionMethods[i], OpensPage)) lastPage = i;
        if (lastPage >= 0) return lastPage + 1;
        if (firstExit >= 0) return firstExit;
        for (int i = n - 1; i >= 0; i--)
            if (Any(optionMethods[i], RestartLike)) return i + 1;
        return n;
    }

    static bool Any(IReadOnlyList<string> names, HashSet<string> set)
    {
        if (names == null) return false;
        foreach (var s in names) if (s != null && set.Contains(s)) return true;
        return false;
    }

    /// <summary>The panel's rows; the online rows only when online players are in the band.</summary>
    public static IReadOnlyList<PauseRow> Rows(bool hasOnlinePlayers)
    {
        var l = new List<PauseRow> { PauseRow.Size, PauseRow.LeftRight, PauseRow.UpDown, PauseRow.Layout };
        if (hasOnlinePlayers) { l.Add(PauseRow.OnlineSize); l.Add(PauseRow.OnlinePlacement); }
        return l;
    }

    public static string Label(PauseRow r) => r switch
    {
        PauseRow.Size => "Size",
        PauseRow.LeftRight => "Left/right",
        PauseRow.UpDown => "Up/down",
        PauseRow.Layout => "Layout",
        PauseRow.OnlineSize => "Online size",
        PauseRow.OnlinePlacement => "Online placement",
        _ => r.ToString(),
    };

    /// <summary>Range of a row's integer value (percent rows: percent; choice rows: index).</summary>
    public static (int min, int max, int step) Range(PauseRow r) => r switch
    {
        PauseRow.Size => (MenuValues.LocalMin, MenuValues.LocalMax, MenuValues.LocalStep),
        PauseRow.LeftRight => (MenuValues.PosMin, MenuValues.PosMax, MenuValues.PosStep),
        PauseRow.UpDown => (VertMin, VertMax, VertStep),
        PauseRow.Layout => (0, MenuValues.LayoutNames.Length - 1, 1),
        PauseRow.OnlineSize => (MenuValues.RemoteMin, MenuValues.RemoteMax, MenuValues.RemoteStep),
        PauseRow.OnlinePlacement => (0, MenuValues.PlacementNames.Length - 1, 1),
        _ => (0, 0, 1),
    };

    public static bool IsChoice(PauseRow r) => r == PauseRow.Layout || r == PauseRow.OnlinePlacement;

    /// <summary>The text shown as the row's value.</summary>
    public static string ValueText(PauseRow r, int v) => r switch
    {
        PauseRow.Size or PauseRow.OnlineSize => MenuValues.PercentLabel(v),
        PauseRow.LeftRight => MenuValues.PositionLabel(v),
        PauseRow.UpDown => v == 0 ? "Bottom" : $"Up {v}%",
        PauseRow.Layout => MenuValues.LayoutNames[Math.Max(0, Math.Min(MenuValues.LayoutNames.Length - 1, v))],
        PauseRow.OnlinePlacement => MenuValues.PlacementNames[Math.Max(0, Math.Min(MenuValues.PlacementNames.Length - 1, v))],
        _ => v.ToString(),
    };

    /// <summary>All value texts of a row in order (for carousels).</summary>
    public static string[] ValueTexts(PauseRow r)
    {
        var (min, max, step) = Range(r);
        var a = new string[MenuValues.Count(min, max, step)];
        for (int i = 0; i < a.Length; i++) a[i] = ValueText(r, min + i * step);
        return a;
    }

    /// <summary>The row's current value from the settings, on the row's grid.</summary>
    public static int Read(PauseRow r, FocusSettings s, int slot, string group)
    {
        var (min, max, step) = Range(r);
        switch (r)
        {
            case PauseRow.Size: return MenuValues.PercentOf(s.Get(slot, group).Scale, min, max, step);
            case PauseRow.LeftRight: return MenuValues.SnapPercent(s.Get(slot, group).OffsetX * 100.0, min, max, step);
            case PauseRow.UpDown: return MenuValues.SnapPercent(s.Get(slot, group).OffsetY * 100.0, min, max, step);
            case PauseRow.Layout: return (int)MenuValues.CurrentLayout(s);
            case PauseRow.OnlineSize: return MenuValues.PercentOf(s.RemoteScale, min, max, step);
            case PauseRow.OnlinePlacement: return Math.Max(min, Math.Min(max, (int)s.RemotePlacement));
            default: return 0;
        }
    }

    /// <summary>
    /// Writes a row's value (snapped to its grid) into the settings. Per-player and online rows switch to Custom
    /// (like the F5 panel). The Layout row is global and needs the band: <paramref name="locals"/> and
    /// <paramref name="focusLocalScale"/> are used by Focus.
    /// </summary>
    public static void Write(PauseRow r, int v, FocusSettings s, int slot, string group,
        IEnumerable<(int slot, string group)> locals = null, float focusLocalScale = 1.25f)
    {
        var (min, max, step) = Range(r);
        v = MenuValues.SnapPercent(v, min, max, step);
        switch (r)
        {
            case PauseRow.Size: s.Edit(slot, group).Scale = v / 100f; s.Mode = LayoutMode.Custom; break;
            case PauseRow.LeftRight: s.Edit(slot, group).OffsetX = v / 100f; s.Mode = LayoutMode.Custom; break;
            case PauseRow.UpDown: s.Edit(slot, group).OffsetY = v / 100f; s.Mode = LayoutMode.Custom; break;
            case PauseRow.Layout:
                MenuValues.ApplyLayout(s, (LayoutChoice)v, locals ?? new[] { (slot, group) }, focusLocalScale);
                break;
            case PauseRow.OnlineSize: s.RemoteScale = v / 100f; s.Mode = LayoutMode.Custom; break;
            case PauseRow.OnlinePlacement: s.RemotePlacement = (RemotePlacement)v; s.Mode = LayoutMode.Custom; break;
        }
        s.Clamp();
    }
}

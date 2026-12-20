using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackstagePass.HighwayFocus.Model;

public enum LayoutMode
{
    /// <summary>The game's own layout, untouched.</summary>
    Default,
    /// <summary>Per-player scale/offset and remote placement from these settings.</summary>
    Custom,
}

public enum RemotePlacement
{
    /// <summary>Remote highways keep their column and shrink around its bottom centre.</summary>
    InPlace,
    /// <summary>Local highways centred; remote highways packed against the left and right edges.</summary>
    Sides,
    /// <summary>Remote highways in a row along the bottom; local highways centred and raised above it.</summary>
    BottomStrip,
}

/// <summary>View settings for one local player (optionally one per instrument group).</summary>
public sealed class PlayerView
{
    /// <summary>Highway size relative to the game's layout (1 = 100 %).</summary>
    public float Scale { get; set; } = 1f;
    /// <summary>Horizontal offset in screen widths (+ = right).</summary>
    public float OffsetX { get; set; }
    /// <summary>Vertical offset in screen heights (+ = up). The strikeline never goes below the screen.</summary>
    public float OffsetY { get; set; }
    /// <summary>Move and scale the player's score/streak/multiplier HUD with the highway.</summary>
    public bool KeepHudAttached { get; set; } = true;

    public PlayerView Clone() => (PlayerView)MemberwiseClone();

    public void Clamp()
    {
        Scale = Clampf(Scale, FocusSettings.MinLocalScale, FocusSettings.MaxLocalScale, 1f);
        OffsetX = Clampf(OffsetX, -FocusSettings.MaxOffsetX, FocusSettings.MaxOffsetX, 0f);
        OffsetY = Clampf(OffsetY, 0f, FocusSettings.MaxOffsetY, 0f);
    }

    public bool IsNeutral => Scale == 1f && OffsetX == 0f && OffsetY == 0f;

    internal static float Clampf(float v, float lo, float hi, float fallback) =>
        float.IsNaN(v) || float.IsInfinity(v) ? fallback : Math.Min(hi, Math.Max(lo, v));
}

/// <summary>Everything the mod remembers (saved as JSON in BepInEx/config).</summary>
public sealed class FocusSettings
{
    public const float MinLocalScale = 0.5f, MaxLocalScale = 2.0f;
    public const float MinRemoteScale = 0.4f, MaxRemoteScale = 1.0f;
    public const float MaxOffsetX = 0.5f, MaxOffsetY = 0.5f;
    public const int MaxLocalSlots = 4;

    public int Version { get; set; } = 1;
    public LayoutMode Mode { get; set; } = LayoutMode.Default;

    /// <summary>Keep separate settings per instrument group for each local slot (guitar vs drums vs pad).</summary>
    public bool PerInstrument { get; set; }

    /// <summary>Keyed "P1".."P4", or "P1.Guitar" etc. when <see cref="PerInstrument"/> is on.</summary>
    public Dictionary<string, PlayerView> Local { get; set; } = new();

    public float RemoteScale { get; set; } = 1f;
    public RemotePlacement RemotePlacement { get; set; } = RemotePlacement.InPlace;
    /// <summary>Remote players' HUDs follow their (moved/shrunk) highways.</summary>
    public bool RemoteHudFollows { get; set; } = true;

    /// <summary>Let highways grow past the screen edge (the part outside is cropped). Off = sizes are limited to fit.</summary>
    public bool AllowCrop { get; set; } = true;

    /// <summary>Upper bound for the HUD scale factor (the game uses the rect height, ~0.5–0.92).</summary>
    public float MaxHudScale { get; set; } = 1.5f;

    public static string Key(int slot, string group, bool perInstrument) =>
        perInstrument && !string.IsNullOrEmpty(group) ? $"P{slot}.{group}" : $"P{slot}";

    /// <summary>The view for a local slot; per-instrument entry first (if enabled), then the slot's, then defaults.</summary>
    public PlayerView Get(int slot, string group)
    {
        if (PerInstrument && Local.TryGetValue(Key(slot, group, true), out var vi) && vi != null) return vi;
        if (Local.TryGetValue(Key(slot, null, false), out var v) && v != null) return v;
        return Defaults;
    }

    static readonly PlayerView Defaults = new();

    /// <summary>The editable entry for a slot (created from the effective view if missing).</summary>
    public PlayerView Edit(int slot, string group)
    {
        var key = Key(slot, group, PerInstrument);
        if (Local.TryGetValue(key, out var v) && v != null) return v;
        v = Get(slot, group).Clone();
        Local[key] = v;
        return v;
    }

    /// <summary>Puts one local player's view back to the game's size and position (HUD attached); other players untouched.</summary>
    public void ResetPlayer(int slot, string group)
    {
        var v = Edit(slot, group);
        v.Scale = 1f; v.OffsetX = 0f; v.OffsetY = 0f; v.KeepHudAttached = true;
    }

    public void Clamp()
    {
        Local ??= new Dictionary<string, PlayerView>();
        foreach (var k in new List<string>(Local.Keys))
        {
            if (Local[k] == null) { Local.Remove(k); continue; }
            Local[k].Clamp();
        }
        RemoteScale = PlayerView.Clampf(RemoteScale, MinRemoteScale, MaxRemoteScale, 1f);
        MaxHudScale = PlayerView.Clampf(MaxHudScale, 0.25f, 3f, 1.5f);
        if (!Enum.IsDefined(typeof(LayoutMode), Mode)) Mode = LayoutMode.Default;
        if (!Enum.IsDefined(typeof(RemotePlacement), RemotePlacement)) RemotePlacement = RemotePlacement.InPlace;
    }

    /// <summary>
    /// "Focus": local highways big and centred, everyone else small at the sides. Local entries at or
    /// below 100 % become <paramref name="localScale"/>; offsets are reset. Larger custom scales are kept.
    /// </summary>
    public void ApplyFocusPreset(IEnumerable<(int slot, string group)> locals, float localScale = 1.25f, float remoteScale = 0.6f)
    {
        Mode = LayoutMode.Custom;
        RemotePlacement = RemotePlacement.Sides;
        RemoteScale = remoteScale;
        RemoteHudFollows = true;
        var seen = new HashSet<string>();
        foreach (var (slot, group) in locals)
        {
            if (!seen.Add(Key(slot, group, PerInstrument))) continue;
            var v = Edit(slot, group);
            if (v.Scale <= 1f) v.Scale = localScale;
            v.OffsetX = 0; v.OffsetY = 0;
        }
        Clamp();
    }

    /// <summary>
    /// Local scale for the Focus preset: 125 %, reduced (not below 100 %) so the local highways still fit next to
    /// the shrunk remote ones. Widths are the game's column widths (fractions of the screen).
    /// </summary>
    public static float FocusLocalScale(float localGameWidth, float remoteGameWidth, float remoteScale = 0.6f, float wanted = 1.25f)
    {
        if (localGameWidth <= 0) return wanted;
        float room = 1f - remoteGameWidth * remoteScale;
        return Math.Max(1f, Math.Min(wanted, room / localGameWidth));
    }

    // ---------------------------------------------------------------- persistence

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static FocusSettings FromJson(string json)
    {
        var s = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<FocusSettings>(json, Json);
        s ??= new FocusSettings();
        s.Clamp();
        return s;
    }

    /// <summary>Loads the file; a missing or broken file gives defaults (a broken one is kept as .bad).</summary>
    public static FocusSettings Load(string path, Action<string> warn = null)
    {
        try
        {
            if (!File.Exists(path)) return new FocusSettings();
            return FromJson(File.ReadAllText(path));
        }
        catch (Exception e)
        {
            warn?.Invoke($"Settings file unreadable ({e.Message}); using defaults");
            try { File.Copy(path, path + ".bad", true); } catch { }
            return new FocusSettings();
        }
    }

    public void Save(string path)
    {
        Clamp();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson());
        File.Move(tmp, path, true);
    }
}

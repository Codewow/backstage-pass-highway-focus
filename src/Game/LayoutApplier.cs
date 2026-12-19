using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.HighwayFocus.Model;
using UnityEngine;
using GameplayManager = RebirthClient.Gameplay.GameplayManager;
using HighwayController = RebirthClient.Gameplay.Controllers.HighwayController;
using PlayerController = RebirthClient.Gameplay.Controllers.PlayerController;
using LocalPlayer = RebirthClient.Common.Players.LocalPlayer;
using Instrument = RebirthCommon.Info.Instrument;

namespace BackstagePass.HighwayFocus.Game;

/// <summary>One highway of the current band, as shown in the overlay.</summary>
internal sealed class RosterEntry
{
    public bool IsLocal;
    public int LocalSlot;          // 1..4 for local players
    public int BandIndex;          // the game's player index (or list order)
    public string Group;           // Guitar / Drums / Pad / Other
    public string Name;
    public IntPtr PlayerPtr;       // the game's Player object (identity only)
    public NRect Game;             // the game's rect this frame
    public HighwayOutput Out;      // what we applied
}

/// <summary>
/// Runs around <c>GameplayManager.PositionTracks()</c> (called by the game every frame). Rendering side only:
/// camera viewport rect, (for crops) camera projection, and the per-player HUD RectTransform.
/// </summary>
internal static class LayoutApplier
{
    sealed class Tracked
    {
        public Camera Cam;
        public RectTransform Hud;
        public NRect GameRect;
        public NRect Applied;
        public bool Overridden;
        public bool ProjOverridden;
        public NRect ProjDesired, ProjVisible;
        public int ProjTexW, ProjTexH;
        public float ProjFov;
        public int Seen;
    }

    static readonly Dictionary<IntPtr, Tracked> ByCamera = new();
    static int _frame;
    static int _errors;
    static bool _disabled;

    // roster cache (slot numbering only changes when the band changes)
    static long _rosterKey = -1;
    static bool _rosterChanged;
    static readonly Dictionary<IntPtr, (int index, bool local, string group, string name, IntPtr player)> Info = new();

    /// <summary>Local players of the current/last song: player object → (local slot, instrument group). Main thread only.</summary>
    public static readonly Dictionary<IntPtr, (int slot, string group)> KnownSlots = new();

    /// <summary>The band as of the last frame (main thread only). Empty outside gameplay.</summary>
    public static List<RosterEntry> Roster { get; private set; } = new();
    public static float LastSeen { get; private set; } = -100f;
    public static bool InGameplay => Time.unscaledTime - LastSeen < 0.5f && Roster.Count > 0;

    /// <summary>Set by the overlay when it changes settings so the RenderTexture is cleared once.</summary>
    public static bool ForceClear;

    // ---------------------------------------------------------------- hooks

    /// <summary>Put back the game's own rects so its "rect changed" check doesn't fire (and clear the texture) every frame.</summary>
    public static void BeforeGameLayout(GameplayManager gm)
    {
        if (_disabled || ByCamera.Count == 0) return;
        try
        {
            foreach (var t in ByCamera.Values)
            {
                if (!t.Overridden || t.Applied == t.GameRect) continue;
                if (!Alive(t.Cam)) continue;
                t.Cam.rect = ToRect(t.GameRect);
            }
        }
        catch (Exception e) { Fail("prefix", e); }
    }

    public static void AfterGameLayout(GameplayManager gm)
    {
        if (_disabled || gm == null) return;
        try { Apply(gm); }
        catch (Exception e) { Fail("postfix", e); }
    }

    static void Fail(string where, Exception e)
    {
        _errors++;
        Plugin.L.LogError($"Highway layout {where}: {e}");
        if (_errors >= 5)
        {
            _disabled = true;
            Plugin.L.LogError("Highway Focus disabled itself after repeated errors (the game's layout is used).");
            try { RestoreAll(null); } catch { }
        }
    }

    // ---------------------------------------------------------------- main

    static void Apply(GameplayManager gm)
    {
        _frame++;
        var list = gm._highways;
        int n = list == null ? 0 : list.Count;
        LastSeen = Time.unscaledTime;

        var controllers = new List<HighwayController>(n);
        var cams = new List<Camera>(n);
        var huds = new List<RectTransform>(n);
        for (int i = 0; i < n; i++)
        {
            var hc = list[i];
            if (hc == null) continue;
            var hw = hc.Highway;
            var cam = hw == null ? null : hw.Camera?.Camera;
            if (!Alive(cam)) continue;
            controllers.Add(hc);
            cams.Add(cam);
            RectTransform hud = null;
            try { hud = hw.CanvasHud; if (!Alive(hud)) hud = null; } catch { }
            huds.Add(hud);
        }

        RefreshRosterInfo(gm, controllers);

        var inputs = new HighwayInput[controllers.Count];
        var roster = new List<RosterEntry>(controllers.Count);
        for (int i = 0; i < controllers.Count; i++)
        {
            var info = Info[controllers[i].Pointer];
            var g = FromRect(cams[i].rect);          // == the game's rect: PositionTracks just enforced it
            roster.Add(new RosterEntry { IsLocal = info.local, BandIndex = info.index, Group = info.group, Name = info.name, Game = g, PlayerPtr = info.player });
        }
        // Local slots 1..4 in band order.
        int slot = 0;
        foreach (var r in roster.Where(r => r.IsLocal).OrderBy(r => r.BandIndex)) r.LocalSlot = Math.Min(++slot, FocusSettings.MaxLocalSlots);
        if (_rosterChanged)
        {
            _rosterChanged = false;
            KnownSlots.Clear();
            foreach (var r in roster) if (r.IsLocal && r.PlayerPtr != IntPtr.Zero) KnownSlots[r.PlayerPtr] = (r.LocalSlot, r.Group);
        }
        for (int i = 0; i < roster.Count; i++) inputs[i] = new HighwayInput(roster[i].Game, roster[i].IsLocal, roster[i].LocalSlot, roster[i].Group);

        var settings = Plugin.Settings;
        if (settings.Mode == LayoutMode.Default)
        {
            if (ByCamera.Count > 0) RestoreAll(gm);
            for (int i = 0; i < roster.Count; i++) roster[i].Out = new HighwayOutput { Desired = roster[i].Game, Viewport = roster[i].Game };
            Roster = roster;
            return;
        }

        var outs = LayoutEngine.Compute(inputs, settings, CameraICalls.Supported);
        bool changed = ForceClear;
        ForceClear = false;
        Vector2 canvas = Vector2.zero;
        try { var ct = gm._canvasTransform; if (Alive(ct)) canvas = ct.sizeDelta; } catch { }

        for (int i = 0; i < roster.Count; i++)
        {
            var cam = cams[i];
            var key = cam.Pointer;
            if (!ByCamera.TryGetValue(key, out var t)) ByCamera[key] = t = new Tracked { Cam = cam };
            t.Seen = _frame;
            t.Hud = huds[i];
            t.GameRect = roster[i].Game;
            var o = outs[i];
            roster[i].Out = o;

            if (!t.Overridden || t.Applied != o.Viewport || FromRect(cam.rect) != o.Viewport)
            {
                cam.rect = ToRect(o.Viewport);
                if (!t.Overridden || t.Applied != o.Viewport) changed = true;
                t.Applied = o.Viewport;
                t.Overridden = true;
            }

            if (o.Cropped) ApplyCrop(t, o);
            else if (t.ProjOverridden) { CameraICalls.ResetProjectionAndAspect(cam); t.ProjOverridden = false; }

            if (o.MoveHud && t.Hud != null && canvas.x > 0)
            {
                t.Hud.anchoredPosition3D = new Vector3(o.HudX * canvas.x, o.HudY * canvas.y, 0f);
                t.Hud.localScale = Vector3.one * o.HudScale;
            }
        }

        // Despawned highways: forget them (their cameras are gone with them).
        foreach (var k in ByCamera.Where(kv => kv.Value.Seen != _frame).Select(kv => kv.Key).ToList())
        {
            var t = ByCamera[k];
            if (Alive(t.Cam)) Restore(t);
            ByCamera.Remove(k);
            changed = true;
        }

        if (changed) ClearTexture(gm);
        Roster = roster;
    }

    static void ApplyCrop(Tracked t, HighwayOutput o)
    {
        var cam = t.Cam;
        int texW = Screen.width, texH = Screen.height;
        try { var rt = cam.targetTexture; if (rt != null) { texW = rt.width; texH = rt.height; } } catch { }
        float fov = cam.fieldOfView;
        if (t.ProjOverridden && t.ProjDesired == o.Desired && t.ProjVisible == o.Viewport && t.ProjTexW == texW && t.ProjTexH == texH && t.ProjFov == fov)
            return;

        // P for the full desired rect, then crop it to the visible part.
        CameraICalls.ResetProjection(cam);
        cam.aspect = o.Desired.W * texW / Math.Max(1e-6f, o.Desired.H * texH);
        var p = cam.projectionMatrix;
        var m = CropMath.Multiply(CropMath.Matrix(o.Desired, o.Viewport), ToArray(p));
        if (CameraICalls.SetProjection(cam, FromArray(m)))
        {
            t.ProjOverridden = true;
            t.ProjDesired = o.Desired; t.ProjVisible = o.Viewport; t.ProjTexW = texW; t.ProjTexH = texH; t.ProjFov = fov;
        }
        else
        {
            CameraICalls.ResetProjectionAndAspect(cam);
            t.ProjOverridden = false;
        }
    }

    /// <summary>Gives every highway back exactly the game's rect, projection and aspect. The game re-sets the HUD itself every frame.</summary>
    static void RestoreAll(GameplayManager gm)
    {
        foreach (var t in ByCamera.Values) if (Alive(t.Cam)) Restore(t);
        ByCamera.Clear();
        if (gm != null) ClearTexture(gm);
    }

    static void Restore(Tracked t)
    {
        if (t.Overridden) t.Cam.rect = ToRect(t.GameRect);
        if (t.ProjOverridden) CameraICalls.ResetProjectionAndAspect(t.Cam);
        t.Overridden = false;
        t.ProjOverridden = false;
    }

    static void ClearTexture(GameplayManager gm)
    {
        try { var img = gm._playerTrackImage; if (Alive(img)) img.ClearRenderTexture(); } catch { }
    }

    // ---------------------------------------------------------------- roster info

    static void RefreshRosterInfo(GameplayManager gm, List<HighwayController> controllers)
    {
        long key = controllers.Count;
        foreach (var c in controllers) key = key * 31 + c.Pointer.ToInt64();
        if (key == _rosterKey && controllers.All(c => Info.ContainsKey(c.Pointer))) return;
        _rosterKey = key;
        _rosterChanged = true;
        Info.Clear();

        var indexOf = new Dictionary<IntPtr, int>();
        try
        {
            var dict = gm._playerIndexDictionary;
            if (dict != null)
                foreach (var kv in dict)
                {
                    var pc = kv.Value;
                    if (pc != null) indexOf[pc.Pointer] = kv.Key;
                }
        }
        catch (Exception e) { Plugin.L.LogWarning("Player index lookup failed (using list order): " + e.Message); }

        for (int i = 0; i < controllers.Count; i++)
        {
            var hc = controllers[i];
            int idx = indexOf.TryGetValue(hc.Pointer, out var v) ? v : 100 + i;
            bool local = false;
            string name = null;
            IntPtr playerPtr = IntPtr.Zero;
            try
            {
                var p = hc.Player;
                if (p != null) playerPtr = p.Pointer;
                local = p != null && p.TryCast<LocalPlayer>() != null;
                name = p?.Profile?.Name;
            }
            catch { }
            string group = "Other";
            try { group = GroupOf(hc.Part.Instrument); } catch { }
            Info[hc.Pointer] = (idx, local, group, string.IsNullOrWhiteSpace(name) ? (local ? "Player" : "Online player") : name, playerPtr);
        }
        Plugin.L.LogInfo("Band: " + string.Join(", ", controllers.Select(c => Info[c.Pointer]).OrderBy(x => x.index)
            .Select(x => $"#{x.index} {(x.local ? "local" : "remote")} {x.group}")));
    }

    internal static string GroupOf(Instrument ins) => ins switch
    {
        Instrument.FiveFretGuitar or Instrument.FiveFretRhythm => "Guitar",
        Instrument.FourLaneDrums or Instrument.ProDrums => "Drums",
        Instrument.FourLanePad or Instrument.FiveLanePad => "Pad",
        _ => "Other",
    };

    // ---------------------------------------------------------------- helpers

    static bool Alive(UnityEngine.Object o)
    {
        try { return o != null && o; } catch { return false; }
    }

    static Rect ToRect(NRect r) => new(r.X, r.Y, r.W, r.H);
    static NRect FromRect(Rect r) => new(r.x, r.y, r.width, r.height);

    static float[] ToArray(Matrix4x4 m) => new[]
    {
        m.m00, m.m01, m.m02, m.m03,
        m.m10, m.m11, m.m12, m.m13,
        m.m20, m.m21, m.m22, m.m23,
        m.m30, m.m31, m.m32, m.m33,
    };

    static Matrix4x4 FromArray(float[] a)
    {
        var m = new Matrix4x4();
        m.m00 = a[0]; m.m01 = a[1]; m.m02 = a[2]; m.m03 = a[3];
        m.m10 = a[4]; m.m11 = a[5]; m.m12 = a[6]; m.m13 = a[7];
        m.m20 = a[8]; m.m21 = a[9]; m.m22 = a[10]; m.m23 = a[11];
        m.m30 = a[12]; m.m31 = a[13]; m.m32 = a[14]; m.m33 = a[15];
        return m;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.HighwayFocus.Game;
using BackstagePass.HighwayFocus.Model;
using UnityEngine;
using Key = UnityEngine.InputSystem.Key;
using Keyboard = UnityEngine.InputSystem.Keyboard;

namespace BackstagePass.HighwayFocus.UI;

/// <summary>Live adjustment panel (IMGUI, explicit rects only). Changes apply on the next frame and are saved automatically.</summary>
public class Overlay : MonoBehaviour
{
    public Overlay(IntPtr ptr) : base(ptr) { }

    internal static Overlay Instance;

    bool _visible;
    float _lastToggle = -10f;
    bool _dirty;
    float _saveAt;
    string _toast; float _toastUntil;
    bool _prevCursorVisible; CursorLockMode _prevLock;
    float _scale = 1f;

    const float PanelW = 660, RowH = 26, Pad = 10;
    const float ScaleStep = 0.05f, OffsetStep = 0.01f;

    static readonly string[] PlacementNames = { "Shrink in place", "Move to sides", "Bottom strip" };

    void Awake() { Instance = this; }

    void Update()
    {
        try
        {
            ModHubBridge.TryRegisterThrottled();
            NativeMenus.Update();
            PauseMenu.Update();
            Preview.Refresh();
            if (HotkeyPressed()) Toggle();

            if (_visible)
            {
                if (!LayoutApplier.InGameplay) { Hide(); Toast("Highway Focus: song ended"); }
                else
                {
                    if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
                    if (!Cursor.visible) Cursor.visible = true;
                }
            }
            if (_dirty && Time.unscaledTime >= _saveAt) { _dirty = false; Plugin.SaveSettings(); }
        }
        catch (Exception e) { Plugin.L.LogError("Overlay.Update: " + e); }
    }

    void LateUpdate()
    {
        try { PauseMenu.LateUpdate(); }
        catch (Exception e) { Plugin.L.LogError("Overlay.LateUpdate: " + e); }
    }

    bool HotkeyPressed()
    {
        try
        {
            var kb = Keyboard.current;
            if (kb == null) return false;
            if (!Enum.TryParse<Key>(Plugin.Hotkey.Value, true, out var k) || k == Key.None) k = Key.F5;
            return kb[k].wasPressedThisFrame;
        }
        catch { return false; }
    }

    /// <summary>Opens the panel (also used by the mod hub entry).</summary>
    internal void Open()
    {
        if (_visible) return;
        if (!LayoutApplier.InGameplay) { Toast("Highway Focus: start a song first"); return; }
        _visible = true;
        _prevCursorVisible = Cursor.visible; _prevLock = Cursor.lockState;
    }

    void Toggle()
    {
        // Debounce: the Input System and IMGUI can both report the same key press.
        if (Time.unscaledTime - _lastToggle < 0.25f) return;
        _lastToggle = Time.unscaledTime;
        if (_visible) Hide(); else Open();
    }

    void Hide()
    {
        _visible = false;
        try { Cursor.visible = _prevCursorVisible; Cursor.lockState = _prevLock; } catch { }
        if (_dirty) { _dirty = false; Plugin.SaveSettings(); }
    }

    /// <summary>Settings were changed elsewhere (the rows in the game's menus): apply next frame, save shortly.</summary>
    internal void NotifyChanged() => Changed();

    void Changed()
    {
        Plugin.Settings.Clamp();
        LayoutApplier.ForceClear = true;
        _dirty = true;
        _saveAt = Time.unscaledTime + 1f;
    }

    void Toast(string msg) { _toast = msg; _toastUntil = Time.unscaledTime + 3f; Plugin.L.LogInfo(msg); }

    void OnDestroy() { if (_dirty) Plugin.SaveSettings(); }

    // ---------------------------------------------------------------- drawing

    void OnGUI()
    {
        try
        {
            var oldMatrix = GUI.matrix;
            Draw.EnsureStyles(1);
            if (_visible && Plugin.ShowPreviewFrames.Value) DrawPreviewFrames();

            float cfg = Plugin.UiScale.Value;
            _scale = cfg > 0.1f ? cfg : Mathf.Max(0.75f, Screen.height / 1080f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(_scale, _scale, 1f));
            float vw = Screen.width / _scale;

            if (_toast != null && Time.unscaledTime < _toastUntil)
            {
                var r = new Rect(vw / 2f - 260, 40, 520, 30);
                Draw.Fill(r, new Color(0, 0, 0, 0.8f));
                Draw.Text(r, _toast, Draw.Center);
            }
            if (_visible) DrawPanel();
            else Preview.OnGUI(vw, Screen.height / _scale);
            GUI.matrix = oldMatrix;
        }
        catch (Exception e) { Plugin.L.LogError("Overlay.OnGUI: " + e); _visible = false; }
    }

    void DrawPreviewFrames()
    {
        float sw = Screen.width, sh = Screen.height;
        foreach (var e in LayoutApplier.Roster)
        {
            var d = e.Out.Desired;
            var col = e.IsLocal ? new Color(0.3f, 1f, 0.5f, 0.9f) : new Color(0.75f, 0.75f, 0.75f, 0.8f);
            var r = new Rect(d.X * sw, (1f - d.Y - d.H) * sh, d.W * sw, d.H * sh);
            Draw.Frame(r, col, 2f);
            var label = e.IsLocal ? $"P{e.LocalSlot}" : "Online";
            var lr = new Rect(Mathf.Clamp(r.x + 6, 0, sw - 90), Mathf.Clamp(r.y + 6, 0, sh - 24), 84, 22);
            Draw.Fill(lr, new Color(0, 0, 0, 0.6f));
            Draw.Text(lr, label, Draw.Center, col);
        }
    }

    void DrawPanel()
    {
        var s = Plugin.Settings;
        var roster = LayoutApplier.Roster;
        var locals = roster.Where(r => r.IsLocal).OrderBy(r => r.LocalSlot).ToList();
        var remotes = roster.Where(r => !r.IsLocal).ToList();

        int rows = 3 + Math.Max(1, locals.Count) * 2 + 2;
        float h = Pad * 2 + rows * RowH + 8;
        var panel = new Rect(20, 70, PanelW, h);
        Draw.Fill(panel, new Color(0.05f, 0.06f, 0.08f, 0.88f));
        Draw.Frame(panel, new Color(1f, 0.85f, 0.45f, 0.6f));

        float x0 = panel.x + Pad, y = panel.y + Pad, w = PanelW - Pad * 2;
        Draw.Text(new Rect(x0, y, w - 90, RowH), $"Highway Focus  ({Plugin.Hotkey.Value})", Draw.Header);
        if (GUI.Button(new Rect(x0 + w - 80, y, 80, RowH - 2), "Close")) Hide();
        y += RowH + 4;

        // Mode row
        float bx = x0;
        if (Draw.Button(new Rect(bx, y, 110, RowH - 2), "Game default", s.Mode == LayoutMode.Default)) { s.Mode = LayoutMode.Default; Changed(); }
        bx += 114;
        if (Draw.Button(new Rect(bx, y, 90, RowH - 2), "Custom", s.Mode == LayoutMode.Custom)) { s.Mode = LayoutMode.Custom; Changed(); }
        bx += 94;
        if (GUI.Button(new Rect(bx, y, 110, RowH - 2), "Focus preset")) ApplyFocus(locals, remotes);
        bx += 114;
        if (Draw.Button(new Rect(bx, y, 150, RowH - 2), s.PerInstrument ? "Per instrument: on" : "Per instrument: off", s.PerInstrument))
        { s.PerInstrument = !s.PerInstrument; Changed(); }
        bx += 154;
        bool cropOk = CameraICalls.Supported;
        if (Draw.Button(new Rect(bx, y, w - (bx - x0), RowH - 2), !cropOk ? "Crop: n/a" : s.AllowCrop ? "Crop: on" : "Crop: off", s.AllowCrop && cropOk, cropOk))
        { s.AllowCrop = !s.AllowCrop; Changed(); }
        y += RowH + 4;

        bool def = s.Mode == LayoutMode.Default;
        Draw.Text(new Rect(x0, y, w, RowH), def
            ? "Game default layout is active. Any change below switches to Custom."
            : "Custom layout active. Size/X/Y act on the game's position for each highway.", Draw.Small, new Color(0.75f, 0.8f, 0.9f));
        y += RowH;

        if (locals.Count == 0)
        {
            Draw.Text(new Rect(x0, y, w, RowH), "No local players in this song.", Draw.Label);
            y += RowH * 2;
        }
        foreach (var e in locals)
        {
            var v = s.Get(e.LocalSlot, e.Group);
            var title = $"P{e.LocalSlot}  {e.Name}  ({e.Group})" + (s.PerInstrument ? "  - settings for this instrument" : "");
            Draw.Text(new Rect(x0, y, w, RowH), title, Draw.Bold, new Color(0.4f, 1f, 0.6f));
            y += RowH;
            float cx = x0 + 8;
            cx = Stepper(cx, y, "Size", $"{v.Scale * 100:0}%", out int ds);
            cx = Stepper(cx + 12, y, "X", $"{v.OffsetX:+0.00;-0.00;0.00}", out int dx);
            cx = Stepper(cx + 12, y, "Y", $"{v.OffsetY:0.00}", out int dy);
            if (ds != 0 || dx != 0 || dy != 0)
            {
                var ev = s.Edit(e.LocalSlot, e.Group);
                ev.Scale = Round(ev.Scale + ds * ScaleStep, 100);
                ev.OffsetX = Round(ev.OffsetX + dx * OffsetStep, 100);
                ev.OffsetY = Round(ev.OffsetY + dy * OffsetStep, 100);
                s.Mode = LayoutMode.Custom;
                Changed();
            }
            if (Draw.Button(new Rect(cx + 12, y, 110, RowH - 2), v.KeepHudAttached ? "HUD: attached" : "HUD: game", v.KeepHudAttached))
            { var ev = s.Edit(e.LocalSlot, e.Group); ev.KeepHudAttached = !ev.KeepHudAttached; s.Mode = LayoutMode.Custom; Changed(); }
            if (GUI.Button(new Rect(x0 + w - 70, y, 70, RowH - 2), "Reset"))
            { var ev = s.Edit(e.LocalSlot, e.Group); ev.Scale = 1; ev.OffsetX = 0; ev.OffsetY = 0; ev.KeepHudAttached = true; Changed(); }
            y += RowH;
        }

        Draw.Text(new Rect(x0, y, w, RowH), remotes.Count == 0 ? "Online players: none in this song (settings still saved)" : $"Online players ({remotes.Count})",
            Draw.Bold, new Color(0.8f, 0.8f, 0.8f));
        y += RowH;
        {
            float cx = x0 + 8;
            cx = Stepper(cx, y, "Size", $"{s.RemoteScale * 100:0}%", out int ds);
            if (ds != 0) { s.RemoteScale = Round(s.RemoteScale + ds * ScaleStep, 100); s.Mode = LayoutMode.Custom; Changed(); }
            int pi = (int)s.RemotePlacement;
            if (GUI.Button(new Rect(cx + 12, y, 170, RowH - 2), "Placement: " + PlacementNames[Math.Clamp(pi, 0, 2)]))
            { s.RemotePlacement = (RemotePlacement)((pi + 1) % 3); s.Mode = LayoutMode.Custom; Changed(); }
            if (Draw.Button(new Rect(cx + 186, y, 130, RowH - 2), s.RemoteHudFollows ? "HUD: follows" : "HUD: game", s.RemoteHudFollows))
            { s.RemoteHudFollows = !s.RemoteHudFollows; s.Mode = LayoutMode.Custom; Changed(); }
        }
    }

    /// <summary>"Label [-] value [+]". Returns the next x.</summary>
    float Stepper(float x, float y, string label, string value, out int delta)
    {
        delta = 0;
        Draw.Text(new Rect(x, y, 34, RowH), label, Draw.Label);
        x += 34;
        if (GUI.Button(new Rect(x, y, 26, RowH - 2), "-")) delta = -1;
        x += 28;
        Draw.Text(new Rect(x, y, 52, RowH), value, Draw.Center);
        x += 52;
        if (GUI.Button(new Rect(x, y, 26, RowH - 2), "+")) delta = 1;
        return x + 26;
    }

    static float Round(float v, int steps) => Mathf.Round(v * steps) / steps;

    void ApplyFocus(List<RosterEntry> locals, List<RosterEntry> remotes)
    {
        var s = Plugin.Settings;
        float lw = locals.Sum(e => e.Game.W), rw = remotes.Sum(e => e.Game.W);
        float scale = FocusSettings.FocusLocalScale(lw, rw);
        var slots = locals.Count > 0
            ? locals.Select(e => (e.LocalSlot, e.Group)).ToList()
            : new List<(int, string)> { (1, null) };
        s.ApplyFocusPreset(slots, scale);
        Changed();
        Toast($"Focus preset: your highway {scale * 100:0}%, online players 60% at the sides");
    }
}

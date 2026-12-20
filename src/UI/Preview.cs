using System;
using System.Collections.Generic;
using BackstagePass.HighwayFocus.Game;
using BackstagePass.HighwayFocus.Model;
using UnityEngine;

namespace BackstagePass.HighwayFocus.UI;

/// <summary>
/// Schematic of the highway layout, shown while one of the mod's rows in the game's menus is selected (menus show
/// no highways). Purely visual: an example band laid out with the game's formula and <see cref="LayoutEngine"/>.
/// </summary>
internal static class Preview
{
    static List<PreviewBox> _boxes;
    static bool _panel;
    static string _title;
    static Rect _menu, _area, _areaVisible;
    static float _groupsAt = -10f;
    static List<string> _groups = new();
    static bool _failed;

    /// <summary>Called every frame from Update (OnGUI runs several times per frame; this keeps it cheap).</summary>
    public static void Refresh()
    {
        _boxes = null;
        if (_failed || !Plugin.ShowMenuPreview.Value) return;
        try
        {
            var req = NativeMenus.Preview();
            if (!req.Show) return;
            if (Time.unscaledTime - _groupsAt > 1f) { _groupsAt = Time.unscaledTime; _groups = NativeMenus.LocalGroups(); }
            int local = NativeMenus.PreviewLocal, online = NativeMenus.PreviewOnline;
            if (req.Panel) local = Math.Max(Math.Max(1, req.HighlightSlot), Math.Min(PreviewModel.MaxLocal, _groups.Count));
            var s = Plugin.Settings;
            _boxes = PreviewModel.Build(local, online, _groups, Screen.width, Screen.height, s, CameraICalls.Supported, req.HighlightSlot);
            _panel = req.Panel;
            _menu = req.Menu;
            _area = req.Area; _areaVisible = req.AreaVisible;
            _title = "Highway Focus preview: " + MenuValues.LayoutNames[(int)MenuValues.CurrentLayout(s)] + "  (" + PreviewModel.BandLabel(local, online) + ")";
        }
        catch (Exception e)
        {
            _failed = true;
            _boxes = null;
            Plugin.L.LogError("Menu preview disabled: " + e);
        }
    }

    /// <summary>Draws the schematic (GUI.matrix already scaled; <paramref name="vw"/>/<paramref name="vh"/> are the scaled screen size).</summary>
    public static void OnGUI(float vw, float vh)
    {
        var boxes = _boxes;
        if (boxes == null || boxes.Count == 0) return;
        try
        {
            const float Pad = 10;
            float W = 440, H = 300, x, y;
            var anchor = Plugin.PreviewAnchor.Value;
            float k0 = vw / Mathf.Max(1, Screen.width);   // pixels -> scaled GUI units
            var menu = new Rect(_menu.x * k0, _menu.y * k0, _menu.width * k0, _menu.height * k0);
            bool clip = false; Rect clipRect = default;
            if (_area.width > 0)
            {
                // Inside the settings list: fit the reserved area (aspect kept), left-aligned, clipped to the visible part.
                var a = new Rect(_area.x * k0, _area.y * k0, _area.width * k0, _area.height * k0);
                float sc = Mathf.Min((a.width - 8) / 440f, (a.height - 8) / 300f);
                W = 440 * sc; H = 300 * sc; x = a.x + 4; y = a.y + 4;
                clipRect = new Rect(_areaVisible.x * k0, _areaVisible.y * k0, _areaVisible.width * k0, _areaVisible.height * k0);
                clip = true;
            }
            else if (anchor == "Auto" && menu.width > 0 && PreviewPlacement.Place(vw, vh, menu.x, menu.y, menu.width, menu.height, out x, out y, out W, out H)) { }
            else
            {
                if (anchor == "Auto") anchor = _panel ? "TopRight" : "Right";
                x = anchor.EndsWith("Left") ? 30 : vw - W - 30;
                y = anchor.StartsWith("Top") ? 80 : anchor.StartsWith("Bottom") ? vh - H - 80 : (vh - H) * 0.5f;
            }
            if (clip) { GUI.BeginClip(clipRect); x -= clipRect.x; y -= clipRect.y; }
            try { DrawPanel(boxes, x, y, W, H); }
            finally { if (clip) GUI.EndClip(); }
        }
        catch (Exception e)
        {
            _failed = true;
            _boxes = null;
            Plugin.L.LogError("Menu preview disabled: " + e);
        }
    }

    static void DrawPanel(List<PreviewBox> boxes, float x, float y, float W, float H)
    {
        const float Pad = 10;
        try
        {
            var panel = new Rect(x, y, W, H);
            Draw.Fill(panel, new Color(0.04f, 0.05f, 0.07f, 0.9f));
            Draw.Frame(panel, new Color(1f, 0.85f, 0.45f, 0.6f));
            Draw.Text(new Rect(x + Pad, y + 4, W - Pad * 2, 22), _title, Draw.Bold, new Color(1f, 0.85f, 0.45f));

            var area = new Rect(x + Pad, y + 30, W - Pad * 2, H - 30 - 40);
            float sw = Mathf.Max(1, Screen.width), sh = Mathf.Max(1, Screen.height);
            var b = PreviewModel.Bounds(boxes);
            float k = Mathf.Min(area.width / (b.W * sw), area.height / (b.H * sh));
            float ox = area.x + (area.width - b.W * sw * k) * 0.5f;
            float oy = area.y + (area.height - b.H * sh * k) * 0.5f;
            Rect ToGui(NRect r) => new(ox + (r.X - b.X) * sw * k, oy + (b.YMax - r.YMax) * sh * k, r.W * sw * k, r.H * sh * k);

            var screen = ToGui(NRect.Unit);
            Draw.Fill(screen, new Color(0.12f, 0.14f, 0.18f, 1f));

            foreach (var e in boxes)
            {
                var col = e.Highlight ? new Color(1f, 0.85f, 0.3f) : e.IsLocal ? new Color(0.3f, 1f, 0.5f) : new Color(0.7f, 0.7f, 0.7f);
                var d = ToGui(e.Desired);
                var v = ToGui(e.Viewport);
                if (e.Cropped) Draw.Fill(d, new Color(1f, 0.25f, 0.25f, 0.28f));   // part outside the screen (cropped)
                Draw.Fill(v, new Color(col.r, col.g, col.b, 0.22f));
                Draw.Frame(d, new Color(col.r, col.g, col.b, 0.9f), e.Highlight ? 2f : 1f);
                if (e.StrikeY >= 0f && e.StrikeY <= 1f)
                {
                    float sy = oy + (b.YMax - e.StrikeY) * sh * k;
                    Draw.Fill(new Rect(v.x, sy - 1, v.width, 2), new Color(1f, 1f, 1f, 0.85f));
                }
                var lr = new Rect(v.x + 2, v.y + 2, Mathf.Max(10, v.width - 4), 18);
                Draw.Text(lr, e.Label, Draw.Small, col);
            }
            Draw.Frame(screen, new Color(1f, 1f, 1f, 0.8f), 1f);

            Draw.Text(new Rect(x + Pad, y + H - 38, W - Pad * 2, 18),
                "Frame: your screen.  Line: strikeline (approx.).  Red: cut off.", Draw.Small, new Color(0.75f, 0.8f, 0.9f));
            Draw.Text(new Rect(x + Pad, y + H - 20, W - Pad * 2, 18),
                _panel ? "This player's highway is highlighted (example band)." : "Example band: see \"Highway preview: example band\".",
                Draw.Small, new Color(0.75f, 0.8f, 0.9f));
        }
        catch (Exception e)
        {
            _failed = true;
            _boxes = null;
            Plugin.L.LogError("Menu preview disabled: " + e);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BackstagePass.HighwayFocus.Model;

int failures = 0, checks = 0;
void Check(bool ok, string what)
{
    checks++;
    if (!ok) { failures++; Console.WriteLine("FAIL: " + what); }
}
bool Near(float a, float b, float eps = 1e-4f) => Math.Abs(a - b) <= eps;
bool OnScreen(NRect r) => r.X >= -1e-4f && r.Y >= -1e-4f && r.XMax <= 1 + 1e-4f && r.YMax <= 1 + 1e-4f;

// The game's own layout (GameplayManager.PositionTracks, decoded from the method body; see docs/research.md).
NRect[] GameRects(int n, int screenW, int screenH)
{
    float min = n == 1 ? 0.92f : n == 2 ? 0.88f : 0.71f;
    float inv = 1f / n;
    float colW = screenW * inv;
    float h = colW / (screenH * 0.835f);
    if (!(min > h)) h = min;
    return Enumerable.Range(0, n).Select(i => new NRect(i * inv, 0, inv, h)).ToArray();
}
List<HighwayInput> Band(int screenW, int screenH, params bool[] local)
{
    var g = GameRects(local.Length, screenW, screenH);
    int slot = 0;
    return g.Select((r, i) => new HighwayInput(r, local[i], local[i] ? ++slot : 0, "Guitar")).ToList();
}

var screens = new[] { (1920, 1080), (2560, 1080), (1280, 1024), (3840, 2160), (1080, 1920) };

// ---------- 1. Default mode returns the game's rects bit-exactly, never overrides
foreach (var (sw, sh) in screens)
    for (int n = 1; n <= 6; n++)
    {
        var band = Band(sw, sh, Enumerable.Range(0, n).Select(i => i % 2 == 0).ToArray());
        var s = new FocusSettings { Mode = LayoutMode.Default };
        s.Edit(1, "Guitar").Scale = 1.7f;   // settings present but ignored in Default
        s.RemoteScale = 0.4f;
        var o = LayoutEngine.Compute(band, s, true);
        Check(o.All(x => !x.Override), $"default: no override ({sw}x{sh}, n={n})");
        Check(o.Select((x, i) => x.Viewport == band[i].Game && x.Desired == band[i].Game).All(b => b), $"default: exact rects ({sw}x{sh}, n={n})");
    }

// ---------- 2. Custom mode with neutral settings is also bit-exact (restore-to-default exactness)
foreach (var (sw, sh) in screens)
    for (int n = 1; n <= 6; n++)
        foreach (var placement in new[] { RemotePlacement.InPlace })
        {
            var band = Band(sw, sh, Enumerable.Range(0, n).Select(i => i == 0).ToArray());
            var s = new FocusSettings { Mode = LayoutMode.Custom, RemotePlacement = placement };
            var o = LayoutEngine.Compute(band, s, true);
            Check(o.Select((x, i) => x.Viewport == band[i].Game && !x.Cropped).All(b => b), $"neutral custom: bit-exact rects ({sw}x{sh}, n={n})");
            Check(o.Select((x, i) => Near(x.HudScale, band[i].Game.H) && Near(x.HudY, 0) &&
                Near(x.HudX, band[i].Game.X + band[i].Game.W / 2 - 0.5f)).All(b => b), $"neutral custom: HUD matches game formula (n={n})");
        }
// Sides with all-local band and 100 % equals the game too (locals re-centred as a group = same columns).
{
    var band = Band(1920, 1080, true, true);
    var o = LayoutEngine.Compute(band, new FocusSettings { Mode = LayoutMode.Custom, RemotePlacement = RemotePlacement.Sides }, true);
    Check(o[0].Viewport == band[0].Game && o[1].Viewport == band[1].Game, "sides without remotes: unchanged");
}

// ---------- 3. Scale/offset composition (in place, bottom-centre anchored)
{
    var band = Band(1920, 1080, false, true, false, false);  // 4 players, local is #2 (x .25..0.5)
    var s = new FocusSettings { Mode = LayoutMode.Custom };
    var v = s.Edit(1, "Guitar"); v.Scale = 1.2f; v.OffsetX = 0.05f; v.OffsetY = 0.1f;
    s.RemoteScale = 0.5f;
    var o = LayoutEngine.Compute(band, s, true);
    var g = band[1].Game;
    Check(Near(o[1].Desired.W, g.W * 1.2f) && Near(o[1].Desired.H, g.H * 1.2f), "local scaled 120%");
    Check(Near(o[1].Desired.CenterX, g.CenterX + 0.05f), "local centre moved by OffsetX");
    Check(Near(o[1].Desired.Y, 0.1f), "local raised by OffsetY");
    Check(!o[1].Cropped && o[1].Viewport == o[1].Desired, "fits: no crop");
    Check(Near(o[0].Desired.W, band[0].Game.W * 0.5f) && Near(o[0].Desired.CenterX, band[0].Game.CenterX) && o[0].Desired.Y == 0, "remote shrinks in place around bottom centre");
    Check(Near(o[1].HudX, o[1].Desired.CenterX - 0.5f) && Near(o[1].HudY, 0.1f) && Near(o[1].HudScale, o[1].Desired.H), "HUD follows local");
    Check(o.All(x => x.MoveHud), "HUD attached by default (local and remote)");
    v.KeepHudAttached = false; s.RemoteHudFollows = false;
    o = LayoutEngine.Compute(band, s, true);
    Check(o.All(x => !x.MoveHud), "HUD detach flags honoured");
}

// ---------- 4. Clamping to the screen
{
    var band = Band(1920, 1080, true, false);
    var s = new FocusSettings { Mode = LayoutMode.Custom };
    var v = s.Edit(1, "Guitar"); v.OffsetX = -0.5f; v.OffsetY = 0.5f;
    var o = LayoutEngine.Compute(band, s, true);
    Check(Near(o[0].Desired.X, 0) && OnScreen(o[0].Desired), "pushed left: stops at the left edge");
    Check(Near(o[0].Desired.YMax, 1f) && !o[0].Cropped, "pushed up: stops at the top edge (no crop from offsets)");
    v.OffsetX = 0.5f; v.OffsetY = 0;
    o = LayoutEngine.Compute(band, s, true);
    Check(OnScreen(o[0].Viewport) && !o[0].Cropped, "pushed right: stays on screen");
    // out-of-range values in the file are clamped
    v.Scale = 9f; v.OffsetX = -3f; v.OffsetY = -1f;
    s.RemoteScale = 5f;
    s.Clamp();
    Check(v.Scale == FocusSettings.MaxLocalScale && v.OffsetX == -FocusSettings.MaxOffsetX && v.OffsetY == 0, "settings clamp local");
    Check(s.RemoteScale == FocusSettings.MaxRemoteScale, "remote scale can't exceed 100%");
    s.RemoteScale = 0.1f; s.Clamp();
    Check(s.RemoteScale == FocusSettings.MinRemoteScale, "remote scale floor 40%");
    v.Scale = float.NaN; s.Clamp();
    Check(v.Scale == 1f, "NaN scale reset");
    // engine clamps even unclamped settings
    var raw = new FocusSettings { Mode = LayoutMode.Custom, RemoteScale = 3f };
    o = LayoutEngine.Compute(Band(1920, 1080, false, false), raw, true);
    Check(o.All(x => x.Desired.W <= 0.5f + 1e-6f), "engine never enlarges remote highways");
    // strikeline never below the screen
    foreach (var (sw, sh) in screens)
    {
        var b = Band(sw, sh, true, true, false);
        var st = new FocusSettings { Mode = LayoutMode.Custom, RemotePlacement = RemotePlacement.BottomStrip };
        st.Edit(1, "Guitar").Scale = 2f; st.Edit(2, "Guitar").OffsetY = 0.5f;
        foreach (var crop in new[] { true, false })
            Check(LayoutEngine.Compute(b, st, crop).All(x => x.Desired.Y >= -1e-6f && x.Viewport.Y >= -1e-6f), $"bottom never below screen ({sw}x{sh}, crop={crop})");
    }
}

// ---------- 5. Growing past the screen: crop vs fit
{
    var band = Band(1920, 1080, true);              // single player: (0,0,1,.92)
    var s = new FocusSettings { Mode = LayoutMode.Custom };
    s.Edit(1, "Guitar").Scale = 1.3f;
    var o = LayoutEngine.Compute(band, s, true);
    Check(o[0].Cropped, "130% single highway is cropped");
    Check(Near(o[0].Desired.W, 1.3f) && Near(o[0].Desired.CenterX, 0.5f) && o[0].Desired.Y == 0, "crop: desired rect centred, bottom-anchored");
    Check(Near(o[0].Viewport.X, 0) && Near(o[0].Viewport.W, 1) && Near(o[0].Viewport.H, 1) && Near(o[0].Viewport.Y, 0), "crop: viewport is the screen");
    // without crop support: limited to fit
    var f = LayoutEngine.Compute(band, s, false);
    Check(!f[0].Cropped && OnScreen(f[0].Desired) && Near(f[0].Desired.W, 1f), "no crop support: size limited to the screen");
    s.AllowCrop = false;
    f = LayoutEngine.Compute(band, s, true);
    Check(!f[0].Cropped && OnScreen(f[0].Desired), "AllowCrop=false: fits");
    // HUD scale capped
    s.AllowCrop = true; s.Edit(1, "Guitar").Scale = 2f;
    o = LayoutEngine.Compute(band, s, true);
    Check(o[0].HudScale <= s.MaxHudScale + 1e-6f, "HUD scale capped");
}

// ---------- 6. Crop matrix maps the desired rect's edges to the right screen positions
{
    var r = new NRect(-0.15f, 0, 1.3f, 1.196f);
    var v = r.Intersect(NRect.Unit);
    var (sx, tx, sy, ty) = CropMath.Coefficients(r, v);
    foreach (var ndcR in new[] { -1f, -0.5f, 0f, 0.37f, 1f })
    {
        float screenX = CropMath.NdcToScreen(ndcR, r.X, r.W);         // where R's NDC point is on screen
        float ndcV = sx * ndcR + tx;                                  // same point in V's NDC after cropping
        Check(Near(CropMath.NdcToScreen(ndcV, v.X, v.W), screenX), $"crop x maps ndc {ndcR}");
        float screenY = CropMath.NdcToScreen(ndcR, r.Y, r.H);
        float ndcVy = sy * ndcR + ty;
        Check(Near(CropMath.NdcToScreen(ndcVy, v.Y, v.H), screenY), $"crop y maps ndc {ndcR}");
    }
    // identity when nothing is cropped
    var id = CropMath.Matrix(v, v);
    Check(Near(id[0], 1) && Near(id[3], 0) && Near(id[5], 1) && Near(id[7], 0), "crop matrix identity for V == R");
    // multiply: M * P applies the crop after projection (clip x' = sx*x + tx*w)
    var p = new float[] { 2, 0, 0, 0, 0, 3, 0, 0, 0, 0, -1, -0.2f, 0, 0, -1, 0 };
    var mp = CropMath.Multiply(CropMath.Matrix(r, v), p);
    Check(Near(mp[0], sx * 2) && Near(mp[2], tx * -1) && Near(mp[5], sy * 3) && Near(mp[6], ty * -1) && Near(mp[10], -1), "M*P composition");
}

// ---------- 7. Placement modes
{
    // 1 local + 3 remote, remote 60%, sides
    var band = Band(1920, 1080, false, true, false, false);
    var s = new FocusSettings { Mode = LayoutMode.Custom, RemotePlacement = RemotePlacement.Sides, RemoteScale = 0.6f };
    s.Edit(1, "Guitar").Scale = 1.25f;
    var o = LayoutEngine.Compute(band, s, true);
    Check(Near(o[1].Desired.CenterX, 0.5f), "sides: local centred");
    Check(Near(o[0].Desired.X, 0) && Near(o[2].Desired.X, o[0].Desired.XMax), "sides: left group packed from the left edge");
    Check(Near(o[3].Desired.XMax, 1f) && o[2].Desired.X < o[3].Desired.X, "sides: right group packed to the right edge, band order kept");
    Check(o.All(x => OnScreen(x.Viewport)), "sides: all on screen");
    Check(o[0].Desired.XMax <= o[1].Desired.X + 1e-5f && o[1].Desired.XMax <= o[3].Desired.X + 1e-5f, "sides: no overlap with the local highway");

    // bottom strip
    s.RemotePlacement = RemotePlacement.BottomStrip;
    o = LayoutEngine.Compute(band, s, true);
    float strip = new[] { 0, 2, 3 }.Max(i => o[i].Desired.H);
    Check(new[] { 0, 2, 3 }.All(i => o[i].Desired.Y == 0), "strip: remotes on the bottom");
    Check(Near(o[1].Desired.Y, strip), "strip: local raised above the strip");
    Check(Near(o[0].Desired.X + (o[3].Desired.XMax - o[0].Desired.X) / 2, 0.5f), "strip: remote row centred");

    // 2 local players with different sizes (guitar 130 %, drums 115 %) + 2 remotes in place
    var b2 = Band(1920, 1080, true, true, false, false);
    b2[1] = new HighwayInput(b2[1].Game, true, 2, "Drums");
    var s2 = new FocusSettings { Mode = LayoutMode.Custom, RemoteScale = 0.7f };
    s2.Edit(1, "Guitar").Scale = 1.3f;
    s2.Edit(2, "Drums").Scale = 1.15f;
    o = LayoutEngine.Compute(b2, s2, true);
    Check(Near(o[0].Desired.W, b2[0].Game.W * 1.3f) && Near(o[1].Desired.W, b2[1].Game.W * 1.15f), "two locals keep their own sizes");
    Check(Near(o[2].Desired.W, b2[2].Game.W * 0.7f) && Near(o[3].Desired.W, b2[3].Game.W * 0.7f), "remotes share one size");

    // wide local group packs to the available width
    var b3 = Band(1920, 1080, true, true, true, false);
    var s3 = new FocusSettings { Mode = LayoutMode.Custom, RemotePlacement = RemotePlacement.Sides, RemoteScale = 1f };
    for (int i = 1; i <= 3; i++) s3.Edit(i, "Guitar").Scale = 2f;
    o = LayoutEngine.Compute(b3, s3, false);
    Check(o.All(x => OnScreen(x.Viewport)), "over-wide local group stays on screen");
}

// ---------- 8. Per-instrument settings and the Focus preset
{
    var s = new FocusSettings();
    s.Edit(1, "Guitar").Scale = 1.3f;            // slot-wide (PerInstrument off)
    Check(s.Get(1, "Drums").Scale == 1.3f, "slot setting applies to every instrument when per-instrument is off");
    s.PerInstrument = true;
    s.Edit(1, "Drums").Scale = 1.15f;             // copies the slot entry, then changes it
    Check(s.Get(1, "Drums").Scale == 1.15f && s.Get(1, "Guitar").Scale == 1.3f, "per-instrument override, others fall back to the slot");
    Check(s.Local.ContainsKey("P1.Drums") && s.Local.ContainsKey("P1"), "keys P1 and P1.Drums");
    Check(s.Get(3, "Pad").Scale == 1f, "unknown slot: defaults");

    var f = new FocusSettings();
    f.Edit(2, null).Scale = 1.6f;
    f.ApplyFocusPreset(new[] { (1, "Guitar"), (2, "Drums") }, 1.25f);
    Check(f.Mode == LayoutMode.Custom && f.RemotePlacement == RemotePlacement.Sides && Near(f.RemoteScale, 0.6f), "focus preset: mode/placement/remote size");
    Check(Near(f.Get(1, "Guitar").Scale, 1.25f) && Near(f.Get(2, "Drums").Scale, 1.6f), "focus preset: enlarges 100% entries, keeps bigger custom ones");
    Check(Near(FocusSettings.FocusLocalScale(0.25f, 0.75f), 1.25f), "focus scale: 1 local of 4");
    Check(Near(FocusSettings.FocusLocalScale(1f, 0f), 1f), "focus scale: 2 locals, no remotes -> 100% (no overlap)");
    Check(FocusSettings.FocusLocalScale(0.5f, 0.5f) <= 1.25f, "focus scale: capped");

    // Default restores: switching back to Default after Focus gives the exact game rects
    var band = Band(1920, 1080, true, false, false);
    f.Mode = LayoutMode.Default;
    var o = LayoutEngine.Compute(band, f, true);
    Check(o.Select((x, i) => x.Viewport == band[i].Game && !x.Override).All(b => b), "Default after Focus: exact game layout");
}

// ---------- 9. JSON round trip and robustness
{
    var s = new FocusSettings { Mode = LayoutMode.Custom, PerInstrument = true, RemoteScale = 0.55f, RemotePlacement = RemotePlacement.BottomStrip, RemoteHudFollows = false };
    s.Edit(1, "Guitar").Scale = 1.3f;
    s.Edit(2, "Drums").OffsetX = -0.1f;
    var json = s.ToJson();
    var back = FocusSettings.FromJson(json);
    Check(back.ToJson() == json, "json round trip is identical");
    Check(json.Contains("\"BottomStrip\"") && json.Contains("\"Custom\""), "enums written as names");
    Check(FocusSettings.FromJson("").Mode == LayoutMode.Default, "empty file -> defaults");
    Check(FocusSettings.FromJson("{ \"Mode\": \"Custom\", \"Local\": { \"P1\": { \"Scale\": 7 } }, }").Get(1, null).Scale == 2f, "trailing comma accepted, values clamped");
    var dir = Path.Combine(Path.GetTempPath(), "hf-test-" + Guid.NewGuid().ToString("N"));
    var path = Path.Combine(dir, "settings.json");
    s.Save(path);
    Check(FocusSettings.Load(path).ToJson() == json, "save/load");
    File.WriteAllText(path, "{ not json");
    string warned = null;
    var bad = FocusSettings.Load(path, w => warned = w);
    Check(bad.Mode == LayoutMode.Default && warned != null && File.Exists(path + ".bad"), "broken file -> defaults + backup");
    Directory.Delete(dir, true);
}

// ---------- 10. Game formula sanity (documented examples)
{
    var g1 = GameRects(1, 1920, 1080)[0];
    var g4 = GameRects(4, 1920, 1080);
    Check(g1 == new NRect(0, 0, 1, 0.92f), "game 1 player: (0,0,1,.92)");
    Check(Near(g4[3].X, 0.75f) && Near(g4[3].W, 0.25f) && Near(g4[3].H, 480f / (1080f * 0.835f)), "game 4 players: quarter columns");
}

// ---------- 11. GameLayout (model) matches the decoded game formula
foreach (var (sw, sh) in screens)
    for (int n = 1; n <= 7; n++)
        Check(GameLayout.Rects(n, sw, sh).SequenceEqual(GameRects(n, sw, sh)), $"GameLayout.Rects == game formula ({sw}x{sh}, n={n})");
Check(GameLayout.Rects(0, 1920, 1080).Length == 0, "GameLayout: no highways");

// ---------- 12. Menu value <-> index mapping
{
    var remote = MenuValues.Percents(MenuValues.RemoteMin, MenuValues.RemoteMax, MenuValues.RemoteStep);
    Check(remote.Length == 13 && remote[0] == 40 && remote[^1] == 100, "remote sizes 40..100 step 5");
    var local = MenuValues.Percents(MenuValues.LocalMin, MenuValues.LocalMax, MenuValues.LocalStep);
    Check(local.Length == 31 && local[0] == 50 && local[^1] == 200, "local sizes 50..200 step 5");
    Check(MenuValues.Percents(MenuValues.PosMin, MenuValues.PosMax, MenuValues.PosStep).Length == 21, "positions -50..50 step 5");
    bool roundTrip = true;
    for (int i = 0; i < remote.Length; i++)
        roundTrip &= MenuValues.IndexOf(MenuValues.FractionAt(i, 40, 100, 5), 40, 100, 5) == i;
    for (int i = 0; i < local.Length; i++)
        roundTrip &= MenuValues.IndexOf(MenuValues.FractionAt(i, 50, 200, 5), 50, 200, 5) == i;
    Check(roundTrip, "index -> fraction -> index round trip");
    Check(MenuValues.IndexOf(1f, 40, 100, 5) == 12 && MenuValues.IndexOf(0.6f, 40, 100, 5) == 4, "remote 100% = last, 60% = index 4");
    Check(MenuValues.IndexOf(1.25f, 50, 200, 5) == 15, "local 125% = index 15");
    Check(MenuValues.IndexOf(0.62f, 40, 100, 5) == 4 && MenuValues.IndexOf(0.63f, 40, 100, 5) == 5, "off-grid value -> nearest step");
    Check(MenuValues.IndexOf(0.1f, 40, 100, 5) == 0 && MenuValues.IndexOf(9f, 40, 100, 5) == 12 && MenuValues.IndexOf(float.NaN, 50, 200, 5) == 10, "out of range clamped, NaN -> 100%");
    Check(MenuValues.FractionAt(-3, 40, 100, 5) == 0.4f && MenuValues.FractionAt(99, 40, 100, 5) == 1f, "FractionAt clamps");
    Check(MenuValues.SnapPercent(123.4, 50, 200, 5) == 125 && MenuValues.SnapPercent(-7, -50, 50, 5) == -5 && MenuValues.SnapPercent(999, 50, 200, 5) == 200 && MenuValues.SnapPercent(double.NaN, 50, 200, 5) == 50, "slider values snapped");
    Check(MenuValues.PercentOf(1.3f, 50, 200, 5) == 130, "PercentOf");
    Check(MenuValues.SnapPercent(0.1f * 100.0, -50, 50, 5) == 10 && MenuValues.SnapPercent(-0.5f * 100.0, -50, 50, 5) == -50, "offset -> position percent");
    Check(MenuValues.PositionLabel(0) == "Centre" && MenuValues.PositionLabel(-20) == "Left 20%" && MenuValues.PositionLabel(15) == "Right 15%", "position labels");
    Check(MenuValues.Labels(40, 100, 5, MenuValues.PercentLabel)[4] == "60%", "percent labels");

    // Every remote-size index written to settings reads back as the same index (what the carousel shows).
    bool rt = true;
    for (int i = 0; i < remote.Length; i++)
    {
        var s = new FocusSettings { RemoteScale = MenuValues.FractionAt(i, 40, 100, 5) };
        s.Clamp();
        rt &= MenuValues.IndexOf(s.RemoteScale, 40, 100, 5) == i;
    }
    Check(rt, "remote size survives clamp + read back");
    bool lt = true;
    for (int p = 50; p <= 200; p += 5)
    {
        var s = new FocusSettings();
        s.Edit(1, null).Scale = p / 100f;
        s.Clamp();
        var back = FocusSettings.FromJson(s.ToJson());
        lt &= MenuValues.PercentOf(back.Get(1, null).Scale, 50, 200, 5) == p;
    }
    Check(lt, "local size survives clamp + JSON + read back");
}

// ---------- 13. Layout choice row
{
    var s = new FocusSettings();
    Check(MenuValues.CurrentLayout(s) == LayoutChoice.GameDefault, "fresh settings: Game default");
    MenuValues.ApplyLayout(s, LayoutChoice.Custom, new[] { (1, (string)null) }, 1.25f);
    Check(s.Mode == LayoutMode.Custom && MenuValues.CurrentLayout(s) == LayoutChoice.Custom, "Custom");
    MenuValues.ApplyLayout(s, LayoutChoice.Focus, new[] { (1, (string)null), (2, (string)null) }, 1.25f);
    Check(MenuValues.CurrentLayout(s) == LayoutChoice.Focus && s.RemotePlacement == RemotePlacement.Sides && Near(s.RemoteScale, 0.6f), "Focus preset applied and recognised");
    Check(Near(s.Get(1, null).Scale, 1.25f) && Near(s.Get(2, null).Scale, 1.25f), "Focus: listed local players enlarged");
    s.RemoteScale = 0.8f;
    Check(MenuValues.CurrentLayout(s) == LayoutChoice.Custom, "changing online size after Focus shows Custom");
    MenuValues.ApplyLayout(s, LayoutChoice.GameDefault, null, 1f);
    Check(s.Mode == LayoutMode.Default && Near(s.Get(1, null).Scale, 1.25f), "Game default keeps custom values for later");
}

// ---------- 14. RowSync: edge-triggered two-way sync
{
    int model = 3, applied = -1;
    var sync = new RowSync(() => model, v => { applied = v; model = v; });
    Check(sync.Step(0) == 3, "first step pushes the model to the widget");
    Check(sync.Step(3) == null, "no change -> nothing");
    Check(sync.Step(5) == null && applied == 5 && model == 5, "widget change -> applied to settings");
    model = 7;   // changed elsewhere (F5 panel)
    Check(sync.Step(5) == 7, "settings change -> widget updated");
    Check(sync.Step(7) == null, "settled");

    // Apply that derives a different value (Custom chosen while settings still look like Focus) must not bounce back.
    int m2 = 2;
    var sticky = new RowSync(() => m2, v => { /* Custom keeps focus-like values: derive stays 2 */ });
    sticky.Step(2);
    Check(sticky.Step(1) == null, "widget change accepted even if derive differs");
    Check(sticky.Step(1) == null, "and the widget is not forced back");
    m2 = 0;
    Check(sticky.Step(1) == 0, "a later real settings change still syncs");
}

// ---------- 15. Panel -> local slot mapping
{
    SlotMapping.SlotInfo L(bool hw = true) => new(true, true, hw);
    SlotMapping.SlotInfo N() => new(true, false, true);
    SlotMapping.SlotInfo E() => new(false, false, false);
    var a = new[] { L(), L(), E(), E() };
    Check(SlotMapping.LocalSlotFor(0, a) == 1 && SlotMapping.LocalSlotFor(1, a) == 2, "two locals -> P1, P2");
    var b = new[] { L(false), L(), N(), L() };   // vocalist in slot 0, online player in slot 2
    Check(SlotMapping.LocalSlotFor(0, b) == 0, "vocals: no highway slot");
    Check(SlotMapping.LocalSlotFor(1, b) == 1 && SlotMapping.LocalSlotFor(3, b) == 2, "vocals and online players skipped");
    Check(SlotMapping.LocalSlotFor(2, b) == 0, "online player: no local slot");
    Check(SlotMapping.LocalSlotFor(-1, b) == 0 && SlotMapping.LocalSlotFor(4, b) == 0 && SlotMapping.LocalSlotFor(0, null) == 0, "bad index");
    Check(SlotMapping.LocalSlotFor(2, new[] { E(), E(), L(), E() }) == 1, "gaps before the player");
}

// ---------- 16. Preview = LayoutEngine on the game's rects
foreach (var (sw, sh) in screens)
    foreach (var placement in new[] { RemotePlacement.InPlace, RemotePlacement.Sides, RemotePlacement.BottomStrip })
        foreach (var (nl, no) in PreviewModel.BandChoices)
        {
            var s = new FocusSettings { Mode = LayoutMode.Custom, RemotePlacement = placement, RemoteScale = 0.6f };
            s.Edit(1, "Guitar").Scale = 1.5f;
            s.Edit(2, "Drums").OffsetX = 0.2f;
            var groups = new[] { "Guitar", "Drums", "Pad", "Guitar" };
            var boxes = PreviewModel.Build(nl, no, groups, sw, sh, s, true, 1);
            var g = GameRects(nl + no, sw, sh);
            var inputs = g.Select((r, i) => new HighwayInput(r, i < nl, i < nl ? i + 1 : 0, i < nl ? groups[i] : null)).ToList();
            var outs = LayoutEngine.Compute(inputs, s, true);
            string tag = $"({sw}x{sh}, {placement}, {nl}+{no})";
            Check(boxes.Count == nl + no, "preview: one box per highway " + tag);
            Check(boxes.Select((bx, i) => bx.Desired == outs[i].Desired && bx.Viewport == outs[i].Viewport && bx.Cropped == outs[i].Cropped && bx.Game == g[i]).All(x => x),
                "preview rects == LayoutEngine " + tag);
            Check(boxes.Count(bx => bx.Highlight) == 1 && boxes[0].Highlight && boxes[0].Label == "P1 Guitar", "preview: P1 highlighted and labelled " + tag);
            Check(boxes.Skip(nl).All(bx => !bx.IsLocal && bx.Label == "Online"), "preview: online boxes " + tag);
            var bnd = PreviewModel.Bounds(boxes);
            Check(bnd.X <= 0 && bnd.Y <= 0 && bnd.XMax >= 1 && bnd.YMax >= 1 && boxes.All(bx => bx.Desired.X >= bnd.X - 1e-6f && bx.Desired.XMax <= bnd.XMax + 1e-6f && bx.Desired.YMax <= bnd.YMax + 1e-6f),
                "preview bounds contain screen and every highway " + tag);
            Check(boxes.All(bx => bx.StrikeY > bx.Desired.Y && bx.StrikeY < bx.Desired.YMax), "strikeline inside highway " + tag);
        }
{
    var d = PreviewModel.Build(2, 1, null, 1920, 1080, new FocusSettings(), true);
    var g = GameRects(3, 1920, 1080);
    Check(d.Select((bx, i) => bx.Viewport == g[i] && !bx.Cropped).All(x => x), "preview in Game default = the game's rects");
    var big = new FocusSettings { Mode = LayoutMode.Custom };
    big.Edit(1, null).Scale = 2f;
    var c = PreviewModel.Build(1, 0, null, 1920, 1080, big, true);
    Check(c[0].Cropped && PreviewModel.Bounds(c).W > 1.5f, "preview: 200% single highway is shown cropped, bounds include the overflow");
    var nc = PreviewModel.Build(1, 0, null, 1920, 1080, big, false);
    Check(!nc[0].Cropped, "preview without crop support: highway limited to the screen");
    Check(PreviewModel.BandChoices.Length == 16 && PreviewModel.BandIndex(2, 3) == 7 && PreviewModel.BandChoices[7] == (2, 3), "band choices / index");
    Check(PreviewModel.BandIndex(9, -1) == PreviewModel.BandIndex(4, 0), "band index clamps");
    Check(PreviewModel.BandLabel(1, 0) == "1 local player" && PreviewModel.BandLabel(2, 3) == "2 local players + 3 online", "band labels");
}

// ---- preview placement never overlaps the menu
{
    bool Overlaps(float ax, float ay, float aw, float ah, float bx, float by, float bw, float bh) =>
        ax < bx + bw && bx < ax + aw && ay < by + bh && by < ay + ah;
    foreach (var (vw, vh) in new[] { (1920f, 1080f), (2560f, 1080f), (1280f, 720f) })
    foreach (var (mx, mw) in new[] { (0.30f, 0.40f), (0.05f, 0.55f), (0.40f, 0.55f), (0.10f, 0.80f) })
    {
        float x0 = vw * mx, w0 = vw * mw, y0 = vh * 0.1f, h0 = vh * 0.8f;
        if (PreviewPlacement.Place(vw, vh, x0, y0, w0, h0, out var x, out var y, out var w, out var h))
        {
            Check(!Overlaps(x, y, w, h, x0, y0, w0, h0), $"preview beside menu {vw}x{vh} menu {mx}/{mw}");
            Check(x >= 0 && y >= 0 && x + w <= vw + 0.01f && y + h <= vh + 0.01f, $"preview on screen {vw}x{vh} {mx}/{mw}");
            Check(Math.Abs(w / h - PreviewPlacement.BaseW / PreviewPlacement.BaseH) < 1e-3, "preview keeps its aspect");
        }
    }
    Check(!PreviewPlacement.Place(1280, 720, 0, 0, 1280, 720, out _, out _, out _, out _), "no room: fall back");
    PreviewPlacement.Place(1920, 1080, 200, 100, 700, 880, out var px, out _, out _, out _);
    Check(px > 900, "picks the wide free side (right)");
}

{
    PreviewPlacement.LeftOverlay(1920, 1080, 820, out var lx, out var ly, out var lw, out var lh);
    Check(lx >= 0 && lx + lw <= 820 && ly >= 0 && ly + lh <= 1080, "left preview stays left of the settings rows");
    Check(lw >= 440 && lw <= 440 * 1.15f + 0.01f, "left preview: full size, capped");
    PreviewPlacement.LeftOverlay(1920, 1080, 500, out _, out _, out var lw2, out _);
    Check(lw2 <= 500, "narrow space: preview shrinks to fit");
}


// ---- pause menu: where "Highway" goes, the panel's rows and values
{
    IReadOnlyList<IReadOnlyList<string>> M(params string[] opts) =>
        opts.Select(o => (IReadOnlyList<string>)(o == "" ? new string[0] : o.Split('+'))).ToList();
    Check(PauseMenuModel.InsertIndex(M("", "RestartSong", "ExitToMusicLibrary")) == 2, "pause: before Exit");
    Check(PauseMenuModel.InsertIndex(M("", "RestartSong", "PushHudPage", "ExitToMusicLibrary", "QuitTour")) == 3, "pause: after a page option, before Exit");
    Check(PauseMenuModel.InsertIndex(M("", "RestartSong", "SwitchToPractice", "PushMenu", "ExitToMusicLibrary")) == 2, "pause: page options after the first leaving option are ignored");
    Check(PauseMenuModel.InsertIndex(M("", "RestartSong", "", "")) == 2, "pause: no exit -> after Restart");
    Check(PauseMenuModel.InsertIndex(M("", "", "")) == 3, "pause: nothing known -> at the end");
    Check(PauseMenuModel.InsertIndex(M("ExitToMusicLibrary")) == 0, "pause: only Exit -> first");
    Check(PauseMenuModel.InsertIndex(M()) == 0 && PauseMenuModel.InsertIndex(null) == 0, "pause: no options");
    Check(PauseMenuModel.InsertIndex(M("", "SetActive+RestartSong", "LeaveParty")) == 2, "pause: several calls per option");

    Check(PauseMenuModel.Rows(false).SequenceEqual(new[] { PauseRow.Size, PauseRow.LeftRight, PauseRow.UpDown, PauseRow.Layout }), "pause rows offline");
    Check(PauseMenuModel.Rows(true).Count == 6 && PauseMenuModel.Rows(true).Contains(PauseRow.OnlineSize) && PauseMenuModel.Rows(true).Contains(PauseRow.OnlinePlacement), "pause rows online");
    Check(PauseMenuModel.Range(PauseRow.Size) == (50, 200, 5) && PauseMenuModel.Range(PauseRow.LeftRight) == (-50, 50, 5), "pause ranges size/position");
    Check(PauseMenuModel.Range(PauseRow.UpDown) == (0, (int)Math.Round(FocusSettings.MaxOffsetY * 100), 5), "pause up/down uses the settings' Y range");
    foreach (PauseRow r in Enum.GetValues(typeof(PauseRow)))
    {
        var (min, max, step) = PauseMenuModel.Range(r);
        Check(min < max && (max - min) % step == 0, $"pause range grid {r}");
        Check(PauseMenuModel.ValueTexts(r).Length == MenuValues.Count(min, max, step) && PauseMenuModel.ValueTexts(r).All(t => !string.IsNullOrEmpty(t)), $"pause texts {r}");
        Check(!string.IsNullOrEmpty(PauseMenuModel.Label(r)), $"pause label {r}");
        // every value round-trips through the settings (per-player rows on P2 Drums)
        for (int v = min; v <= max; v += step)
        {
            var st = new FocusSettings();
            PauseMenuModel.Write(r, v, st, 2, "Drums", new[] { (1, "Guitar"), (2, "Drums") }, 1.2f);
            int back = PauseMenuModel.Read(r, st, 2, "Drums");
            Check(back == v, $"pause round trip {r} {v} (got {back})");
        }
    }
    Check(PauseMenuModel.ValueText(PauseRow.Size, 120) == "120%" && PauseMenuModel.ValueText(PauseRow.LeftRight, -10) == "Left 10%" && PauseMenuModel.ValueText(PauseRow.LeftRight, 0) == "Centre", "pause value texts");
    Check(PauseMenuModel.ValueText(PauseRow.Layout, 2) == "Focus" && PauseMenuModel.ValueText(PauseRow.OnlinePlacement, 1) == "Move to sides", "pause choice texts");

    var s2 = new FocusSettings();
    PauseMenuModel.Write(PauseRow.Size, 150, s2, 1, null);
    Check(s2.Mode == LayoutMode.Custom && Near(s2.Get(1, null).Scale, 1.5f) && s2.Get(2, null).Scale == 1f, "pause size: own player only, switches to Custom");
    PauseMenuModel.Write(PauseRow.Size, 137, s2, 1, null);
    Check(Near(s2.Get(1, null).Scale, 1.35f), "pause size snaps to 5 %");
    PauseMenuModel.Write(PauseRow.UpDown, 999, s2, 1, null);
    Check(Near(s2.Get(1, null).OffsetY, FocusSettings.MaxOffsetY), "pause up/down clamped");
    PauseMenuModel.Write(PauseRow.Layout, (int)LayoutChoice.GameDefault, s2, 1, null);
    Check(s2.Mode == LayoutMode.Default && Near(s2.Get(1, null).Scale, 1.35f), "pause layout Game default keeps the player's values");
    PauseMenuModel.Write(PauseRow.Layout, (int)LayoutChoice.Focus, s2, 1, null, new[] { (1, (string)null), (2, (string)null) }, 1.2f);
    Check(MenuValues.CurrentLayout(s2) == LayoutChoice.Focus && Near(s2.Get(2, null).Scale, 1.2f) && Near(s2.Get(1, null).Scale, 1.35f) && s2.Get(1, null).OffsetY == 0, "pause layout Focus applies the preset to the band's local players");
    PauseMenuModel.Write(PauseRow.OnlineSize, 70, s2, 1, null);
    Check(Near(s2.RemoteScale, 0.7f) && s2.Mode == LayoutMode.Custom && MenuValues.CurrentLayout(s2) == LayoutChoice.Custom, "pause online size");

    var s3 = new FocusSettings { PerInstrument = true };
    PauseMenuModel.Write(PauseRow.LeftRight, 20, s3, 1, "Drums");
    PauseMenuModel.Write(PauseRow.Size, 80, s3, 2, "Guitar");
    s3.ResetPlayer(1, "Drums");
    var r1 = s3.Get(1, "Drums");
    Check(r1.IsNeutral && r1.KeepHudAttached && Near(s3.Get(2, "Guitar").Scale, 0.8f), "reset this player: only that player");
    var json = FocusSettings.FromJson(s3.ToJson());
    Check(Near(json.Get(2, "Guitar").Scale, 0.8f) && json.Get(1, "Drums").IsNeutral, "reset survives save/load");
}

Console.WriteLine($"{checks - failures}/{checks} checks passed");
return failures == 0 ? 0 : 1;

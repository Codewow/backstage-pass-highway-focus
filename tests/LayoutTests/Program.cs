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

Console.WriteLine($"{checks - failures}/{checks} checks passed");
return failures == 0 ? 0 : 1;

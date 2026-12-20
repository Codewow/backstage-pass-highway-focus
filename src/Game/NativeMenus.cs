using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.HighwayFocus.Model;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using RebirthClient.Common.Menu;
using RebirthClient.Common.Menu.Settings;
using UnityEngine;
using AdvancedSettingsPanelMenu = RebirthClient.Common.Menu.PlayerPanels.AdvancedSettingsPanelMenu;
using SettingsMenuT = RebirthClient.Menu.SettingsMenu.SettingsMenu;
using TooltipText = RebirthClient.Common.Menu.TooltipText;

namespace BackstagePass.HighwayFocus.Game;

/// <summary>
/// Highway Focus rows inside the game's own menus, cloned from the game's rows so they look and navigate
/// (keyboard, controller, mouse) like the game's.
///
/// Hooks (all take only __instance or a string):
///  - postfix SettingsMenu.Start / SettingsMenu.OnEnable: append a "Highway Focus" section to the general
///    (Gameplay) tab: Layout, Online players size, Online placement, Online HUD follows, Preview band.
///  - postfix AdvancedSettingsPanelMenu.OnInitialize: append "Highway size" and "Highway position" for the
///    panel's own player.
///  - prefix TooltipText.SetTooltipKey: our rows' description keys are answered with our own text.
///
/// The clones have no SettingField and no UnityEvent listeners; values are polled every frame from
/// <see cref="Update"/> and written only to <see cref="Plugin.Settings"/> (the mod's JSON). Any exception
/// disables this integration for the session (rows removed, game menus untouched); F5 keeps working.
/// </summary>
internal static class NativeMenus
{
    public static bool Failed { get; private set; }

    const string SectionName = "BackstagePass.HighwayFocus.Section";
    const string PanelRowPrefix = "BackstagePass.HighwayFocus.PanelRow";

    static readonly List<Row> Rows = new();
    static readonly Dictionary<string, string> Descriptions = new();

    /// <summary>Example band of the preview (not saved).</summary>
    public static int PreviewLocal = 1, PreviewOnline = 3;
    static bool _previewBandSet;
    /// <summary>Empty space reserved in the settings list, below our rows; the preview is drawn into it.</summary>
    static GameObject _previewArea;
    const string PreviewAreaName = "BackstagePass.HighwayFocus.PreviewArea";

    // ------------------------------------------------------------------ rows

    enum Where { Settings, Panel }

    abstract class Row
    {
        public GameObject Go;
        public Navigatable Nav;
        public RowSync Sync;
        public Where Where;
        public int Slot;            // panel rows: the player's local slot
        public string Group;        // panel rows: instrument group
        public IntPtr PlayerPtr;    // panel rows
        public AdvancedSettingsPanelMenu Panel;
        public float NextResolve;
        public abstract int Read();
        public abstract void Write(int v);
    }

    sealed class CarouselRow : Row
    {
        public CarouselField F;
        public override int Read() => F.Value;
        public override void Write(int v) => F.SetValueWithoutNotify(v);
    }

    sealed class ToggleRow : Row
    {
        public ToggleField F;
        public override int Read() => F.Value ? 1 : 0;
        public override void Write(int v) => F.SetValueWithoutNotify(v != 0);
    }

    sealed class SliderRow : Row
    {
        public SliderField F;
        public int Min, Max, Step;
        public override int Read() => MenuValues.SnapPercent(F.Value, Min, Max, Step);
        public override void Write(int v) => F.SetValueWithoutNotify((double)v);
    }

    // ------------------------------------------------------------------ install

    public static void Apply(Harmony h)
    {
        try
        {
            var sm = typeof(SettingsMenuT);
            Patch(h, AccessTools.Method(sm, "Start"), postfix: nameof(SettingsMenuPostfix));
            Patch(h, AccessTools.Method(sm, "OnEnable"), postfix: nameof(SettingsMenuPostfix));
            Patch(h, AccessTools.Method(typeof(AdvancedSettingsPanelMenu), "OnInitialize"), postfix: nameof(AdvancedPanelPostfix));
            Patch(h, AccessTools.Method(typeof(TooltipText), nameof(TooltipText.SetTooltipKey), new[] { typeof(string) }), prefix: nameof(SetTooltipKeyPrefix));
            Plugin.L.LogInfo("Native menu hooks installed (Settings > Gameplay, player Advanced settings)");
        }
        catch (Exception e) { Fail("installing the menu hooks", e); }
    }

    static void Patch(Harmony h, System.Reflection.MethodBase m, string prefix = null, string postfix = null)
    {
        if (m == null) throw new MissingMethodException("menu hook target not found");
        h.Patch(m, prefix: prefix == null ? null : new HarmonyMethod(typeof(NativeMenus), prefix),
                   postfix: postfix == null ? null : new HarmonyMethod(typeof(NativeMenus), postfix));
    }

    static void Fail(string what, Exception e)
    {
        if (!Failed) Plugin.L.LogError($"Highway Focus menu rows disabled ({what} failed); use {Plugin.Hotkey?.Value ?? "F5"} during a song instead. {e}");
        Failed = true;
        foreach (var r in Rows) { try { if (NativeUi.Alive(r.Go)) UnityEngine.Object.Destroy(r.Go); } catch { } }
        foreach (var go in Extra) { try { if (NativeUi.Alive(go)) UnityEngine.Object.Destroy(go); } catch { } }
        Rows.Clear();
        Extra.Clear();
    }

    /// <summary>Non-row objects we added (section header).</summary>
    static readonly List<GameObject> Extra = new();

    // ------------------------------------------------------------------ hooks

    static void SettingsMenuPostfix(Il2CppObjectBase __instance)
    {
        if (Failed || __instance == null) return;
        try { InjectSettings(__instance.Cast<SettingsMenuT>()); }
        catch (Exception e) { Fail("adding rows to the settings menu", e); }
    }

    static void AdvancedPanelPostfix(Il2CppObjectBase __instance)
    {
        if (Failed || __instance == null) return;
        try { InjectPanel(__instance.Cast<AdvancedSettingsPanelMenu>()); }
        catch (Exception e) { Fail("adding rows to the Advanced settings panel", e); }
    }

    static bool SetTooltipKeyPrefix(Il2CppObjectBase __instance, string __0)
    {
        var localizationKey = __0;
        if (Failed || __instance == null || localizationKey == null || !localizationKey.StartsWith(NativeUi.KeyPrefix, StringComparison.Ordinal)) return true;
        try
        {
            Descriptions.TryGetValue(localizationKey, out var text);
            __instance.Cast<TooltipText>().SetTooltip(localizationKey, text ?? "Highway Focus (mod)");
            return false;
        }
        catch (Exception e) { Fail("showing a description", e); return true; }
    }

    // ------------------------------------------------------------------ settings tab

    static void InjectSettings(SettingsMenuT menu)
    {
        var tab = menu._generalSettingsTab;
        if (tab == null) throw new InvalidOperationException("SettingsMenu._generalSettingsTab is null");
        Rows.RemoveAll(r => r.Where == Where.Settings && !NativeUi.Alive(r.Go));

        // The tab's last row: our section goes right after it, in the same list.
        var fields = FieldsIn(tab);
        if (fields.Count == 0) throw new InvalidOperationException("no setting rows in the general tab");
        var last = fields.LastOrDefault(f => ShownUnder(f.transform, tab.transform)) ?? fields[fields.Count - 1];
        var lastRow = NativeUi.SingleRow(last.transform, tab.transform);
        var container = lastRow.parent;
        if (container == null) throw new InvalidOperationException("general tab row has no parent");
        if (container.Find("BackstagePass.HighwayFocus.Layout") != null) return;   // already there
        int at = lastRow.GetSiblingIndex() + 1;

        // Templates: rows bound to a game setting are generic; prefer those, then anything in this tab, then other tabs.
        var searchRoots = new[] { tab, menu._graphicsSettingsTab, menu._audioSettingsTab }.Where(g => g != null).ToList();
        var carouselRoot = FindTemplateRow<CarouselField>(searchRoots, out var carousel)
            ?? throw new InvalidOperationException("no carousel row to copy");
        var toggleRoot = FindTemplateRow<ToggleField>(searchRoots, out _);

        // Optional section header: a text-only child of the list (no navigatable), e.g. a group title.
        if (TryAddHeader(container, at)) at++;

        var s = Plugin.Settings;
        AddCarousel(container, at++, carouselRoot.gameObject, "Layout", "Highway layout",
            "Highway Focus (mod): Game default leaves the highways as the game lays them out. Custom uses your sizes and positions. Focus makes your highway bigger and moves online players' highways small to the sides.",
            MenuValues.LayoutNames, () => (int)MenuValues.CurrentLayout(Plugin.Settings), ApplyLayoutChoice);
        AddCarousel(container, at++, carouselRoot.gameObject, "RemoteSize", "Online players' highway size",
            "Highway Focus (mod): size of online band members' highways on your screen (40-100 %). Only your view changes.",
            MenuValues.Labels(MenuValues.RemoteMin, MenuValues.RemoteMax, MenuValues.RemoteStep, MenuValues.PercentLabel),
            () => MenuValues.IndexOf(Plugin.Settings.RemoteScale, MenuValues.RemoteMin, MenuValues.RemoteMax, MenuValues.RemoteStep),
            i => Change(x => x.RemoteScale = MenuValues.FractionAt(i, MenuValues.RemoteMin, MenuValues.RemoteMax, MenuValues.RemoteStep)));
        AddCarousel(container, at++, carouselRoot.gameObject, "RemotePlacement", "Online players' highway placement",
            "Highway Focus (mod): where online band members' highways go: shrink in their own place, move to the screen sides, or a strip along the bottom.",
            MenuValues.PlacementNames, () => Math.Max(0, Math.Min(2, (int)Plugin.Settings.RemotePlacement)),
            i => Change(x => x.RemotePlacement = (RemotePlacement)Math.Max(0, Math.Min(2, i))));
        const string hudLabel = "Online HUD follows highway", hudDesc =
            "Highway Focus (mod): move and scale online players' score and streak display with their highway.";
        if (toggleRoot != null)
            AddToggle(container, at++, toggleRoot.gameObject, "RemoteHud", hudLabel, hudDesc, () => Plugin.Settings.RemoteHudFollows ? 1 : 0,
                v => Change(x => x.RemoteHudFollows = v != 0));
        else
            AddCarousel(container, at++, carouselRoot.gameObject, "RemoteHud", hudLabel, hudDesc, MenuValues.OnOffNames,
                () => Plugin.Settings.RemoteHudFollows ? 1 : 0, v => Change(x => x.RemoteHudFollows = v != 0));
        AddCarousel(container, at++, carouselRoot.gameObject, "PreviewBand", "Highway preview: example band",
            "Highway Focus (mod): band used by the preview. Changes nothing.",
            PreviewModel.BandChoices.Select(b => PreviewModel.BandLabel(b.local, b.online)).ToArray(),
            () => { EnsurePreviewBand(); return PreviewModel.BandIndex(PreviewLocal, PreviewOnline); },
            i => { var b = PreviewModel.BandChoices[Math.Max(0, Math.Min(PreviewModel.BandChoices.Length - 1, i))]; PreviewLocal = b.local; PreviewOnline = b.online; _previewBandSet = true; });

        AddPreviewArea(container, at, lastRow);

        NativeUi.RefreshNav(container.gameObject);
        Plugin.L.LogInfo($"Settings: added Highway Focus rows (template '{carousel.name}', list '{container.name}', layout now {s.Mode})");
    }

    /// <summary>A plain, non-navigable spacer in the list (about five rows tall) for the preview to be drawn into.</summary>
    static void AddPreviewArea(Transform container, int at, Transform rowForHeight)
    {
        try
        {
            if (!Plugin.ShowMenuPreview.Value) return;
            var go = new GameObject(PreviewAreaName);
            go.layer = container.gameObject.layer;
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(container, false);
            float rowH = 60f;
            try { var r = rowForHeight.TryCast<RectTransform>(); if (r != null && r.rect.height > 10) rowH = r.rect.height; } catch { }
            var le = go.AddComponent<UnityEngine.UI.LayoutElement>();
            le.minHeight = le.preferredHeight = rowH * 5.2f;
            le.flexibleWidth = 1;
            go.transform.SetSiblingIndex(at);
            Extra.Add(go);
            _previewArea = go;
        }
        catch (Exception e) { Plugin.L.LogWarning("Preview area not added (preview will float): " + e.Message); _previewArea = null; }
    }

    /// <summary>Screen rect (pixels, top-left origin) of a RectTransform.</summary>
    static Rect ScreenRect(RectTransform rt, Camera cam)
    {
        var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
        rt.GetWorldCorners(corners);
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int i = 0; i < 4; i++)
        {
            Vector2 p = RectTransformUtility.WorldToScreenPoint(cam, corners[i]);
            x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x); y0 = Mathf.Min(y0, p.y); y1 = Mathf.Max(y1, p.y);
        }
        float sh = Screen.height;
        return Rect.MinMaxRect(x0, sh - y1, x1, sh - y0);
    }

    static Camera CanvasCamera(GameObject go)
    {
        var canvas = go.GetComponentInParent<Canvas>();
        var root = canvas != null ? canvas.rootCanvas : null;
        return root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
    }

    /// <summary>The preview area's full rect and the part of it visible inside the scrolling list, or false if not on screen.</summary>
    static bool PreviewAreaRects(out Rect full, out Rect visible)
    {
        full = visible = default;
        var go = _previewArea;
        if (!NativeUi.Alive(go) || !go.activeInHierarchy || !Visible(go)) return false;
        var cam = CanvasCamera(go);
        full = ScreenRect(go.transform.Cast<RectTransform>(), cam);
        visible = full;
        var sr = go.GetComponentInParent<UnityEngine.UI.ScrollRect>();
        var vp = sr != null ? (sr.viewport != null ? sr.viewport : sr.transform.TryCast<RectTransform>()) : null;
        if (vp != null)
        {
            var v = ScreenRect(vp, cam);
            visible = Rect.MinMaxRect(Mathf.Max(full.xMin, v.xMin), Mathf.Max(full.yMin, v.yMin), Mathf.Min(full.xMax, v.xMax), Mathf.Min(full.yMax, v.yMax));
        }
        return visible.width > 20 && visible.height > 20;
    }

    /// <summary>True if the object and its parents up to <paramref name="root"/> are active themselves (the tab may be hidden).</summary>
    static bool ShownUnder(Transform t, Transform root)
    {
        for (; t != null && t.Pointer != root.Pointer; t = t.parent) if (!t.gameObject.activeSelf) return false;
        return true;
    }

    static List<Navigatable> FieldsIn(GameObject root) =>
        root.GetComponentsInChildren<Navigatable>(true)
            .Where(n => n != null && !n.gameObject.name.StartsWith("BackstagePass", StringComparison.Ordinal))
            .Where(n => n.TryCast<CarouselField>() != null || n.TryCast<ToggleField>() != null || n.TryCast<SliderField>() != null)
            .ToList();

    /// <summary>
    /// A row to copy: the first field of type T bound to a game setting (else the first of type T), searched tab by
    /// tab. Returns the row object (the largest ancestor that holds only this one field).
    /// </summary>
    static Transform FindTemplateRow<T>(List<GameObject> roots, out T field) where T : Navigatable
    {
        foreach (var root in roots)
        {
            var all = FieldsIn(root).Select(n => n.TryCast<T>()).Where(x => x != null)
                .OrderBy(x => ShownUnder(x.transform, root.transform) ? 0 : 1).ToList();
            field = all.FirstOrDefault(x => x.GetComponent<SettingField>() != null) ?? all.FirstOrDefault();
            if (field != null) return NativeUi.SingleRow(field.transform, root.transform);
        }
        field = null;
        return null;
    }

    static bool TryAddHeader(Transform container, int at)
    {
        try
        {
            GameObject header = null;
            for (int i = 0; i < container.childCount; i++)
            {
                var c = container.GetChild(i).gameObject;
                if (!c.activeSelf || c.GetComponentInChildren<Navigatable>(true) != null) continue;
                var texts = c.GetComponentsInChildren<TMPro.TMP_Text>(true);
                if (texts.Length != 1) continue;
                header = c;
                break;
            }
            if (header == null) return false;
            var go = UnityEngine.Object.Instantiate(header, container);
            go.name = SectionName;
            foreach (var lt in go.GetComponentsInChildren<RebirthClient.Common.Localization.LocalizeText>(true)) { lt.SetTextDirectly("Highway Focus"); lt.enabled = false; }
            go.GetComponentInChildren<TMPro.TMP_Text>(true).text = "Highway Focus";
            go.transform.SetSiblingIndex(at);
            Extra.Add(go);
            return true;
        }
        catch (Exception e) { Plugin.L.LogWarning("Settings: no section header (" + e.Message + ")"); return false; }
    }

    static void AddCarousel(Transform container, int sibling, GameObject template, string id, string label, string desc,
        IReadOnlyList<string> values, Func<int> derive, Action<int> apply)
    {
        var go = NativeUi.CloneRow(template, "BackstagePass.HighwayFocus." + id);
        try
        {
            var f = go.GetComponentInChildren<CarouselField>(true) ?? throw new InvalidOperationException("clone has no carousel");
            NativeUi.SetLabel(go, label, f._valueText);
            SetDescription(go, id, desc);
            f._disableLocalization = true;      // value keys are shown as they are
            f._localizationPrefix = null;
            NativeUi.Place(go, container, sibling);
            f.SetValueKeysWithoutNotify(NativeUi.List(values));
            int v = derive();
            f.SetValueWithoutNotify(v);
            try { f.SetLocked(false); } catch { }
            Rows.Add(new CarouselRow { Go = go, Nav = f, F = f, Where = Where.Settings, Sync = new RowSync(derive, apply) });
        }
        catch { UnityEngine.Object.Destroy(go); throw; }
    }

    static void AddToggle(Transform container, int sibling, GameObject template, string id, string label, string desc, Func<int> derive, Action<int> apply)
    {
        var go = NativeUi.CloneRow(template, "BackstagePass.HighwayFocus." + id);
        try
        {
            var f = go.GetComponentInChildren<ToggleField>(true) ?? throw new InvalidOperationException("clone has no toggle");
            NativeUi.SetLabel(go, label, null);
            SetDescription(go, id, desc);
            NativeUi.Place(go, container, sibling);
            f.SetValueWithoutNotify(derive() != 0);
            try { f.SetLocked(false); } catch { }
            Rows.Add(new ToggleRow { Go = go, Nav = f, F = f, Where = Where.Settings, Sync = new RowSync(derive, apply) });
        }
        catch { UnityEngine.Object.Destroy(go); throw; }
    }

    static void SetDescription(GameObject go, string id, string desc)
    {
        var key = NativeUi.KeyPrefix + id;
        Descriptions[key] = desc;
        NativeUi.SetTooltipKey(go, key);
    }

    static void ApplyLayoutChoice(int i)
    {
        var choice = (LayoutChoice)Math.Max(0, Math.Min(2, i));
        var players = MenuPlayers.Read();
        var locals = players.LocalSlots().ToList();
        if (locals.Count == 0) locals.Add((1, null));
        EnsurePreviewBand();
        var rects = GameLayout.Rects(PreviewLocal + PreviewOnline, Screen.width, Screen.height);
        float lw = rects.Take(PreviewLocal).Sum(r => r.W), rw = rects.Skip(PreviewLocal).Sum(r => r.W);
        float scale = FocusSettings.FocusLocalScale(lw, rw, MenuValues.FocusRemoteScale);
        MenuValues.ApplyLayout(Plugin.Settings, choice, locals, scale);
        Changed();
    }

    /// <summary>Edit a shared (online players) value; like the F5 panel, any change switches to Custom.</summary>
    static void Change(Action<FocusSettings> edit)
    {
        var s = Plugin.Settings;
        edit(s);
        s.Mode = LayoutMode.Custom;
        Changed();
    }

    static void Changed() => UI.Overlay.Instance?.NotifyChanged();

    static void EnsurePreviewBand()
    {
        if (_previewBandSet) return;
        _previewBandSet = true;
        try
        {
            int n = MenuPlayers.Read().LocalSlots().Count();
            PreviewLocal = Math.Max(1, Math.Min(PreviewModel.MaxLocal, n));
        }
        catch { PreviewLocal = 1; }
        PreviewOnline = 3;
    }

    // ------------------------------------------------------------------ per-player panel

    static void InjectPanel(AdvancedSettingsPanelMenu panel)
    {
        var slider = panel._inputCalibrationSlider;
        if (slider == null) throw new InvalidOperationException("Advanced panel has no calibration slider");
        if (panel.GetComponentsInChildren<Transform>(true).Any(t => t.name.StartsWith(PanelRowPrefix, StringComparison.Ordinal))) return;

        var player = panel.Player;
        var (slot, group, why) = ResolvePanelSlot(player);
        if (slot == 0) { Plugin.L.LogInfo($"Advanced panel: no Highway Focus rows ({why})"); return; }

        var root = NativeUi.SingleRow(slider.transform, panel.transform);
        var container = root.parent ?? throw new InvalidOperationException("calibration row has no parent");
        int sibling = root.GetSiblingIndex() + 1;
        IntPtr ptr = player == null ? IntPtr.Zero : player.Pointer;

        AddSlider(panel, container, root.gameObject, sibling, "Size", "Highway size (%)",
            "Highway Focus (mod): size of this player's highway on this screen, 50-200 %. Only your view changes.",
            MenuValues.LocalMin, MenuValues.LocalMax, MenuValues.LocalStep, slot, group, ptr,
            r => MenuValues.PercentOf(Plugin.Settings.Get(r.Slot, r.Group).Scale, MenuValues.LocalMin, MenuValues.LocalMax, MenuValues.LocalStep),
            (r, p) => EditLocal(r, v => v.Scale = p / 100f));
        AddSlider(panel, container, root.gameObject, sibling + 1, "Position", "Highway position (left/right %)",
            "Highway Focus (mod): move this player's highway left (-) or right (+), in percent of the screen width.",
            MenuValues.PosMin, MenuValues.PosMax, MenuValues.PosStep, slot, group, ptr,
            r => MenuValues.SnapPercent(Plugin.Settings.Get(r.Slot, r.Group).OffsetX * 100.0, MenuValues.PosMin, MenuValues.PosMax, MenuValues.PosStep),
            (r, p) => EditLocal(r, v => v.OffsetX = p / 100f));
        NativeUi.RefreshNav(container.gameObject);
        Plugin.L.LogInfo($"Advanced panel: added Highway Focus rows for P{slot}{(group == null ? "" : " " + group)} ({why})");
    }

    static void EditLocal(Row r, Action<PlayerView> edit)
    {
        var s = Plugin.Settings;
        edit(s.Edit(r.Slot, r.Group));
        s.Mode = LayoutMode.Custom;
        Changed();
    }

    static void AddSlider(AdvancedSettingsPanelMenu panel, Transform container, GameObject template, int sibling, string id, string label, string desc,
        int min, int max, int step, int slot, string group, IntPtr playerPtr, Func<Row, int> derive, Action<Row, int> apply)
    {
        var go = NativeUi.CloneRow(template, PanelRowPrefix + "." + id);
        try
        {
            var f = go.GetComponentInChildren<SliderField>(true) ?? throw new InvalidOperationException("clone has no slider");
            NativeUi.SetLabel(go, label, f._valueText);
            SetDescription(go, "Panel." + id, desc);
            f._usePercentFormat = false;
            f._zeroLocalizationKey = null;
            f._allowZeroBelowMin = false;
            NativeUi.Place(go, container, sibling);
            f.MinValue = min;
            f.MaxValue = max;
            f.StepSize = step;
            f.DecimalPlaces = 0;
            var row = new SliderRow { Go = go, Nav = f, F = f, Min = min, Max = max, Step = step, Where = Where.Panel, Slot = slot, Group = group, PlayerPtr = playerPtr, Panel = panel };
            row.Sync = new RowSync(() => derive(row), v => apply(row, v));
            f.SetValueWithoutNotify((double)derive(row));
            try { f.SetLocked(false); } catch { }
            Rows.Add(row);
        }
        catch { UnityEngine.Object.Destroy(go); throw; }
    }

    /// <summary>
    /// The mod's local slot for a menu player. During a song: exactly the slot the layout uses for that player's
    /// highway. Otherwise: rank among the local, non-vocal players in the game's player slots (see docs).
    /// </summary>
    static (int slot, string group, string why) ResolvePanelSlot(RebirthClient.Common.Players.Player player)
    {
        if (player == null) return (0, null, "panel has no player");
        if (LayoutApplier.InGameplay && LayoutApplier.KnownSlots.TryGetValue(player.Pointer, out var k))
            return (k.slot, k.group, "matched to the band in this song");
        var mp = MenuPlayers.Read();
        int idx = mp.IndexOf(player);
        if (idx < 0) return (0, null, "player not found in the player slots");
        int slot = SlotMapping.LocalSlotFor(idx, mp.Slots);
        if (slot == 0) return (0, null, mp.Slots[idx].Local ? "vocals have no highway" : "not a local player");
        return (slot, mp.Groups[idx], $"player slot {idx + 1}, estimated from local players outside a song");
    }

    // ------------------------------------------------------------------ per frame

    /// <summary>Polls our rows (called every frame from the overlay's Update).</summary>
    public static void Update()
    {
        if (Failed || Rows.Count == 0) return;
        try
        {
            Rows.RemoveAll(r => !NativeUi.Alive(r.Go) || !NativeUi.Alive(r.Nav));
            Extra.RemoveAll(g => !NativeUi.Alive(g));
            float now = Time.unscaledTime;
            foreach (var r in Rows)
            {
                if (!r.Go.activeInHierarchy) continue;
                if (r.Where == Where.Panel && now >= r.NextResolve)
                {
                    r.NextResolve = now + 1f;
                    if (LayoutApplier.InGameplay && LayoutApplier.KnownSlots.TryGetValue(r.PlayerPtr, out var k) && (k.slot != r.Slot || k.group != r.Group))
                    { r.Slot = k.slot; r.Group = k.group; r.Sync = Resync(r); }
                }
                var w = r.Sync.Step(r.Read());
                if (w.HasValue) r.Write(w.Value);
            }
        }
        catch (Exception e) { Fail("updating the menu rows", e); }
    }

    static RowSync Resync(Row r)
    {
        // Slot changed (band order known now): rebind to the new slot, showing its value.
        var old = r.Sync;
        var sr = r as SliderRow;
        if (sr == null) return old;
        bool size = r.Go.name.EndsWith(".Size", StringComparison.Ordinal);
        Func<int> derive = size
            ? () => MenuValues.PercentOf(Plugin.Settings.Get(r.Slot, r.Group).Scale, MenuValues.LocalMin, MenuValues.LocalMax, MenuValues.LocalStep)
            : () => MenuValues.SnapPercent(Plugin.Settings.Get(r.Slot, r.Group).OffsetX * 100.0, MenuValues.PosMin, MenuValues.PosMax, MenuValues.PosStep);
        Action<int> apply = size ? p => EditLocal(r, v => v.Scale = p / 100f) : p => EditLocal(r, v => v.OffsetX = p / 100f);
        return new RowSync(derive, apply);
    }

    /// <summary>What the preview should show this frame, if anything.</summary>
    public readonly struct PreviewRequest
    {
        public readonly bool Show, Panel;
        public readonly int HighlightSlot;
        /// <summary>Screen area (pixels, top-left origin) the menu around the selected row occupies; zero size if unknown.</summary>
        public readonly Rect Menu;
        /// <summary>Settings tab: the reserved area in the list (full rect and its visible part), pixels, top-left origin.</summary>
        public readonly Rect Area, AreaVisible;
        public PreviewRequest(bool show, bool panel, int slot, Rect menu, Rect area = default, Rect areaVisible = default)
        { Show = show; Panel = panel; HighlightSlot = slot; Menu = menu; Area = area; AreaVisible = areaVisible; }
    }

    public static PreviewRequest Preview()
    {
        if (Failed || Rows.Count == 0) return default;
        try
        {
            foreach (var r in Rows)
            {
                if (!NativeUi.Alive(r.Go) || !NativeUi.Alive(r.Nav) || !r.Go.activeInHierarchy || !r.Nav.Selected) continue;
                var g = r.Nav.NavGroup;
                if (g != null && !g.Focused) continue;
                if (!Visible(r.Go)) continue;
                if (r.Where == Where.Panel && LayoutApplier.InGameplay) return default;   // the real highway shows it
                if (r.Where == Where.Settings && PreviewAreaRects(out var full, out var vis))
                    return new PreviewRequest(true, false, 0, default, full, vis);
                return new PreviewRequest(true, r.Where == Where.Panel, r.Where == Where.Panel ? r.Slot : 0, MenuRect(r.Go));
            }
            // Settings tab: the in-list preview stays visible whenever its area is scrolled into view.
            if (PreviewAreaRects(out var f2, out var v2)) return new PreviewRequest(true, false, 0, default, f2, v2);
        }
        catch (Exception e) { Fail("checking the selected row", e); }
        return default;
    }

    /// <summary>
    /// The on-screen area of the menu that holds <paramref name="row"/>: the largest ancestor RectTransform that is still
    /// narrower than 75% of the screen (full-screen backgrounds and canvases are skipped). Pixels, top-left origin.
    /// </summary>
    static Rect MenuRect(GameObject row)
    {
        try
        {
            var canvas = row.GetComponentInParent<Canvas>();
            Camera cam = null;
            if (canvas != null && canvas.rootCanvas != null && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay) cam = canvas.rootCanvas.worldCamera;
            float sw = Screen.width, sh = Screen.height;
            Rect best = default;
            var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
            for (var t = row.transform; t != null; t = t.parent)
            {
                var rt = t.TryCast<RectTransform>();
                if (rt == null) continue;
                rt.GetWorldCorners(corners);
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                for (int i = 0; i < 4; i++)
                {
                    Vector2 p = RectTransformUtility.WorldToScreenPoint(cam, corners[i]);
                    x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x); y0 = Mathf.Min(y0, p.y); y1 = Mathf.Max(y1, p.y);
                }
                var r = Rect.MinMaxRect(Mathf.Max(0, x0), Mathf.Max(0, sh - y1), Mathf.Min(sw, x1), Mathf.Min(sh, sh - y0));
                if (r.width <= 0 || r.height <= 0) continue;
                if (r.width >= sw * 0.75f) break;   // reached a full-screen container
                if (r.width * r.height > best.width * best.height) best = r;
            }
            return best;
        }
        catch { return default; }
    }

    static bool Visible(GameObject go)
    {
        foreach (var cg in go.GetComponentsInParent<CanvasGroup>(true))
            if (cg != null && cg.isActiveAndEnabled && cg.alpha < 0.05f) return false;
        return true;
    }

    /// <summary>Instrument groups of the local highway players, in slot order (for the preview labels).</summary>
    public static List<string> LocalGroups()
    {
        try { return MenuPlayers.Read().LocalSlots().Select(x => x.group).ToList(); }
        catch { return new List<string>(); }
    }

    public static int PanelLocalCount()
    {
        try { return MenuPlayers.Read().LocalSlots().Count(); } catch { return 0; }
    }
}

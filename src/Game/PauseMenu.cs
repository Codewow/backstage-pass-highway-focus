using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.HighwayFocus.Model;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using RebirthClient.Common.Menu;
using UnityEngine;
using UnityEngine.Events;
using AdvancedSettingsPanelMenu = RebirthClient.Common.Menu.PlayerPanels.AdvancedSettingsPanelMenu;
using CustomPanelMenuEntry = RebirthClient.Common.Menu.PlayerPanels.CustomPanelMenuEntry;
using GameplayManager = RebirthClient.Gameplay.GameplayManager;
using PanelMenu = RebirthClient.Common.Menu.PlayerPanels.PanelMenu;
using PanelMenuManager = RebirthClient.Common.Menu.PlayerPanels.PanelMenuManager;
using PanelOptionConfigurator = RebirthClient.Common.Menu.PlayerPanels.PanelOptionConfigurator;
using PausePanelMenu = RebirthClient.Gameplay.Menu.PausePanelMenu;
using Player = RebirthClient.Common.Players.Player;

namespace BackstagePass.HighwayFocus.Game;

/// <summary>
/// "Highway" option in each local highway player's in-song pause panel, opening a small per-player panel with the
/// game's own panel machinery:
///  - hook: postfix PausePanelMenu.OnInitialize (runs inside PanelMenu.Initialize, before the saved selection is
///    restored, so selection indices stay consistent when the pause panel is rebuilt after Back);
///  - the option is a copy of one of the pause panel's own options (else the manager's option prefab), events
///    emptied, set up with PanelOptionConfigurator.Initialize(text, showArrow, onSubmit);
///  - submitting it calls PanelMenuManager.PushMenu(name, allowPoppingWithBack: true, hideNavBar: false, no entries),
///    the game's custom-panel path (as used for its own option lists); into the panel it creates we put slider rows
///    copied from a player panel's slider (Advanced settings' calibration slider) and a "Reset this player" option.
///    Back pops it like any game panel and the pause panel is rebuilt by the game.
/// Rows write only <see cref="Plugin.Settings"/> (saved shortly after). Any error: logged once, everything we added
/// is removed, our panel is closed, and only this integration is off for the session.
/// </summary>
internal static class PauseMenu
{
    public static bool Failed { get; private set; }

    const string EntryName = "BackstagePass.HighwayFocus.PauseEntry";
    const string RowPrefix = "BackstagePass.HighwayFocus.PauseRow.";
    const string ResetName = "BackstagePass.HighwayFocus.PauseReset";

    sealed class Row
    {
        public GameObject Go;
        public SliderField F;
        public PauseRow Kind;
        public HighwayPanel P;
        public RowSync Sync;
        public int Min, Max, Step;
        public int Read() => MenuValues.SnapPercent(F.Value, Min, Max, Step);
        public void Write(int v) => F.SetValueWithoutNotify((double)v);
    }

    static readonly List<Row> Rows = new();
    /// <summary>Everything we created (pause entries, panel rows, reset option).</summary>
    static readonly List<GameObject> Added = new();

    /// <summary>An open Highway panel (one per player at most; players can have theirs open at the same time).</summary>
    sealed class HighwayPanel
    {
        public PanelMenuManager Manager;
        public IntPtr PanelPtr;
        public int Slot;
        public string Group;
        public GameplayManager Gm;
        public bool IsCurrent()
        {
            if (!NativeUi.Alive(Manager) || PanelPtr == IntPtr.Zero) return false;
            var cur = Manager._currentMenu;
            return cur != null && cur.Pointer == PanelPtr;
        }
    }
    static readonly List<HighwayPanel> Panels = new();

    static GameObject _sliderTemplate;
    static readonly HashSet<string> Logged = new();

    // ------------------------------------------------------------------ install

    public static void Apply(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(PausePanelMenu), "OnInitialize") ?? throw new MissingMethodException("PausePanelMenu.OnInitialize not found");
            h.Patch(m, postfix: new HarmonyMethod(typeof(PauseMenu), nameof(PausePostfix)));
            try { NativeUi.InstallTooltipHook(h); } catch (Exception e) { Plugin.L.LogWarning("Pause panel: no descriptions (" + e.Message + ")"); }
            Plugin.L.LogInfo("Pause menu hook installed (Highway option per player)");
        }
        catch (Exception e) { Fail("installing the pause menu hook", e); }
    }

    static void Fail(string what, Exception e)
    {
        if (!Failed) Plugin.L.LogError($"Highway Focus pause-menu option disabled ({what} failed); the pause menu is unchanged. Use {Plugin.Hotkey?.Value ?? "F5"} instead. {e}");
        Failed = true;
        try
        {
            foreach (var p in Panels) { try { if (p.IsCurrent()) p.Manager.PopMenu(); } catch { } }
        }
        catch { }
        foreach (var go in Added) { try { if (NativeUi.Alive(go)) UnityEngine.Object.Destroy(go); } catch { } }
        Added.Clear();
        Rows.Clear();
        Panels.Clear();
    }

    static void LogOnce(string msg) { if (Logged.Add(msg)) Plugin.L.LogInfo(msg); }

    // ------------------------------------------------------------------ pause panel entry

    static void PausePostfix(Il2CppObjectBase __instance)
    {
        if (Failed || __instance == null || !Plugin.PauseEntryEnabled.Value) return;
        GameObject made = null;
        try { made = AddEntry(__instance.Cast<PausePanelMenu>()); }
        catch (Exception e)
        {
            try { if (NativeUi.Alive(made)) UnityEngine.Object.DestroyImmediate(made); } catch { }
            Fail("adding the Highway option to the pause menu", e);
        }
    }

    /// <summary>The player's local highway slot in this song, or 0 (no highway: vocals, online, not in the band).</summary>
    static (int slot, string group) SlotOf(Player p)
    {
        if (p == null || LayoutApplier.Roster.Count == 0) return (0, null);
        return LayoutApplier.KnownSlots.TryGetValue(p.Pointer, out var k) ? k : (0, null);
    }

    static GameObject AddEntry(PausePanelMenu pause)
    {
        if (pause.GetComponentsInChildren<Transform>(true).Any(t => t.name == EntryName)) return null;
        var player = pause.Player;
        var (slot, _) = SlotOf(player);
        if (slot == 0) { LogOnce("Pause menu: no Highway option for a player without a local highway in this song"); return null; }
        var manager = pause.Manager;
        if (manager == null) throw new InvalidOperationException("pause panel has no manager");
        if (SliderTemplate() == null) { LogOnce("Pause menu: no player-panel slider found to copy; Highway option not added"); return null; }

        // The pause options: one row per button, all in the same list.
        var rows = new List<Transform>();
        foreach (var b in pause.GetComponentsInChildren<ButtonNavigatable>(true))
        {
            if (b == null || b.gameObject.name.StartsWith("BackstagePass", StringComparison.Ordinal)) continue;
            var r = NativeUi.SingleRow(b.transform, pause.transform);
            if (!rows.Any(x => x.Pointer == r.Pointer)) rows.Add(r);
        }
        if (rows.Count == 0) throw new InvalidOperationException("pause panel has no options");
        var container = rows.Where(r => r.parent != null).GroupBy(r => r.parent.Pointer).OrderByDescending(g => g.Count()).First().First().parent;
        var options = rows.Where(r => r.parent != null && r.parent.Pointer == container.Pointer && r.gameObject.activeSelf)
            .OrderBy(r => r.GetSiblingIndex()).ToList();
        if (options.Count == 0) throw new InvalidOperationException("pause options are all hidden");
        var methods = options.Select(o => (IReadOnlyList<string>)SubmitMethods(o)).ToList();
        int at = PauseMenuModel.InsertIndex(methods);
        int sibling = at < options.Count ? options[at].GetSiblingIndex() : options[options.Count - 1].GetSiblingIndex() + 1;

        // Copy a pause option that has the game's option configurator (same look), else the manager's option prefab.
        GameObject template = options.Select(o => o.GetComponentInChildren<PanelOptionConfigurator>(true)).FirstOrDefault(c => c != null)?.gameObject;
        if (template == null) { var op = manager._optionPrefab; if (op != null) template = op.gameObject; }
        template ??= options[0].gameObject;

        var go = NativeUi.CloneRow(template, EntryName);
        Added.Add(go);
        string headerKey = pause.MenuLocalizationKey;
        var gm = pause._gameplayManager;
        var onSubmit = Action(() => Open(manager, headerKey, player, gm));
        var cfg = go.GetComponentInChildren<PanelOptionConfigurator>(true);
        if (cfg != null) cfg.Initialize(PauseMenuModel.EntryLabel, true, onSubmit, null);
        else
        {
            NativeUi.SetLabel(go, PauseMenuModel.EntryLabel, null);
            var btn = go.GetComponentInChildren<ButtonNavigatable>(true) ?? throw new InvalidOperationException("option copy has no button");
            btn.AddOnSubmitListener(onSubmit);
        }
        NativeUi.SetTooltipKey(go, NativeUi.KeyPrefix + "Pause.Entry");
        NativeUi.Descriptions[NativeUi.KeyPrefix + "Pause.Entry"] = "Highway Focus (mod): this player's highway size and position.";
        NativeUi.Place(go, container, sibling);
        NativeUi.RefreshNav(go);
        LogOnce($"Pause menu: Highway option at position {at + 1} of {options.Count + 1} (options: {string.Join(" | ", methods.Select(m => m.Count == 0 ? "?" : string.Join("+", m)))})");
        return go;
    }

    /// <summary>Method names the option's submit events call (prefab-wired, so language independent).</summary>
    static List<string> SubmitMethods(Transform option)
    {
        var l = new List<string>();
        try
        {
            foreach (var b in option.GetComponentsInChildren<ButtonNavigatable>(true))
            {
                foreach (UnityEventBase ev in new UnityEventBase[] { b._onSubmit, b._onPlayerSubmit })
                {
                    if (ev == null) continue;
                    int n = ev.GetPersistentEventCount();
                    for (int i = 0; i < n; i++) { var m = ev.GetPersistentMethodName(i); if (!string.IsNullOrEmpty(m)) l.Add(m); }
                }
            }
        }
        catch { }
        return l;
    }

    static UnityAction Action(Action a) => DelegateSupport.ConvertDelegate<UnityAction>(new Action(() =>
    {
        if (Failed) return;
        try { a(); }
        catch (Exception e) { Fail("the Highway panel", e); }
    }));

    // ------------------------------------------------------------------ templates

    /// <summary>A slider row from a player panel (Advanced settings' calibration slider preferred), as loaded by the game.</summary>
    static GameObject SliderTemplate()
    {
        if (NativeUi.Alive(_sliderTemplate)) return _sliderTemplate;
        _sliderTemplate = null;
        foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<AdvancedSettingsPanelMenu>()))
        {
            var p = o?.TryCast<AdvancedSettingsPanelMenu>();
            var s = p == null ? null : p._inputCalibrationSlider;
            if (s == null) continue;
            _sliderTemplate = NativeUi.SingleRow(s.transform, p.transform).gameObject;
            return _sliderTemplate;
        }
        foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<SliderField>()))
        {
            var s = o?.TryCast<SliderField>();
            if (s == null || s.gameObject.name.StartsWith("BackstagePass", StringComparison.Ordinal)) continue;
            var p = s.GetComponentInParent<PanelMenu>(true);
            if (p == null) continue;
            _sliderTemplate = NativeUi.SingleRow(s.transform, p.transform).gameObject;
            return _sliderTemplate;
        }
        return null;
    }

    // ------------------------------------------------------------------ the Highway panel

    static void Open(PanelMenuManager manager, string headerKey, Player player, GameplayManager gm)
    {
        if (!NativeUi.Alive(manager)) return;
        var (slot, group) = SlotOf(player);
        if (slot == 0) { LogOnce("Highway panel: player has no local highway (any more)"); return; }
        var template = SliderTemplate() ?? throw new InvalidOperationException("no slider to copy");

        // The game's custom panel (no entries of its own): name, Back pops it, nav bar shown.
        var entries = new Il2CppSystem.Collections.Generic.List<CustomPanelMenuEntry>();
        var list = new Il2CppSystem.Collections.Generic.IReadOnlyList<CustomPanelMenuEntry>(entries.Pointer);
        manager.PushMenu(headerKey ?? "", true, false, list);
        var panel = manager._currentMenu;
        if (panel == null || panel.TryCast<PausePanelMenu>() != null) throw new InvalidOperationException("the game did not open the panel");

        Panels.RemoveAll(p => p.Manager == null || p.Manager.Pointer == manager.Pointer || !p.IsCurrent());
        var op = new HighwayPanel { Manager = manager, PanelPtr = panel.Pointer, Slot = slot, Group = group, Gm = gm };
        Panels.Add(op);
        int first = Rows.Count;
        var container = panel.transform;
        bool online = LayoutApplier.Roster.Any(r => !r.IsLocal);
        foreach (var kind in PauseMenuModel.Rows(online)) AddRow(op, container, template, kind);

        // "Reset this player": the game's option prefab.
        var opt = manager._optionPrefab;
        if (opt != null)
        {
            var go = NativeUi.CloneRow(opt.gameObject, ResetName);
            Added.Add(go);
            var cfg = go.GetComponentInChildren<PanelOptionConfigurator>(true) ?? throw new InvalidOperationException("option prefab has no configurator");
            cfg.Initialize(PauseMenuModel.ResetLabel, false, Action(() => ResetPlayer(op)), null);
            NativeUi.Place(go, container, -1);
        }
        else LogOnce("Highway panel: no option prefab, no Reset option");

        if (Rows.Count > first)
        {
            NativeUi.RefreshNav(Rows[first].Go);
            try { var ng = panel.NavGroup; if (ng != null) ng.SelectNavigatable(Rows[first].F, true); } catch (Exception e) { LogOnce("Highway panel: first row not selected (" + e.Message + ")"); }
        }
        SetHeader(op);
        LogOnce($"Highway panel opened for P{slot}{(group == null ? "" : " " + group)} ({Rows.Count - first} rows{(online ? ", online players present" : "")})");
    }

    static void AddRow(HighwayPanel op, Transform container, GameObject template, PauseRow kind)
    {
        var go = NativeUi.CloneRow(template, RowPrefix + kind);
        Added.Add(go);
        var f = go.GetComponentInChildren<SliderField>(true) ?? throw new InvalidOperationException("slider copy has no slider");
        NativeUi.SetLabel(go, PauseMenuModel.Label(kind), f._valueText);
        var key = NativeUi.KeyPrefix + "Pause." + kind;
        NativeUi.Descriptions[key] = Description(kind);
        NativeUi.SetTooltipKey(go, key);
        f._usePercentFormat = false;
        f._zeroLocalizationKey = null;
        f._allowZeroBelowMin = false;
        NativeUi.Place(go, container, -1);
        var (min, max, step) = PauseMenuModel.Range(kind);
        f.MinValue = min;
        f.MaxValue = max;
        f.StepSize = step;
        f.DecimalPlaces = 0;
        var row = new Row { Go = go, F = f, Kind = kind, P = op, Min = min, Max = max, Step = step };
        row.Sync = new RowSync(() => PauseMenuModel.Read(kind, Plugin.Settings, op.Slot, op.Group), v => Apply(op, kind, v));
        f.SetValueWithoutNotify((double)PauseMenuModel.Read(kind, Plugin.Settings, op.Slot, op.Group));
        try { f.SetLocked(false); } catch { }
        Rows.Add(row);
        FixText(row);
    }

    static string Description(PauseRow k) => k switch
    {
        PauseRow.Size => "Highway Focus (mod): size of this player's highway on this screen (50-200 %).",
        PauseRow.LeftRight => "Highway Focus (mod): move this player's highway left or right.",
        PauseRow.UpDown => "Highway Focus (mod): raise this player's highway.",
        PauseRow.Layout => "Highway Focus (mod): Game default, Custom (your sizes) or Focus (you big, online players small at the sides). For everyone on this screen.",
        PauseRow.OnlineSize => "Highway Focus (mod): size of online band members' highways on your screen.",
        PauseRow.OnlinePlacement => "Highway Focus (mod): where online band members' highways go.",
        _ => "Highway Focus (mod)",
    };

    static void Apply(HighwayPanel op, PauseRow kind, int v)
    {
        var s = Plugin.Settings;
        if (kind == PauseRow.Layout)
        {
            var roster = LayoutApplier.Roster;
            var locals = roster.Where(r => r.IsLocal).Select(r => (r.LocalSlot, r.Group)).Distinct().ToList();
            if (locals.Count == 0) locals.Add((op.Slot, op.Group));
            float lw = roster.Where(r => r.IsLocal).Sum(r => r.Game.W), rw = roster.Where(r => !r.IsLocal).Sum(r => r.Game.W);
            PauseMenuModel.Write(kind, v, s, op.Slot, op.Group, locals, FocusSettings.FocusLocalScale(lw, rw, MenuValues.FocusRemoteScale));
        }
        else PauseMenuModel.Write(kind, v, s, op.Slot, op.Group);
        Changed(op);
    }

    static void ResetPlayer(HighwayPanel op)
    {
        Plugin.Settings.ResetPlayer(op.Slot, op.Group);
        Changed(op);
    }

    static void Changed(HighwayPanel op)
    {
        UI.Overlay.Instance?.NotifyChanged();
        // The game lays the highways out every frame (also while paused); if that ever stops, lay out once now.
        try
        {
            if (Time.unscaledTime - LayoutApplier.LastSeen > 0.25f && NativeUi.Alive(op.Gm))
            {
                LogOnce("Highway panel: the layout was not running; applying the change once");
                op.Gm.PositionTracks();
            }
        }
        catch (Exception e) { LogOnce("Highway panel: could not re-apply the layout (" + e.Message + ")"); }
    }

    // ------------------------------------------------------------------ per frame

    public static void Update()
    {
        if (Failed) return;
        if (Rows.Count == 0) { if (Added.Count > 0) Added.RemoveAll(g => !NativeUi.Alive(g)); return; }
        try
        {
            Rows.RemoveAll(r => !NativeUi.Alive(r.Go) || !NativeUi.Alive(r.F));
            Added.RemoveAll(g => !NativeUi.Alive(g));
            if (Rows.Count == 0) { Panels.Clear(); return; }
            Panels.RemoveAll(p => !Rows.Any(r => r.P == p));
            foreach (var r in Rows)
            {
                if (!r.Go.activeInHierarchy) continue;
                var w = r.Sync.Step(r.Read());
                if (w.HasValue) r.Write(w.Value);
            }
        }
        catch (Exception e) { Fail("updating the Highway panel", e); }
    }

    /// <summary>After the game's own updates: our value texts and the panel header.</summary>
    public static void LateUpdate()
    {
        if (Failed || Rows.Count == 0) return;
        try
        {
            foreach (var r in Rows) if (NativeUi.Alive(r.Go) && NativeUi.Alive(r.F)) FixText(r);
            foreach (var p in Panels) SetHeader(p);
        }
        catch (Exception e) { Fail("showing the Highway panel values", e); }
    }

    static void FixText(Row r)
    {
        var t = r.F._valueText;
        if (t == null) return;
        var want = PauseMenuModel.ValueText(r.Kind, r.Read());
        if (t.text != want) t.text = want;
    }

    static void SetHeader(HighwayPanel p)
    {
        if (!p.IsCurrent()) return;
        var h = p.Manager._headerText;
        if (h != null && h.text != PauseMenuModel.EntryLabel) h.text = PauseMenuModel.EntryLabel;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using RebirthClient.Common.Localization;
using RebirthClient.Common.Menu;
using RebirthClient.Common.Menu.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using TooltipText = RebirthClient.Common.Menu.TooltipText;

namespace BackstagePass.HighwayFocus.Game;

/// <summary>
/// Helpers for cloning the game's own menu rows. A clone is made under an inactive holder (so none of its
/// Awake/OnEnable run), stripped of everything that talks to the game's settings, and only then moved into place.
/// </summary>
internal static class NativeUi
{
    public const string KeyPrefix = "backstagepass.highwayfocus.";

    static GameObject _holder;

    // ------------------------------------------------------------------ descriptions (tooltips)

    /// <summary>Description texts of our rows, by key (keys start with <see cref="KeyPrefix"/>).</summary>
    public static readonly Dictionary<string, string> Descriptions = new();
    static bool _tooltipHook, _tooltipFailed;

    /// <summary>
    /// Prefix on TooltipText.SetTooltipKey(string): keys starting with <see cref="KeyPrefix"/> are answered with our own
    /// text (same as the game's method minus the localization lookup). Installed once, shared by all menu integrations.
    /// </summary>
    public static void InstallTooltipHook(HarmonyLib.Harmony h)
    {
        if (_tooltipHook) return;
        var m = HarmonyLib.AccessTools.Method(typeof(TooltipText), nameof(TooltipText.SetTooltipKey), new[] { typeof(string) })
            ?? throw new MissingMethodException("TooltipText.SetTooltipKey not found");
        h.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(NativeUi), nameof(SetTooltipKeyPrefix)));
        _tooltipHook = true;
    }

    static bool SetTooltipKeyPrefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance, string __0)
    {
        var key = __0;
        if (_tooltipFailed || __instance == null || key == null || !key.StartsWith(KeyPrefix, StringComparison.Ordinal)) return true;
        try
        {
            Descriptions.TryGetValue(key, out var text);
            __instance.Cast<TooltipText>().SetTooltip(key, text ?? "Highway Focus (mod)");
            return false;
        }
        catch (Exception e)
        {
            _tooltipFailed = true;
            Plugin.L.LogError("Highway Focus descriptions disabled (showing one failed): " + e);
            return true;
        }
    }

    /// <summary>An inactive, never-shown parent for fresh clones.</summary>
    static Transform Holder
    {
        get
        {
            if (_holder == null || !_holder)
            {
                _holder = new GameObject("BackstagePass.HighwayFocus.CloneHolder");
                _holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_holder);
                _holder.hideFlags = HideFlags.HideAndDontSave;
            }
            return _holder.transform;
        }
    }

    /// <summary>
    /// Clones <paramref name="template"/> inactive, removes the game's setting bindings (SettingField, its name
    /// localizer) and every serialized UnityEvent listener, so nothing in the clone can write the game's settings.
    /// </summary>
    public static GameObject CloneRow(GameObject template, string name)
    {
        var go = UnityEngine.Object.Instantiate(template, Holder);
        go.name = name;
        try
        {
            foreach (var sf in go.GetComponentsInChildren<SettingField>(true).ToList()) UnityEngine.Object.DestroyImmediate(sf);
            // The name text is read from the localizer before it is destroyed (see SetLabel).
            ScrubEvents(go);
            if (go.GetComponentsInChildren<SettingField>(true).Length != 0) throw new InvalidOperationException("setting binding could not be removed");
            return go;
        }
        catch
        {
            UnityEngine.Object.DestroyImmediate(go);
            throw;
        }
    }

    /// <summary>Moves a prepared clone into the menu (this is when its Awake/OnEnable run, if the menu is active).</summary>
    public static void Place(GameObject go, Transform parent, int siblingIndex)
    {
        go.transform.SetParent(parent, false);
        if (siblingIndex >= 0) go.transform.SetSiblingIndex(siblingIndex);
        else go.transform.SetAsLastSibling();
        go.SetActive(true);
    }

    /// <summary>
    /// Empties every UnityEvent held by any component of the clone (persistent calls from the prefab and runtime
    /// listeners). Uses IL2CPP field metadata, so it also covers components this mod doesn't know.
    /// </summary>
    public static void ScrubEvents(GameObject go)
    {
        var baseClass = Il2CppClassPointerStore<UnityEventBase>.NativeClassPtr;
        if (baseClass == IntPtr.Zero) throw new InvalidOperationException("UnityEventBase class not found");
        int cleared = 0;
        foreach (var c in go.GetComponentsInChildren<Component>(true))
        {
            if (c == null) continue;
            IntPtr obj = c.Pointer;
            for (IntPtr k = IL2CPP.il2cpp_object_get_class(obj); k != IntPtr.Zero; k = IL2CPP.il2cpp_class_get_parent(k))
            {
                IntPtr iter = IntPtr.Zero, f;
                while ((f = IL2CPP.il2cpp_class_get_fields(k, ref iter)) != IntPtr.Zero)
                {
                    if ((IL2CPP.il2cpp_field_get_flags(f) & 0x10) != 0) continue;   // static
                    var t = IL2CPP.il2cpp_field_get_type(f);
                    if (t == IntPtr.Zero) continue;
                    var fk = IL2CPP.il2cpp_class_from_type(t);
                    if (fk == IntPtr.Zero || !DerivesFrom(fk, baseClass)) continue;
                    int off = (int)IL2CPP.il2cpp_field_get_offset(f);
                    if (off <= 0) continue;
                    IntPtr ev = Marshal.ReadIntPtr(obj + off);
                    if (ev == IntPtr.Zero) continue;
                    Clear(new UnityEvent(ev));
                    cleared++;
                }
            }
        }
    }

    static bool DerivesFrom(IntPtr k, IntPtr b)
    {
        for (int depth = 0; k != IntPtr.Zero && depth < 32; depth++, k = IL2CPP.il2cpp_class_get_parent(k))
            if (k == b) return true;
        return false;
    }

    static void Clear(UnityEventBase ev)
    {
        ev.RemoveAllListeners();
        if (ev.GetPersistentEventCount() > 0)
        {
            ev.m_PersistentCalls.m_Calls.Clear();
            ev.m_CallsDirty = true;
        }
        if (ev.GetPersistentEventCount() != 0) throw new InvalidOperationException("persistent menu event could not be cleared");
    }

    /// <summary>
    /// Sets a cloned row's name text. Order: the setting-name localizer's text, then a LocalizeText that isn't the
    /// value text (disabled afterwards so its Start() can't re-localize), then the first other text.
    /// </summary>
    public static void SetLabel(GameObject go, string text, TMP_Text valueText)
    {
        TMP_Text target = null;
        var loc = go.GetComponentInChildren<SettingFieldLocalizer>(true);
        if (loc != null)
        {
            target = loc._nameText;
            UnityEngine.Object.DestroyImmediate(loc);
        }
        foreach (var lt in go.GetComponentsInChildren<LocalizeText>(true))
        {
            var tt = lt.GetComponent<TMP_Text>();
            if (valueText != null && tt != null && tt.Pointer == valueText.Pointer) { lt.enabled = false; continue; }
            if (target == null || (tt != null && tt.Pointer == target.Pointer))
            {
                lt.SetTextDirectly(text);
                lt.enabled = false;
                if (target == null) target = tt;
            }
            else lt.enabled = false;
        }
        if (target == null)
            target = go.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => valueText == null || t.Pointer != valueText.Pointer);
        if (target == null) throw new InvalidOperationException($"no label text in {go.name}");
        target.text = text;
    }

    /// <summary>Gives the clone's tooltip stylers our own key (resolved to text by the TooltipText hook).</summary>
    public static void SetTooltipKey(GameObject go, string key)
    {
        foreach (var st in go.GetComponentsInChildren<TooltipStyler>(true)) st._tooltipKey = key;
    }

    /// <summary>
    /// The row object of a field: the field's largest ancestor (below <paramref name="stopAt"/>) that contains no other
    /// navigatable, i.e. the field plus its label/background but not its neighbours.
    /// </summary>
    public static Transform SingleRow(Transform field, Transform stopAt)
    {
        var t = field;
        while (t.parent != null && t.parent.Pointer != stopAt.Pointer && t.parent.GetComponentsInChildren<Navigatable>(true).Length == 1)
            t = t.parent;
        return t;
    }

    public static void RefreshNav(GameObject child)
    {
        try { child.GetComponentInParent<HierarchicalNavGroup>(true)?.SetHierarchyDirty(); } catch { }
    }

    public static bool Alive(UnityEngine.Object o)
    {
        try { return o != null && o; } catch { return false; }
    }

    /// <summary>A string list as the game's IReadOnlyList&lt;string&gt;.</summary>
    public static Il2CppSystem.Collections.Generic.IReadOnlyList<string> List(IEnumerable<string> items)
    {
        var l = new Il2CppSystem.Collections.Generic.List<string>();
        foreach (var s in items) l.Add(s);
        return new Il2CppSystem.Collections.Generic.IReadOnlyList<string>(l.Pointer);
    }
}

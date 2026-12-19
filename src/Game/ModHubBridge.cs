using System;
using System.Linq;
using System.Reflection;

namespace BackstagePass.HighwayFocus.Game;

/// <summary>
/// Optional registration with the Backstage Pass mod hub (no compile-time reference). The manager may load
/// after this plugin, so registration is retried for a while from the overlay's Update.
/// </summary>
internal static class ModHubBridge
{
    static bool _done;
    static int _tries;
    static float _next;

    /// <summary>Called every frame; tries every 2 s until registered (or given up after 20 tries).</summary>
    public static void TryRegisterThrottled()
    {
        if (_done || UnityEngine.Time.unscaledTime < _next) return;
        _next = UnityEngine.Time.unscaledTime + 2f;
        TryRegister(() => UI.Overlay.Instance?.Open(), () => LayoutApplier.InGameplay);
    }

    public static void TryRegister(Action open, Func<bool> isAvailable)
    {
        if (_done || _tries >= 20) return;
        _tries++;
        try
        {
            Type hub = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                hub = a.GetType("BackstagePass.ModManager.ModHub", false);
                if (hub != null) break;
            }
            if (hub == null) return;
            var reg = hub.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "Register" && m.GetParameters().Select(p => p.ParameterType)
                    .SequenceEqual(new[] { typeof(string), typeof(string), typeof(string), typeof(Action), typeof(Func<bool>) }));
            if (reg == null) { _done = true; Plugin.L.LogWarning("Mod hub found but Register(id, title, description, open, isAvailable) is missing"); return; }
            reg.Invoke(null, new object[]
            {
                "backstagepass.highwayfocus",
                "Highway Focus",
                "Resize and move note highways during a song (own highway bigger, online players smaller).",
                open,
                isAvailable,
            });
            _done = true;
            Plugin.L.LogInfo("Registered with the mod hub");
        }
        catch (Exception e) { _done = true; Plugin.L.LogWarning("Mod hub registration failed: " + e.Message); }
    }
}

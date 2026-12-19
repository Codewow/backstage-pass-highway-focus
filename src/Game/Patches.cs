using System;
using HarmonyLib;
using GameplayManager = RebirthClient.Gameplay.GameplayManager;

namespace BackstagePass.HighwayFocus.Game;

/// <summary>
/// The only hook: <c>GameplayManager.PositionTracks()</c> (private, no parameters, void). It is the game's
/// per-frame highway layout: camera viewport rects + per-player HUD placement. Nothing gameplay-relevant is
/// computed there; see docs/research.md.
/// </summary>
internal static class Patches
{
    public static bool Apply(Harmony h)
    {
        var m = AccessTools.Method(typeof(GameplayManager), "PositionTracks", Type.EmptyTypes);
        if (m == null) { Plugin.L.LogError("GameplayManager.PositionTracks not found; Highway Focus inactive"); return false; }
        h.Patch(m, prefix: new HarmonyMethod(typeof(Patches), nameof(Prefix)), postfix: new HarmonyMethod(typeof(Patches), nameof(Postfix)));
        return true;
    }

    static void Prefix(GameplayManager __instance) => LayoutApplier.BeforeGameLayout(__instance);

    static void Postfix(GameplayManager __instance) => LayoutApplier.AfterGameLayout(__instance);
}

using System;
using System.IO;
using BackstagePass.HighwayFocus.Model;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace BackstagePass.HighwayFocus;

[BepInPlugin(Guid, "Backstage Pass Highway Focus", "0.1.0")]
[BepInDependency("local.backstagepass.modmanager", BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BasePlugin
{
    public const string Guid = "local.backstagepass.highwayfocus";
    internal static ManualLogSource L;

    internal static ConfigEntry<string> Hotkey;
    internal static ConfigEntry<float> UiScale;
    internal static ConfigEntry<bool> ShowPreviewFrames;

    /// <summary>Layout settings (JSON next to the .cfg: per-player sizes, remote placement, mode).</summary>
    internal static FocusSettings Settings = new();
    internal static string SettingsPath;

    public override void Load()
    {
        L = Log;
        var enabled = Config.Bind("General", "Enabled", true, "Set to false to disable Highway Focus.").Value;
        Hotkey = Config.Bind("General", "Hotkey", "F5", "Key (UnityEngine.InputSystem.Key name) that toggles the adjustment overlay during a song.");
        UiScale = Config.Bind("UI", "Scale", 0f, "Overlay scale. 0 = automatic (screen height / 1080).");
        ShowPreviewFrames = Config.Bind("UI", "ShowPreviewFrames", true, "While the overlay is open, outline each highway's area on screen.");
        if (!enabled) { L.LogInfo("Disabled in config."); return; }

        SettingsPath = Path.Combine(Paths.ConfigPath, "backstagepass.highwayfocus.json");
        Settings = FocusSettings.Load(SettingsPath, w => L.LogWarning(w));

        try
        {
            Game.CameraICalls.Init();
            if (!Game.Patches.Apply(new Harmony(Guid))) return;
            ClassInjector.RegisterTypeInIl2Cpp<UI.Overlay>();
            var go = new GameObject("BackstagePass.HighwayFocus");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<UI.Overlay>();
            L.LogInfo($"Highway Focus ready (layout: {Settings.Mode}). Press {Hotkey.Value} during a song.");
        }
        catch (Exception e) { L.LogError("Highway Focus failed to start: " + e); }
    }

    internal static void SaveSettings()
    {
        try { Settings.Save(SettingsPath); }
        catch (Exception e) { L.LogWarning("Saving settings failed: " + e.Message); }
    }
}

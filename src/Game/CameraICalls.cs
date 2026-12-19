using System;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace BackstagePass.HighwayFocus.Game;

/// <summary>
/// Camera.projectionMatrix (setter), ResetProjectionMatrix and ResetAspect are stripped from this build's managed
/// CoreModule, but the engine still registers their internal calls. Unity 6 "_Injected" icalls take the native
/// object pointer (UnityEngine.Object.m_CachedPtr, managed object + 0x10), as seen in the game's Camera.set_rect.
/// If anything can't be resolved, <see cref="Supported"/> stays false and the layout keeps highways on screen
/// instead of cropping.
/// </summary>
internal static class CameraICalls
{
    delegate void SetMatrixFn(IntPtr nativeSelf, ref Matrix4x4 value);
    delegate void VoidFn(IntPtr nativeSelf);

    static SetMatrixFn _setProjection;
    static VoidFn _resetProjection, _resetAspect;
    static bool _tried;

    public static bool Supported { get; private set; }

    public static void Init()
    {
        if (_tried) return;
        _tried = true;
        try
        {
            _setProjection = IL2CPP.ResolveICall<SetMatrixFn>("UnityEngine.Camera::set_projectionMatrix_Injected");
            _resetProjection = IL2CPP.ResolveICall<VoidFn>("UnityEngine.Camera::ResetProjectionMatrix_Injected");
            _resetAspect = IL2CPP.ResolveICall<VoidFn>("UnityEngine.Camera::ResetAspect_Injected");
            Supported = _setProjection != null && _resetProjection != null && _resetAspect != null;
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning("Camera projection icalls unavailable (" + e.Message + "); highways will be kept on screen instead of cropped");
            Supported = false;
        }
        Plugin.L.LogInfo(Supported ? "Crop projection available" : "Crop projection not available; sizes limited to the screen");
    }

    static IntPtr Native(Camera cam)
    {
        if (cam == null) return IntPtr.Zero;
        var managed = cam.Pointer;
        return managed == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(managed + 0x10);
    }

    public static bool SetProjection(Camera cam, Matrix4x4 m)
    {
        if (!Supported) return false;
        var p = Native(cam);
        if (p == IntPtr.Zero) return false;
        _setProjection(p, ref m);
        return true;
    }

    public static void ResetProjectionAndAspect(Camera cam)
    {
        if (!Supported) return;
        var p = Native(cam);
        if (p == IntPtr.Zero) return;
        _resetProjection(p);
        _resetAspect(p);
    }

    public static void ResetProjection(Camera cam)
    {
        if (!Supported) return;
        var p = Native(cam);
        if (p != IntPtr.Zero) _resetProjection(p);
    }
}

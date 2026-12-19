using UnityEngine;

namespace BackstagePass.HighwayFocus.UI;

/// <summary>IMGUI primitives built only from explicit-Rect GUI calls (GUILayout is not used: parts are stripped in IL2CPP builds).</summary>
internal static class Draw
{
    static Texture2D _white;
    public static GUIStyle Label, Small, Bold, Center, Header, Box;

    public static Texture2D White
    {
        get
        {
            if (_white == null || !_white)
            {
                _white = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _white.SetPixel(0, 0, Color.white);
                _white.Apply();
                _white.hideFlags = HideFlags.HideAndDontSave;
                Box = null; // rebuild styles that reference the texture
            }
            return _white;
        }
    }

    /// <summary>Must be called from OnGUI (GUI.skin is only valid there).</summary>
    public static void EnsureStyles(float scale)
    {
        var w = White;
        if (Label != null && Box != null) return;
        Label = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false, clipping = TextClipping.Clip, richText = false };
        Label.normal.textColor = new Color(0.92f, 0.92f, 0.92f);
        Small = new GUIStyle(Label) { fontSize = 11 };
        Bold = new GUIStyle(Label) { fontStyle = FontStyle.Bold };
        Center = new GUIStyle(Label) { alignment = TextAnchor.MiddleCenter };
        Header = new GUIStyle(Label) { fontSize = 15, fontStyle = FontStyle.Bold };
        Header.normal.textColor = new Color(1f, 0.85f, 0.45f);
        Box = new GUIStyle(GUI.skin.box);
        Box.normal.background = w;
    }

    public static void Fill(Rect r, Color c)
    {
        var old = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, White);
        GUI.color = old;
    }

    public static void Frame(Rect r, Color c, float t = 1f)
    {
        Fill(new Rect(r.x, r.y, r.width, t), c);
        Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
        Fill(new Rect(r.x, r.y, t, r.height), c);
        Fill(new Rect(r.xMax - t, r.y, t, r.height), c);
    }

    public static void Text(Rect r, string s, GUIStyle st = null, Color? color = null)
    {
        st ??= Label;
        if (color is Color c)
        {
            var old = st.normal.textColor;
            st.normal.textColor = c;
            GUI.Label(r, s, st);
            st.normal.textColor = old;
        }
        else GUI.Label(r, s, st);
    }

    /// <summary>Button with an "on" tint.</summary>
    public static bool Button(Rect r, string text, bool on = false, bool enabled = true)
    {
        var oldBg = GUI.backgroundColor;
        var oldEn = GUI.enabled;
        if (on) GUI.backgroundColor = new Color(0.3f, 0.8f, 1f);
        GUI.enabled = enabled;
        bool b = GUI.Button(r, text);
        GUI.backgroundColor = oldBg;
        GUI.enabled = oldEn;
        return b;
    }
}

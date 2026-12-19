using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Kerbintelligence.Core.Util;
using Kerbintelligence.Game;
using Kerbintelligence.Persistence;
using UnityEngine;

namespace Kerbintelligence.UI
{
    /// <summary>Base IMGUI window: fixed-size layout, close button, drag bar, resize grip, persistent geometry.</summary>
    public abstract class Window
    {
        public readonly string Key;
        public Rect Rect;
        public bool Visible;
        public string Title;
        protected readonly WindowManager Wm;
        protected Vector2 MinSize = new Vector2(320, 200);
        private readonly int _id;
        private bool _resizing;

        protected Window(WindowManager wm, string key, string title, Rect defaultRect)
        {
            Wm = wm;
            Key = key;
            Title = title;
            _id = 0x4B490000 ^ (int)AstronautHash(key);
            Rect = wm.RestoreRect(key, defaultRect);
        }

        private static uint AstronautHash(string s) { return Core.Characters.AstronautPersona.StableHash(s) & 0xFFFF; }

        public virtual void Open() { Visible = true; Wm.BringToFront(this); }
        public virtual void Close() { Visible = false; Wm.OnWindowClosed(this); }

        public void Draw()
        {
            var before = Rect;
            Rect = Wm.LayoutWindow(_id, Rect, DrawFrame, Title, GUILayout.Width(Rect.width), GUILayout.Height(Rect.height));
            // keep on screen
            Rect.x = Mathf.Clamp(Rect.x, -Rect.width + 60, Screen.width - 60);
            Rect.y = Mathf.Clamp(Rect.y, 0, Screen.height - 40);
            if (before.x != Rect.x || before.y != Rect.y || before.width != Rect.width || before.height != Rect.height) Wm.RememberRect(Key, Rect);
        }

        private void DrawFrame(int id)
        {
            if (GUI.Button(new Rect(Rect.width - 24, 4, 20, 18), "x")) { Close(); return; }
            try { DrawBody(); }
            catch (ExitGUIException) { throw; }
            catch (Exception e)
            {
                GUILayout.Label("UI error: " + e.Message, Styles.Error);
                Log.Error("UI", Key + " draw failed: " + e);
            }
            HandleResize();
            var focused = GUI.GetNameOfFocusedControl();
            if (focused != null && focused.StartsWith(WindowManager.FieldPrefix)) Wm.NoteTyping();
            GUI.DragWindow(new Rect(0, 0, Rect.width - 28, 22));
        }

        private void HandleResize()
        {
            var grip = new Rect(Rect.width - 20, Rect.height - 20, 18, 18);
            if (Styles.GripTex != null) GUI.DrawTexture(grip, Styles.GripTex);
            var e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && grip.Contains(e.mousePosition))
            {
                _resizing = true;
                GUIUtility.hotControl = GUIUtility.GetControlID(FocusType.Passive); // keep receiving drags outside the window
                e.Use();
            }
            else if (_resizing && e.type == EventType.MouseDrag)
            {
                Rect.width = Mathf.Max(MinSize.x, Rect.width + e.delta.x);
                Rect.height = Mathf.Max(MinSize.y, Rect.height + e.delta.y);
                e.Use();
            }
            else if (_resizing && (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp))
            {
                _resizing = false;
                GUIUtility.hotControl = 0;
            }
        }

        protected abstract void DrawBody();
    }

    public static class Styles
    {
        private static float _builtScale = -1f;
        public static GUIStyle Wrap, Bold, Small, Error, Warn, Good, Player, Speaker, Header, Mono, Rich, Dim,
                               BubbleDirector, BubbleCharacter, BubbleSystem, Composer, ComposerBox, SendButton, TinyButton, Badge, BadgeCritical;
        public static Texture2D GripTex;
        public static int BaseSize = 14;

        /// <summary>Builds styles from the KSP skin at the configured UI scale (rebuilt when the scale changes).</summary>
        public static void Init()
        {
            float scale = Persistence.SettingsStore.Options.UiScale;
            if (Math.Abs(scale - _builtScale) < 0.001f && Wrap != null) return;
            _builtScale = scale;
            var skin = GUI.skin;
            BaseSize = Mathf.RoundToInt(Math.Max(14, skin.label.fontSize) * scale);
            int small = Math.Max(10, BaseSize - 2);

            Wrap = new GUIStyle(skin.label) { wordWrap = true, richText = false, fontSize = BaseSize };
            Rich = new GUIStyle(Wrap) { richText = true };
            Bold = new GUIStyle(Wrap) { fontStyle = FontStyle.Bold };
            Header = new GUIStyle(Bold) { fontSize = BaseSize + 2 };
            Small = new GUIStyle(Wrap) { fontSize = small };
            Dim = new GUIStyle(Small); Dim.normal.textColor = new Color(0.62f, 0.66f, 0.7f);
            Error = new GUIStyle(Wrap); Error.normal.textColor = new Color(1f, 0.5f, 0.45f);
            Warn = new GUIStyle(Wrap); Warn.normal.textColor = new Color(1f, 0.82f, 0.35f);
            Good = new GUIStyle(Wrap); Good.normal.textColor = new Color(0.55f, 1f, 0.55f);
            Player = new GUIStyle(Rich); Player.normal.textColor = new Color(0.82f, 0.9f, 1f);
            Speaker = new GUIStyle(Bold) { fontSize = small + 1 }; Speaker.normal.textColor = new Color(0.62f, 1f, 0.62f);
            Mono = new GUIStyle(Small) { wordWrap = true };

            BubbleDirector = Bubble(new Color(0.16f, 0.22f, 0.32f, 0.95f), new Color(0.35f, 0.5f, 0.75f, 1f));
            BubbleCharacter = Bubble(new Color(0.13f, 0.17f, 0.15f, 0.95f), new Color(0.3f, 0.5f, 0.35f, 1f));
            BubbleSystem = Bubble(new Color(0.12f, 0.12f, 0.12f, 0.6f), new Color(0.3f, 0.3f, 0.3f, 1f));

            ComposerBox = Bubble(new Color(0.05f, 0.06f, 0.08f, 1f), new Color(0.55f, 0.7f, 0.85f, 1f));
            Composer = new GUIStyle(skin.textArea) { wordWrap = true, fontSize = BaseSize, padding = new RectOffset(8, 8, 6, 6) };
            Composer.normal.background = Solid(new Color(0.09f, 0.11f, 0.14f, 1f));
            Composer.focused.background = Solid(new Color(0.11f, 0.14f, 0.18f, 1f));
            Composer.normal.textColor = Composer.focused.textColor = new Color(0.95f, 0.97f, 1f);
            SendButton = new GUIStyle(skin.button) { fontSize = BaseSize + 1, fontStyle = FontStyle.Bold };
            SendButton.normal.textColor = new Color(0.7f, 1f, 0.7f);
            TinyButton = new GUIStyle(skin.button) { fontSize = small, padding = new RectOffset(4, 4, 1, 1), margin = new RectOffset(2, 2, 0, 0) };
            Badge = new GUIStyle(skin.button) { fontSize = BaseSize, fontStyle = FontStyle.Bold };
            Badge.normal.textColor = new Color(1f, 0.85f, 0.35f);
            BadgeCritical = new GUIStyle(Badge);
            BadgeCritical.normal.textColor = new Color(1f, 0.45f, 0.4f);

            if (GripTex == null) GripTex = MakeGrip();
        }

        private static GUIStyle Bubble(Color fill, Color border)
        {
            var st = new GUIStyle(GUI.skin.box) { padding = new RectOffset(10, 10, 6, 8), margin = new RectOffset(4, 4, 3, 3), alignment = TextAnchor.UpperLeft };
            st.normal.background = Framed(fill, border);
            st.border = new RectOffset(2, 2, 2, 2);
            return st;
        }

        public static Texture2D Solid(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.ARGB32, false);
            t.SetPixel(0, 0, c);
            t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }

        private static Texture2D Framed(Color fill, Color border)
        {
            const int n = 6;
            var t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    t.SetPixel(x, y, x < 1 || y < 1 || x >= n - 1 || y >= n - 1 ? border : fill);
            t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }

        private static Texture2D MakeGrip()
        {
            const int n = 18;
            var t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            var clear = new Color(0, 0, 0, 0);
            var line = new Color(0.8f, 0.85f, 0.9f, 0.85f);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int d = x - (n - 1 - y); // texture y grows upwards
                    bool on = (d == 4 || d == 9 || d == 14) && x > 2;
                    t.SetPixel(x, y, on ? line : clear);
                }
            t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }
    }

    /// <summary>
    /// Owns all windows. Prevents duplicates, persists geometry, and stops clicks/keystrokes from reaching the game:
    /// ClickThroughBlocker is used when installed (soft dependency via reflection); otherwise an input lock is held
    /// while the mouse is over a window. Typing in a Kerbintelligence text field always locks game keys (e.g. staging).
    /// </summary>
    public sealed class WindowManager
    {
        private const string HoverLock = "Kerbintelligence_Hover";
        private const string TypingLock = "Kerbintelligence_Typing";
        public const string FieldPrefix = "KI_";

        private readonly List<Window> _windows = new List<Window>();
        private readonly Dictionary<string, Window> _byKey = new Dictionary<string, Window>();
        private bool _hoverLocked, _typingLocked, _layoutDirty, _typingSeen;
        private float _lastLayoutSave;
        private bool _hiddenByF2;

        private delegate Rect CtbWindowFn(int id, Rect rect, GUI.WindowFunction fn, string title, GUILayoutOption[] options);
        private CtbWindowFn _ctb;
        private bool _ctbResolved;

        public bool HiddenByF2 { get { return _hiddenByF2; } set { _hiddenByF2 = value; } }
        public bool AnyVisible { get { foreach (var w in _windows) if (w.Visible) return true; return false; } }

        public T GetOrCreate<T>(string key, Func<T> create) where T : Window
        {
            Window w;
            if (_byKey.TryGetValue(key, out w)) return (T)w;
            var t = create();
            _byKey[key] = t;
            _windows.Add(t);
            return t;
        }

        public void Remove(string key)
        {
            Window w;
            if (!_byKey.TryGetValue(key, out w)) return;
            _byKey.Remove(key);
            _windows.Remove(w);
        }

        public IEnumerable<Window> All { get { return _windows; } }

        public void BringToFront(Window w)
        {
            _windows.Remove(w);
            _windows.Add(w);
        }

        public void OnWindowClosed(Window w) { ReleaseLocks(); }

        /// <summary>Called from inside window functions when one of our text fields has keyboard focus.</summary>
        public void NoteTyping() { _typingSeen = true; }

        public void CloseAll()
        {
            foreach (var w in _windows) w.Visible = false;
            ReleaseLocks();
        }

        // -------------------------------------------------------------- geometry persistence

        public Rect RestoreRect(string key, Rect fallback)
        {
            try
            {
                var v = SettingsStore.WindowLayout.GetValue(Sanitize(key));
                if (v != null)
                {
                    var p = v.Split(',');
                    if (p.Length == 4)
                    {
                        var r = new Rect(F(p[0]), F(p[1]), F(p[2]), F(p[3]));
                        if (r.width >= 200 && r.height >= 120) return r;
                    }
                }
            }
            catch { }
            return fallback;
        }

        public void RememberRect(string key, Rect r)
        {
            string k = Sanitize(key);
            string v = string.Format(CultureInfo.InvariantCulture, "{0:0},{1:0},{2:0},{3:0}", r.x, r.y, r.width, r.height);
            if (SettingsStore.WindowLayout.HasValue(k)) SettingsStore.WindowLayout.SetValue(k, v);
            else SettingsStore.WindowLayout.AddValue(k, v);
            _layoutDirty = true;
        }

        private static string Sanitize(string key)
        {
            var chars = key.ToCharArray();
            for (int i = 0; i < chars.Length; i++) if (!char.IsLetterOrDigit(chars[i])) chars[i] = '_';
            return new string(chars);
        }

        private static float F(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }

        // -------------------------------------------------------------- frame hooks

        public Rect LayoutWindow(int id, Rect rect, GUI.WindowFunction fn, string title, params GUILayoutOption[] options)
        {
            if (!_ctbResolved) ResolveCtb();
            if (_ctb != null)
            {
                try { return _ctb(id, rect, fn, title, options); }
                catch (Exception e)
                {
                    Log.Warn("UI", "ClickThroughBlocker call failed, falling back to plain windows: " + e.Message);
                    _ctb = null;
                }
            }
            return GUILayout.Window(id, rect, fn, title, options);
        }

        private void ResolveCtb()
        {
            _ctbResolved = true;
            if (!ModPresence.ClickThroughBlocker) return;
            try
            {
                Type t = null;
                foreach (var a in AssemblyLoader.loadedAssemblies)
                {
                    t = a.assembly.GetType("ClickThroughFix.ClickThruBlocker", false);
                    if (t != null) break;
                }
                if (t == null) return;
                var m = t.GetMethod("GUILayoutWindow", BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(int), typeof(Rect), typeof(GUI.WindowFunction), typeof(string), typeof(GUILayoutOption[]) }, null);
                if (m == null) return;
                _ctb = (CtbWindowFn)Delegate.CreateDelegate(typeof(CtbWindowFn), m);
                Log.Info("UI", "ClickThroughBlocker detected; using it for window input blocking.");
            }
            catch (Exception e)
            {
                Log.Warn("UI", "ClickThroughBlocker present but not usable: " + e.Message);
                _ctb = null;
            }
        }

        public void OnGUI()
        {
            if (_hiddenByF2) return;
            GUI.skin = HighLogic.Skin;
            Styles.Init();
            var ev = Event.current;
            var mouse = ev.mousePosition;
            bool over = false;
            foreach (var w in _windows) if (w.Visible && w.Rect.Contains(mouse)) over = true;

            if (ev.type == EventType.Layout)
            {
                // focus was observed inside the window functions during the previous frame's events
                SetTypingLock(_typingSeen && AnyVisible);
                _typingSeen = false;
                if (_ctb == null) SetHoverLock(over);
            }
            // clicking into the game world takes keyboard focus away from our text fields
            if (ev.type == EventType.MouseDown && !over && GUIUtility.keyboardControl != 0)
            {
                GUIUtility.keyboardControl = 0;
                SetTypingLock(false);
            }

            // copy: windows can open/close others while drawing
            foreach (var w in _windows.ToArray())
                if (w.Visible) w.Draw();
        }

        public void Update()
        {
            if (_layoutDirty && Time.realtimeSinceStartup - _lastLayoutSave > 5f)
            {
                _layoutDirty = false;
                _lastLayoutSave = Time.realtimeSinceStartup;
                KerbintelligenceAddon.SaveSettings();
            }
        }

        private void SetTypingLock(bool on)
        {
            if (on == _typingLocked) return;
            _typingLocked = on;
            if (on) InputLockManager.SetControlLock(ControlTypes.All, TypingLock);
            else InputLockManager.RemoveControlLock(TypingLock);
        }

        private void SetHoverLock(bool on)
        {
            if (on == _hoverLocked) return;
            _hoverLocked = on;
            if (on) InputLockManager.SetControlLock(ControlTypes.ALLBUTCAMERAS, HoverLock);
            else InputLockManager.RemoveControlLock(HoverLock);
        }

        public void ReleaseLocks()
        {
            if (_typingLocked) { InputLockManager.RemoveControlLock(TypingLock); _typingLocked = false; }
            if (_hoverLocked) { InputLockManager.RemoveControlLock(HoverLock); _hoverLocked = false; }
            GUIUtility.keyboardControl = 0;
        }
    }

    /// <summary>Small IMGUI helpers.</summary>
    public static class Ui
    {
        private static readonly Dictionary<string, string> Buffers = new Dictionary<string, string>();

        public static string TextField(string name, string value, params GUILayoutOption[] opts)
        {
            GUI.SetNextControlName(WindowManager.FieldPrefix + name);
            return GUILayout.TextField(value ?? "", opts);
        }

        public static int IntField(string name, int value, int min, int max)
        {
            string buf;
            if (!Buffers.TryGetValue(name, out buf)) buf = value.ToString(CultureInfo.InvariantCulture);
            GUI.SetNextControlName(WindowManager.FieldPrefix + name);
            buf = GUILayout.TextField(buf, GUILayout.Width(90));
            Buffers[name] = buf;
            int v;
            if (int.TryParse(buf, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return Mathf.Clamp(v, min, max);
            return value;
        }

        public static double DoubleField(string name, double value, double min, double max)
        {
            string buf;
            if (!Buffers.TryGetValue(name, out buf)) buf = value.ToString("0.###", CultureInfo.InvariantCulture);
            GUI.SetNextControlName(WindowManager.FieldPrefix + name);
            buf = GUILayout.TextField(buf, GUILayout.Width(90));
            Buffers[name] = buf;
            double v;
            if (double.TryParse(buf, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return Math.Max(min, Math.Min(max, v));
            return value;
        }

        /// <summary>Forget cached text of numeric fields (when switching profile).</summary>
        public static void ResetBuffers(string prefix)
        {
            var keys = new List<string>(Buffers.Keys);
            foreach (var k in keys) if (k.StartsWith(prefix)) Buffers.Remove(k);
        }

        public static T EnumButtons<T>(T value, params T[] options) where T : struct
        {
            GUILayout.BeginHorizontal();
            foreach (var o in options)
            {
                bool on = value.Equals(o);
                if (GUILayout.Toggle(on, o.ToString(), GUI.skin.button) && !on) value = o;
            }
            GUILayout.EndHorizontal();
            return value;
        }

        public static string Ago(DateTime utc)
        {
            var d = DateTime.UtcNow - utc;
            if (d.TotalMinutes < 1) return "just now";
            if (d.TotalHours < 1) return (int)d.TotalMinutes + " min ago";
            if (d.TotalDays < 1) return (int)d.TotalHours + " h ago";
            return (int)d.TotalDays + " d ago";
        }
    }
}

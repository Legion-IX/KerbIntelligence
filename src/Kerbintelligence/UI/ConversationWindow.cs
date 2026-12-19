using System;
using System.Collections.Generic;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Memory;
using Kerbintelligence.Core.Util;
using UnityEngine;
using EventType = UnityEngine.EventType;

namespace Kerbintelligence.UI
{
    /// <summary>Shared rendering for chat transcripts and the message composer.</summary>
    public static class ChatView
    {
        private static readonly Dictionary<string, string> RichCache = new Dictionary<string, string>();

        public static string Rich(string md)
        {
            string r;
            if (RichCache.TryGetValue(md, out r)) return r;
            r = Markdown.ToRichText(md, Styles.BaseSize);
            if (RichCache.Count > 400) RichCache.Clear();
            RichCache[md] = r;
            return r;
        }

        public static string Stamp(ConversationTurn t)
        {
            string game = "";
            try { game = KSPUtil.PrintDate(t.UT, false, false); } catch { }
            return game + " · " + t.RealTimeUtc.ToLocalTime().ToString("HH:mm");
        }

        /// <summary>Draws one message. Returns true if the Continue button was pressed.</summary>
        public static bool DrawTurn(ConversationTurn t, string speaker, float width, bool canContinue)
        {
            bool cont = false;
            if (t.Speaker == "system")
            {
                GUILayout.Label(t.Text, Styles.Dim);
                return false;
            }
            var bubble = t.FromPlayer ? Styles.BubbleDirector : Styles.BubbleCharacter;
            GUILayout.BeginHorizontal();
            if (t.FromPlayer) GUILayout.Space(Math.Min(60f, width * 0.08f));
            GUILayout.BeginVertical(bubble, GUILayout.MaxWidth(width * 0.92f));
            GUILayout.BeginHorizontal();
            GUILayout.Label(speaker + (t.Unsolicited ? "  (incoming call)" : ""), t.FromPlayer ? Styles.Bold : Styles.Speaker);
            GUILayout.FlexibleSpace();
            GUILayout.Label(Stamp(t), Styles.Dim);
            if (GUILayout.Button("Copy", Styles.TinyButton, GUILayout.Width(48)))
            {
                GUIUtility.systemCopyBuffer = Markdown.ToPlain(t.Text);
                ScreenMessages.PostScreenMessage("Message copied", 1.5f, ScreenMessageStyle.UPPER_CENTER);
            }
            GUILayout.EndHorizontal();
            GUILayout.Label(Rich(t.Text), t.FromPlayer ? Styles.Player : Styles.Rich);
            if (t.Truncated)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("— reply was cut off at the token limit", Styles.Warn);
                GUILayout.FlexibleSpace();
                if (canContinue && GUILayout.Button("Continue", Styles.TinyButton, GUILayout.Width(80))) cont = true;
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();
            if (!t.FromPlayer) GUILayout.Space(Math.Min(60f, width * 0.08f));
            GUILayout.EndHorizontal();
            return cont;
        }

        public static void Typing(string who)
        {
            int dots = 1 + (int)(Time.realtimeSinceStartup * 2.5f) % 3;
            GUILayout.Label(who + " is typing" + new string('.', dots), Styles.Dim);
        }

        /// <summary>
        /// Composer anchored at the bottom of a window: contrasting framed box, placeholder, multiline,
        /// Enter sends, Shift+Enter inserts a newline. Returns true when the user asked to send.
        /// </summary>
        public static bool Composer(string fieldName, ref string text, string placeholder, bool busy, float height, Action extraButtons = null)
        {
            bool send = false;
            var e = Event.current;
            string focused = GUI.GetNameOfFocusedControl();
            string full = WindowManager.FieldPrefix + fieldName;
            if (e.type == EventType.KeyDown && !e.shift && focused == full)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { send = true; e.Use(); }
                else if (e.character == '\n' || e.character == '\r') e.Use();
            }

            GUILayout.BeginVertical(Styles.ComposerBox);
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName(full);
            text = GUILayout.TextArea(text ?? "", 4000, Styles.Composer, GUILayout.Height(height), GUILayout.ExpandWidth(true));
            var area = GUILayoutUtility.GetLastRect();
            if (string.IsNullOrEmpty(text) && focused != full && e.type == EventType.Repaint)
                GUI.Label(new Rect(area.x + 10, area.y + 6, area.width - 20, area.height - 8), placeholder, Styles.Dim);
            GUILayout.BeginVertical(GUILayout.Width(96));
            GUI.enabled = !busy && (text ?? "").Trim().Length > 0;
            if (GUILayout.Button("Send", Styles.SendButton, GUILayout.Height(Math.Max(34f, height * 0.6f)))) send = true;
            GUI.enabled = true;
            if (extraButtons != null) extraButtons();
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            GUILayout.Label("Enter to send · Shift+Enter for a new line", Styles.Dim);
            GUILayout.EndVertical();
            return send && !busy && (text ?? "").Trim().Length > 0;
        }

        public static void ErrorBox(LlmResult err, string who, bool canRetry, Action retry, Action dismiss)
        {
            GUILayout.BeginVertical(Styles.BubbleSystem);
            GUILayout.Label("No reply from " + who + ". This is a connection/model problem, not dialogue. Your message is kept.", Styles.Error);
            GUILayout.Label(err.DiagnosticSummary(), Styles.Small);
            GUILayout.BeginHorizontal();
            if (canRetry && GUILayout.Button("Retry")) retry();
            if (GUILayout.Button("Provider settings")) KerbintelligenceAddon.Instance.OpenSettings();
            if (GUILayout.Button("Diagnostics")) KerbintelligenceAddon.Instance.OpenDiagnostics();
            if (GUILayout.Button("Dismiss")) dismiss();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }
    }

    /// <summary>One window per character (deduplicated by character id in the WindowManager).</summary>
    public sealed class ConversationWindow : Window
    {
        private readonly ConversationSession _session;
        private string _input = "";
        private Vector2 _scroll, _ctxScroll;
        private int _lastTurnCount = -1;
        private bool _showContext, _confirmClear, _scrollToEnd;
        private readonly string _fieldName;

        public ConversationWindow(WindowManager wm, ConversationSession session, string subtitle)
            : base(wm, "chat:" + session.CharacterId, session.DisplayName + (string.IsNullOrEmpty(subtitle) ? "" : " — " + subtitle),
                   new Rect(Screen.width * 0.5f - 330, Screen.height * 0.12f, 660, 700))
        {
            _session = session;
            _fieldName = "chat_" + Core.Characters.AstronautPersona.StableHash(session.CharacterId);
            MinSize = new Vector2(440, 380);
            session.Changed += () => _scrollToEnd = true;
        }

        public ConversationSession Session { get { return _session; } }

        public override void Open()
        {
            base.Open();
            _scrollToEnd = true;
        }

        protected override void DrawBody()
        {
            var state = _session.State;

            GUILayout.BeginHorizontal();
            GUILayout.Label(state.ConversationCount == 0 ? "First conversation" : state.ConversationCount + " exchanges" + (string.IsNullOrEmpty(state.LongTermSummary) ? "" : " · older ones remembered in summary"), Styles.Dim);
            GUILayout.FlexibleSpace();
            _showContext = GUILayout.Toggle(_showContext, "Briefing", GUI.skin.button, GUILayout.Width(90));
            if (!_confirmClear) { if (GUILayout.Button("Forget chat", GUILayout.Width(100))) _confirmClear = true; }
            else
            {
                if (GUILayout.Button("Confirm", GUILayout.Width(80))) { state.Turns.Clear(); state.LongTermSummary = ""; _confirmClear = false; KerbintelligenceAddon.MarkMemoryChanged(); }
                if (GUILayout.Button("Cancel", GUILayout.Width(70))) _confirmClear = false;
            }
            GUILayout.EndHorizontal();

            if (_showContext)
            {
                GUILayout.Label("Exactly what was sent with the last message (live game data + memory):", Styles.Dim);
                _ctxScroll = GUILayout.BeginScrollView(_ctxScroll, GUILayout.Height(Rect.height * 0.3f));
                var ctx = _session.LastContextPreview ?? "Send a message to see the briefing.";
                if (ctx.Length > 12000) ctx = ctx.Substring(0, 12000) + "\n...";
                GUILayout.Label(ctx, Styles.Mono);
                GUILayout.EndScrollView();
            }

            // ---- history (fills the space; the composer stays anchored below it)
            if (state.Turns.Count != _lastTurnCount) { _lastTurnCount = state.Turns.Count; _scrollToEnd = true; }
            float contentWidth = Rect.width - 48;
            _scroll = GUILayout.BeginScrollView(_scroll, false, true, GUILayout.ExpandHeight(true));
            if (state.Turns.Count == 0 && !_session.Busy)
                GUILayout.Label("Ask " + _session.DisplayName + " anything about the program.", Styles.Dim);
            for (int i = 0; i < state.Turns.Count; i++)
            {
                var t = state.Turns[i];
                bool isLast = i == state.Turns.Count - 1;
                if (ChatView.DrawTurn(t, t.FromPlayer ? "Director" : _session.DisplayName, contentWidth, isLast && _session.CanContinue))
                    _session.Continue();
            }
            if (!string.IsNullOrEmpty(_session.PendingQuestion))
                ChatView.DrawTurn(new ConversationTurn { FromPlayer = true, Text = _session.PendingQuestion, UT = KerbintelligenceAddon.Instance.Collector.CurrentUT }, "Director (sending)", contentWidth, false);
            if (_session.Busy) ChatView.Typing(_session.DisplayName);
            GUILayout.EndScrollView();
            if (_scrollToEnd && Event.current.type == EventType.Repaint) { _scroll.y = float.MaxValue; _scrollToEnd = false; }

            var err = _session.LastError;
            if (err != null) ChatView.ErrorBox(err, _session.DisplayName, _session.CanRetry, _session.Retry, _session.DismissError);

            if (ChatView.Composer(_fieldName, ref _input, "Message " + _session.DisplayName + "...", _session.Busy, 64 * Persistence.SettingsStore.Options.UiScale,
                () => { if (_session.Busy && GUILayout.Button("Cancel")) _session.Cancel(); }))
            {
                var q = _input.Trim();
                _input = "";
                _session.Ask(q);
                KerbintelligenceAddon.MarkMemoryChanged();
            }
        }
    }
}

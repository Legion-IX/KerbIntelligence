using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Util;
using Kerbintelligence.Persistence;
using UnityEngine;

namespace Kerbintelligence.UI
{
    public sealed class DiagnosticsWindow : Window
    {
        private Vector2 _scroll;
        private int _tab;
        private LogLevel _min = LogLevel.Info;
        private readonly HashSet<int> _expanded = new HashSet<int>();

        public DiagnosticsWindow(WindowManager wm) : base(wm, "diagnostics", "Kerbintelligence — Diagnostics", new Rect(260, 120, 720, 520)) { MinSize = new Vector2(480, 300); }

        protected override void DrawBody()
        {
            GUILayout.BeginHorizontal();
            _tab = GUILayout.Toolbar(_tab, new[] { "Log", "Model calls" }, GUILayout.Width(240));
            GUILayout.FlexibleSpace();
            bool dbg = GUILayout.Toggle(SettingsStore.DebugLogging, "Debug logging", GUILayout.Width(120));
            if (dbg != SettingsStore.DebugLogging)
            {
                SettingsStore.DebugLogging = dbg;
                Log.MinimumLevel = dbg ? LogLevel.Debug : LogLevel.Info;
                KerbintelligenceAddon.SaveSettings();
            }
            if (GUILayout.Button("Copy", GUILayout.Width(60))) GUIUtility.systemCopyBuffer = Export();
            if (GUILayout.Button("Clear", GUILayout.Width(60))) Log.Clear();
            GUILayout.EndHorizontal();

            if (_tab == 0)
            {
                _min = Ui.EnumButtons(_min, LogLevel.Debug, LogLevel.Info, LogLevel.Warning, LogLevel.Error);
                _scroll = GUILayout.BeginScrollView(_scroll);
                var entries = Log.Snapshot();
                for (int i = entries.Count - 1; i >= 0 && i >= entries.Count - 300; i--)
                {
                    var e = entries[i];
                    if (e.Level < _min) continue;
                    GUILayout.Label(e.ToString(), e.Level == LogLevel.Error ? Styles.Error : e.Level == LogLevel.Warning ? Styles.Warn : Styles.Mono);
                }
                GUILayout.EndScrollView();
            }
            else
            {
                GUILayout.Label("Endpoints, HTTP status, timing and token use for every model call. API keys are never shown.", Styles.Small);
                _scroll = GUILayout.BeginScrollView(_scroll);
                var list = new List<LlmCallRecord>(KerbintelligenceAddon.Instance.Llm.History);
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var r = list[i];
                    GUILayout.BeginVertical(GUI.skin.box);
                    GUILayout.Label((r.Success ? "[OK] " : "[FAIL] ") + r.TimeUtc.ToLocalTime().ToString("HH:mm:ss") + "  " + r.Tag + "  ·  " + r.Profile + " / " + r.Model, r.Success ? Styles.Good : Styles.Error);
                    GUILayout.Label("HTTP " + r.Status + " · " + r.LatencySeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s · attempts " + r.Attempts +
                                    " · tokens " + r.PromptTokens + " -> " + r.CompletionTokens + (r.ReasoningTokens > 0 ? " (reasoning " + r.ReasoningTokens + ")" : "") +
                                    (r.CachedTokens > 0 ? " · cached " + r.CachedTokens : "") + (r.Truncated ? " · CUT OFF at token limit" : "") +
                                    (r.CostKnown ? " · $" + r.CostUsd.ToString("0.######", CultureInfo.InvariantCulture) : "") + " · " + r.Endpoint, Styles.Small);
                    if (!r.Success) GUILayout.Label(r.Error, Styles.Error);
                    if (r.ReasoningPreview != null)
                    {
                        bool open = _expanded.Contains(i);
                        if (GUILayout.Button(open ? "Hide internal reasoning" : "Show internal reasoning (diagnostic only, never used as dialogue)")) { if (open) _expanded.Remove(i); else _expanded.Add(i); }
                        if (open) GUILayout.Label(r.ReasoningPreview, Styles.Mono);
                    }
                    GUILayout.EndVertical();
                }
                if (list.Count == 0) GUILayout.Label("No model calls yet.", Styles.Small);
                GUILayout.EndScrollView();
            }
        }

        private string Export()
        {
            var sb = new StringBuilder();
            sb.Append("Kerbintelligence ").Append(KerbintelligenceAddon.Version).Append(" diagnostics\n");
            foreach (var p in KerbintelligenceAddon.Instance.Llm.Settings.Profiles)
                sb.Append("profile ").Append(p.DisplayName).Append(": ").Append(p.Type).Append(' ').Append(p.BaseUrl).Append(" model=").Append(p.Model)
                  .Append(" key=").Append(p.KeySource).Append(" effort=").Append(p.Effort).Append(" thinking=").Append(p.Thinking).Append(" maxTokens=").Append(p.MaxResponseTokens).Append('\n');
            foreach (var r in KerbintelligenceAddon.Instance.Llm.History)
                sb.Append(r.TimeUtc.ToString("o")).Append(' ').Append(r.Tag).Append(' ').Append(r.Endpoint).Append(" HTTP ").Append(r.Status)
                  .Append(r.Success ? " OK" : " FAIL " + r.Error).Append('\n');
            foreach (var e in Log.Snapshot()) sb.Append(e).Append('\n');
            return SecretRedactor.Redact(sb.ToString());
        }
    }
}

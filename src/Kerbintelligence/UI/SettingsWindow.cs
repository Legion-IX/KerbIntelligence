using System;
using System.Collections.Generic;
using System.Globalization;
using Kerbintelligence.Core;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Llm.Providers;
using Kerbintelligence.Persistence;
using UnityEngine;

namespace Kerbintelligence.UI
{
    /// <summary>In-game provider configuration: profiles, keys, model selection with live catalogue, purpose routing, connection test.</summary>
    public sealed class SettingsWindow : Window
    {
        private Vector2 _scroll, _modelScroll, _profileScroll;
        private string _selectedId;
        private string _modelFilter = "";
        private bool _showKey;
        private string _modelsStatus = "";
        private bool _fetching;
        private ConnectionTester _tester;
        private ProviderType _newType = ProviderType.OpenRouter;
        private bool _confirmDelete;
        private bool _dirty;
        public int Tab;
        private Vector2 _optScroll;

        private static readonly ProviderType[] Types =
            { ProviderType.OpenRouter, ProviderType.OpenAI, ProviderType.Anthropic, ProviderType.Gemini, ProviderType.LMStudio, ProviderType.Ollama, ProviderType.CustomOpenAI };

        public SettingsWindow(WindowManager wm) : base(wm, "settings", "Kerbintelligence — Settings", new Rect(200, 60, 820, 700))
        {
            MinSize = new Vector2(620, 420);
        }

        private LlmSettings S { get { return KerbintelligenceAddon.Instance.Llm.Settings; } }

        public override void Close()
        {
            if (_dirty) { KerbintelligenceAddon.SaveSettings(); _dirty = false; }
            base.Close();
        }

        protected override void DrawBody()
        {
            Tab = GUILayout.Toolbar(Tab, new[] { "Language models", "Options" }, GUILayout.Height(26));
            if (Tab == 1) { DrawOptions(); return; }
            if (_selectedId == null || S.Find(_selectedId) == null)
            {
                var d = S.ForPurpose(LlmPurpose.Dialogue);
                _selectedId = d != null ? d.Id : null;
            }

            GUILayout.BeginHorizontal();
            DrawProfileList();
            GUILayout.BeginVertical();
            _scroll = GUILayout.BeginScrollView(_scroll);
            var p = S.Find(_selectedId ?? "");
            if (p != null) DrawProfile(p);
            else GUILayout.Label("Add a provider profile on the left.", Styles.Warn);
            GUILayout.Space(10);
            DrawPurposes();
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            GUILayout.Label(_dirty ? "Unsaved changes" : "All changes saved", _dirty ? Styles.Warn : Styles.Small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Save", GUILayout.Width(90))) { KerbintelligenceAddon.SaveSettings(); _dirty = false; }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        private void DrawProfileList()
        {
            GUILayout.BeginVertical(GUILayout.Width(180));
            GUILayout.Label("Profiles", Styles.Bold);
            _profileScroll = GUILayout.BeginScrollView(_profileScroll, GUILayout.Height(220));
            foreach (var pr in S.Profiles)
            {
                bool sel = pr.Id == _selectedId;
                if (GUILayout.Toggle(sel, pr.DisplayName + "\n" + pr.Type, GUI.skin.button) && !sel)
                {
                    _selectedId = pr.Id;
                    _tester = null;
                    _modelsStatus = "";
                    _confirmDelete = false;
                    Ui.ResetBuffers("p_");
                }
            }
            GUILayout.EndScrollView();
            GUILayout.Label("New profile type:", Styles.Small);
            if (GUILayout.Button(_newType.ToString())) _newType = Types[(Array.IndexOf(Types, _newType) + 1) % Types.Length];
            if (GUILayout.Button("Add profile"))
            {
                var np = ProviderProfile.CreateDefault(_newType);
                np.DisplayName = UniqueName(_newType.ToString());
                S.Profiles.Add(np);
                if (S.Profiles.Count == 1) foreach (LlmPurpose pu in Enum.GetValues(typeof(LlmPurpose))) S.PurposeProfile[pu] = np.Id;
                _selectedId = np.Id;
                Ui.ResetBuffers("p_");
                _dirty = true;
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label("Keys are stored in\nGameData/Kerbintelligence/\nPluginData/secrets.cfg\n(never in saves or logs).", Styles.Small);
            GUILayout.EndVertical();
        }

        private string UniqueName(string b)
        {
            string n = b;
            int i = 2;
            while (S.Profiles.Exists(x => x.DisplayName == n)) n = b + " " + i++;
            return n;
        }

        private void Changed() { _dirty = true; }

        private void DrawProfile(ProviderProfile p)
        {
            var svc = KerbintelligenceAddon.Instance.Llm;

            Row("Name", () => { var v = Ui.TextField("p_name", p.DisplayName); if (v != p.DisplayName) { p.DisplayName = v; Changed(); } });
            Row("Provider", () =>
            {
                var t = (ProviderType)GUILayout.SelectionGrid((int)p.Type, Array.ConvertAll(Types, x => x.ToString()), 4);
                if (t != p.Type)
                {
                    bool urlWasDefault = p.BaseUrl == ProviderProfile.DefaultBaseUrl(p.Type);
                    bool envWasDefault = p.ApiKeyEnvVar == ProviderProfile.DefaultEnvVar(p.Type);
                    p.Type = t;
                    if (urlWasDefault || string.IsNullOrEmpty(p.BaseUrl)) p.BaseUrl = ProviderProfile.DefaultBaseUrl(t);
                    if (envWasDefault) p.ApiKeyEnvVar = ProviderProfile.DefaultEnvVar(t);
                    if (!ProviderProfile.RequiresKey(t) && p.KeySource == ApiKeySource.Stored && string.IsNullOrEmpty(p.StoredApiKey)) p.KeySource = ApiKeySource.None;
                    if (ProviderProfile.RequiresKey(t) && p.KeySource == ApiKeySource.None) p.KeySource = ApiKeySource.Stored;
                    p.Model = "";
                    Changed();
                }
            });
            Row("Base URL", () =>
            {
                var v = Ui.TextField("p_url", p.BaseUrl);
                if (v != p.BaseUrl) { p.BaseUrl = v.Trim(); Changed(); }
                if (GUILayout.Button("Default", GUILayout.Width(70))) { p.BaseUrl = ProviderProfile.DefaultBaseUrl(p.Type); Changed(); }
            });

            // ---- API key
            Row("API key", () =>
            {
                var src = Ui.EnumButtons(p.KeySource, ApiKeySource.Stored, ApiKeySource.EnvironmentVariable, ApiKeySource.File, ApiKeySource.None);
                if (src != p.KeySource) { p.KeySource = src; Changed(); }
            });
            if (p.KeySource == ApiKeySource.Stored)
            {
                Row("", () =>
                {
                    GUI.SetNextControlName(WindowManager.FieldPrefix + "p_key");
                    string v = _showKey ? GUILayout.TextField(p.StoredApiKey ?? "") : GUILayout.PasswordField(p.StoredApiKey ?? "", '*');
                    if (v != p.StoredApiKey) { p.StoredApiKey = v.Trim(); Changed(); }
                    _showKey = GUILayout.Toggle(_showKey, "show", GUILayout.Width(50));
                    if (GUILayout.Button("Paste", GUILayout.Width(55))) { p.StoredApiKey = (GUIUtility.systemCopyBuffer ?? "").Trim(); Changed(); }
                });
                if (p.Type == ProviderType.OpenRouter && string.IsNullOrEmpty(p.StoredApiKey))
                    GUILayout.Label("Create a key at openrouter.ai > Keys, then paste it here.", Styles.Small);
            }
            else if (p.KeySource == ApiKeySource.EnvironmentVariable)
                Row("Variable", () => { var v = Ui.TextField("p_env", p.ApiKeyEnvVar); if (v != p.ApiKeyEnvVar) { p.ApiKeyEnvVar = v.Trim(); Changed(); } });
            else if (p.KeySource == ApiKeySource.File)
                Row("Key file", () => { var v = Ui.TextField("p_file", p.ApiKeyFile); if (v != p.ApiKeyFile) { p.ApiKeyFile = v.Trim(); Changed(); } });

            // ---- model
            GUILayout.Space(6);
            Row("Model", () =>
            {
                var v = Ui.TextField("p_model", p.Model);
                if (v != p.Model) { p.Model = v.Trim(); Changed(); }
                GUI.enabled = !_fetching;
                if (GUILayout.Button(_fetching ? "Fetching..." : "Fetch models", GUILayout.Width(110))) FetchModels(p);
                GUI.enabled = true;
            });
            if (_modelsStatus.Length > 0) GUILayout.Label(_modelsStatus, _modelsStatus.StartsWith("Error") ? Styles.Error : Styles.Small);
            var models = svc.CachedModels(p.Id);
            if (models != null && models.Count > 0)
            {
                Row("Search", () => { _modelFilter = Ui.TextField("p_modelfilter", _modelFilter); });
                _modelScroll = GUILayout.BeginScrollView(_modelScroll, GUILayout.Height(150));
                int n = 0;
                foreach (var m in models)
                {
                    if (_modelFilter.Length > 0 && m.Id.IndexOf(_modelFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                        m.Name.IndexOf(_modelFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (++n > 200) { GUILayout.Label("... refine the search to see more", Styles.Small); break; }
                    string label = m.Id + (m.PriceLabel().Length > 0 ? "   (" + m.PriceLabel() + ")" : "") + (m.SupportsReasoning == true ? "   [reasoning]" : "");
                    bool sel = string.Equals(m.Id, p.Model, StringComparison.OrdinalIgnoreCase);
                    if (GUILayout.Toggle(sel, label, GUI.skin.button) && !sel) { p.Model = m.Id; Changed(); }
                }
                GUILayout.EndScrollView();
            }
            foreach (var line in Capabilities.Describe(p, svc.FindModel(p))) GUILayout.Label(line, Styles.Small);

            // ---- generation
            GUILayout.Space(6);
            GUILayout.Label("Generation", Styles.Bold);
            Row("Temperature", () =>
            {
                bool use = GUILayout.Toggle(p.Temperature.HasValue, "set", GUILayout.Width(50));
                if (use && !p.Temperature.HasValue) { p.Temperature = 0.7; Changed(); }
                if (!use && p.Temperature.HasValue) { p.Temperature = null; Changed(); }
                if (p.Temperature.HasValue)
                {
                    var t = Ui.DoubleField("p_temp_" + p.Id, p.Temperature.Value, 0, 2);
                    if (Math.Abs(t - p.Temperature.Value) > 1e-9) { p.Temperature = t; Changed(); }
                }
                else GUILayout.Label("provider default", Styles.Small);
            });
            Row("Max response tokens", () =>
            {
                var v = Ui.IntField("p_max_" + p.Id, p.MaxResponseTokens, 64, 200000);
                if (v != p.MaxResponseTokens) { p.MaxResponseTokens = v; Changed(); }
                GUILayout.Label("includes reasoning for most models", Styles.Small);
            });
            Row("Reasoning effort", () =>
            {
                var v = Ui.EnumButtons(p.Effort, ReasoningEffort.Default, ReasoningEffort.None, ReasoningEffort.Minimal, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High);
                if (v != p.Effort) { p.Effort = v; Changed(); }
            });
            Row("Thinking", () =>
            {
                var v = Ui.EnumButtons(p.Thinking, ThinkingMode.Auto, ThinkingMode.Off, ThinkingMode.On);
                if (v != p.Thinking) { p.Thinking = v; Changed(); }
            });
            if (p.Type == ProviderType.Anthropic || p.Type == ProviderType.Gemini)
                Row("Thinking budget", () =>
                {
                    var v = Ui.IntField("p_budget_" + p.Id, p.ThinkingBudgetTokens, 0, 64000);
                    if (v != p.ThinkingBudgetTokens) { p.ThinkingBudgetTokens = v; Changed(); }
                    GUILayout.Label("tokens (manual-budget models)", Styles.Small);
                });

            GUILayout.Space(6);
            GUILayout.Label("Reliability & limits", Styles.Bold);
            Row("Timeout (s)", () => { var v = Ui.IntField("p_to_" + p.Id, p.TimeoutSeconds, 5, 600); if (v != p.TimeoutSeconds) { p.TimeoutSeconds = v; Changed(); } });
            Row("Retries", () => { var v = Ui.IntField("p_retry_" + p.Id, p.MaxRetries, 0, 6); if (v != p.MaxRetries) { p.MaxRetries = v; Changed(); } GUILayout.Label("for timeouts, 429 and 5xx only", Styles.Small); });
            Row("Requests / minute", () => { var v = Ui.IntField("p_rpm_" + p.Id, p.MaxRequestsPerMinute, 0, 1000); if (v != p.MaxRequestsPerMinute) { p.MaxRequestsPerMinute = v; Changed(); } GUILayout.Label("0 = unlimited", Styles.Small); });
            Row("Session spending cap $", () =>
            {
                var v = Ui.DoubleField("p_spend_" + p.Id, p.SpendingLimitUsd, 0, 10000);
                if (Math.Abs(v - p.SpendingLimitUsd) > 1e-9) { p.SpendingLimitUsd = v; Changed(); }
                GUILayout.Label("0 = none · spent this session: $" + svc.SpentUsd(p.Id).ToString("0.####", CultureInfo.InvariantCulture), Styles.Small);
            });

            // ---- test
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            GUI.enabled = _tester == null || _tester.Finished;
            if (GUILayout.Button("Test connection", GUILayout.Width(150), GUILayout.Height(28)))
            {
                KerbintelligenceAddon.SaveSettings();
                _dirty = false;
                _tester = new ConnectionTester(svc, p);
                _tester.Run();
            }
            GUI.enabled = true;
            GUILayout.FlexibleSpace();
            if (!_confirmDelete) { if (GUILayout.Button("Delete profile", GUILayout.Width(110))) _confirmDelete = true; }
            else
            {
                if (GUILayout.Button("Really delete", GUILayout.Width(100)))
                {
                    S.Profiles.Remove(p);
                    var keys = new List<LlmPurpose>(S.PurposeProfile.Keys);
                    foreach (var k in keys) if (S.PurposeProfile[k] == p.Id) S.PurposeProfile.Remove(k);
                    _selectedId = null;
                    _confirmDelete = false;
                    Changed();
                    return;
                }
                if (GUILayout.Button("Cancel", GUILayout.Width(60))) _confirmDelete = false;
            }
            GUILayout.EndHorizontal();
            if (_tester != null)
            {
                foreach (var step in _tester.Steps)
                {
                    GUIStyle st = step.Status == TestStepStatus.Passed ? Styles.Good : step.Status == TestStepStatus.Failed ? Styles.Error :
                                  step.Status == TestStepStatus.Warning ? Styles.Warn : Styles.Small;
                    string icon = step.Status == TestStepStatus.Passed ? "[OK]" : step.Status == TestStepStatus.Failed ? "[FAIL]" : step.Status == TestStepStatus.Warning ? "[!]" : "[...]";
                    GUILayout.Label(icon + " " + step.Name + (step.Detail.Length > 0 ? ": " + step.Detail : ""), st);
                }
                if (_tester.Finished)
                    GUILayout.Label(_tester.Succeeded ? "Connection works. Characters will use this model." : "Connection test failed - see the step above and the Diagnostics window.",
                        _tester.Succeeded ? Styles.Good : Styles.Error);
            }
        }

        private void DrawOptions()
        {
            var o = SettingsStore.Options;
            _optScroll = GUILayout.BeginScrollView(_optScroll);

            GUILayout.Label("Interface", Styles.Header);
            Row("UI scale", () =>
            {
                float v = GUILayout.HorizontalSlider(o.UiScale, 0.8f, 1.6f, GUILayout.Width(220));
                v = Mathf.Round(v * 20f) / 20f;
                if (Math.Abs(v - o.UiScale) > 0.001f) { o.UiScale = v; Changed(); }
                GUILayout.Label((o.UiScale * 100).ToString("0") + "%", GUILayout.Width(60));
            });

            GUILayout.Space(8);
            GUILayout.Label("Cost and context", Styles.Header);
            Row("Reply length", () => { var v = Ui.EnumButtons(o.Length, ResponseLength.Brief, ResponseLength.Normal, ResponseLength.Detailed); if (v != o.Length) { o.Length = v; Changed(); } });
            Row("Briefing budget", () =>
            {
                int v = Mathf.RoundToInt(GUILayout.HorizontalSlider(o.ContextBudgetChars, 2000, 20000, GUILayout.Width(220)) / 500f) * 500;
                if (v != o.ContextBudgetChars) { o.ContextBudgetChars = v; Changed(); }
                GUILayout.Label(o.ContextBudgetChars + " chars (~" + (o.ContextBudgetChars / 4) + " tokens) of live data per message", Styles.Dim);
            });
            Row("Recent messages sent", () =>
            {
                int v = Mathf.RoundToInt(GUILayout.HorizontalSlider(o.RecentTurnsSent, 2, 30, GUILayout.Width(220)));
                if (v != o.RecentTurnsSent) { o.RecentTurnsSent = v; Changed(); }
                GUILayout.Label(o.RecentTurnsSent + " (older ones are summarised)", Styles.Dim);
            });
            GUILayout.Label("Stable instructions are sent first so providers can cache them; live data goes last. Max tokens, reasoning effort and spending caps are per provider profile.", Styles.Dim);

            GUILayout.Space(8);
            GUILayout.Label("Meetings (group chats)", Styles.Header);
            Row("Default mode", () => { var v = Ui.EnumButtons(o.GroupDefaultMode, GroupMode.Moderated, GroupMode.Economical, GroupMode.Independent); if (v != o.GroupDefaultMode) { o.GroupDefaultMode = v; Changed(); } });
            Row("Moderated: replies per topic", () =>
            {
                int v = Mathf.RoundToInt(GUILayout.HorizontalSlider(o.ModeratedMaxTurns, 2, 12, GUILayout.Width(220)));
                if (v != o.ModeratedMaxTurns) { o.ModeratedMaxTurns = v; Changed(); }
                GUILayout.Label(o.ModeratedMaxTurns + " (then the floor returns to you)", Styles.Dim);
            });
            bool llmNom = GUILayout.Toggle(o.ModeratedLlmNomination, " Moderated: let the model pick who answers your messages (one small extra request each; off = local scoring)");
            if (llmNom != o.ModeratedLlmNomination) { o.ModeratedLlmNomination = llmNom; Changed(); }
            Row("Max replies per message", () =>
            {
                int v = Mathf.RoundToInt(GUILayout.HorizontalSlider(o.GroupMaxResponders, 1, 6, GUILayout.Width(220)));
                if (v != o.GroupMaxResponders) { o.GroupMaxResponders = v; Changed(); }
                GUILayout.Label(o.GroupMaxResponders.ToString(), GUILayout.Width(30));
            });
            Row("Rounds per Continue", () =>
            {
                int v = Mathf.RoundToInt(GUILayout.HorizontalSlider(o.GroupMaxContinueRounds, 1, 3, GUILayout.Width(220)));
                if (v != o.GroupMaxContinueRounds) { o.GroupMaxContinueRounds = v; Changed(); }
                GUILayout.Label(o.GroupMaxContinueRounds.ToString(), GUILayout.Width(30));
            });
            GUILayout.Label("Moderated (default): one person at a time; you approve each speaker, so skipped people cost nothing. Economical voices all responders in one request; Independent sends one request per responder.", Styles.Dim);

            GUILayout.Space(8);
            GUILayout.Label("Proactive communications", Styles.Header);
            bool en = GUILayout.Toggle(o.CommsEnabled, " Let personnel and astronauts request conversations (off by default)");
            if (en != o.CommsEnabled) { o.CommsEnabled = en; Changed(); }
            GUILayout.Label("Triggers are evaluated locally from real game state; nothing is sent to a model until you accept a call.", Styles.Dim);
            GUI.enabled = o.CommsEnabled;
            Row("Chattiness", () =>
            {
                float v = Mathf.Round(GUILayout.HorizontalSlider(o.CommsChattiness, 0f, 3f, GUILayout.Width(220)) * 10f) / 10f;
                if (Math.Abs(v - o.CommsChattiness) > 0.001f) { o.CommsChattiness = v; Changed(); }
                GUILayout.Label("×" + o.CommsChattiness.ToString("0.0"), GUILayout.Width(50));
            });
            Row("Per-character cooldown", () =>
            {
                float v = Mathf.Round(GUILayout.HorizontalSlider(o.CommsCharacterCooldownMinutes, 5, 240, GUILayout.Width(220)) / 5f) * 5f;
                if (Math.Abs(v - o.CommsCharacterCooldownMinutes) > 0.001f) { o.CommsCharacterCooldownMinutes = v; Changed(); }
                GUILayout.Label(o.CommsCharacterCooldownMinutes.ToString("0") + " min (real time)", Styles.Dim);
            });
            Row("Global cooldown", () =>
            {
                float v = Mathf.Round(GUILayout.HorizontalSlider(o.CommsGlobalCooldownMinutes, 0, 60, GUILayout.Width(220)));
                if (Math.Abs(v - o.CommsGlobalCooldownMinutes) > 0.001f) { o.CommsGlobalCooldownMinutes = v; Changed(); }
                GUILayout.Label(o.CommsGlobalCooldownMinutes.ToString("0") + " min between any two non-critical calls", Styles.Dim);
            });
            Row("Max pending requests", () =>
            {
                int v = Mathf.RoundToInt(GUILayout.HorizontalSlider(o.CommsMaxPending, 1, 15, GUILayout.Width(220)));
                if (v != o.CommsMaxPending) { o.CommsMaxPending = v; Changed(); }
                GUILayout.Label(o.CommsMaxPending.ToString(), GUILayout.Width(30));
            });
            Row("Quiet above warp", () =>
            {
                float v = Mathf.Round(GUILayout.HorizontalSlider(o.CommsWarpSuppressAbove, 1, 1000, GUILayout.Width(220)));
                if (Math.Abs(v - o.CommsWarpSuppressAbove) > 0.001f) { o.CommsWarpSuppressAbove = v; Changed(); }
                GUILayout.Label("×" + o.CommsWarpSuppressAbove.ToString("0") + " (only critical calls above this)", Styles.Dim);
            });
            bool cas = GUILayout.Toggle(o.CommsCasualChats, " Allow occasional casual chats");
            if (cas != o.CommsCasualChats) { o.CommsCasualChats = cas; Changed(); }
            GUI.enabled = true;

            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            GUILayout.Label(_dirty ? "Unsaved changes" : "All changes saved", _dirty ? Styles.Warn : Styles.Dim);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Save", GUILayout.Width(90))) { KerbintelligenceAddon.SaveSettings(); _dirty = false; }
            GUILayout.EndHorizontal();
        }

        private void FetchModels(ProviderProfile p)
        {
            _fetching = true;
            _modelsStatus = "Fetching model list...";
            KerbintelligenceAddon.Instance.Llm.FetchModels(p, (list, err) =>
            {
                _fetching = false;
                if (list == null) _modelsStatus = "Error: " + (err != null ? err.DiagnosticSummary() : "unknown");
                else _modelsStatus = list.Count + " models available. Click one to select it.";
            });
        }

        private void DrawPurposes()
        {
            GUILayout.Label("Which profile does what", Styles.Bold);
            GUILayout.Label("Use an inexpensive model for dialogue and a stronger one for strategy if you like.", Styles.Small);
            foreach (LlmPurpose pu in Enum.GetValues(typeof(LlmPurpose)))
            {
                var current = S.ForPurpose(pu);
                Row(pu.ToString(), () =>
                {
                    if (GUILayout.Button(current != null ? current.DisplayName + " (" + (string.IsNullOrEmpty(current.Model) ? "no model" : current.Model) + ")" : "none"))
                    {
                        if (S.Profiles.Count == 0) return;
                        int idx = current == null ? -1 : S.Profiles.IndexOf(current);
                        S.PurposeProfile[pu] = S.Profiles[(idx + 1) % S.Profiles.Count].Id;
                        Changed();
                    }
                });
            }
            GUILayout.Label("Strategy is reserved for upcoming mission-planning features; Summarization condenses long conversations into memory.", Styles.Small);
        }

        private static void Row(string label, Action body)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(150));
            body();
            GUILayout.EndHorizontal();
        }
    }
}

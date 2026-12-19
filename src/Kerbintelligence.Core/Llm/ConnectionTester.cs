using System;
using System.Collections.Generic;
using System.Globalization;
using Kerbintelligence.Core.Json;
using Kerbintelligence.Core.Llm.Providers;

namespace Kerbintelligence.Core.Llm
{
    public enum TestStepStatus { Running, Passed, Warning, Failed, Skipped }

    public sealed class TestStep
    {
        public string Name;
        public TestStepStatus Status;
        public string Detail = "";
    }

    /// <summary>
    /// Real end-to-end connection test for one profile:
    /// configuration → key check (where the provider has one) → model catalogue → a real completion
    /// with the selected model, verifying that a final answer (not just reasoning) comes back.
    /// </summary>
    public sealed class ConnectionTester
    {
        private readonly LlmService _svc;
        private readonly ProviderProfile _profile;
        public readonly List<TestStep> Steps = new List<TestStep>();
        public bool Finished { get; private set; }
        public bool Succeeded { get; private set; }
        public event Action Changed;

        public ConnectionTester(LlmService svc, ProviderProfile profile)
        {
            _svc = svc;
            _profile = profile.Clone(); // test exactly what was configured at click time
            _profile.Id = profile.Id;
        }

        private TestStep Begin(string name)
        {
            var s = new TestStep { Name = name, Status = TestStepStatus.Running };
            Steps.Add(s);
            Raise();
            return s;
        }

        private void Raise() { var c = Changed; if (c != null) c(); }

        private void Finish(bool ok)
        {
            Finished = true;
            Succeeded = ok;
            Raise();
        }

        public void Run()
        {
            var cfg = Begin("Configuration");
            string err = LlmService.ValidateProfile(_profile);
            if (err != null) { cfg.Status = TestStepStatus.Failed; cfg.Detail = err; Finish(false); return; }
            cfg.Status = TestStepStatus.Passed;
            cfg.Detail = _profile.Type + " · " + _profile.BaseUrl + " · model " + _profile.Model;
            Raise();
            KeyCheck();
        }

        private void KeyCheck()
        {
            string key, err;
            ApiKeyResolver.TryResolve(_profile, out key, out err);
            var adapter = ProviderAdapters.For(_profile.Type);
            var spec = adapter.BuildAuthCheck(_profile, key);
            if (spec == null) { ModelCheck(); return; }

            var step = Begin("API key");
            _svc.SubmitRaw(_profile, spec, "test:key", resp =>
            {
                if (resp.TransportError != null || resp.StatusCode < 200 || resp.StatusCode >= 300)
                {
                    var f = AdapterUtil.HttpFailure(resp, spec.Url);
                    step.Status = TestStepStatus.Failed;
                    step.Detail = f.DiagnosticSummary();
                    Finish(false);
                    return;
                }
                step.Status = TestStepStatus.Passed;
                JsonValue j;
                string perr;
                if (JsonParser.TryParse(resp.Body, out j, out perr))
                {
                    var d = j["data"];
                    string label = d["label"].AsString ?? "key";
                    var remaining = d["limit_remaining"];
                    var usage = d["usage"];
                    step.Detail = "Authenticated (" + label + ")" +
                        (usage.Type == JsonType.Number ? ", usage $" + usage.AsNumber().ToString("0.####", CultureInfo.InvariantCulture) : "") +
                        (remaining.Type == JsonType.Number ? ", limit remaining $" + remaining.AsNumber().ToString("0.##", CultureInfo.InvariantCulture) : ", no key limit");
                }
                else step.Detail = "Authenticated.";
                Raise();
                ModelCheck();
            });
        }

        private void ModelCheck()
        {
            var step = Begin("Model catalogue");
            _svc.FetchModels(_profile, (list, error) =>
            {
                if (list == null)
                {
                    // Some custom servers have no /models endpoint; that alone is not fatal.
                    bool fatal = error != null && (error.Error == LlmErrorKind.Authentication || error.Error == LlmErrorKind.Network || error.Error == LlmErrorKind.Timeout);
                    step.Status = fatal ? TestStepStatus.Failed : TestStepStatus.Warning;
                    step.Detail = error != null ? error.DiagnosticSummary() : "No model list.";
                    if (fatal) { Finish(false); return; }
                }
                else
                {
                    ModelInfo found = null;
                    foreach (var m in list) if (string.Equals(m.Id, _profile.Model, StringComparison.OrdinalIgnoreCase)) found = m;
                    if (found == null)
                    {
                        step.Status = TestStepStatus.Warning;
                        step.Detail = list.Count + " models available, but '" + _profile.Model + "' is not among them. Check the identifier.";
                    }
                    else
                    {
                        step.Status = TestStepStatus.Passed;
                        step.Detail = "'" + found.Id + "' found among " + list.Count + " models. " + string.Join(" ", Capabilities.Describe(_profile, found).ToArray());
                    }
                }
                Raise();
                Completion();
            });
        }

        private void Completion()
        {
            var step = Begin("Test completion");
            var req = new ChatRequest
            {
                Tag = "test:chat",
                SystemPrompt = "You are a connectivity check. Answer with exactly one word.",
                Messages = { new ChatMessage("user", "Reply with exactly the word READY.") },
            };
            _svc.SubmitTo(_profile, req, res =>
            {
                if (!res.Success)
                {
                    step.Status = TestStepStatus.Failed;
                    step.Detail = res.DiagnosticSummary();
                    Finish(false);
                    return;
                }
                bool exact = res.Text.Trim().TrimEnd('.', '!').Equals("READY", StringComparison.OrdinalIgnoreCase);
                step.Status = exact ? TestStepStatus.Passed : TestStepStatus.Warning;
                step.Detail = "Final answer: \"" + Short(res.Text) + "\"" +
                              (exact ? "" : " (unexpected wording, but a final answer was received)") +
                              " · " + res.LatencySeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s" +
                              " · tokens in/out " + res.Usage.PromptTokens + "/" + res.Usage.CompletionTokens +
                              (res.Usage.ReasoningTokens > 0 ? " (reasoning " + res.Usage.ReasoningTokens + ")" : "") +
                              (string.IsNullOrEmpty(res.Reasoning) ? "" : " · reasoning returned separately and hidden (" + res.Reasoning.Length + " chars)") +
                              (res.EstimatedCostUsd > 0 ? " · $" + res.EstimatedCostUsd.ToString("0.######", CultureInfo.InvariantCulture) : "");
                Finish(true);
            });
        }

        private static string Short(string s)
        {
            s = (s ?? "").Replace('\n', ' ');
            return s.Length > 80 ? s.Substring(0, 80) + "…" : s;
        }
    }
}

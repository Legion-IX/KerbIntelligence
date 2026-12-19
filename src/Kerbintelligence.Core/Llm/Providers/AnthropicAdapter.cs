using System;
using System.Collections.Generic;
using System.Text;
using Kerbintelligence.Core.Json;

namespace Kerbintelligence.Core.Llm.Providers
{
    /// <summary>Anthropic Messages API (POST /v1/messages).</summary>
    public sealed class AnthropicAdapter : IProviderAdapter
    {
        public const string ApiVersion = "2023-06-01";

        private static void AddHeaders(HttpRequestSpec spec, string apiKey)
        {
            if (!string.IsNullOrEmpty(apiKey)) spec.Headers["x-api-key"] = apiKey;
            spec.Headers["anthropic-version"] = ApiVersion;
        }

        public HttpRequestSpec BuildChat(ProviderProfile p, ChatRequest r, string apiKey, ModelInfo modelInfo)
        {
            var spec = new HttpRequestSpec { Method = "POST", Url = AdapterUtil.JoinUrl(p.BaseUrl, "/messages"), TimeoutSeconds = p.TimeoutSeconds };
            AddHeaders(spec, apiKey);
            spec.Headers["Content-Type"] = "application/json";

            var body = JsonValue.NewObject();
            body.Set("model", p.Model);
            int maxTokens = r.MaxTokensOverride ?? p.MaxResponseTokens;

            if (!string.IsNullOrEmpty(r.SystemPrompt))
            {
                if (r.CachePrefix)
                    body.Set("system", JsonValue.NewArray().Add(JsonValue.NewObject().Set("type", "text").Set("text", r.SystemPrompt)
                        .Set("cache_control", JsonValue.NewObject().Set("type", "ephemeral"))));
                else body.Set("system", r.SystemPrompt);
            }
            var msgs = JsonValue.NewArray();
            foreach (var m in AdapterUtil.Normalize(r.Messages))
                msgs.Add(JsonValue.NewObject().Set("role", m.Role).Set("content", m.Content));
            body.Set("messages", msgs);

            bool thinking = WantsThinking(p);
            if (thinking)
            {
                if (Capabilities.AnthropicStyle(p.Model) == AnthropicThinkingStyle.Adaptive)
                {
                    body.Set("thinking", JsonValue.NewObject().Set("type", "adaptive"));
                    string effort = AnthropicEffort(p.Effort);
                    if (effort != null) body.Set("output_config", JsonValue.NewObject().Set("effort", effort));
                }
                else
                {
                    int budget = Math.Max(1024, p.ThinkingBudgetTokens);
                    if (maxTokens <= budget) maxTokens = budget + Math.Max(512, p.MaxResponseTokens);
                    body.Set("thinking", JsonValue.NewObject().Set("type", "enabled").Set("budget_tokens", budget));
                }
            }
            else if (p.Temperature.HasValue)
            {
                // Temperature is only sent without thinking; thinking requires the default temperature.
                body.Set("temperature", Math.Max(0, Math.Min(1, p.Temperature.Value)));
            }
            body.Set("max_tokens", maxTokens);
            spec.Body = body.ToString();
            return spec;
        }

        private static bool WantsThinking(ProviderProfile p)
        {
            if (p.Thinking == ThinkingMode.Off || p.Effort == ReasoningEffort.None) return false;
            if (p.Thinking == ThinkingMode.On) return true;
            return p.Effort != ReasoningEffort.Default; // Auto: only when an effort was chosen
        }

        private static string AnthropicEffort(ReasoningEffort e)
        {
            switch (e)
            {
                case ReasoningEffort.Minimal:
                case ReasoningEffort.Low: return "low";
                case ReasoningEffort.Medium: return "medium";
                case ReasoningEffort.High: return "high";
                default: return null;
            }
        }

        public LlmResult ParseChat(ProviderProfile p, HttpResponseSpec r)
        {
            string endpoint = AdapterUtil.JoinUrl(p.BaseUrl, "/messages");
            if (r.TransportError != null || r.StatusCode < 200 || r.StatusCode >= 300)
            {
                var f = AdapterUtil.HttpFailure(r, endpoint);
                if (r.StatusCode == 529) f.Error = LlmErrorKind.ServerError; // overloaded
                return f;
            }
            JsonValue j;
            LlmResult err;
            if (!AdapterUtil.TryParseBody(r, endpoint, out j, out err)) return err;

            var res = new LlmResult { HttpStatus = r.StatusCode, Endpoint = endpoint };
            if (!j["content"].IsArray)
            {
                var fail = LlmResult.Fail(LlmErrorKind.ParseFailure, "Response contained no 'content' array. Body starts: " + AdapterUtil.Truncate(r.Body, 200));
                fail.HttpStatus = r.StatusCode; fail.Endpoint = endpoint;
                return fail;
            }
            var text = new StringBuilder();
            var reasoning = new StringBuilder();
            foreach (var block in j["content"].Items)
            {
                string type = block["type"].AsString ?? "";
                if (type == "text") text.Append(block["text"].AsString ?? "");
                else if (type == "thinking") reasoning.Append(block["thinking"].AsString ?? "").Append('\n');
                // redacted_thinking and tool blocks are ignored
            }
            var split = ReasoningSeparator.SplitContent(text.ToString());
            res.Text = split.Final;
            res.Reasoning = (reasoning.ToString() + split.Reasoning).Trim();
            res.FinishReason = j["stop_reason"].AsString ?? "";
            res.ModelReported = j["model"].AsString ?? "";
            res.Usage.PromptTokens = (int)j["usage"]["input_tokens"].AsNumber(0);
            res.Usage.CompletionTokens = (int)j["usage"]["output_tokens"].AsNumber(0);
            res.Usage.CachedPromptTokens = (int)j["usage"]["cache_read_input_tokens"].AsNumber(0);

            if (res.FinishReason == "refusal" && string.IsNullOrEmpty(res.Text))
            {
                res.Success = false;
                res.Error = LlmErrorKind.ContentFiltered;
                res.ErrorMessage = "The model declined to respond (stop_reason: refusal).";
                return res;
            }
            return AdapterUtil.Classify(res);
        }

        public HttpRequestSpec BuildListModels(ProviderProfile p, string apiKey)
        {
            var spec = new HttpRequestSpec { Method = "GET", Url = AdapterUtil.JoinUrl(p.BaseUrl, "/models?limit=1000"), TimeoutSeconds = Math.Min(p.TimeoutSeconds, 45) };
            AddHeaders(spec, apiKey);
            return spec;
        }

        public List<ModelInfo> ParseListModels(ProviderProfile p, HttpResponseSpec r, out LlmResult error)
        {
            string endpoint = AdapterUtil.JoinUrl(p.BaseUrl, "/models");
            error = null;
            if (r.TransportError != null || r.StatusCode < 200 || r.StatusCode >= 300) { error = AdapterUtil.HttpFailure(r, endpoint); return null; }
            JsonValue j;
            if (!AdapterUtil.TryParseBody(r, endpoint, out j, out error)) return null;
            var list = new List<ModelInfo>();
            foreach (var m in j["data"].Items)
            {
                var id = m["id"].AsString;
                if (string.IsNullOrEmpty(id)) continue;
                list.Add(new ModelInfo { Id = id, Name = m["display_name"].AsString ?? "", SupportsReasoning = true });
            }
            return list;
        }

        public HttpRequestSpec BuildAuthCheck(ProviderProfile p, string apiKey) { return null; }
    }
}

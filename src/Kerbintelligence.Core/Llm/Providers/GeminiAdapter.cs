using System;
using System.Collections.Generic;
using System.Text;
using Kerbintelligence.Core.Json;

namespace Kerbintelligence.Core.Llm.Providers
{
    /// <summary>Google Gemini generateContent API.</summary>
    public sealed class GeminiAdapter : IProviderAdapter
    {
        private static string ModelPath(string model)
        {
            model = (model ?? "").Trim();
            return model.StartsWith("models/") ? model : "models/" + model;
        }

        private static void AddKey(HttpRequestSpec spec, string apiKey)
        {
            if (!string.IsNullOrEmpty(apiKey)) spec.Headers["x-goog-api-key"] = apiKey;
        }

        public HttpRequestSpec BuildChat(ProviderProfile p, ChatRequest r, string apiKey, ModelInfo modelInfo)
        {
            var spec = new HttpRequestSpec
            {
                Method = "POST",
                Url = AdapterUtil.JoinUrl(p.BaseUrl, "/" + ModelPath(p.Model) + ":generateContent"),
                TimeoutSeconds = p.TimeoutSeconds
            };
            AddKey(spec, apiKey);
            spec.Headers["Content-Type"] = "application/json";

            var body = JsonValue.NewObject();
            if (!string.IsNullOrEmpty(r.SystemPrompt))
                body.Set("systemInstruction", JsonValue.NewObject().Set("parts", JsonValue.NewArray().Add(JsonValue.NewObject().Set("text", r.SystemPrompt))));

            var contents = JsonValue.NewArray();
            foreach (var m in AdapterUtil.Normalize(r.Messages))
                contents.Add(JsonValue.NewObject()
                    .Set("role", m.Role == "assistant" ? "model" : "user")
                    .Set("parts", JsonValue.NewArray().Add(JsonValue.NewObject().Set("text", m.Content))));
            body.Set("contents", contents);

            var gen = JsonValue.NewObject();
            if (p.Temperature.HasValue) gen.Set("temperature", p.Temperature.Value);
            gen.Set("maxOutputTokens", r.MaxTokensOverride ?? p.MaxResponseTokens);

            var thinking = JsonValue.NewObject().Set("includeThoughts", false);
            if (Capabilities.GeminiUsesThinkingLevel(p.Model))
            {
                string level = null;
                if (p.Thinking == ThinkingMode.Off || p.Effort == ReasoningEffort.None || p.Effort == ReasoningEffort.Minimal) level = "minimal";
                else if (p.Effort == ReasoningEffort.Low) level = "low";
                else if (p.Effort == ReasoningEffort.Medium) level = "medium";
                else if (p.Effort == ReasoningEffort.High) level = "high";
                if (level != null) thinking.Set("thinkingLevel", level);
            }
            else
            {
                int? budget = null;
                if (p.Thinking == ThinkingMode.Off || p.Effort == ReasoningEffort.None) budget = 0;
                else if (p.Effort == ReasoningEffort.Minimal || p.Effort == ReasoningEffort.Low) budget = 1024;
                else if (p.Effort == ReasoningEffort.Medium) budget = 4096;
                else if (p.Effort == ReasoningEffort.High) budget = 16384;
                else if (p.Thinking == ThinkingMode.On) budget = Math.Max(0, p.ThinkingBudgetTokens);
                if (budget.HasValue) thinking.Set("thinkingBudget", budget.Value);
            }
            gen.Set("thinkingConfig", thinking);
            body.Set("generationConfig", gen);

            spec.Body = body.ToString();
            return spec;
        }

        public LlmResult ParseChat(ProviderProfile p, HttpResponseSpec r)
        {
            string endpoint = AdapterUtil.JoinUrl(p.BaseUrl, "/" + ModelPath(p.Model) + ":generateContent");
            if (r.TransportError != null || r.StatusCode < 200 || r.StatusCode >= 300) return AdapterUtil.HttpFailure(r, endpoint);
            JsonValue j;
            LlmResult err;
            if (!AdapterUtil.TryParseBody(r, endpoint, out j, out err)) return err;

            var res = new LlmResult { HttpStatus = r.StatusCode, Endpoint = endpoint, ModelReported = j["modelVersion"].AsString ?? "" };
            var usage = j["usageMetadata"];
            res.Usage.PromptTokens = (int)usage["promptTokenCount"].AsNumber(0);
            res.Usage.CompletionTokens = (int)usage["candidatesTokenCount"].AsNumber(0);
            res.Usage.ReasoningTokens = (int)usage["thoughtsTokenCount"].AsNumber(0);
            res.Usage.CachedPromptTokens = (int)usage["cachedContentTokenCount"].AsNumber(0);

            var block = j["promptFeedback"]["blockReason"].AsString;
            var cands = j["candidates"];
            if (!cands.IsArray || cands.Count == 0)
            {
                if (!string.IsNullOrEmpty(block))
                {
                    res.Error = LlmErrorKind.ContentFiltered;
                    res.ErrorMessage = "Gemini blocked the prompt (" + block + ").";
                    return res;
                }
                var fail = LlmResult.Fail(LlmErrorKind.ParseFailure, "Response contained no candidates. Body starts: " + AdapterUtil.Truncate(r.Body, 200));
                fail.HttpStatus = r.StatusCode; fail.Endpoint = endpoint;
                return fail;
            }
            var c = cands[0];
            res.FinishReason = c["finishReason"].AsString ?? "";
            var text = new StringBuilder();
            var reasoning = new StringBuilder();
            foreach (var part in c["content"]["parts"].Items)
            {
                var t = part["text"].AsString;
                if (string.IsNullOrEmpty(t)) continue;
                if (part["thought"].AsBool(false)) reasoning.Append(t).Append('\n');
                else text.Append(t);
            }
            var split = ReasoningSeparator.SplitContent(text.ToString());
            res.Text = split.Final;
            res.Reasoning = (reasoning.ToString() + split.Reasoning).Trim();

            if (string.IsNullOrEmpty(res.Text) && (res.FinishReason == "SAFETY" || res.FinishReason == "PROHIBITED_CONTENT" || res.FinishReason == "BLOCKLIST" || res.FinishReason == "RECITATION"))
            {
                res.Error = LlmErrorKind.ContentFiltered;
                res.ErrorMessage = "Gemini stopped the response (" + res.FinishReason + ").";
                return res;
            }
            return AdapterUtil.Classify(res);
        }

        public HttpRequestSpec BuildListModels(ProviderProfile p, string apiKey)
        {
            var spec = new HttpRequestSpec { Method = "GET", Url = AdapterUtil.JoinUrl(p.BaseUrl, "/models?pageSize=1000"), TimeoutSeconds = Math.Min(p.TimeoutSeconds, 45) };
            AddKey(spec, apiKey);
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
            foreach (var m in j["models"].Items)
            {
                bool canGenerate = false;
                foreach (var meth in m["supportedGenerationMethods"].Items) if (meth.AsString == "generateContent") canGenerate = true;
                if (!canGenerate) continue;
                string id = m["name"].AsString ?? "";
                if (id.StartsWith("models/")) id = id.Substring(7);
                list.Add(new ModelInfo
                {
                    Id = id,
                    Name = m["displayName"].AsString ?? "",
                    ContextLength = (int)m["inputTokenLimit"].AsNumber(0),
                    SupportsReasoning = m["thinking"].Type == JsonType.Bool ? m["thinking"].AsBool() : (bool?)null,
                });
            }
            list.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public HttpRequestSpec BuildAuthCheck(ProviderProfile p, string apiKey) { return null; }
    }
}

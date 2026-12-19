using System;
using System.Collections.Generic;
using System.Text;
using Kerbintelligence.Core.Json;

namespace Kerbintelligence.Core.Llm.Providers
{
    /// <summary>
    /// Chat Completions API: OpenRouter, OpenAI, LM Studio, Ollama (/v1) and custom OpenAI-compatible servers.
    /// OpenRouter is handled explicitly (its reasoning object, attribution headers, key endpoint, pricing catalogue).
    /// </summary>
    public sealed class OpenAICompatibleAdapter : IProviderAdapter
    {
        public HttpRequestSpec BuildChat(ProviderProfile p, ChatRequest r, string apiKey, ModelInfo modelInfo)
        {
            var spec = new HttpRequestSpec
            {
                Method = "POST",
                Url = AdapterUtil.JoinUrl(p.BaseUrl, "/chat/completions"),
                TimeoutSeconds = p.TimeoutSeconds,
            };
            AddAuth(p, spec, apiKey);
            spec.Headers["Content-Type"] = "application/json";

            var body = JsonValue.NewObject();
            body.Set("model", p.Model);

            var msgs = JsonValue.NewArray();
            if (!string.IsNullOrEmpty(r.SystemPrompt))
            {
                if (r.CachePrefix && NeedsExplicitCacheMarkers(p))
                {
                    // OpenRouter passes cache_control through to Anthropic and Gemini models; other providers cache prefixes automatically.
                    var part = JsonValue.NewObject().Set("type", "text").Set("text", r.SystemPrompt)
                        .Set("cache_control", JsonValue.NewObject().Set("type", "ephemeral"));
                    msgs.Add(JsonValue.NewObject().Set("role", "system").Set("content", JsonValue.NewArray().Add(part)));
                }
                else msgs.Add(JsonValue.NewObject().Set("role", "system").Set("content", r.SystemPrompt));
            }
            foreach (var m in AdapterUtil.Normalize(r.Messages))
                msgs.Add(JsonValue.NewObject().Set("role", m.Role).Set("content", m.Content));
            body.Set("messages", msgs);

            int maxTokens = r.MaxTokensOverride ?? p.MaxResponseTokens;
            bool openAIReasoningModel = p.Type == ProviderType.OpenAI && Capabilities.IsOpenAIReasoningModel(p.Model);

            if (p.Type == ProviderType.OpenAI) body.Set("max_completion_tokens", maxTokens);
            else body.Set("max_tokens", maxTokens);

            // OpenAI reasoning models only accept the default temperature.
            if (p.Temperature.HasValue && !openAIReasoningModel)
                body.Set("temperature", p.Temperature.Value);

            body.Set("stream", false);
            ApplyReasoning(p, body, modelInfo);

            if (p.Type == ProviderType.OpenRouter)
                body.Set("usage", JsonValue.NewObject().Set("include", true));

            spec.Body = body.ToString();
            return spec;
        }

        public static bool NeedsExplicitCacheMarkers(ProviderProfile p)
        {
            if (p.Type != ProviderType.OpenRouter || string.IsNullOrEmpty(p.Model)) return false;
            return p.Model.StartsWith("anthropic/", StringComparison.OrdinalIgnoreCase) || p.Model.StartsWith("google/gemini", StringComparison.OrdinalIgnoreCase);
        }

        private static void ApplyReasoning(ProviderProfile p, JsonValue body, ModelInfo info)
        {
            string effort = AdapterUtil.EffortWord(p.Effort);
            if (p.Thinking == ThinkingMode.Off) effort = "none";

            if (p.Type == ProviderType.OpenRouter)
            {
                bool mandatory = info != null && info.ReasoningMandatory;
                bool supports = info == null || info.SupportsReasoning != false;
                if (!supports) return;
                var reasoning = JsonValue.NewObject();
                if (effort == "none")
                {
                    if (mandatory) return; // documented: models with mandatory reasoning reject effort "none"
                    reasoning.Set("effort", "none");
                }
                else if (effort != null) reasoning.Set("effort", effort);
                else if (p.Thinking == ThinkingMode.On) reasoning.Set("enabled", true);
                else return; // Auto + Default: model default
                body.Set("reasoning", reasoning);
                return;
            }

            // OpenAI, LM Studio, Ollama and most OpenAI-compatible servers use reasoning_effort.
            if (effort != null) body.Set("reasoning_effort", effort);
        }

        private static void AddAuth(ProviderProfile p, HttpRequestSpec spec, string apiKey)
        {
            if (!string.IsNullOrEmpty(apiKey)) spec.Headers["Authorization"] = "Bearer " + apiKey;
            if (p.Type == ProviderType.OpenRouter)
            {
                if (!string.IsNullOrEmpty(p.AppReferer)) spec.Headers["HTTP-Referer"] = p.AppReferer;
                if (!string.IsNullOrEmpty(p.AppTitle)) spec.Headers["X-Title"] = p.AppTitle;
            }
        }

        public LlmResult ParseChat(ProviderProfile p, HttpResponseSpec r)
        {
            string endpoint = AdapterUtil.JoinUrl(p.BaseUrl, "/chat/completions");
            if (r.TransportError != null || r.StatusCode < 200 || r.StatusCode >= 300)
                return AdapterUtil.HttpFailure(r, endpoint);

            JsonValue j;
            LlmResult err;
            if (!AdapterUtil.TryParseBody(r, endpoint, out j, out err)) return err;

            var res = new LlmResult { HttpStatus = r.StatusCode, Endpoint = endpoint };

            // OpenRouter can return HTTP 200 with an error object (e.g. upstream failure mid-request).
            if (j["error"].IsObject && j["choices"].Count == 0)
            {
                var fail = LlmResult.Fail(LlmErrorKind.ServerError, AdapterUtil.ExtractErrorMessage(r.Body));
                var code = j["error"]["code"].AsNumber(0);
                if (code == 401 || code == 403) fail.Error = LlmErrorKind.Authentication;
                else if (code == 402) fail.Error = LlmErrorKind.InsufficientCredit;
                else if (code == 429) fail.Error = LlmErrorKind.RateLimited;
                else if (code >= 400 && code < 500) fail.Error = LlmErrorKind.BadRequest;
                fail.HttpStatus = r.StatusCode;
                fail.Endpoint = endpoint;
                return fail;
            }

            var choices = j["choices"];
            if (!choices.IsArray || choices.Count == 0)
            {
                var fail = LlmResult.Fail(LlmErrorKind.ParseFailure, "Response contained no 'choices'. Body starts: " + AdapterUtil.Truncate(r.Body, 200));
                fail.HttpStatus = r.StatusCode;
                fail.Endpoint = endpoint;
                return fail;
            }

            var choice = choices[0];
            var msg = choice["message"];
            res.FinishReason = choice["finish_reason"].AsString ?? "";
            res.ModelReported = j["model"].AsString ?? "";

            string content = ReadContent(msg["content"]);
            var reasoning = new StringBuilder();
            AppendIf(reasoning, msg["reasoning"].AsString);          // OpenRouter, Ollama
            AppendIf(reasoning, msg["reasoning_content"].AsString);  // DeepSeek, LM Studio, vLLM
            if (reasoning.Length == 0 && msg["reasoning_details"].IsArray)
            {
                foreach (var d in msg["reasoning_details"].Items)
                {
                    AppendIf(reasoning, d["text"].AsString);
                    AppendIf(reasoning, d["summary"].AsString);
                }
            }

            var split = ReasoningSeparator.SplitContent(content);
            AppendIf(reasoning, split.Reasoning);
            res.Text = split.Final;
            res.Reasoning = reasoning.ToString().Trim();

            var usage = j["usage"];
            res.Usage.PromptTokens = (int)usage["prompt_tokens"].AsNumber(0);
            res.Usage.CompletionTokens = (int)usage["completion_tokens"].AsNumber(0);
            res.Usage.ReasoningTokens = (int)usage["completion_tokens_details"]["reasoning_tokens"].AsNumber(0);
            res.Usage.CachedPromptTokens = (int)usage["prompt_tokens_details"]["cached_tokens"].AsNumber(0);
            if (usage["cost"].Type == JsonType.Number) res.Usage.ReportedCostUsd = usage["cost"].AsNumber(0);

            string refusal = msg["refusal"].AsString;
            if (string.IsNullOrEmpty(res.Text) && !string.IsNullOrEmpty(refusal))
            {
                res.Success = false;
                res.Error = LlmErrorKind.ContentFiltered;
                res.ErrorMessage = "The model refused: " + refusal;
                return res;
            }
            if (res.FinishReason == "content_filter" && string.IsNullOrEmpty(res.Text))
            {
                res.Success = false;
                res.Error = LlmErrorKind.ContentFiltered;
                res.ErrorMessage = "The provider's content filter blocked the response.";
                return res;
            }
            return AdapterUtil.Classify(res);
        }

        private static string ReadContent(JsonValue content)
        {
            if (content.IsString) return content.AsString;
            if (content.IsArray)
            {
                var sb = new StringBuilder();
                foreach (var part in content.Items)
                {
                    string type = part["type"].AsString ?? "";
                    if (type == "reasoning" || type == "thinking") continue;
                    var t = part["text"].AsString;
                    if (!string.IsNullOrEmpty(t)) sb.Append(t);
                }
                return sb.ToString();
            }
            return "";
        }

        private static void AppendIf(StringBuilder sb, string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(s);
        }

        public HttpRequestSpec BuildListModels(ProviderProfile p, string apiKey)
        {
            var spec = new HttpRequestSpec { Method = "GET", Url = AdapterUtil.JoinUrl(p.BaseUrl, "/models"), TimeoutSeconds = Math.Min(p.TimeoutSeconds, 45) };
            AddAuth(p, spec, apiKey);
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
            var data = j["data"].IsArray ? j["data"] : (j["models"].IsArray ? j["models"] : j);
            foreach (var m in data.Items)
            {
                var info = new ModelInfo
                {
                    Id = m["id"].AsString ?? m["name"].AsString ?? m["model"].AsString ?? "",
                    Name = m["name"].AsString ?? "",
                    ContextLength = (int)m["context_length"].AsNumber(0),
                };
                if (string.IsNullOrEmpty(info.Id)) continue;
                // OpenRouter lists batch-only variants (":batch") that the chat endpoint rejects with 404.
                if (info.Id.EndsWith(":batch", StringComparison.OrdinalIgnoreCase)) continue;
                var pricing = m["pricing"];
                if (pricing.IsObject)
                {
                    double pp = pricing["prompt"].AsNumber(double.NaN), cp = pricing["completion"].AsNumber(double.NaN);
                    if (!double.IsNaN(pp) && pp >= 0) info.PromptPrice = pp;
                    if (!double.IsNaN(cp) && cp >= 0) info.CompletionPrice = cp;
                }
                if (m["supported_parameters"].IsArray)
                {
                    foreach (var sp in m["supported_parameters"].Items)
                        if (sp.AsString != null) info.SupportedParameters.Add(sp.AsString);
                    info.SupportsReasoning = info.SupportedParameters.Contains("reasoning") || info.SupportedParameters.Contains("include_reasoning");
                }
                var reasoning = m["reasoning"];
                if (reasoning.IsObject && reasoning["mandatory"].AsBool(false)) info.ReasoningMandatory = true;
                list.Add(info);
            }
            list.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public HttpRequestSpec BuildAuthCheck(ProviderProfile p, string apiKey)
        {
            if (p.Type != ProviderType.OpenRouter) return null;
            var spec = new HttpRequestSpec { Method = "GET", Url = AdapterUtil.JoinUrl(p.BaseUrl, "/key"), TimeoutSeconds = Math.Min(p.TimeoutSeconds, 30) };
            AddAuth(p, spec, apiKey);
            return spec;
        }
    }
}

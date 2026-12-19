using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kerbintelligence.Core.Json;

namespace Kerbintelligence.Core.Llm.Providers
{
    public interface IProviderAdapter
    {
        HttpRequestSpec BuildChat(ProviderProfile profile, ChatRequest request, string apiKey, ModelInfo modelInfo);
        LlmResult ParseChat(ProviderProfile profile, HttpResponseSpec response);
        HttpRequestSpec BuildListModels(ProviderProfile profile, string apiKey);
        List<ModelInfo> ParseListModels(ProviderProfile profile, HttpResponseSpec response, out LlmResult error);
        /// <summary>Lightweight authenticated call that validates the key without generating tokens; null if none.</summary>
        HttpRequestSpec BuildAuthCheck(ProviderProfile profile, string apiKey);
    }

    public static class ProviderAdapters
    {
        public static IProviderAdapter For(ProviderType type)
        {
            switch (type)
            {
                case ProviderType.Anthropic: return new AnthropicAdapter();
                case ProviderType.Gemini: return new GeminiAdapter();
                default: return new OpenAICompatibleAdapter();
            }
        }
    }

    internal static class AdapterUtil
    {
        public static string JoinUrl(string baseUrl, string path)
        {
            baseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
            if (!path.StartsWith("/")) path = "/" + path;
            return baseUrl + path;
        }

        /// <summary>Map an HTTP failure to an error result, extracting the provider's error message when present.</summary>
        public static LlmResult HttpFailure(HttpResponseSpec r, string endpoint)
        {
            LlmResult res;
            if (r.TransportError != null || r.StatusCode == 0)
            {
                res = LlmResult.Fail(r.TimedOut ? LlmErrorKind.Timeout : LlmErrorKind.Network,
                    r.TimedOut ? "Request timed out" : ("Connection failed: " + (r.TransportError ?? "no response")));
                res.Endpoint = endpoint;
                return res;
            }

            string providerMessage = ExtractErrorMessage(r.Body);
            LlmErrorKind kind;
            long s = r.StatusCode;
            if (s == 401 || s == 403) kind = LlmErrorKind.Authentication;
            else if (s == 402) kind = LlmErrorKind.InsufficientCredit;
            else if (s == 404) kind = LlmErrorKind.NotFound;
            else if (s == 408) kind = LlmErrorKind.Timeout;
            else if (s == 429) kind = LlmErrorKind.RateLimited;
            else if (s >= 500) kind = LlmErrorKind.ServerError;
            else kind = LlmErrorKind.BadRequest;

            string hint = "";
            switch (kind)
            {
                case LlmErrorKind.Authentication: hint = " — check the API key and that it is enabled for this provider."; break;
                case LlmErrorKind.InsufficientCredit: hint = " — the account or key has insufficient credit."; break;
                case LlmErrorKind.NotFound: hint = " — check the model identifier and base URL."; break;
                case LlmErrorKind.BadRequest: hint = " — the provider rejected a parameter; try Reasoning effort = Default or Thinking = Auto."; break;
            }
            res = LlmResult.Fail(kind, (string.IsNullOrEmpty(providerMessage) ? "HTTP " + s : providerMessage) + hint);
            res.HttpStatus = s;
            res.Endpoint = endpoint;
            return res;
        }

        public static string ExtractErrorMessage(string body)
        {
            if (string.IsNullOrEmpty(body)) return "";
            JsonValue j;
            string err;
            if (!JsonParser.TryParse(body, out j, out err)) return Truncate(body.Trim(), 300);
            var e = j["error"];
            if (e.IsString) return e.AsString;
            if (e.IsObject)
            {
                string msg = e["message"].AsString ?? "";
                // OpenRouter puts the upstream provider's message in metadata.raw.
                var raw = e["metadata"]["raw"];
                if (!raw.IsNull && raw.AsString != null && raw.AsString != msg) msg += " | upstream: " + Truncate(raw.AsString, 300);
                var code = e["code"].AsString ?? e["type"].AsString ?? e["status"].AsString;
                return string.IsNullOrEmpty(code) ? msg : msg + " [" + code + "]";
            }
            if (j["message"].IsString) return j["message"].AsString;
            if (j["detail"].IsString) return j["detail"].AsString;
            return Truncate(body.Trim(), 300);
        }

        public static string Truncate(string s, int n)
        {
            if (s == null) return "";
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        public static bool TryParseBody(HttpResponseSpec r, string endpoint, out JsonValue json, out LlmResult error)
        {
            string perr;
            if (!JsonParser.TryParse(r.Body ?? "", out json, out perr))
            {
                error = LlmResult.Fail(LlmErrorKind.ParseFailure, "Response was not valid JSON (" + perr + "). Body starts: " + Truncate(r.Body, 200));
                error.HttpStatus = r.StatusCode;
                error.Endpoint = endpoint;
                return false;
            }
            error = null;
            return true;
        }

        /// <summary>Common final classification once final text and reasoning have been extracted.</summary>
        public static LlmResult Classify(LlmResult res)
        {
            bool truncated = res.FinishReason == "length" || res.FinishReason == "max_tokens" || res.FinishReason == "MAX_TOKENS";
            if (!string.IsNullOrEmpty(res.Text))
            {
                res.Success = true;
                res.Error = LlmErrorKind.None;
                res.Truncated = truncated;
                return res;
            }
            res.Success = false;
            if (!string.IsNullOrEmpty(res.Reasoning))
            {
                res.Error = LlmErrorKind.ReasoningOnly;
                res.ErrorMessage = "The model returned reasoning but no final answer" +
                    (truncated ? " (it hit the token limit while thinking)" : "") +
                    ". Raise Max response tokens, lower Reasoning effort, or set Thinking = Off.";
            }
            else
            {
                res.Error = LlmErrorKind.EmptyResponse;
                res.ErrorMessage = truncated
                    ? "The token limit was reached before any answer was produced (hidden reasoning may have used it). Raise Max response tokens or lower Reasoning effort."
                    : "The model returned an empty answer (finish reason: " + (string.IsNullOrEmpty(res.FinishReason) ? "none" : res.FinishReason) + ").";
            }
            return res;
        }

        public static string EffortWord(ReasoningEffort e)
        {
            switch (e)
            {
                case ReasoningEffort.None: return "none";
                case ReasoningEffort.Minimal: return "minimal";
                case ReasoningEffort.Low: return "low";
                case ReasoningEffort.Medium: return "medium";
                case ReasoningEffort.High: return "high";
                default: return null;
            }
        }

        /// <summary>Merge consecutive same-role messages and drop empties (Anthropic/Gemini require alternation).</summary>
        public static List<ChatMessage> Normalize(List<ChatMessage> messages)
        {
            var list = new List<ChatMessage>();
            foreach (var m in messages)
            {
                if (m == null || string.IsNullOrEmpty(m.Content)) continue;
                string role = m.Role == "assistant" ? "assistant" : "user";
                if (list.Count > 0 && list[list.Count - 1].Role == role)
                    list[list.Count - 1] = new ChatMessage(role, list[list.Count - 1].Content + "\n\n" + m.Content);
                else list.Add(new ChatMessage(role, m.Content));
            }
            if (list.Count > 0 && list[0].Role != "user") list.Insert(0, new ChatMessage("user", "(conversation resumed)"));
            return list;
        }

        public static double ParsePrice(JsonValue v)
        {
            return v.AsNumber(double.NaN);
        }
    }
}

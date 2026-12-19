using System;
using System.Collections.Generic;
using System.Globalization;

namespace Kerbintelligence.Core.Llm
{
    public enum ProviderType { OpenRouter, OpenAI, Anthropic, Gemini, LMStudio, Ollama, CustomOpenAI }

    public enum ApiKeySource { None, Stored, EnvironmentVariable, File }

    /// <summary>Default = don't send any reasoning parameter; the model/provider default applies.</summary>
    public enum ReasoningEffort { Default, None, Minimal, Low, Medium, High }

    /// <summary>Auto = follow ReasoningEffort/provider defaults; Off = ask for no thinking where possible; On = request thinking.</summary>
    public enum ThinkingMode { Auto, Off, On }

    public enum LlmPurpose { Dialogue, Strategy, Summarization }

    public sealed class ProviderProfile
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string DisplayName = "New profile";
        public ProviderType Type = ProviderType.OpenRouter;
        public string BaseUrl = "";
        public string Model = "";

        public ApiKeySource KeySource = ApiKeySource.Stored;
        public string ApiKeyEnvVar = "";
        public string ApiKeyFile = "";
        /// <summary>Only populated in memory; persisted separately in secrets.cfg, never in saves or logs.</summary>
        [NonSerialized] public string StoredApiKey = "";

        public double? Temperature = 0.7;
        public int MaxResponseTokens = 4000;
        public ReasoningEffort Effort = ReasoningEffort.Default;
        public ThinkingMode Thinking = ThinkingMode.Auto;
        /// <summary>Thinking budget used by providers that take a token budget (Anthropic manual mode, Gemini 2.5).</summary>
        public int ThinkingBudgetTokens = 2048;

        public int TimeoutSeconds = 90;
        public int MaxRetries = 2;
        public double RetryBaseDelaySeconds = 2.0;

        /// <summary>USD cap for the current game session (0 = no cap). Enforced from reported usage cost or catalogue pricing.</summary>
        public double SpendingLimitUsd = 0;
        /// <summary>Requests per minute (0 = unlimited).</summary>
        public int MaxRequestsPerMinute = 20;

        // OpenRouter attribution headers (optional, documented by OpenRouter).
        public string AppReferer = "https://github.com/naraka/kerbintelligence";
        public string AppTitle = "Kerbintelligence (KSP)";

        public ProviderProfile Clone()
        {
            var p = (ProviderProfile)MemberwiseClone();
            return p;
        }

        public static string DefaultBaseUrl(ProviderType t)
        {
            switch (t)
            {
                case ProviderType.OpenRouter: return "https://openrouter.ai/api/v1";
                case ProviderType.OpenAI: return "https://api.openai.com/v1";
                case ProviderType.Anthropic: return "https://api.anthropic.com/v1";
                case ProviderType.Gemini: return "https://generativelanguage.googleapis.com/v1beta";
                case ProviderType.LMStudio: return "http://localhost:1234/v1";
                case ProviderType.Ollama: return "http://localhost:11434/v1";
                default: return "http://localhost:8080/v1";
            }
        }

        public static string DefaultEnvVar(ProviderType t)
        {
            switch (t)
            {
                case ProviderType.OpenRouter: return "OPENROUTER_API_KEY";
                case ProviderType.OpenAI: return "OPENAI_API_KEY";
                case ProviderType.Anthropic: return "ANTHROPIC_API_KEY";
                case ProviderType.Gemini: return "GEMINI_API_KEY";
                default: return "";
            }
        }

        public static bool RequiresKey(ProviderType t)
        {
            return t == ProviderType.OpenRouter || t == ProviderType.OpenAI || t == ProviderType.Anthropic || t == ProviderType.Gemini;
        }

        public static ProviderProfile CreateDefault(ProviderType t)
        {
            var p = new ProviderProfile
            {
                Type = t,
                DisplayName = t.ToString(),
                BaseUrl = DefaultBaseUrl(t),
                ApiKeyEnvVar = DefaultEnvVar(t),
                KeySource = RequiresKey(t) ? ApiKeySource.Stored : ApiKeySource.None,
            };
            if (t == ProviderType.LMStudio || t == ProviderType.Ollama) p.MaxRequestsPerMinute = 0;
            return p;
        }
    }

    public sealed class ChatMessage
    {
        public string Role; // "user" | "assistant"
        public string Content;
        public ChatMessage(string role, string content) { Role = role; Content = content; }
    }

    public sealed class ChatRequest
    {
        public LlmPurpose Purpose = LlmPurpose.Dialogue;
        /// <summary>
        /// Stable instructions (identity, rules). Kept byte-identical between turns so providers can cache it.
        /// Live game data goes into the final user message instead, after the cacheable prefix.
        /// </summary>
        public string SystemPrompt = "";
        /// <summary>Ask providers that need explicit markers (Anthropic, OpenRouter→Anthropic/Gemini) to cache the stable prefix.</summary>
        public bool CachePrefix = true;
        public List<ChatMessage> Messages = new List<ChatMessage>();
        public int? MaxTokensOverride;
        /// <summary>Free-form tag for logs, e.g. "chat:gene".</summary>
        public string Tag = "";
    }

    public sealed class HttpRequestSpec
    {
        public string Method = "POST";
        public string Url;
        public Dictionary<string, string> Headers = new Dictionary<string, string>();
        public string Body; // null for GET
        public int TimeoutSeconds = 60;
    }

    public sealed class HttpResponseSpec
    {
        public long StatusCode;        // 0 when the request never got an HTTP response
        public string Body = "";
        public string TransportError;  // DNS/TLS/connection/timeout description, null if an HTTP response arrived
        public bool TimedOut;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Header(string name)
        {
            string v;
            return Headers != null && Headers.TryGetValue(name, out v) ? v : null;
        }
    }

    public enum LlmErrorKind
    {
        None,
        Configuration,      // missing key/model/url
        Network,            // DNS, TLS, refused
        Timeout,
        Authentication,     // 401/403
        NotFound,           // 404 (bad model id or base URL)
        BadRequest,         // 400/422 (unsupported parameter etc.)
        RateLimited,        // 429 from provider
        InsufficientCredit, // 402
        ServerError,        // 5xx
        ParseFailure,       // body not understood
        ReasoningOnly,      // only reasoning came back, no final answer
        EmptyResponse,      // nothing usable
        ContentFiltered,
        LocalRateLimit,     // our own limiter refused
        SpendingLimit,      // our own spending cap refused
        Cancelled,
    }

    public sealed class TokenUsage
    {
        public int PromptTokens;
        public int CompletionTokens;
        public int ReasoningTokens;
        /// <summary>Prompt tokens served from the provider's cache, when reported.</summary>
        public int CachedPromptTokens;
        /// <summary>Cost in USD if the provider reported it (OpenRouter does), otherwise null.</summary>
        public double? ReportedCostUsd;
    }

    public sealed class LlmResult
    {
        public bool Success;
        /// <summary>Final answer text only. Never contains reasoning.</summary>
        public string Text = "";
        /// <summary>Reasoning/thinking text, kept only for diagnostics. Must never be shown as dialogue.</summary>
        public string Reasoning = "";
        public string FinishReason = "";
        public string ModelReported = "";
        public TokenUsage Usage = new TokenUsage();

        /// <summary>A final answer arrived but the provider stopped at the token limit, so it is incomplete.</summary>
        public bool Truncated;

        public LlmErrorKind Error = LlmErrorKind.None;
        public string ErrorMessage = "";
        public long HttpStatus;
        public string Endpoint = "";
        public int Attempts;
        public double LatencySeconds;
        public double EstimatedCostUsd;

        public static LlmResult Fail(LlmErrorKind kind, string message)
        {
            return new LlmResult { Success = false, Error = kind, ErrorMessage = message };
        }

        public bool IsRetryable
        {
            get
            {
                return Error == LlmErrorKind.Network || Error == LlmErrorKind.Timeout ||
                       Error == LlmErrorKind.RateLimited || Error == LlmErrorKind.ServerError;
            }
        }

        public string DiagnosticSummary()
        {
            if (Success) return "OK (" + HttpStatus + ") " + Endpoint;
            return Error + (HttpStatus > 0 ? " (HTTP " + HttpStatus.ToString(CultureInfo.InvariantCulture) + ")" : "") +
                   ": " + ErrorMessage + (string.IsNullOrEmpty(Endpoint) ? "" : " — " + Endpoint);
        }
    }

    public sealed class ModelInfo
    {
        public string Id = "";
        public string Name = "";
        public int ContextLength;
        /// <summary>USD per token, if the catalogue reports it.</summary>
        public double? PromptPrice;
        public double? CompletionPrice;
        public bool? SupportsReasoning;
        public bool ReasoningMandatory;
        public List<string> SupportedParameters = new List<string>();

        public override string ToString() { return string.IsNullOrEmpty(Name) || Name == Id ? Id : Id + " — " + Name; }

        public string PriceLabel()
        {
            if (PromptPrice == null || CompletionPrice == null) return "";
            if (PromptPrice == 0 && CompletionPrice == 0) return "free";
            return "$" + (PromptPrice.Value * 1e6).ToString("0.##", CultureInfo.InvariantCulture) + "/$" +
                   (CompletionPrice.Value * 1e6).ToString("0.##", CultureInfo.InvariantCulture) + " per M tok";
        }
    }
}

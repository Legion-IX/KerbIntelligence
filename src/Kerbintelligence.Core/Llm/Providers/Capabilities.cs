using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Kerbintelligence.Core.Llm.Providers
{
    public enum AnthropicThinkingStyle { Manual, Adaptive }

    /// <summary>
    /// Provider/model capability detection. Uses catalogue data where the provider publishes it (OpenRouter
    /// supported_parameters / reasoning.mandatory) and model-ID rules where it does not.
    /// </summary>
    public static class Capabilities
    {
        private static readonly Regex OpenAIReasoning = new Regex(@"^(o\d|gpt-5|gpt-oss)", RegexOptions.IgnoreCase);
        private static readonly Regex ClaudeVersion = new Regex(@"claude-(?:(?:opus|sonnet|haiku|fable|mythos)-(\d+)(?:[-.](\d{1,2}))?(?![0-9])|(\d+)[-.](\d)-(?:opus|sonnet|haiku))", RegexOptions.IgnoreCase);
        private static readonly Regex GeminiVersion = new Regex(@"gemini-(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase);

        public static bool IsOpenAIReasoningModel(string model)
        {
            if (string.IsNullOrEmpty(model)) return false;
            string id = model.Contains("/") ? model.Substring(model.LastIndexOf('/') + 1) : model;
            if (id.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase) && id.IndexOf("chat", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return OpenAIReasoning.IsMatch(id);
        }

        /// <summary>
        /// Anthropic: Claude 4.6 and later use adaptive thinking ("enabled" is rejected from 4.7 on and deprecated on 4.6);
        /// earlier models require manual budget_tokens.
        /// </summary>
        public static AnthropicThinkingStyle AnthropicStyle(string model)
        {
            if (string.IsNullOrEmpty(model)) return AnthropicThinkingStyle.Adaptive;
            var m = ClaudeVersion.Match(model);
            if (!m.Success) return AnthropicThinkingStyle.Adaptive; // unknown/new naming: assume current API
            int major, minor = 0;
            if (m.Groups[1].Success)
            {
                major = int.Parse(m.Groups[1].Value);
                if (m.Groups[2].Success) minor = int.Parse(m.Groups[2].Value);
            }
            else
            {
                major = int.Parse(m.Groups[3].Value); // legacy claude-3-7-sonnet
                minor = int.Parse(m.Groups[4].Value);
            }
            if (major > 4) return AnthropicThinkingStyle.Adaptive;
            if (major == 4 && minor >= 6) return AnthropicThinkingStyle.Adaptive;
            return AnthropicThinkingStyle.Manual;
        }

        /// <summary>Gemini 3 and later take thinkingLevel; Gemini 2.5 takes thinkingBudget.</summary>
        public static bool GeminiUsesThinkingLevel(string model)
        {
            var m = GeminiVersion.Match(model ?? "");
            if (!m.Success) return true;
            return int.Parse(m.Groups[1].Value) >= 3;
        }

        public static List<string> Describe(ProviderProfile p, ModelInfo info)
        {
            var lines = new List<string>();
            switch (p.Type)
            {
                case ProviderType.OpenRouter:
                    if (info == null) lines.Add("Model not found in the OpenRouter catalogue yet — fetch models to detect capabilities.");
                    else
                    {
                        lines.Add(info.SupportsReasoning == true ? "Reasoning: supported (reasoning.effort sent when set)." :
                                  info.SupportsReasoning == false ? "Reasoning: not supported by this model; reasoning settings are ignored." :
                                  "Reasoning: unknown.");
                        if (info.ReasoningMandatory) lines.Add("Reasoning is mandatory for this model; it cannot be disabled.");
                        if (info.ContextLength > 0) lines.Add("Context window: " + info.ContextLength + " tokens.");
                        var price = info.PriceLabel();
                        if (price.Length > 0) lines.Add("Price: " + price + ".");
                    }
                    break;
                case ProviderType.OpenAI:
                    lines.Add(IsOpenAIReasoningModel(p.Model)
                        ? "Reasoning model: temperature is not sent; reasoning_effort sent when set; reasoning text is not returned."
                        : "Non-reasoning model: temperature is sent; reasoning_effort only if you set it.");
                    break;
                case ProviderType.Anthropic:
                    lines.Add(AnthropicStyle(p.Model) == AnthropicThinkingStyle.Adaptive
                        ? "Thinking: adaptive (effort via output_config). Thinking blocks are hidden from dialogue."
                        : "Thinking: manual budget_tokens (min 1024). Thinking blocks are hidden from dialogue.");
                    break;
                case ProviderType.Gemini:
                    lines.Add(GeminiUsesThinkingLevel(p.Model)
                        ? "Thinking: thinkingLevel (minimal/low/medium/high); thought parts are filtered out."
                        : "Thinking: thinkingBudget (0 disables where the model allows); thought parts are filtered out.");
                    break;
                default:
                    lines.Add("OpenAI-compatible local/custom server. <think> blocks and reasoning fields are separated from dialogue.");
                    break;
            }
            return lines;
        }
    }
}

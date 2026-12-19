using System.Collections.Generic;
using Kerbintelligence.Core.Json;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Llm.Providers;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Core.Tests
{
    public static class ProviderTests
    {
        private static ChatRequest Req()
        {
            return new ChatRequest { SystemPrompt = "sys", Messages = { new ChatMessage("user", "hello") }, Tag = "t" };
        }

        private static ProviderProfile OR(string model = "deepseek/deepseek-r1")
        {
            var p = ProviderProfile.CreateDefault(ProviderType.OpenRouter);
            p.Model = model;
            p.StoredApiKey = "sk-or-v1-abcdefghijklmnopqrstuvwxyz0123456789";
            return p;
        }

        private static HttpResponseSpec Ok(string body) { return new HttpResponseSpec { StatusCode = 200, Body = body }; }

        [Test] public static void Json_RoundTrip()
        {
            var j = JsonParser.Parse("{\"a\":[1,2.5,\"x\\n\\u00e9\",true,null],\"b\":{\"c\":-3e2}}");
            Assert.Equal(2.5, j["a"][1].AsNumber());
            Assert.Equal("x\né", j["a"][2].AsString);
            Assert.Equal(-300.0, j["b"]["c"].AsNumber());
            Assert.True(j["missing"]["deeper"].IsNull);
            var again = JsonParser.Parse(j.ToString());
            Assert.Equal(j.ToString(), again.ToString());
        }

        [Test] public static void Json_RejectsGarbage()
        {
            JsonValue v; string err;
            Assert.False(JsonParser.TryParse("<html>502 Bad Gateway</html>", out v, out err));
            Assert.False(JsonParser.TryParse("{\"a\":1", out v, out err));
        }

        [Test] public static void Reasoning_ThinkTagsStripped()
        {
            var s = ReasoningSeparator.SplitContent("<think>Let me compute orbits...</think>\n\nWe should fly the Mun contract first.");
            Assert.Equal("We should fly the Mun contract first.", s.Final);
            Assert.Contains("compute orbits", s.Reasoning);
        }

        [Test] public static void Reasoning_UnterminatedThinkIsNotDialogue()
        {
            var s = ReasoningSeparator.SplitContent("<think>Okay the director wants... I should consider");
            Assert.Equal("", s.Final);
            Assert.Contains("director wants", s.Reasoning);
        }

        [Test] public static void Reasoning_CloseTagOnly()
        {
            var s = ReasoningSeparator.SplitContent("planning the reply</think>Good morning, Director.");
            Assert.Equal("Good morning, Director.", s.Final);
        }

        [Test] public static void OpenRouter_BuildsFirstClassRequest()
        {
            var p = OR();
            p.Effort = ReasoningEffort.Low;
            var spec = new OpenAICompatibleAdapter().BuildChat(p, Req(), p.StoredApiKey, null);
            Assert.Equal("https://openrouter.ai/api/v1/chat/completions", spec.Url);
            Assert.Equal("Bearer " + p.StoredApiKey, spec.Headers["Authorization"]);
            Assert.True(spec.Headers.ContainsKey("X-Title") && spec.Headers.ContainsKey("HTTP-Referer"));
            var body = JsonParser.Parse(spec.Body);
            Assert.Equal("low", body["reasoning"]["effort"].AsString);
            Assert.Equal("system", body["messages"][0]["role"].AsString);
            Assert.True(body["usage"]["include"].AsBool());
            Assert.NotContains(p.StoredApiKey, spec.Body, "key must not be in body");
        }

        [Test] public static void OpenRouter_DisableReasoning_RespectsMandatory()
        {
            var p = OR();
            p.Thinking = ThinkingMode.Off;
            var a = new OpenAICompatibleAdapter();
            var body = JsonParser.Parse(a.BuildChat(p, Req(), "k", new ModelInfo { Id = p.Model, SupportsReasoning = true }).Body);
            Assert.Equal("none", body["reasoning"]["effort"].AsString);
            body = JsonParser.Parse(a.BuildChat(p, Req(), "k", new ModelInfo { Id = p.Model, SupportsReasoning = true, ReasoningMandatory = true }).Body);
            Assert.True(body["reasoning"].IsNull, "mandatory reasoning models must not receive effort none");
        }

        [Test] public static void OpenRouter_ParsesFinalSeparateFromReasoning()
        {
            var body = "{\"id\":\"gen-1\",\"model\":\"deepseek/deepseek-r1\",\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"Director, I'd take the Mun flyby contract.\",\"reasoning\":\"The user is asking about contracts. I should...\",\"reasoning_details\":[{\"type\":\"reasoning.text\",\"text\":\"The user is asking...\"}]}}],\"usage\":{\"prompt_tokens\":900,\"completion_tokens\":300,\"completion_tokens_details\":{\"reasoning_tokens\":250},\"cost\":0.00123}}";
            var r = new OpenAICompatibleAdapter().ParseChat(OR(), Ok(body));
            Assert.True(r.Success);
            Assert.Equal("Director, I'd take the Mun flyby contract.", r.Text);
            Assert.NotContains("The user is asking", r.Text);
            Assert.Contains("The user is asking", r.Reasoning);
            Assert.Equal(250, r.Usage.ReasoningTokens);
            Assert.Equal(0.00123, r.Usage.ReportedCostUsd.Value);
        }

        [Test] public static void OpenRouter_ReasoningOnlyIsAnError()
        {
            var body = "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"role\":\"assistant\",\"content\":\"\",\"reasoning\":\"Thinking about the Mun...\"}}],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":4000}}";
            var r = new OpenAICompatibleAdapter().ParseChat(OR(), Ok(body));
            Assert.False(r.Success);
            Assert.Equal(LlmErrorKind.ReasoningOnly, r.Error);
            Assert.Equal("", r.Text);
            Assert.Contains("token limit", r.ErrorMessage);
        }

        [Test] public static void OpenRouter_NullContentLengthIsEmptyError()
        {
            var body = "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"role\":\"assistant\",\"content\":null}}]}";
            var r = new OpenAICompatibleAdapter().ParseChat(OR(), Ok(body));
            Assert.Equal(LlmErrorKind.EmptyResponse, r.Error);
        }

        [Test] public static void OpenRouter_ErrorInsideHttp200()
        {
            var body = "{\"error\":{\"code\":502,\"message\":\"Provider returned error\",\"metadata\":{\"raw\":\"upstream exploded\"}}}";
            var r = new OpenAICompatibleAdapter().ParseChat(OR(), Ok(body));
            Assert.False(r.Success);
            Assert.Equal(LlmErrorKind.ServerError, r.Error);
            Assert.Contains("upstream exploded", r.ErrorMessage);
        }

        [Test] public static void OpenRouter_Http401Mapped()
        {
            var r = new OpenAICompatibleAdapter().ParseChat(OR(), new HttpResponseSpec { StatusCode = 401, Body = "{\"error\":{\"code\":401,\"message\":\"No auth credentials found\"}}" });
            Assert.Equal(LlmErrorKind.Authentication, r.Error);
            Assert.Contains("No auth credentials found", r.ErrorMessage);
            Assert.Equal(401L, r.HttpStatus);
            Assert.Contains("/chat/completions", r.Endpoint);
        }

        [Test] public static void OpenRouter_HtmlBodyIsParseFailure()
        {
            var r = new OpenAICompatibleAdapter().ParseChat(OR(), Ok("<html>gateway</html>"));
            Assert.Equal(LlmErrorKind.ParseFailure, r.Error);
        }

        [Test] public static void OpenRouter_ModelCatalogue()
        {
            var body = "{\"data\":[{\"id\":\"openai/gpt-5-mini\",\"name\":\"GPT-5 Mini\",\"context_length\":400000,\"pricing\":{\"prompt\":\"0.00000025\",\"completion\":\"0.000002\"},\"supported_parameters\":[\"reasoning\",\"max_tokens\"],\"reasoning\":{\"mandatory\":true}},{\"id\":\"meta-llama/llama-3.3-70b-instruct\",\"name\":\"Llama\",\"pricing\":{\"prompt\":\"0\",\"completion\":\"0\"},\"supported_parameters\":[\"max_tokens\"]}]}";
            LlmResult err;
            var list = new OpenAICompatibleAdapter().ParseListModels(OR(), Ok(body), out err);
            Assert.Equal(2, list.Count);
            Assert.True(list[1].ReasoningMandatory && list[1].SupportsReasoning == true);
            Assert.Equal(0.00000025, list[1].PromptPrice.Value);
            Assert.True(list[0].SupportsReasoning == false);
            Assert.Equal("free", list[0].PriceLabel());
        }

        [Test] public static void OpenAI_ReasoningModelParams()
        {
            var p = ProviderProfile.CreateDefault(ProviderType.OpenAI);
            p.Model = "gpt-5-mini";
            p.Effort = ReasoningEffort.Minimal;
            var body = JsonParser.Parse(new OpenAICompatibleAdapter().BuildChat(p, Req(), "sk-x", null).Body);
            Assert.True(body["max_completion_tokens"].AsNumber() > 0);
            Assert.True(body["max_tokens"].IsNull);
            Assert.True(body["temperature"].IsNull, "temperature not sent to reasoning models");
            Assert.Equal("minimal", body["reasoning_effort"].AsString);
            p.Model = "gpt-4.1";
            body = JsonParser.Parse(new OpenAICompatibleAdapter().BuildChat(p, Req(), "sk-x", null).Body);
            Assert.False(body["temperature"].IsNull);
        }

        [Test] public static void Local_ThinkTagsInContent()
        {
            var p = ProviderProfile.CreateDefault(ProviderType.LMStudio);
            p.Model = "qwen3-8b";
            var body = "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"<think>\\nhmm\\n</think>\\n\\nAll systems nominal, Director.\"}}]}";
            var r = new OpenAICompatibleAdapter().ParseChat(p, Ok(body));
            Assert.True(r.Success);
            Assert.Equal("All systems nominal, Director.", r.Text);
            var spec = new OpenAICompatibleAdapter().BuildChat(p, Req(), "", null);
            Assert.False(spec.Headers.ContainsKey("Authorization"), "no auth header without key");
            Assert.Equal("http://localhost:1234/v1/chat/completions", spec.Url);
        }

        [Test] public static void Ollama_ReasoningField()
        {
            var p = ProviderProfile.CreateDefault(ProviderType.Ollama);
            p.Model = "gpt-oss:20b";
            var body = "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"Fuel is at 40%.\",\"reasoning\":\"check resources\"}}]}";
            var r = new OpenAICompatibleAdapter().ParseChat(p, Ok(body));
            Assert.Equal("Fuel is at 40%.", r.Text);
            Assert.Equal("check resources", r.Reasoning);
        }

        [Test] public static void Anthropic_AdaptiveVsManual()
        {
            Assert.Equal(AnthropicThinkingStyle.Adaptive, Capabilities.AnthropicStyle("claude-opus-5-5"));
            Assert.Equal(AnthropicThinkingStyle.Adaptive, Capabilities.AnthropicStyle("claude-sonnet-4-6"));
            Assert.Equal(AnthropicThinkingStyle.Manual, Capabilities.AnthropicStyle("claude-sonnet-4-5"));
            Assert.Equal(AnthropicThinkingStyle.Manual, Capabilities.AnthropicStyle("claude-sonnet-4-20250514"));
            Assert.Equal(AnthropicThinkingStyle.Manual, Capabilities.AnthropicStyle("claude-3-7-sonnet-20250219"));
            Assert.Equal(AnthropicThinkingStyle.Adaptive, Capabilities.AnthropicStyle("claude-fable-5-2"));

            var p = ProviderProfile.CreateDefault(ProviderType.Anthropic);
            p.Model = "claude-sonnet-4-5"; p.Thinking = ThinkingMode.On; p.ThinkingBudgetTokens = 3000; p.MaxResponseTokens = 1000;
            var spec = new AnthropicAdapter().BuildChat(p, Req(), "sk-ant-xyz", null);
            var body = JsonParser.Parse(spec.Body);
            Assert.Equal("enabled", body["thinking"]["type"].AsString);
            Assert.True(body["max_tokens"].AsNumber() > body["thinking"]["budget_tokens"].AsNumber(), "max_tokens must exceed budget");
            Assert.True(body["temperature"].IsNull);
            Assert.Equal("2023-06-01", spec.Headers["anthropic-version"]);
            Assert.Equal("sk-ant-xyz", spec.Headers["x-api-key"]);
            Assert.Equal("sys", body["system"][0]["text"].AsString);
            Assert.Equal("ephemeral", body["system"][0]["cache_control"]["type"].AsString);

            p.Model = "claude-opus-5-5"; p.Effort = ReasoningEffort.High;
            body = JsonParser.Parse(new AnthropicAdapter().BuildChat(p, Req(), "k", null).Body);
            Assert.Equal("adaptive", body["thinking"]["type"].AsString);
            Assert.Equal("high", body["output_config"]["effort"].AsString);

            p.Thinking = ThinkingMode.Off;
            body = JsonParser.Parse(new AnthropicAdapter().BuildChat(p, Req(), "k", null).Body);
            Assert.True(body["thinking"].IsNull);
        }

        [Test] public static void Anthropic_ThinkingBlocksHidden()
        {
            var p = ProviderProfile.CreateDefault(ProviderType.Anthropic); p.Model = "claude-opus-5-5";
            var body = "{\"type\":\"message\",\"model\":\"claude-opus-5-5\",\"stop_reason\":\"end_turn\",\"content\":[{\"type\":\"thinking\",\"thinking\":\"secret plan\",\"signature\":\"x\"},{\"type\":\"text\",\"text\":\"We launch at dawn.\"}],\"usage\":{\"input_tokens\":10,\"output_tokens\":20}}";
            var r = new AnthropicAdapter().ParseChat(p, Ok(body));
            Assert.True(r.Success);
            Assert.Equal("We launch at dawn.", r.Text);
            Assert.Equal("secret plan", r.Reasoning);
            var onlyThinking = "{\"stop_reason\":\"max_tokens\",\"content\":[{\"type\":\"thinking\",\"thinking\":\"still thinking\"}]}";
            Assert.Equal(LlmErrorKind.ReasoningOnly, new AnthropicAdapter().ParseChat(p, Ok(onlyThinking)).Error);
        }

        [Test] public static void Gemini_ThoughtPartsFiltered()
        {
            var p = ProviderProfile.CreateDefault(ProviderType.Gemini); p.Model = "gemini-3.5-flash"; p.Effort = ReasoningEffort.Low;
            var spec = new GeminiAdapter().BuildChat(p, Req(), "AIzaXXXXXXXXXXXXXXXXXXXXXXXXX", null);
            Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash:generateContent", spec.Url);
            var body = JsonParser.Parse(spec.Body);
            Assert.Equal("low", body["generationConfig"]["thinkingConfig"]["thinkingLevel"].AsString);
            Assert.False(body["generationConfig"]["thinkingConfig"]["includeThoughts"].AsBool(true));
            Assert.Equal("sys", body["systemInstruction"]["parts"][0]["text"].AsString);

            p.Model = "gemini-2.5-flash"; p.Thinking = ThinkingMode.Off;
            body = JsonParser.Parse(new GeminiAdapter().BuildChat(p, Req(), "k", null).Body);
            Assert.Equal(0.0, body["generationConfig"]["thinkingConfig"]["thinkingBudget"].AsNumber(-1));

            var resp = "{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"role\":\"model\",\"parts\":[{\"text\":\"pondering\",\"thought\":true},{\"text\":\"Minmus first.\"}]}}],\"usageMetadata\":{\"promptTokenCount\":5,\"candidatesTokenCount\":3,\"thoughtsTokenCount\":40}}";
            var r = new GeminiAdapter().ParseChat(p, Ok(resp));
            Assert.Equal("Minmus first.", r.Text);
            Assert.Equal(40, r.Usage.ReasoningTokens);

            var onlyThought = "{\"candidates\":[{\"finishReason\":\"MAX_TOKENS\",\"content\":{\"parts\":[{\"text\":\"pondering\",\"thought\":true}]}}]}";
            Assert.Equal(LlmErrorKind.ReasoningOnly, new GeminiAdapter().ParseChat(p, Ok(onlyThought)).Error);
        }

        [Test] public static void Redactor_RemovesKeys()
        {
            var sink = new CaptureSink();
            Log.AddSink(sink);
            SecretRedactor.Register("my-custom-local-key-123456");
            Log.Error("T", "auth failed with sk-or-v1-0123456789abcdef0123456789abcdef and my-custom-local-key-123456 and Bearer abcdefghijklmnop123");
            Log.RemoveSink(sink);
            var line = sink.Lines[sink.Lines.Count - 1];
            Assert.NotContains("0123456789abcdef0123456789abcdef", line);
            Assert.NotContains("my-custom-local-key-123456", line);
            Assert.NotContains("abcdefghijklmnop123", line);
        }

        [Test] public static void Capabilities_OpenAIDetection()
        {
            Assert.True(Capabilities.IsOpenAIReasoningModel("o3-mini"));
            Assert.True(Capabilities.IsOpenAIReasoningModel("gpt-5"));
            Assert.False(Capabilities.IsOpenAIReasoningModel("gpt-5-chat-latest"));
            Assert.False(Capabilities.IsOpenAIReasoningModel("gpt-4o"));
            Assert.True(Capabilities.GeminiUsesThinkingLevel("gemini-3.5-flash"));
            Assert.False(Capabilities.GeminiUsesThinkingLevel("gemini-2.5-pro"));
        }
    }
}

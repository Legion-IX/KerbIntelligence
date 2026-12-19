using System;
using System.Globalization;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core.Llm
{
    /// <summary>
    /// LlmSettings ⇄ DataNode. API keys are written to a separate SECRETS node (separate file),
    /// so the settings file can be shared for troubleshooting without leaking keys.
    /// </summary>
    public static class SettingsSerializer
    {
        public const int Version = 1;

        public static DataNode Save(LlmSettings s)
        {
            var root = new DataNode("KERBINTELLIGENCE_SETTINGS");
            root.Add("version", Version);
            foreach (var kv in s.PurposeProfile)
                root.AddNode("PURPOSE").Add("purpose", kv.Key.ToString()).Add("profile", kv.Value);
            foreach (var p in s.Profiles)
            {
                var n = root.AddNode("PROFILE");
                n.Add("id", p.Id);
                n.Add("name", p.DisplayName);
                n.Add("type", p.Type.ToString());
                n.Add("baseUrl", p.BaseUrl);
                n.Add("model", p.Model);
                n.Add("keySource", p.KeySource.ToString());
                n.Add("keyEnvVar", p.ApiKeyEnvVar);
                n.Add("keyFile", p.ApiKeyFile);
                n.Add("temperature", p.Temperature.HasValue ? p.Temperature.Value.ToString("R", CultureInfo.InvariantCulture) : "");
                n.Add("maxTokens", p.MaxResponseTokens);
                n.Add("effort", p.Effort.ToString());
                n.Add("thinking", p.Thinking.ToString());
                n.Add("thinkingBudget", p.ThinkingBudgetTokens);
                n.Add("timeout", p.TimeoutSeconds);
                n.Add("maxRetries", p.MaxRetries);
                n.Add("retryDelay", p.RetryBaseDelaySeconds);
                n.Add("spendingLimit", p.SpendingLimitUsd);
                n.Add("rpm", p.MaxRequestsPerMinute);
                n.Add("appReferer", p.AppReferer);
                n.Add("appTitle", p.AppTitle);
            }
            return root;
        }

        public static DataNode SaveSecrets(LlmSettings s)
        {
            var root = new DataNode("KERBINTELLIGENCE_SECRETS");
            foreach (var p in s.Profiles)
                if (p.KeySource == ApiKeySource.Stored && !string.IsNullOrEmpty(p.StoredApiKey))
                    root.AddNode("KEY").Add("profile", p.Id).Add("value", p.StoredApiKey);
            return root;
        }

        public static LlmSettings Load(DataNode root, DataNode secrets)
        {
            var s = new LlmSettings();
            if (root == null) return s;
            foreach (var n in root.GetNodes("PROFILE"))
            {
                var p = new ProviderProfile
                {
                    Id = n.Get("id") ?? Guid.NewGuid().ToString("N").Substring(0, 8),
                    DisplayName = n.Get("name", "Profile"),
                    Type = E(n.Get("type"), ProviderType.OpenRouter),
                    BaseUrl = n.Get("baseUrl", ""),
                    Model = n.Get("model", ""),
                    KeySource = E(n.Get("keySource"), ApiKeySource.Stored),
                    ApiKeyEnvVar = n.Get("keyEnvVar", ""),
                    ApiKeyFile = n.Get("keyFile", ""),
                    MaxResponseTokens = n.GetInt("maxTokens", 4000),
                    Effort = E(n.Get("effort"), ReasoningEffort.Default),
                    Thinking = E(n.Get("thinking"), ThinkingMode.Auto),
                    ThinkingBudgetTokens = n.GetInt("thinkingBudget", 2048),
                    TimeoutSeconds = n.GetInt("timeout", 90),
                    MaxRetries = n.GetInt("maxRetries", 2),
                    RetryBaseDelaySeconds = n.GetDouble("retryDelay", 2),
                    SpendingLimitUsd = n.GetDouble("spendingLimit", 0),
                    MaxRequestsPerMinute = n.GetInt("rpm", 20),
                    AppReferer = n.Get("appReferer", ""),
                    AppTitle = n.Get("appTitle", ""),
                };
                double t;
                var ts = n.Get("temperature", "");
                p.Temperature = double.TryParse(ts, NumberStyles.Float, CultureInfo.InvariantCulture, out t) ? t : (double?)null;
                if (string.IsNullOrEmpty(p.BaseUrl)) p.BaseUrl = ProviderProfile.DefaultBaseUrl(p.Type);
                s.Profiles.Add(p);
            }
            foreach (var n in root.GetNodes("PURPOSE"))
            {
                LlmPurpose purpose;
                if (Enum.TryParse(n.Get("purpose", ""), out purpose)) s.PurposeProfile[purpose] = n.Get("profile", "");
            }
            if (secrets != null)
            {
                foreach (var k in secrets.GetNodes("KEY"))
                {
                    var p = s.Find(k.Get("profile", ""));
                    if (p != null) p.StoredApiKey = k.Get("value", "");
                }
            }
            return s;
        }

        /// <summary>First-run defaults: one OpenRouter profile used for every purpose.</summary>
        public static LlmSettings CreateDefault()
        {
            var s = new LlmSettings();
            var or = ProviderProfile.CreateDefault(ProviderType.OpenRouter);
            or.DisplayName = "OpenRouter";
            or.MaxResponseTokens = 4000;
            s.Profiles.Add(or);
            s.PurposeProfile[LlmPurpose.Dialogue] = or.Id;
            s.PurposeProfile[LlmPurpose.Strategy] = or.Id;
            s.PurposeProfile[LlmPurpose.Summarization] = or.Id;
            return s;
        }

        private static T E<T>(string v, T fallback) where T : struct
        {
            T r;
            return v != null && Enum.TryParse(v, true, out r) ? r : fallback;
        }
    }
}

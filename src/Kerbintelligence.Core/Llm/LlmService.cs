using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Kerbintelligence.Core.Llm.Providers;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Core.Llm
{
    public interface IHttpOperation { void Abort(); }

    /// <summary>
    /// Asynchronous HTTP transport. <paramref name="onComplete"/> may be invoked on any thread;
    /// LlmService marshals results back to the thread that calls <see cref="LlmService.Tick"/>.
    /// </summary>
    public interface IHttpTransport
    {
        IHttpOperation Send(HttpRequestSpec request, Action<HttpResponseSpec> onComplete);
    }

    public sealed class LlmSettings
    {
        public List<ProviderProfile> Profiles = new List<ProviderProfile>();
        public Dictionary<LlmPurpose, string> PurposeProfile = new Dictionary<LlmPurpose, string>();

        public ProviderProfile Find(string id)
        {
            foreach (var p in Profiles) if (p.Id == id) return p;
            return null;
        }

        /// <summary>Profile assigned to a purpose, falling back to the Dialogue profile, then the first profile.</summary>
        public ProviderProfile ForPurpose(LlmPurpose purpose)
        {
            string id;
            ProviderProfile p = null;
            if (PurposeProfile.TryGetValue(purpose, out id)) p = Find(id);
            if (p == null && purpose != LlmPurpose.Dialogue && PurposeProfile.TryGetValue(LlmPurpose.Dialogue, out id)) p = Find(id);
            if (p == null && Profiles.Count > 0) p = Profiles[0];
            return p;
        }
    }

    public static class ApiKeyResolver
    {
        public static bool TryResolve(ProviderProfile p, out string key, out string error)
        {
            key = null;
            error = null;
            try
            {
                switch (p.KeySource)
                {
                    case ApiKeySource.None:
                        key = "";
                        break;
                    case ApiKeySource.Stored:
                        key = (p.StoredApiKey ?? "").Trim();
                        if (key.Length == 0) error = "No API key entered for profile '" + p.DisplayName + "'. Paste it in Provider Settings.";
                        break;
                    case ApiKeySource.EnvironmentVariable:
                        if (string.IsNullOrEmpty(p.ApiKeyEnvVar)) { error = "Environment variable name is empty."; break; }
                        key = Environment.GetEnvironmentVariable(p.ApiKeyEnvVar);
                        if (string.IsNullOrEmpty(key))
                        {
                            // KSP launched from a launcher often doesn't inherit freshly set user variables.
                            try { key = Environment.GetEnvironmentVariable(p.ApiKeyEnvVar, EnvironmentVariableTarget.User); } catch { }
                        }
                        if (string.IsNullOrEmpty(key))
                        {
                            try { key = Environment.GetEnvironmentVariable(p.ApiKeyEnvVar, EnvironmentVariableTarget.Machine); } catch { }
                        }
                        key = (key ?? "").Trim();
                        if (key.Length == 0) error = "Environment variable " + p.ApiKeyEnvVar + " is not set (restart KSP and its launcher after setting it).";
                        break;
                    case ApiKeySource.File:
                        if (string.IsNullOrEmpty(p.ApiKeyFile) || !File.Exists(p.ApiKeyFile)) { error = "API key file not found: " + p.ApiKeyFile; break; }
                        foreach (var line in File.ReadAllLines(p.ApiKeyFile))
                        {
                            var t = line.Trim();
                            if (t.Length > 0 && !t.StartsWith("#")) { key = t; break; }
                        }
                        if (string.IsNullOrEmpty(key)) error = "API key file is empty: " + p.ApiKeyFile;
                        break;
                }
            }
            catch (Exception e)
            {
                error = "Could not read API key: " + e.Message;
            }
            if (error == null && ProviderProfile.RequiresKey(p.Type) && string.IsNullOrEmpty(key))
                error = "This provider requires an API key.";
            if (error == null) SecretRedactor.Register(key);
            return error == null;
        }
    }

    public sealed class LlmCallRecord
    {
        public DateTime TimeUtc;
        public string Tag;
        public string Profile;
        public string Model;
        public string Endpoint;
        public long Status;
        public double LatencySeconds;
        public int Attempts;
        public int PromptTokens, CompletionTokens, ReasoningTokens, CachedTokens;
        public bool Truncated;
        public double CostUsd;
        public bool CostKnown;
        public bool Success;
        public string Error;
        /// <summary>Truncated reasoning, for the diagnostic console only.</summary>
        public string ReasoningPreview;
    }

    /// <summary>
    /// Request queue with per-profile rate limiting, spending caps, retries and timeouts.
    /// All callbacks fire inside <see cref="Tick"/>, i.e. on the caller's (Unity main) thread.
    /// </summary>
    public sealed class LlmService
    {
        private sealed class Job
        {
            public int Id;
            public ProviderProfile Profile;
            public ChatRequest Chat;
            public HttpRequestSpec Raw;       // for non-chat calls (model list, key check)
            public Action<LlmResult> OnChat;
            public Action<HttpResponseSpec> OnRaw;
            public int Attempts;
            public double NotBefore;
            public double FirstSubmit;
            public double SentAt;
            public IHttpOperation Op;
            public string Tag;
            public bool Cancelled;
        }

        private readonly IHttpTransport _transport;
        private readonly IClock _clock;
        private readonly List<Job> _pending = new List<Job>();
        private readonly List<Job> _inFlight = new List<Job>();
        private readonly Queue<KeyValuePair<Job, HttpResponseSpec>> _completed = new Queue<KeyValuePair<Job, HttpResponseSpec>>();
        private readonly object _completedGate = new object();
        private readonly Dictionary<string, List<double>> _requestTimes = new Dictionary<string, List<double>>();
        private readonly Dictionary<string, double> _spent = new Dictionary<string, double>();
        private readonly Dictionary<string, List<ModelInfo>> _catalogue = new Dictionary<string, List<ModelInfo>>();
        private readonly LinkedList<LlmCallRecord> _history = new LinkedList<LlmCallRecord>();
        private int _nextId = 1;

        public LlmSettings Settings;
        public int MaxConcurrent = 3;
        public int HistoryCapacity = 100;

        public LlmService(IHttpTransport transport, IClock clock, LlmSettings settings)
        {
            _transport = transport;
            _clock = clock;
            Settings = settings ?? new LlmSettings();
        }

        public int PendingCount { get { return _pending.Count + _inFlight.Count; } }
        public IEnumerable<LlmCallRecord> History { get { return _history; } }

        public double SpentUsd(string profileId)
        {
            double v;
            return _spent.TryGetValue(profileId ?? "", out v) ? v : 0;
        }

        public List<ModelInfo> CachedModels(string profileId)
        {
            List<ModelInfo> l;
            return _catalogue.TryGetValue(profileId ?? "", out l) ? l : null;
        }

        public ModelInfo FindModel(ProviderProfile p)
        {
            var list = CachedModels(p.Id);
            if (list == null) return null;
            foreach (var m in list) if (string.Equals(m.Id, p.Model, StringComparison.OrdinalIgnoreCase)) return m;
            return null;
        }

        /// <summary>Submit a chat request routed by purpose. Returns a job id usable with <see cref="Cancel"/>.</summary>
        public int Submit(ChatRequest request, Action<LlmResult> onResult)
        {
            return SubmitTo(Settings.ForPurpose(request.Purpose), request, onResult);
        }

        public int SubmitTo(ProviderProfile profile, ChatRequest request, Action<LlmResult> onResult)
        {
            var job = new Job { Id = _nextId++, Profile = profile, Chat = request, OnChat = onResult, Tag = request.Tag, FirstSubmit = _clock.NowSeconds };
            string configError = ValidateProfile(profile);
            if (configError != null)
            {
                Deliver(job, LlmResult.Fail(LlmErrorKind.Configuration, configError));
                return job.Id;
            }
            _pending.Add(job);
            return job.Id;
        }

        /// <summary>Send an arbitrary request (model listing, key check) through the same queue/limits.</summary>
        public int SubmitRaw(ProviderProfile profile, HttpRequestSpec spec, string tag, Action<HttpResponseSpec> onResponse)
        {
            var job = new Job { Id = _nextId++, Profile = profile, Raw = spec, OnRaw = onResponse, Tag = tag, FirstSubmit = _clock.NowSeconds };
            _pending.Add(job);
            return job.Id;
        }

        public void Cancel(int jobId)
        {
            foreach (var j in _pending) if (j.Id == jobId) j.Cancelled = true;
            foreach (var j in _inFlight) if (j.Id == jobId) { j.Cancelled = true; try { if (j.Op != null) j.Op.Abort(); } catch { } }
        }

        public void CancelAll()
        {
            foreach (var j in _pending) j.Cancelled = true;
            foreach (var j in _inFlight) { j.Cancelled = true; try { if (j.Op != null) j.Op.Abort(); } catch { } }
        }

        public static string ValidateProfile(ProviderProfile p)
        {
            if (p == null) return "No provider profile is configured. Open Kerbintelligence → Provider Settings.";
            if (string.IsNullOrEmpty(p.BaseUrl)) return "Profile '" + p.DisplayName + "' has no base URL.";
            Uri u;
            if (!Uri.TryCreate(p.BaseUrl.Trim(), UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https"))
                return "Profile '" + p.DisplayName + "' has an invalid base URL: " + p.BaseUrl;
            if (string.IsNullOrEmpty(p.Model)) return "Profile '" + p.DisplayName + "' has no model selected.";
            string key, err;
            if (!ApiKeyResolver.TryResolve(p, out key, out err)) return err;
            return null;
        }

        /// <summary>Drive the queue. Call once per frame from the main thread.</summary>
        public void Tick()
        {
            double now = _clock.NowSeconds;

            // 1. completed responses → parse → retry or deliver
            while (true)
            {
                KeyValuePair<Job, HttpResponseSpec> item;
                lock (_completedGate)
                {
                    if (_completed.Count == 0) break;
                    item = _completed.Dequeue();
                }
                _inFlight.Remove(item.Key);
                HandleResponse(item.Key, item.Value, now);
            }

            // 2. watchdog for transports that never answer
            for (int i = _inFlight.Count - 1; i >= 0; i--)
            {
                var j = _inFlight[i];
                if (now - j.SentAt > j.Profile.TimeoutSeconds + 15)
                {
                    try { if (j.Op != null) j.Op.Abort(); } catch { }
                    _inFlight.RemoveAt(i);
                    HandleResponse(j, new HttpResponseSpec { StatusCode = 0, TimedOut = true, TransportError = "Watchdog timeout" }, now);
                }
            }

            // 3. dispatch pending
            for (int i = 0; i < _pending.Count && _inFlight.Count < MaxConcurrent; )
            {
                var j = _pending[i];
                if (j.Cancelled)
                {
                    _pending.RemoveAt(i);
                    Deliver(j, LlmResult.Fail(LlmErrorKind.Cancelled, "Cancelled"));
                    continue;
                }
                if (j.NotBefore > now) { i++; continue; }

                double wait = RateLimitWait(j.Profile, now);
                if (wait > 0) { j.NotBefore = now + wait; i++; continue; }

                if (j.Chat != null && j.Profile.SpendingLimitUsd > 0 && SpentUsd(j.Profile.Id) >= j.Profile.SpendingLimitUsd)
                {
                    _pending.RemoveAt(i);
                    Deliver(j, LlmResult.Fail(LlmErrorKind.SpendingLimit,
                        "Session spending limit of $" + j.Profile.SpendingLimitUsd.ToString("0.00", CultureInfo.InvariantCulture) + " reached for '" + j.Profile.DisplayName + "'."));
                    continue;
                }

                _pending.RemoveAt(i);
                Dispatch(j, now);
            }
        }

        private double RateLimitWait(ProviderProfile p, double now)
        {
            if (p.MaxRequestsPerMinute <= 0) return 0;
            List<double> times;
            if (!_requestTimes.TryGetValue(p.Id, out times)) { times = new List<double>(); _requestTimes[p.Id] = times; }
            times.RemoveAll(t => now - t >= 60);
            if (times.Count < p.MaxRequestsPerMinute) return 0;
            return 60 - (now - times[0]) + 0.01;
        }

        private void Dispatch(Job j, double now)
        {
            HttpRequestSpec spec;
            if (j.Raw != null) spec = j.Raw;
            else
            {
                string key, err;
                if (!ApiKeyResolver.TryResolve(j.Profile, out key, out err))
                {
                    Deliver(j, LlmResult.Fail(LlmErrorKind.Configuration, err));
                    return;
                }
                try
                {
                    spec = ProviderAdapters.For(j.Profile.Type).BuildChat(j.Profile, j.Chat, key, FindModel(j.Profile));
                }
                catch (Exception e)
                {
                    Deliver(j, LlmResult.Fail(LlmErrorKind.Configuration, "Could not build request: " + e.Message));
                    return;
                }
            }

            j.Attempts++;
            j.SentAt = now;
            List<double> times;
            if (!_requestTimes.TryGetValue(j.Profile.Id, out times)) { times = new List<double>(); _requestTimes[j.Profile.Id] = times; }
            times.Add(now);

            Log.Info("LLM", "→ " + spec.Method + " " + spec.Url + " [" + j.Profile.Type + " / " + j.Profile.Model + "] tag=" + j.Tag + " attempt " + j.Attempts);
            _inFlight.Add(j);
            try
            {
                j.Op = _transport.Send(spec, resp =>
                {
                    lock (_completedGate) _completed.Enqueue(new KeyValuePair<Job, HttpResponseSpec>(j, resp));
                });
            }
            catch (Exception e)
            {
                lock (_completedGate) _completed.Enqueue(new KeyValuePair<Job, HttpResponseSpec>(j, new HttpResponseSpec { TransportError = "Transport threw: " + e.Message }));
            }
        }

        private void HandleResponse(Job j, HttpResponseSpec resp, double now)
        {
            if (j.Cancelled)
            {
                Deliver(j, LlmResult.Fail(LlmErrorKind.Cancelled, "Cancelled"));
                return;
            }
            double latency = now - j.SentAt;
            Log.Info("LLM", "← HTTP " + resp.StatusCode + (resp.TransportError != null ? " (" + resp.TransportError + ")" : "") +
                            " in " + latency.ToString("0.0", CultureInfo.InvariantCulture) + "s tag=" + j.Tag);

            if (j.Raw != null)
            {
                bool retryRaw = (resp.TransportError != null || resp.StatusCode == 429 || resp.StatusCode >= 500) && j.Attempts <= j.Profile.MaxRetries;
                if (retryRaw && !j.Cancelled) { Requeue(j, resp, now); return; }
                try { if (j.OnRaw != null) j.OnRaw(resp); }
                catch (Exception e) { Log.Error("LLM", "Raw callback failed: " + e); }
                return;
            }

            LlmResult res;
            try { res = ProviderAdapters.For(j.Profile.Type).ParseChat(j.Profile, resp); }
            catch (Exception e)
            {
                res = LlmResult.Fail(LlmErrorKind.ParseFailure, "Parser exception: " + e.Message);
                res.HttpStatus = resp.StatusCode;
            }
            res.Attempts = j.Attempts;
            res.LatencySeconds = latency;

            if (!res.Success && res.IsRetryable && j.Attempts <= j.Profile.MaxRetries)
            {
                Log.Warn("LLM", "Retryable failure: " + res.DiagnosticSummary());
                Requeue(j, resp, now);
                return;
            }

            AccountCost(j.Profile, res);
            if (!res.Success)
            {
                Log.Error("LLM", "Request failed tag=" + j.Tag + ": " + res.DiagnosticSummary() +
                                 (resp.Body != null && resp.Body.Length > 0 && res.Error == LlmErrorKind.ParseFailure ? " body: " + AdapterUtil_Truncate(resp.Body, 500) : ""));
            }
            else if (res.Truncated)
            {
                Log.Warn("LLM", "Answer was cut off at the token limit (tag=" + j.Tag + "); the player can ask to continue.");
            }
            else if (!string.IsNullOrEmpty(res.Reasoning))
            {
                Log.Debug("LLM", "Separated " + res.Reasoning.Length + " chars of reasoning from the final answer (tag=" + j.Tag + ").");
            }
            Record(j, res);
            Deliver(j, res);
        }

        private static string AdapterUtil_Truncate(string s, int n) { return s.Length <= n ? s : s.Substring(0, n) + "…"; }

        private void Requeue(Job j, HttpResponseSpec resp, double now)
        {
            double delay = j.Profile.RetryBaseDelaySeconds * Math.Pow(2, j.Attempts - 1);
            var ra = resp.Header("Retry-After");
            double raSeconds;
            if (ra != null && double.TryParse(ra, NumberStyles.Float, CultureInfo.InvariantCulture, out raSeconds))
                delay = Math.Max(delay, Math.Min(raSeconds, 120));
            j.NotBefore = now + delay;
            j.Op = null;
            _pending.Add(j);
        }

        private void AccountCost(ProviderProfile p, LlmResult res)
        {
            double cost = 0;
            bool known = false;
            if (res.Usage.ReportedCostUsd.HasValue) { cost = res.Usage.ReportedCostUsd.Value; known = true; }
            else
            {
                var info = FindModel(p);
                if (info != null && info.PromptPrice.HasValue && info.CompletionPrice.HasValue)
                {
                    cost = res.Usage.PromptTokens * info.PromptPrice.Value + res.Usage.CompletionTokens * info.CompletionPrice.Value;
                    known = true;
                }
            }
            res.EstimatedCostUsd = known ? cost : 0;
            if (known && cost > 0)
            {
                double prev;
                _spent.TryGetValue(p.Id, out prev);
                _spent[p.Id] = prev + cost;
            }
        }

        private void Record(Job j, LlmResult res)
        {
            _history.AddLast(new LlmCallRecord
            {
                TimeUtc = DateTime.UtcNow,
                Tag = j.Tag,
                Profile = j.Profile.DisplayName,
                Model = j.Profile.Model,
                Endpoint = res.Endpoint,
                Status = res.HttpStatus,
                LatencySeconds = res.LatencySeconds,
                Attempts = res.Attempts,
                PromptTokens = res.Usage.PromptTokens,
                CompletionTokens = res.Usage.CompletionTokens,
                ReasoningTokens = res.Usage.ReasoningTokens,
                CachedTokens = res.Usage.CachedPromptTokens,
                Truncated = res.Truncated,
                CostUsd = res.EstimatedCostUsd,
                CostKnown = res.Usage.ReportedCostUsd.HasValue || res.EstimatedCostUsd > 0,
                Success = res.Success,
                Error = res.Success ? null : res.DiagnosticSummary(),
                ReasoningPreview = string.IsNullOrEmpty(res.Reasoning) ? null : AdapterUtil_Truncate(res.Reasoning, 2000),
            });
            while (_history.Count > HistoryCapacity) _history.RemoveFirst();
        }

        private void Deliver(Job j, LlmResult res)
        {
            if (j.Raw != null)
            {
                try { if (j.OnRaw != null) j.OnRaw(new HttpResponseSpec { TransportError = res.ErrorMessage }); } catch (Exception e) { Log.Error("LLM", "Callback failed: " + e); }
                return;
            }
            if (!res.Success && res.Error != LlmErrorKind.Cancelled && j.Attempts == 0)
                Log.Error("LLM", "Request not sent tag=" + j.Tag + ": " + res.DiagnosticSummary());
            try { if (j.OnChat != null) j.OnChat(res); }
            catch (Exception e) { Log.Error("LLM", "Result callback threw: " + e); }
        }

        // ---------- model catalogue ----------

        public void FetchModels(ProviderProfile p, Action<List<ModelInfo>, LlmResult> done)
        {
            string key, err;
            if (!ApiKeyResolver.TryResolve(p, out key, out err) && ProviderProfile.RequiresKey(p.Type))
            {
                done(null, LlmResult.Fail(LlmErrorKind.Configuration, err));
                return;
            }
            var adapter = ProviderAdapters.For(p.Type);
            var spec = adapter.BuildListModels(p, key);
            SubmitRaw(p, spec, "models:" + p.DisplayName, resp =>
            {
                LlmResult error;
                var list = adapter.ParseListModels(p, resp, out error);
                if (list != null)
                {
                    _catalogue[p.Id] = list;
                    Log.Info("LLM", "Fetched " + list.Count + " models from " + spec.Url);
                }
                else Log.Error("LLM", "Model list failed: " + (error != null ? error.DiagnosticSummary() : "unknown"));
                done(list, error);
            });
        }
    }
}

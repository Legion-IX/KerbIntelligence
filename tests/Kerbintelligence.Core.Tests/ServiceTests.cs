using System.Collections.Generic;
using System.Text;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core.Tests
{
    public static class ServiceTests
    {
        private const string OkBody = "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"Roger that, Director.\"}}],\"usage\":{\"prompt_tokens\":1000,\"completion_tokens\":100}}";

        private static LlmService Svc(FakeTransport t, ManualClock c, out ProviderProfile p)
        {
            var s = SettingsSerializer.CreateDefault();
            p = s.Profiles[0];
            p.Model = "test/model";
            p.StoredApiKey = "sk-or-v1-testtesttesttesttest";
            p.RetryBaseDelaySeconds = 1;
            return new LlmService(t, c, s);
        }

        [Test] public static void Service_SuccessDeliveredOnTick()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            t.Enqueue(200, OkBody);
            LlmResult got = null;
            svc.Submit(new ChatRequest { Messages = { new ChatMessage("user", "hi") } }, r => got = r);
            Assert.True(got == null, "not delivered before Tick");
            svc.Tick(); // dispatch (fake completes synchronously on another thread)
            svc.Tick(); // deliver
            Assert.True(got != null && got.Success);
            Assert.Equal("Roger that, Director.", got.Text);
        }

        [Test] public static void Service_RetriesRateLimitThenSucceeds()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            t.Responses.Enqueue(new HttpResponseSpec { StatusCode = 429, Body = "{\"error\":{\"message\":\"slow down\"}}" });
            t.Enqueue(200, OkBody);
            LlmResult got = null;
            svc.Submit(new ChatRequest { Messages = { new ChatMessage("user", "hi") } }, r => got = r);
            svc.Tick(); svc.Tick();
            Assert.True(got == null, "should be waiting for retry");
            c.Now += 5;
            svc.Tick(); svc.Tick();
            Assert.True(got != null && got.Success, "succeeds after retry");
            Assert.Equal(2, got.Attempts);
            Assert.Equal(2, t.Requests.Count);
        }

        [Test] public static void Service_AuthErrorNotRetried()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            t.Enqueue(401, "{\"error\":{\"message\":\"bad key\"}}");
            LlmResult got = null;
            svc.Submit(new ChatRequest { Messages = { new ChatMessage("user", "hi") } }, r => got = r);
            svc.Tick(); svc.Tick();
            Assert.Equal(LlmErrorKind.Authentication, got.Error);
            Assert.Equal(1, t.Requests.Count);
        }

        [Test] public static void Service_MissingKeyIsConfigurationError()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            p.StoredApiKey = "";
            LlmResult got = null;
            svc.Submit(new ChatRequest { Messages = { new ChatMessage("user", "hi") } }, r => got = r);
            Assert.Equal(LlmErrorKind.Configuration, got.Error);
            Assert.Contains("Provider Settings", got.ErrorMessage);
            Assert.Equal(0, t.Requests.Count);
        }

        [Test] public static void Service_RateLimiterDelays()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            p.MaxRequestsPerMinute = 2;
            for (int i = 0; i < 3; i++) t.Enqueue(200, OkBody);
            int done = 0;
            for (int i = 0; i < 3; i++) svc.Submit(new ChatRequest { Messages = { new ChatMessage("user", "hi") } }, r => done++);
            svc.Tick(); svc.Tick();
            Assert.Equal(2, done);
            c.Now += 61;
            svc.Tick(); svc.Tick();
            Assert.Equal(3, done);
        }

        [Test] public static void Service_SpendingCapStops()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            p.SpendingLimitUsd = 0.001;
            t.Enqueue(200, "{\"choices\":[{\"message\":{\"content\":\"a\"}}],\"usage\":{\"prompt_tokens\":1,\"completion_tokens\":1,\"cost\":0.002}}");
            LlmResult second = null;
            svc.Submit(new ChatRequest { Messages = { new ChatMessage("user", "hi") } }, r => { });
            svc.Tick(); svc.Tick();
            svc.Submit(new ChatRequest { Messages = { new ChatMessage("user", "hi") } }, r => second = r);
            svc.Tick();
            Assert.Equal(LlmErrorKind.SpendingLimit, second.Error);
        }

        [Test] public static void Service_WatchdogTimesOut()
        {
            var t = new FakeTransport { Hang = true }; var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            p.MaxRetries = 0; p.TimeoutSeconds = 10;
            LlmResult got = null;
            svc.Submit(new ChatRequest { Messages = { new ChatMessage("user", "hi") } }, r => got = r);
            svc.Tick();
            c.Now += 30;
            svc.Tick();
            Assert.Equal(LlmErrorKind.Timeout, got.Error);
        }

        [Test] public static void Settings_RoundTripWithoutLeakingKeys()
        {
            var s = SettingsSerializer.CreateDefault();
            s.Profiles[0].Model = "anthropic/claude-sonnet-4.5";
            s.Profiles[0].StoredApiKey = "sk-or-v1-secretsecretsecret";
            s.Profiles[0].Temperature = null;
            var node = SettingsSerializer.Save(s);
            var secrets = SettingsSerializer.SaveSecrets(s);
            Assert.NotContains("secretsecret", Dump(node));
            Assert.Contains("secretsecret", Dump(secrets));
            var back = SettingsSerializer.Load(node, secrets);
            Assert.Equal("anthropic/claude-sonnet-4.5", back.Profiles[0].Model);
            Assert.Equal("sk-or-v1-secretsecretsecret", back.Profiles[0].StoredApiKey);
            Assert.True(back.Profiles[0].Temperature == null);
            Assert.Equal(back.Profiles[0].Id, back.ForPurpose(LlmPurpose.Strategy).Id);
        }

        private static string Dump(DataNode n)
        {
            var sb = new StringBuilder();
            foreach (var kv in n.Values) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
            foreach (var c in n.Nodes) sb.Append(Dump(c));
            return sb.ToString();
        }

        // ---------------------------------------------------------------- memory

        /// <summary>Emulates KSP ConfigNode text: "key = value" lines, values trimmed, "//" starts a comment, braces structural.</summary>
        private static string ToConfigText(DataNode n, int depth = 0)
        {
            var sb = new StringBuilder();
            string ind = new string('\t', depth);
            sb.Append(ind).Append(n.Name).Append("\n").Append(ind).Append("{\n");
            foreach (var kv in n.Values) sb.Append(ind).Append('\t').Append(kv.Key).Append(" = ").Append(ConfigText.Escape(kv.Value)).Append('\n');
            foreach (var c in n.Nodes) sb.Append(ToConfigText(c, depth + 1));
            sb.Append(ind).Append("}\n");
            return sb.ToString();
        }

        private static DataNode FromConfigText(string text)
        {
            var lines = text.Split('\n');
            int i = 0;
            return ParseNode(lines, ref i);
        }

        private static DataNode ParseNode(string[] lines, ref int i)
        {
            var node = new DataNode(lines[i++].Trim());
            i++; // {
            while (i < lines.Length)
            {
                var raw = lines[i];
                int comment = raw.IndexOf("//", System.StringComparison.Ordinal);
                if (comment >= 0) raw = raw.Substring(0, comment);
                var line = raw.Trim();
                if (line == "}") { i++; return node; }
                if (line.Contains("{") || line.Contains("}")) throw new AssertException("unescaped brace leaked into config: " + line);
                int eq = line.IndexOf('=');
                if (eq < 0)
                {
                    if (line.Length == 0) { i++; continue; }
                    node.AddNode(ParseNode(lines, ref i));
                    continue;
                }
                node.Add(line.Substring(0, eq).Trim(), ConfigText.Unescape(line.Substring(eq + 1).Trim()));
                i++;
            }
            return node;
        }

        [Test] public static void Memory_RoundTripsThroughConfigNodeText()
        {
            var m = new AgencyMemory();
            var gene = m.GetOrCreate("staff:gene", CharacterKind.Staff, "Gene Kerman");
            string tricky = "Line one {with braces}\nLine two // not a comment\\path  trailing ";
            gene.Turns.Add(new ConversationTurn { FromPlayer = true, Text = tricky, UT = 1234.5 });
            gene.Turns.Add(new ConversationTurn { FromPlayer = false, Text = " leading space", UT = 1234.5 });
            gene.LongTermSummary = "Director wants a Mun landing = priority";
            gene.Relationships["staff:wernher"] = new Relationship { TargetId = "staff:wernher", Affinity = 0.5f, Note = "respects him" };
            m.AddEvent(new AgencyEvent { UT = 10, Type = EventType.Launch, Text = "Launched Kerbal X", Kerbals = { "Jebediah Kerman" } });
            m.Missions.Add(new MissionRecord { VesselId = "abc", Name = "Kerbal X", LaunchUT = 10, Crew = { "Jebediah Kerman" } });

            var text = ToConfigText(MemorySerializer.Save(m));
            var back = MemorySerializer.Load(FromConfigText(text));
            var g2 = back.Characters["staff:gene"];
            Assert.Equal(tricky.TrimEnd() + " ", g2.Turns[0].Text.TrimEnd() + " ");
            Assert.Equal(tricky, g2.Turns[0].Text);
            Assert.Equal(" leading space", g2.Turns[1].Text);
            Assert.Equal(1234.5, g2.Turns[0].UT);
            Assert.Equal("Director wants a Mun landing = priority", g2.LongTermSummary);
            Assert.Equal(0.5f, g2.Relationships["staff:wernher"].Affinity);
            Assert.Equal(EventType.Launch, back.Events[0].Type);
            Assert.Equal("Jebediah Kerman", back.Missions[0].Crew[0]);
            Assert.Equal(m.SaveId, back.SaveId);
        }

        [Test] public static void Memory_MigratesUnversioned()
        {
            var root = new DataNode(MemorySerializer.RootName);
            root.AddNode("CHARACTER").Add("id", "kerbal:Bob Kerman").Add("kind", "Astronaut").Add("name", "Bob Kerman");
            var m = MemorySerializer.Load(root);
            Assert.Equal(AgencyMemory.CurrentSchemaVersion, m.SchemaVersion);
            Assert.True(m.Characters.ContainsKey("kerbal:Bob Kerman"));
        }

        [Test] public static void Memory_EventsBounded()
        {
            var m = new AgencyMemory();
            for (int i = 0; i < AgencyMemory.MaxEvents + 50; i++) m.AddEvent(new AgencyEvent { UT = i, Type = EventType.Launch, Text = "x" });
            Assert.True(m.Events.Count <= AgencyMemory.MaxEvents);
            Assert.Contains("Launch", m.EventArchiveSummary);
        }

        // ---------------------------------------------------------------- conversations

        private sealed class FakeGame : IGameContextProvider
        {
            public GameStateSnapshot Snap = new GameStateSnapshot();
            public GameStateSnapshot Collect() { return Snap; }
            public AstronautStats GetAstronautStats(string n) { return new AstronautStats { Name = n, Trait = "Scientist", Courage = 0.9f, Stupidity = 0.1f }; }
            public double CurrentUT { get { return 5000; } }
            public string FormatDate(double ut) { return "Day " + (int)(ut / 21600 + 1); }
        }

        private static GameStateSnapshot SampleSnapshot()
        {
            var s = new GameStateSnapshot { GameMode = "CAREER", Date = "Year 1, Day 12", UT = 5000, Funds = 123456, Science = 42.5f, Reputation = 87 };
            s.Contracts.Add(new ContractInfo { Title = "Explore the Mun", State = "Offered", FundsReward = 60000, Objectives = { "Fly by the Mun" } });
            s.Contracts.Add(new ContractInfo { Title = "Test RT-10 at the launch site", State = "Active", FundsReward = 5000 });
            s.Vessels.Add(new VesselInfo { Id = "v1", Name = "Science Station Alpha", Type = "Station", Situation = "ORBITING", Body = "Kerbin", Orbit = new OrbitInfo { ReferenceBody = "Kerbin", ApoapsisAlt = 250000, PeriapsisAlt = 248000, Inclination = 0.1, Eccentricity = 0.001, Period = 2400 }, CommConnected = false, Crew = { "Bill Kerman", "Linmy Kerman" } });
            s.Crew.Add(new CrewInfo { Name = "Linmy Kerman", Trait = "Scientist", Level = 1, Status = "Assigned", Type = "Crew", VesselId = "v1", VesselName = "Science Station Alpha", CareerLog = { "Orbit Kerbin" } });
            s.Crew.Add(new CrewInfo { Name = "Valentina Kerman", Trait = "Pilot", Level = 2, Status = "Available", Type = "Crew" });
            s.Unavailable.Add("Kerbalism life-support data not collected");
            return s;
        }

        [Test] public static void Conversation_SuccessPersistsTurns()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            var game = new FakeGame { Snap = SampleSnapshot() };
            var mgr = new ConversationManager(svc, game, new AgencyMemory());
            var s = mgr.ForStaff(StaffCatalog.Find("gene"));
            t.Enqueue(200, OkBody);
            s.Ask("What contract should we fly next?");
            Assert.True(s.Busy);
            svc.Tick(); svc.Tick();
            Assert.False(s.Busy);
            Assert.Equal(2, s.State.Turns.Count);
            Assert.Equal("Roger that, Director.", s.State.Turns[1].Text);
            // The real contract made it into the prompt.
            Assert.Contains("Explore the Mun", t.Requests[0].Body);
            Assert.Contains("123,456", t.Requests[0].Body);
        }

        [Test] public static void Conversation_FailureDoesNotInventDialogue()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            var mgr = new ConversationManager(svc, new FakeGame { Snap = SampleSnapshot() }, new AgencyMemory());
            var s = mgr.ForStaff(StaffCatalog.Find("wernher"));
            t.Enqueue(200, "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"content\":\"\",\"reasoning\":\"hmm\"}}]}");
            s.Ask("Which tech next?");
            svc.Tick(); svc.Tick();
            Assert.Equal(0, s.State.Turns.Count);
            Assert.True(s.LastError != null && s.LastError.Error == LlmErrorKind.ReasoningOnly);
            Assert.Equal("Which tech next?", s.PendingQuestion);
            t.Enqueue(200, OkBody);
            s.Retry();
            svc.Tick(); svc.Tick();
            Assert.Equal(2, s.State.Turns.Count);
        }

        [Test] public static void Conversation_DiscardsReplyAfterSaveSwitch()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            var oldMem = new AgencyMemory();
            var mgr = new ConversationManager(svc, new FakeGame { Snap = SampleSnapshot() }, oldMem);
            var s = mgr.ForStaff(StaffCatalog.Find("gene"));
            t.Enqueue(200, OkBody);
            s.Ask("Status?");
            mgr.SetMemory(new AgencyMemory());
            svc.Tick(); svc.Tick();
            Assert.False(oldMem.Characters.ContainsKey("staff:gene") && oldMem.Characters["staff:gene"].Turns.Count > 0);
            Assert.False(mgr.Memory.Characters.ContainsKey("staff:gene") && mgr.Memory.Characters["staff:gene"].Turns.Count > 0);
        }

        [Test] public static void Conversation_CompactsDeterministically()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            p.MaxRequestsPerMinute = 0; // 21 requests in one test
            var summaryProfile = ProviderProfile.CreateDefault(ProviderType.OpenAI); // no key → invalid → deterministic
            svc.Settings.Profiles.Add(summaryProfile);
            svc.Settings.PurposeProfile[LlmPurpose.Summarization] = summaryProfile.Id;
            var mgr = new ConversationManager(svc, new FakeGame { Snap = SampleSnapshot() }, new AgencyMemory());
            var s = mgr.ForStaff(StaffCatalog.Find("gus"));
            for (int i = 0; i < 21; i++)
            {
                t.Enqueue(200, OkBody);
                s.Ask("Question number " + i);
                svc.Tick(); svc.Tick();
            }
            Assert.True(s.State.Turns.Count <= ConversationMemory.MaxStoredTurns);
            Assert.Contains("Question number 0", s.State.LongTermSummary);
        }

        [Test] public static void Context_AstronautWithoutCommsHasNoNews()
        {
            var snap = SampleSnapshot();
            var linmy = snap.FindCrew("Linmy Kerman");
            var text = ContextBuilder.BuildForAstronaut(linmy, "what contracts are there?", snap, new AgencyMemory());
            Assert.Contains("aboard Science Station Alpha", text);
            Assert.Contains("NO COMMUNICATION LINK", text);
            Assert.NotContains("Explore the Mun", text);
            Assert.NotContains("123,456", text);
            Assert.Contains("Bill Kerman", text);
        }

        [Test] public static void Context_AstronautAtKscKnowsBriefings()
        {
            var snap = SampleSnapshot();
            var val = snap.FindCrew("Valentina Kerman");
            var text = ContextBuilder.BuildForAstronaut(val, "anything new?", snap, new AgencyMemory());
            Assert.Contains("Kerbal Space Center", text);
            Assert.Contains("Explore the Mun", text);
            Assert.NotContains("123,456", text);
        }

        [Test] public static void Context_StaffGetsRoleSections()
        {
            var snap = SampleSnapshot();
            var gene = ContextBuilder.BuildForStaff(StaffCatalog.Find("gene"), "what next?", snap, new AgencyMemory());
            Assert.Contains("Explore the Mun", gene);
            Assert.Contains("Science Station Alpha", gene);
            Assert.Contains("Kerbalism life-support data not collected", gene);
            var mort = ContextBuilder.BuildForStaff(StaffCatalog.Find("mortimer"), "how are we doing?", snap, new AgencyMemory());
            Assert.NotContains("Science Station Alpha", mort);
            var mort2 = ContextBuilder.BuildForStaff(StaffCatalog.Find("mortimer"), "what is the station costing us?", snap, new AgencyMemory());
            Assert.Contains("Science Station Alpha", mort2);
        }

        [Test] public static void Persona_StableAndStatDriven()
        {
            var a = new CharacterState(); var b = new CharacterState();
            var stats = new AstronautStats { Name = "Jebediah Kerman", Trait = "Pilot", Courage = 0.5f, Stupidity = 0.5f, IsBadass = true, Veteran = true };
            AstronautPersona.Initialise(a, stats);
            AstronautPersona.Initialise(b, stats);
            Assert.Equal(string.Join("|", a.Traits), string.Join("|", b.Traits));
            Assert.Contains("unflappable", string.Join("|", a.Traits));
            Assert.Contains("veteran", string.Join("|", a.Traits));
        }

        [Test] public static void Tester_EndToEndOpenRouter()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            p.Model = "openai/gpt-5-mini";
            t.Enqueue(200, "{\"data\":{\"label\":\"sk-or-v1-abc...xyz\",\"usage\":1.5,\"limit\":null,\"limit_remaining\":null}}");
            t.Enqueue(200, "{\"data\":[{\"id\":\"openai/gpt-5-mini\",\"name\":\"GPT-5 Mini\",\"supported_parameters\":[\"reasoning\"],\"pricing\":{\"prompt\":\"0.00000025\",\"completion\":\"0.000002\"}}]}");
            t.Enqueue(200, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"READY\",\"reasoning\":\"trivial\"}}],\"usage\":{\"prompt_tokens\":20,\"completion_tokens\":30,\"cost\":0.00006}}");
            var tester = new ConnectionTester(svc, p);
            tester.Run();
            for (int i = 0; i < 10 && !tester.Finished; i++) svc.Tick();
            Assert.True(tester.Finished && tester.Succeeded, "test should succeed: " + Describe(tester));
            Assert.Equal(4, tester.Steps.Count);
            Assert.Contains("/key", t.Requests[0].Url);
            Assert.Contains("/models", t.Requests[1].Url);
            Assert.Contains("hidden", tester.Steps[3].Detail);
        }

        [Test] public static void Tester_ReportsAuthFailure()
        {
            var t = new FakeTransport(); var c = new ManualClock(); ProviderProfile p;
            var svc = Svc(t, c, out p);
            t.Enqueue(401, "{\"error\":{\"code\":401,\"message\":\"User not found.\"}}");
            var tester = new ConnectionTester(svc, p);
            tester.Run();
            for (int i = 0; i < 6 && !tester.Finished; i++) svc.Tick();
            Assert.True(tester.Finished && !tester.Succeeded);
            Assert.Contains("User not found", tester.Steps[1].Detail);
        }

        private static string Describe(ConnectionTester t)
        {
            var sb = new StringBuilder();
            foreach (var s in t.Steps) sb.Append(s.Name).Append(':').Append(s.Status).Append(' ').Append(s.Detail).Append(" | ");
            return sb.ToString();
        }
    }
}

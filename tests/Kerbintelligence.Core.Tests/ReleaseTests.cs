using System;
using System.Collections.Generic;
using System.Linq;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Comms;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Json;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Llm.Providers;
using Kerbintelligence.Core.Memory;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Core.Tests
{
    /// <summary>Tests for the public-release work: reliability, accuracy, cost, group chats, memory, comms.</summary>
    public static class ReleaseTests
    {
        private const string Ok = "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"Roger.\"}}]}";

        private sealed class Game : IGameContextProvider
        {
            public GameStateSnapshot Snap;
            public double Ut = 100000;
            public GameStateSnapshot Collect() { return Snap; }
            public AstronautStats GetAstronautStats(string n) { return new AstronautStats { Name = n, Trait = "Pilot", Courage = 0.5f, Stupidity = 0.5f }; }
            public double CurrentUT { get { return Ut; } }
            public string FormatDate(double ut) { return "Day " + (int)(ut / 21600 + 1); }
        }

        private static LlmService Svc(FakeTransport t, out ManualClock c)
        {
            c = new ManualClock();
            var s = SettingsSerializer.CreateDefault();
            s.Profiles[0].Model = "test/model";
            s.Profiles[0].StoredApiKey = "sk-or-v1-testtesttesttesttest";
            s.Profiles[0].MaxRequestsPerMinute = 0;
            return new LlmService(t, c, s);
        }

        private static void Pump(LlmService svc, int n = 4) { for (int i = 0; i < n; i++) svc.Tick(); }

        public static GameStateSnapshot Snapshot()
        {
            var s = new GameStateSnapshot { GameMode = "CAREER", Date = "Year 1, Day 120", UT = 100000, Funds = 50000, Science = 40, Reputation = 100, HomeBody = "Kerbin" };
            s.Bodies.Add(new BodyInfo { Name = "Kerbin", Parent = "Sun", Radius = 600000, HasAtmosphere = true, AtmosphereHeight = 70000, SurfaceGravity = 9.81, GravParameter = 3.5316e12, SoiRadius = 84159286, RotationPeriod = 21549.4 });
            s.Bodies.Add(new BodyInfo { Name = "Mun", Parent = "Kerbin", Radius = 200000, SurfaceGravity = 1.63, GravParameter = 6.5138398e10, SoiRadius = 2429559, RotationPeriod = 138984, TidallyLocked = true });
            s.Vessels.Add(new VesselInfo
            {
                Id = "olse", Name = "O.L.S.E", Type = "Station", Situation = "ORBITING", Body = "Kerbin", CommConnected = true, MissionTime = 34 * 21600.0,
                Orbit = new OrbitInfo { ReferenceBody = "Kerbin", ApoapsisAlt = 101000, PeriapsisAlt = 100000, Eccentricity = 0.0008, Period = 1920, Speed = 2246 },
                Crew = { "Newgard Kerman", "Sansey Kerman" }, CrewCapacity = null, PartCount = 41,
                Resources = { new ResourceInfo { Name = "Food", Amount = 10, Max = 127 }, new ResourceInfo { Name = "Oxygen", Amount = 9600, Max = 12100 } },
                Docking = new DockingInfo { PortsEngaged = 1, PortsFree = 1, DockedWith = { "Bifrost Prototype" } },
                Kerbalism = new KerbalismVesselData { RadiationRadPerHour = 0.0045, HabitatRadiationRadPerHour = 0.003, InnerBelt = false },
            });
            s.Crew.Add(new CrewInfo { Name = "Newgard Kerman", Trait = "Scientist", Level = 1, Status = "Assigned", Type = "Crew", VesselId = "olse", VesselName = "O.L.S.E", Courage = 0.4f, FlightsCompleted = 2 });
            s.Crew.Add(new CrewInfo { Name = "Sansey Kerman", Trait = "Pilot", Level = 1, Status = "Assigned", Type = "Crew", VesselId = "olse", VesselName = "O.L.S.E", Courage = 0.8f, FlightsCompleted = 1 });
            s.Crew.Add(new CrewInfo { Name = "Valentina Kerman", Trait = "Pilot", Level = 3, Status = "Available", Type = "Crew", Courage = 0.6f, FlightsCompleted = null });
            s.SpaceObjects.Add(new SpaceObjectInfo
            {
                Id = "leia", Name = "Ast. Leia (OPB-090)", Kind = "Asteroid", SizeClass = "F", Tracked = true,
                Orbit = new OrbitInfo { ReferenceBody = "Sun", ApoapsisAlt = 1.5e10, PeriapsisAlt = 1.3e10, Speed = 9138.6 },
                Predictions = { new OrbitPrediction { Transition = "ENCOUNTER", FromBody = "Sun", ToBody = "Kerbin", AtUT = 100000 + 76 * 21600.0, PeriapsisAlt = 34623973, PeriapsisUT = 100000 + 83 * 21600.0 } },
            });
            s.SpaceObjects.Add(new SpaceObjectInfo { Id = "x", Name = "Ast. XYZ-123", Tracked = false });
            s.Contracts.Add(new ContractInfo { Title = "Plant a flag on the Mun", State = "Offered", FundsReward = 90000 });
            s.ResearchedTechCount = null;
            return s;
        }

        // ------------------------------------------------------------------ reliability

        [Test] public static void Truncated_AnswerIsKeptButFlagged()
        {
            var p = ProviderProfile.CreateDefault(ProviderType.OpenRouter); p.Model = "z-ai/glm-5.3-flash";
            var r = new OpenAICompatibleAdapter().ParseChat(p, new HttpResponseSpec { StatusCode = 200, Body = "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"content\":\"And keep it a rock\"}}]}" });
            Assert.True(r.Success && r.Truncated);
            Assert.Equal("And keep it a rock", r.Text);
        }

        [Test] public static void BatchVariantsHiddenFromModelList()
        {
            var p = ProviderProfile.CreateDefault(ProviderType.OpenRouter);
            LlmResult err;
            var list = new OpenAICompatibleAdapter().ParseListModels(p, new HttpResponseSpec { StatusCode = 200, Body = "{\"data\":[{\"id\":\"z-ai/glm-5.3-flash\"},{\"id\":\"z-ai/glm-5.3-flash:batch\"}]}" }, out err);
            Assert.Equal(1, list.Count);
            Assert.Equal("z-ai/glm-5.3-flash", list[0].Id);
        }

        [Test] public static void ContinueAppendsToCutOffReply()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, new AgencyMemory());
            var s = mgr.ForStaff(StaffCatalog.Find("gus"));
            t.Enqueue(200, "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"content\":\"First half\"}}]}");
            s.Ask("Plan?");
            Pump(svc);
            Assert.True(s.CanContinue);
            Assert.Equal(2, s.State.Turns.Count);
            t.Enqueue(200, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"second half.\"}}]}");
            s.Continue();
            Pump(svc);
            Assert.Equal(2, s.State.Turns.Count);
            Assert.Equal("First half second half.", s.State.Turns[1].Text);
            Assert.False(s.State.Turns[1].Truncated);
            Assert.Contains("cut off", t.Requests[1].Body);
        }

        [Test] public static void FailedRequestKeepsHistoryAndRetries()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            svc.Settings.Profiles[0].MaxRetries = 0;
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, new AgencyMemory());
            var s = mgr.ForStaff(StaffCatalog.Find("gene"));
            t.Enqueue(200, Ok); s.Ask("one"); Pump(svc);
            t.Enqueue(503, "{\"error\":{\"message\":\"overloaded\"}}"); s.Ask("two"); Pump(svc);
            Assert.Equal(2, s.State.Turns.Count);
            Assert.True(s.CanRetry);
            t.Enqueue(200, Ok); s.Retry(); Pump(svc);
            Assert.Equal(4, s.State.Turns.Count);
        }

        // ------------------------------------------------------------------ caching & cost

        [Test] public static void SystemPromptStableAcrossTurns_BriefingInLastMessage()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, new AgencyMemory());
            var s = mgr.ForStaff(StaffCatalog.Find("bobak"));
            t.Enqueue(200, Ok); s.Ask("Status of O.L.S.E?"); Pump(svc);
            t.Enqueue(200, Ok); s.Ask("And the asteroid?"); Pump(svc);
            var a = JsonParser.Parse(t.Requests[0].Body)["messages"];
            var b = JsonParser.Parse(t.Requests[1].Body)["messages"];
            // after the first turn the memory note "first conversation" disappears; from turn 2 on the system must be identical
            t.Enqueue(200, Ok); s.Ask("Thanks"); Pump(svc);
            var d = JsonParser.Parse(t.Requests[2].Body)["messages"];
            Assert.Equal(b[0]["content"].AsString, d[0]["content"].AsString, "system prompt must be byte-identical between turns");
            Assert.Contains(PromptBuilder.BriefingOpen, b[b.Count - 1]["content"].AsString);
            Assert.NotContains(PromptBuilder.BriefingOpen, b[1]["content"].AsString, "stored history carries no briefing");
            Assert.Equal("Status of O.L.S.E?", b[1]["content"].AsString);
        }

        [Test] public static void OpenRouterAnthropicGetsCacheMarkers()
        {
            var p = ProviderProfile.CreateDefault(ProviderType.OpenRouter); p.Model = "anthropic/claude-sonnet-5-5";
            var req = new ChatRequest { SystemPrompt = "static", Messages = { new ChatMessage("user", "hi") } };
            var body = JsonParser.Parse(new OpenAICompatibleAdapter().BuildChat(p, req, "k", null).Body);
            Assert.Equal("ephemeral", body["messages"][0]["content"][0]["cache_control"]["type"].AsString);
            p.Model = "openai/gpt-5-mini";
            body = JsonParser.Parse(new OpenAICompatibleAdapter().BuildChat(p, req, "k", null).Body);
            Assert.Equal("static", body["messages"][0]["content"].AsString);
        }

        [Test] public static void BriefingRespectsBudget()
        {
            var s = Snapshot();
            for (int i = 0; i < 200; i++) s.Crew.Add(new CrewInfo { Name = "Extra" + i + " Kerman", Trait = "Engineer", Status = "Available", Type = "Crew" });
            var text = ContextBuilder.BuildForStaff(StaffCatalog.Find("gene"), "who is on the roster?", s, new AgencyMemory(), 2000);
            Assert.True(text.Length < 2200, "length " + text.Length);
            Assert.Contains("truncated to the context budget", text);
        }

        // ------------------------------------------------------------------ accuracy

        [Test] public static void UnknownIsNeverZero()
        {
            var text = ContextBuilder.BuildForStaff(StaffCatalog.Find("gene"), "status of O.L.S.E and the tech tree", Snapshot(), new AgencyMemory());
            Assert.Contains("cap unknown", text);
            Assert.Contains("tech=unknown", text);
            Assert.NotContains("cap 0", text);
            var roster = ContextBuilder.BuildForStaff(StaffCatalog.Find("gene"), "who is on the crew roster", Snapshot(), new AgencyMemory());
            Assert.Contains("flights unknown", roster);
        }

        [Test] public static void AsteroidsAndPredictionsReachBobak()
        {
            var text = ContextBuilder.BuildForStaff(StaffCatalog.Find("bobak"), "Your thoughts on Leia?", Snapshot(), new AgencyMemory());
            Assert.Contains("Ast. Leia (OPB-090)", text);
            Assert.Contains("class F", text);
            Assert.Contains("ENCOUNTER Kerbin SOI in 76 d", text);
            Assert.Contains("Pe alt 34.624 Mm", text);
            Assert.Contains("(est.)", text);
            Assert.Contains("m/s rel. Sun", text);
            Assert.Contains("1 more object(s) detected but not tracked", text);
        }

        [Test] public static void DockingAndKerbalismInVesselLine()
        {
            var text = ContextBuilder.BuildForStaff(StaffCatalog.Find("gus"), "O.L.S.E docking ports?", Snapshot(), new AgencyMemory());
            Assert.Contains("1 pair(s) engaged (docked: Bifrost Prototype), 1 free port(s)", text);
            Assert.Contains("env radiation 4.5 mrad/h", text);
            Assert.Contains("Ap alt 101 km", text);
        }

        [Test] public static void BodyPhysicsComputedFromGameValues()
        {
            var b = Snapshot().FindBody("Kerbin");
            Assert.True(System.Math.Abs(b.EscapeVelocity.Value - 3431) < 2, "escape " + b.EscapeVelocity);
            Assert.True(System.Math.Abs(b.SynchronousAltitude.Value - 2863334) < 2000, "sync " + b.SynchronousAltitude);
            var text = ContextBuilder.BuildForStaff(StaffCatalog.Find("wernher"), "What gravity does the Mun have?", Snapshot(), new AgencyMemory());
            Assert.Contains("Mun (orbits Kerbin): R 200 km, g 1.63", text);
            Assert.Contains("tidally locked", text);
        }

        [Test] public static void AstronautSeesOwnKerbalismHealth()
        {
            var s = Snapshot();
            s.Crew[0].Kerbalism = new KerbalismCrewData { Rules = { new KerbalismRule { Name = "radiation", Value = 0.32, Warning = 0.5, Danger = 0.8, Fatal = 1 } } };
            var text = ContextBuilder.BuildForAstronaut(s.Crew[0], "how much radiation have I taken?", s, new AgencyMemory());
            Assert.Contains("radiation 0.32 of fatal 1", text);
            Assert.Contains("env radiation", text);
        }

        // ------------------------------------------------------------------ markdown

        [Test] public static void MarkdownToRichText()
        {
            var r = Markdown.ToRichText("# Plan\n**What the telemetry tells us.** Leia passes at *34.6 Mm*.\n- one\n2. two\n<color=red>x</color>");
            Assert.Contains("<b>Plan</b>", r);
            Assert.Contains("<b>What the telemetry tells us.</b>", r);
            Assert.Contains("<i>34.6 Mm</i>", r);
            Assert.Contains("• one", r);
            Assert.Contains("2. two", r);
            Assert.NotContains("<color", r);
        }

        // ------------------------------------------------------------------ group chats

        private static string N(string id) { return id.StartsWith("staff:") ? StaffCatalog.Find(id).Name : id.Substring(7); }

        [Test] public static void Group_MentionsAndParsing()
        {
            var parts = new List<string> { "staff:gene", "staff:wernher", "kerbal:Newgard Kerman" };
            var m = GroupSession.Mentions("@Wernher and @Gene, thoughts?", parts, N);
            Assert.Equal("staff:wernher", m[0]); Assert.Equal("staff:gene", m[1]);

            var json = "```json\n{\"replies\":[{\"speaker\":\"staff:gene\",\"text\":\"Go.\"},{\"speaker\":\"Wernher\",\"text\":\"Gene: no wait.\"},{\"speaker\":\"staff:walt\",\"text\":\"not here\"}]}\n```";
            var r = GroupSession.ParseReplies(json, parts, N, 3);
            Assert.Equal(2, r.Count);
            Assert.Equal("staff:wernher", r[1].Key);

            var lines = GroupSession.ParseReplies("**Gene Kerman:** We go.\nNewgard: Ready up here.\nsecond line", parts, N, 3);
            Assert.Equal(2, lines.Count);
            Assert.Contains("second line", lines[1].Value);

            var capped = GroupSession.ParseReplies("{\"replies\":[{\"speaker\":\"staff:gene\",\"text\":\"a\"},{\"speaker\":\"staff:wernher\",\"text\":\"b\"}]}", parts, N, 1);
            Assert.Equal(1, capped.Count);
        }

        [Test] public static void Group_EconomicalOneRequestManyReplies()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mem = new AgencyMemory();
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, mem);
            var g = mgr.CreateGroup("Mun landing", new[] { "staff:gene", "staff:wernher", "staff:mortimer", "kerbal:Newgard Kerman" });
            var gs = mgr.ForGroup(g);
            gs.Mode = GroupMode.Economical;
            t.Enqueue(200, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"{\\\"replies\\\":[{\\\"speaker\\\":\\\"staff:gene\\\",\\\"text\\\":\\\"Two launches.\\\"},{\\\"speaker\\\":\\\"staff:wernher\\\",\\\"text\\\":\\\"I disagree, one stack.\\\"}]}\"}}]}");
            gs.Send("@Gene @Wernher how do we land on the Mun?");
            Pump(svc);
            Assert.Equal(1, t.Requests.Count);
            Assert.Equal(3, g.Turns.Count);
            Assert.Equal("staff:wernher", g.Turns[2].Speaker);
            Assert.Contains("OUTPUT FORMAT", t.Requests[0].Body);
            Assert.Contains("Respond now as: staff:gene, staff:wernher", t.Requests[0].Body);
            Assert.Contains("topic: @Gene @Wernher", g.Digest);
            // the group digest reaches Gene's one-to-one prompt
            var s = mgr.ForStaff(StaffCatalog.Find("gene"));
            t.Enqueue(200, Ok); s.Ask("Recap?"); Pump(svc);
            Assert.Contains("Group discussion", t.Requests[1].Body);
        }

        [Test] public static void Group_IndependentSequentialAndBounded()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, new AgencyMemory());
            mgr.Options.GroupMaxResponders = 2;
            var g = mgr.CreateGroup("Ops", new[] { "staff:gene", "staff:gus", "staff:walt" });
            var gs = mgr.ForGroup(g);
            gs.Mode = GroupMode.Independent;
            for (int i = 0; i < 2; i++) t.Enqueue(200, Ok);
            gs.Send("General status please");
            Pump(svc, 8);
            Assert.Equal(2, t.Requests.Count);
            Assert.Equal(3, g.Turns.Count);
            Assert.False(gs.Busy);
            // the second responder saw the first one's reply
            Assert.Contains("Roger.", t.Requests[1].Body);
            // continue: bounded to one round of at most 2 replies
            for (int i = 0; i < 4; i++) t.Enqueue(200, Ok);
            gs.ContinueDiscussion();
            Pump(svc, 10);
            Assert.Equal(4, t.Requests.Count);
            Assert.False(gs.Busy);
        }

        [Test] public static void Group_DecisionGoesToAgencyLogAndMemory()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mem = new AgencyMemory();
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, mem);
            var g = mgr.CreateGroup("Rescue", new[] { "staff:gene", "kerbal:Newgard Kerman" });
            mgr.ForGroup(g).RecordDecision("Fly one two-seat pod to O.L.S.E");
            Assert.Equal(1, mem.Decisions.Count);
            Assert.Equal(EventType.Decision, mem.Events[mem.Events.Count - 1].Type);
            Assert.Contains("two-seat pod", mem.Characters["kerbal:Newgard Kerman"].Memories[0].Text);
        }

        [Test] public static void SchemaV2_RoundTripAndV1Migration()
        {
            var m = new AgencyMemory();
            var g = new GroupConversation { Title = "Ops {meeting}", Participants = { "staff:gene" }, Digest = "a // b" };
            g.Turns.Add(new ConversationTurn { Speaker = "staff:gene", Text = "Hi", Truncated = true });
            m.Groups.Add(g);
            m.Comms.Add(new CommRequest { CharacterId = "staff:bobak", Kind = "report", Priority = CommPriority.Critical, Facts = "x" });
            m.CommHistory["k1"] = 5;
            m.MutedCharacters.Add("staff:walt");
            var back = MemorySerializer.Load(MemorySerializer.Save(m));
            Assert.Equal("Ops {meeting}", back.Groups[0].Title);
            Assert.True(back.Groups[0].Turns[0].Truncated);
            Assert.Equal("staff:gene", back.Groups[0].Turns[0].Speaker);
            Assert.Equal(CommPriority.Critical, back.Comms[0].Priority);
            Assert.True(back.CommHistory.ContainsKey("k1"));
            Assert.Equal("staff:walt", back.MutedCharacters[0]);

            var v1 = new DataNode(MemorySerializer.RootName);
            v1.Add("schemaVersion", 1);
            v1.AddNode("CHARACTER").Add("id", "staff:gene").Add("kind", "Staff").Add("name", "Gene Kerman").AddNode("TURN").Add("player", true).Add("text", "old");
            var mv = MemorySerializer.Load(v1);
            Assert.Equal(2, mv.SchemaVersion);
            Assert.Equal("old", mv.Characters["staff:gene"].Turns[0].Text);
            Assert.Equal(0, mv.Groups.Count);
        }

        // ------------------------------------------------------------------ proactive comms

        // chattiness 3 saturates probabilities to 1 so these tests are independent of the random save id
        private static KiOptions On() { return new KiOptions { CommsEnabled = true, CommsGlobalCooldownMinutes = 0, CommsCharacterCooldownMinutes = 0, CommsCasualChats = false, CommsChattiness = 3f, CommsMaxPending = 20 }; }

        [Test] public static void Comms_DisabledByDefault()
        {
            Assert.False(new KiOptions().CommsEnabled);
            var sched = new CommsScheduler();
            var raised = sched.Evaluate(Snapshot(), new AgencyMemory(), new KiOptions(), 0, 1);
            Assert.Equal(0, raised.Count);
        }

        [Test] public static void Comms_LowFoodRaisesGroundedRequestOnce()
        {
            var sched = new CommsScheduler();
            var mem = new AgencyMemory();
            var raised = sched.Evaluate(Snapshot(), mem, On(), 1000, 1);
            var food = raised.FirstOrDefault(r => r.Kind == "resource-warning");
            Assert.True(food != null, "expected a resource warning");
            Assert.Equal("kerbal:Newgard Kerman", food.CharacterId); // lower courage raises the concern
            Assert.Contains("Food at 8%", food.Facts);
            Assert.Equal(CommPriority.High, food.Priority);
            var again = sched.Evaluate(Snapshot(), mem, On(), 5000, 1);
            Assert.False(again.Any(r => r.Kind == "resource-warning"), "deduplicated");
        }

        [Test] public static void Comms_WarpSuppressesAllButCritical()
        {
            var s = Snapshot();
            var sched = new CommsScheduler();
            var raised = sched.Evaluate(s, new AgencyMemory(), On(), 1000, 1000f);
            Assert.False(raised.Any(r => r.Priority != CommPriority.Critical));
            s.Vessels[0].Resources[0].Amount = 2; // 1.6% → critical
            raised = new CommsScheduler().Evaluate(s, new AgencyMemory(), On(), 1000, 1000f);
            Assert.True(raised.Any(r => r.Priority == CommPriority.Critical && r.Kind == "resource-warning"));
        }

        [Test] public static void Comms_MuteAndMaxPending()
        {
            var mem = new AgencyMemory();
            mem.MutedCharacters.Add("kerbal:Newgard Kerman");
            var raised = new CommsScheduler().Evaluate(Snapshot(), mem, On(), 1000, 1);
            Assert.False(raised.Any(r => r.CharacterId == "kerbal:Newgard Kerman" && r.Priority != CommPriority.Critical));

            var o = On(); o.CommsMaxPending = 1;
            var mem2 = new AgencyMemory();
            raised = new CommsScheduler().Evaluate(Snapshot(), mem2, o, 1000, 1);
            Assert.True(CommsScheduler.Visible(mem2).Count() <= 1);
        }

        [Test] public static void Comms_CommsLossMeansCrewCannotCall()
        {
            var s = Snapshot();
            s.Vessels[0].CommConnected = false;
            var raised = new CommsScheduler().Evaluate(s, new AgencyMemory(), On(), 1000, 1);
            Assert.False(raised.Any(r => r.CharacterId.StartsWith("kerbal:Newgard")));
            Assert.True(raised.Any(r => r.CharacterId == "staff:bobak" && r.Subject.Contains("Lost contact with O.L.S.E")));
        }

        [Test] public static void Comms_OnlyNewEventsAndEncounterReport()
        {
            var mem = new AgencyMemory();
            mem.AddEvent(new AgencyEvent { Type = EventType.CrewKilled, Text = "old loss" });
            var sched = new CommsScheduler();
            var first = sched.Evaluate(Snapshot(), mem, On(), 1000, 1);
            Assert.False(first.Any(r => r.Facts == "old loss"), "history is not replayed on load");
            Assert.True(first.Any(r => r.CharacterId == "staff:bobak" && r.Kind == "report" && r.Facts.Contains("Ast. Leia")));
            mem.AddEvent(new AgencyEvent { Type = EventType.CrewKilled, Text = "Jeb was killed" });
            var second = sched.Evaluate(Snapshot(), mem, On(), 2000, 1);
            Assert.True(second.Any(r => r.CharacterId == "staff:walt" && r.Facts == "Jeb was killed"));
        }

        [Test] public static void Comms_RollIsDeterministic()
        {
            Assert.Equal(CommsScheduler.Roll("save", "k", 10), CommsScheduler.Roll("save", "k", 20));
            double a = CommsScheduler.Roll("save", "k", 10), b = CommsScheduler.Roll("save", "k2", 10);
            Assert.True(a >= 0 && a < 1 && b >= 0 && b < 1);
        }

        [Test] public static void Comms_AcceptGeneratesUnsolicitedTurn()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mem = new AgencyMemory();
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, mem);
            var req = new CommRequest { CharacterId = "kerbal:Newgard Kerman", Kind = "resource-warning", Facts = "O.L.S.E has Food at 8%." };
            var s = mgr.ForCharacterId(req.CharacterId);
            t.Enqueue(200, Ok);
            s.Initiate(req);
            Pump(svc);
            Assert.Equal(1, s.State.Turns.Count);
            Assert.True(s.State.Turns[0].Unsolicited);
            Assert.False(s.State.Turns[0].FromPlayer);
            Assert.Contains("Food at 8%", t.Requests[0].Body);
        }

        [Test] public static void Options_RoundTripAndClamp()
        {
            var o = new KiOptions { UiScale = 1.4f, CommsEnabled = true, GroupMaxResponders = 4, Length = ResponseLength.Brief };
            var back = KiOptions.Load(o.Save());
            Assert.Equal(1.4f, back.UiScale);
            Assert.True(back.CommsEnabled);
            Assert.Equal(4, back.GroupMaxResponders);
            Assert.Equal(ResponseLength.Brief, back.Length);
            var bad = new DataNode("X"); bad.Add("uiScale", 50.0); bad.Add("groupMaxResponders", 99);
            var c = KiOptions.Load(bad);
            Assert.Equal(2f, c.UiScale);
            Assert.Equal(8, c.GroupMaxResponders);
            Assert.False(c.CommsEnabled);
        }
    
        // ------------------------------------------------------------------ moderated meetings

        private static string Reply(string content)
        {
            return "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":" + JsonWriter.Write(JsonValue.From(content)) + "}}]}";
        }

        private static ConversationTurn D(string text) { return new ConversationTurn { FromPlayer = true, Text = text }; }
        private static ConversationTurn C(string id, string text) { return new ConversationTurn { Speaker = id, Text = text }; }

        private static ModeratorInput In(List<string> parts, params ConversationTurn[] turns)
        {
            int auto = 0;
            for (int i = turns.Length - 1; i >= 0 && !turns[i].FromPlayer; i--) auto++;
            return new ModeratorInput { Participants = parts, Turns = new List<ConversationTurn>(turns), NameOf = N, Snapshot = Snapshot(), Skipped = new List<string>(), NominatedSinceDirector = new List<string>(), AutoTurns = auto, MaxAutoTurns = 6 };
        }

        [Test] public static void Moderator_DirectAddressWins()
        {
            var parts = new List<string> { "staff:gene", "staff:wernher", "staff:mortimer" };
            var n = Moderator.Nominate(In(parts, D("@Mortimer can we afford a second launch this month?")));
            Assert.Equal("staff:mortimer", n.Id);
            Assert.Contains("asked them directly", n.Reason);
        }

        [Test] public static void Moderator_RelevanceNotParticipantOrder()
        {
            var a = new List<string> { "staff:gene", "staff:wernher", "staff:mortimer" };
            var b = new List<string> { "staff:mortimer", "staff:wernher", "staff:gene" };
            const string q = "What will the budget look like if we recover and reuse the boosters?";
            Assert.Equal("staff:mortimer", Moderator.Nominate(In(a, D(q))).Id);
            Assert.Equal("staff:mortimer", Moderator.Nominate(In(b, D(q))).Id);
            Assert.Equal("staff:wernher", Moderator.Nominate(In(a, D("Can the new engine design handle a heavier lander stage?"))).Id);
            // a general greeting goes to the flight director (chair), not simply the first in the list
            Assert.Equal("staff:gene", Moderator.Nominate(In(b, D("Morning everyone, where do we stand?"))).Id);
        }

        [Test] public static void Moderator_RightOfReplyAndOwedAnswer()
        {
            var parts = new List<string> { "staff:gene", "staff:wernher", "staff:linus" };
            var reply = Moderator.Nominate(In(parts, D("Plan for the Mun?"), C("staff:wernher", "One big stack will do it."), C("staff:gene", "I disagree, a single launch is too risky for the crew.")));
            Assert.Equal("staff:wernher", reply.Id);
            Assert.Contains("objection", reply.Reason);

            var owed = Moderator.Nominate(In(parts, D("Plan for the Mun?"), C("staff:wernher", "Linus, how much science would one landing return?"), C("staff:gene", "Good question, we need that number before we commit.")));
            Assert.Equal("staff:linus", owed.Id);
            Assert.Contains("owes Wernher an answer", owed.Reason);
        }

        [Test] public static void Moderator_ExclusionsDampersAndNaturalEnd()
        {
            var parts = new List<string> { "staff:gene", "staff:wernher", "staff:mortimer" };
            // never the last speaker, never someone skipped
            var inp = In(parts, D("Thoughts on the engine budget?"), C("staff:mortimer", "The engine costs too much."));
            inp.Skipped = new List<string> { "staff:wernher" };
            foreach (var s in Moderator.Score(inp)) { Assert.False(s.Id == "staff:mortimer"); Assert.False(s.Id == "staff:wernher"); }
            // hard cap
            var capped = In(parts, D("Go on."), C("staff:gene", "x"), C("staff:wernher", "y"));
            capped.MaxAutoTurns = 2;
            Assert.True(Moderator.Nominate(capped) == null, "cap reached");
            // closing remarks after a few turns end the discussion
            var done = In(parts, D("Do we launch Tuesday?"), C("staff:gene", "Yes, weather permitting."), C("staff:wernher", "The rocket is ready."), C("staff:mortimer", "Agreed, sounds good to me."));
            Assert.True(Moderator.Nominate(done) == null, "nobody has anything to add");
            // the speaker's hidden hint pulls in the named person; "none" pushes towards the end
            var hinted = In(parts, D("Launch plan?"), C("staff:gene", "We go Tuesday."));
            hinted.ModelHint = "staff:mortimer";
            Assert.Equal("staff:mortimer", Moderator.Nominate(hinted).Id);
            // repeated nominations are damped
            var rep1 = In(parts, D("Budget?"), C("staff:gene", "Ask finance."));
            var first = Moderator.Score(rep1)[0];
            rep1.NominatedSinceDirector = new List<string> { first.Id, first.Id };
            Assert.True(Moderator.Score(rep1)[0].Score < first.Score);
        }

        [Test] public static void Moderator_NextTagStrippedAndResolved()
        {
            var parts = new List<string> { "staff:gene", "staff:mortimer" };
            string hint, why;
            Assert.Equal("Fine by me.", Moderator.StripNextTag("Fine by me.\n[[next: Mortimer | cost question]]", parts, N, out hint, out why));
            Assert.Equal("staff:mortimer", hint); Assert.Equal("cost question", why);
            Moderator.StripNextTag("Done. [[next: none | settled]]", parts, N, out hint, out why);
            Assert.Equal(Moderator.HintNone, hint);
            Assert.Equal("Cut off here", Moderator.StripNextTag("Cut off here [[next: Mor", parts, N, out hint, out why));
            Assert.True(hint == null);
            Assert.Equal("No tag.", Moderator.StripNextTag("No tag.", parts, N, out hint, out why));
            Moderator.StripNextTag("x [[next: Walt | ?]]", parts, N, out hint, out why);
            Assert.True(hint == null, "non-participant ignored");
        }

        [Test] public static void Moderated_IsDefaultAndOnlyAcceptedSpeakersCost()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, new AgencyMemory());
            var g = mgr.CreateGroup("Mun", new[] { "staff:gene", "staff:wernher", "staff:mortimer" });
            var gs = mgr.ForGroup(g);
            Assert.Equal(GroupMode.Moderated, gs.Mode);

            gs.Send("@Wernher can the lander carry two kerbals?");
            Assert.Equal(0, t.Requests.Count);
            Assert.True(gs.HasNominee);
            Assert.Equal("staff:wernher", g.NomineeId);

            gs.SkipNominee();                         // skipped: no reply generated
            Assert.Equal(0, t.Requests.Count);
            Assert.False(g.NomineeId == "staff:wernher");

            gs.GiveFloorTo("staff:wernher");          // Director picks him after all
            t.Enqueue(200, Reply("Yes, with the new pod. The extra mass costs fuel though.\n[[next: Mortimer | fuel cost]]"));
            Pump(svc);
            Assert.Equal(1, t.Requests.Count);
            Assert.Contains("MODERATED MEETING", t.Requests[0].Body);
            var last = g.Turns[g.Turns.Count - 1];
            Assert.Equal("staff:wernher", last.Speaker);
            Assert.NotContains("[[", last.Text);
            Assert.Equal("staff:mortimer", g.NomineeId);
            Assert.Equal(1, g.AutoTurns);

            gs.EndMeeting();
            Assert.False(gs.HasNominee);
            Assert.Equal("adjourned", g.Floor);
            Assert.Equal(1, t.Requests.Count);
        }

        [Test] public static void Moderated_DirectorCanAlwaysInterrupt()
        {
            var t = new FakeTransport { Hang = true }; ManualClock c; var svc = Svc(t, out c);
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, new AgencyMemory());
            var g = mgr.CreateGroup("Ops", new[] { "staff:gene", "staff:gus", "staff:walt" });
            var gs = mgr.ForGroup(g);
            gs.Send("@Gus how is the launchpad?");
            gs.AcceptNominee();
            Assert.True(gs.Busy);
            int turns = g.Turns.Count;
            gs.Send("Stop. @Walt, what do we tell the press?");   // interrupts Gus mid-reply
            Pump(svc, 6);
            Assert.False(gs.Busy);
            Assert.Equal(turns + 1, g.Turns.Count);               // only the Director's new message
            Assert.Equal("staff:walt", g.NomineeId);
            Assert.True(gs.LastError == null, "interrupt is not an error");
        }

        [Test] public static void Moderated_BoundedAndRecovers()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, new AgencyMemory());
            mgr.Options.ModeratedMaxTurns = 2;
            var g = mgr.CreateGroup("Ops", new[] { "staff:gene", "staff:wernher", "staff:mortimer" });
            var gs = mgr.ForGroup(g);
            gs.Send("@Gene @Wernher @Mortimer quick round on the engine budget?");
            for (int i = 0; i < 2; i++)
            {
                Assert.True(gs.HasNominee, "nominee " + i);
                t.Enqueue(200, Reply("Point " + i + " about the engine budget. [[next: " + (i == 0 ? "Mortimer" : "Gene") + " | budget]]"));
                gs.AcceptNominee();
                Pump(svc);
            }
            Assert.False(gs.HasNominee);
            Assert.Equal("paused", g.Floor);
            Assert.Equal(2, t.Requests.Count);
            gs.InviteDiscussion();                                // Director re-opens: fresh budget
            Assert.True(gs.HasNominee);
            // a failed reply keeps the nominee and can be retried
            t.Enqueue(401, "{\"error\":{\"message\":\"bad key\"}}");
            var who = g.NomineeId;
            gs.AcceptNominee();
            Pump(svc);
            Assert.True(gs.LastError != null, "error shown");
            Assert.Equal(who, g.NomineeId);
            t.Enqueue(200, Reply("Recovered."));
            gs.Retry(); Pump(svc);
            Assert.Equal("Recovered.", g.Turns[g.Turns.Count - 1].Text);
        }

        [Test] public static void Moderated_OptionalLlmNomination()
        {
            var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
            var mgr = new ConversationManager(svc, new Game { Snap = Snapshot() }, new AgencyMemory());
            mgr.Options.ModeratedLlmNomination = true;
            var g = mgr.CreateGroup("Ops", new[] { "staff:gene", "staff:wernher", "staff:mortimer" });
            var gs = mgr.ForGroup(g);
            t.Enqueue(200, Reply("{\"next\":\"Mortimer\",\"reason\":\"it is about money\"}"));
            gs.Send("Should we take the tourism contract?");
            Pump(svc);
            Assert.Equal(1, t.Requests.Count);
            Assert.Contains("Do not write any dialogue", t.Requests[0].Body);
            Assert.Equal("staff:mortimer", g.NomineeId);
            Assert.Equal("it is about money", g.NomineeReason);
            // a direct @mention needs no nomination request
            gs.Send("@Gene your view?");
            Assert.Equal(1, t.Requests.Count);
            Assert.Equal("staff:gene", g.NomineeId);
            // a broken nomination reply falls back to local scoring silently
            t.Enqueue(200, Reply("I think Wernher maybe"));
            gs.Send("What about the engine design for it?");
            Pump(svc);
            Assert.True(gs.HasNominee);
            Assert.True(gs.LastError == null);
        }

        [Test] public static void Moderated_StatePersistsAndOldSavesKeepTheirMode()
        {
            var m = new AgencyMemory();
            var g = new GroupConversation { Title = "M", Participants = { "staff:gene", "staff:walt" }, Mode = "Moderated", NomineeId = "staff:walt", NomineeReason = "press", Floor = "nominated", AutoTurns = 2, NextHint = "none" };
            g.Skipped.Add("staff:gene"); g.Nominated.Add("staff:walt");
            m.Groups.Add(g);
            var back = MemorySerializer.Load(MemorySerializer.Save(m)).Groups[0];
            Assert.Equal("Moderated", back.Mode);
            Assert.Equal("staff:walt", back.NomineeId);
            Assert.Equal("press", back.NomineeReason);
            Assert.Equal("nominated", back.Floor);
            Assert.Equal(2, back.AutoTurns);
            Assert.Equal("staff:gene", back.Skipped[0]);
            Assert.Equal("staff:walt", back.Nominated[0]);

            var old = new DataNode(MemorySerializer.RootName);
            old.Add("schemaVersion", 2);
            old.AddNode("GROUP").Add("id", "abc").Add("title", "Old").Add("participant", "staff:gene");
            Assert.Equal("Economical", MemorySerializer.Load(old).Groups[0].Mode);

            // options: v1 files (implicit Economical default) move to Moderated; an explicit v2 choice is kept
            var v1 = new DataNode("KERBINTELLIGENCE_OPTIONS"); v1.Add("groupDefaultMode", "Economical");
            Assert.Equal(GroupMode.Moderated, KiOptions.Load(v1).GroupDefaultMode);
            var v2 = new KiOptions { GroupDefaultMode = GroupMode.Independent, ModeratedMaxTurns = 99 };
            var o = KiOptions.Load(v2.Save());
            Assert.Equal(GroupMode.Independent, o.GroupDefaultMode);
            Assert.Equal(12, o.ModeratedMaxTurns);
            Assert.False(new KiOptions().ModeratedLlmNomination);
        }
    
        // ------------------------------------------------------------------ RP-1 mode

        private static Rp1Leader L(string strategy, string person, string name, string dept, string slot, params string[] effects)
        {
            return new Rp1Leader { StrategyName = strategy, PersonKey = person, Name = name, Department = dept, SlotTitle = slot, Biography = name + " biography from RP-1.", Effects = new List<string>(effects), AppointedUT = 1000 };
        }

        private static void Rp1(Action body)
        {
            AgencyProfile.Mode = AgencyMode.Rp1;
            try { body(); }
            finally { AgencyProfile.Mode = AgencyMode.Stock; StaffCatalog.SetRp1Leaders(null); }
        }

        private static GameStateSnapshot Rp1Snapshot(params Rp1Leader[] leaders)
        {
            var s = Snapshot();
            s.Rp1 = new Rp1Info { Confidence = 1234, Engineers = 85, Researchers = 12, Applicants = 3, UnassignedEngineers = 5, ProgramSlots = 3, SpaceCenter = "Cape Canaveral" };
            s.Rp1.Leaders.AddRange(leaders);
            foreach (var d in new[] { "Administration", "Engineering", "FlightDirector", "Science" })
                if (!leaders.Any(l => l.Department == d)) s.Rp1.VacantSlots.Add(d == "Engineering" ? "Chief Designer" : d == "FlightDirector" ? "Flight Director" : d == "Science" ? "Chief Scientist" : d);
            s.Rp1.Contractors.Add(L("contractorAerojet", "contractorAerojet", "Aerojet", "MainContractor", "Main Contractor", "-10% engine cost"));
            s.Rp1.ActivePrograms.Add(new Rp1Program { Name = "EarlyXPlanes", Title = "X-Plane Research", Objectives = "Complete X-Planes contracts.", HumanSpaceflight = true, DeadlineUT = s.UT + 30 * 86400.0, TotalFunding = 800000, FundsPaidOut = 120000 });
            s.Rp1.CompletedPrograms.Add(new Rp1Program { Name = "SuborbRocketDev", Title = "Suborbital Rocket Development" });
            s.Rp1.LaunchComplexes.Add(new Rp1LaunchComplex { Name = "LC-1", Type = "Pad", MassMax = 20, HumanRated = false, Operational = true, Engineers = 40, MaxEngineers = 60, BuildQueue = 2 });
            s.Calendar.DaySeconds = 86400; s.Calendar.YearSeconds = 31536000;
            return s;
        }

        private static readonly Rp1Leader Korolev = L("leaderKorolev", "leaderKorolev", "Sergei Korolev", "Engineering", "Chief Designer", "-5% engine research time");
        private static readonly Rp1Leader Kranz = L("leaderKranz", "leaderKranz", "Gene Kranz", "FlightDirector", "Flight Director");
        private static readonly Rp1Leader KorolevAdmin = L("leaderKorolevAdmin", "leaderKorolev", "Sergei Korolev", "Administration", "Administration");
        private static readonly Rp1Leader Glushko = L("leaderGlushko", "leaderGlushko", "Valentin Glushko", "Engineering", "Chief Designer");

        [Test] public static void Rp1_LeadersReplaceStockStaff()
        {
            Rp1(() =>
            {
                StaffCatalog.SetRp1Leaders(new List<Rp1Leader> { Kranz, Korolev, Rp1Snapshot().Rp1.Contractors[0] });
                Assert.Equal(2, StaffCatalog.All.Count);                       // contractors are not people
                Assert.Equal("Sergei Korolev", StaffCatalog.All[0].Name);       // ordered by department: Engineering before Flight Director
                Assert.False(StaffCatalog.All.Any(x => x.Id == "gene"));
                Assert.False(StaffCatalog.IsActive("staff:gene"));
                Assert.True(StaffCatalog.IsActive("staff:rp1.leaderKranz"));
                Assert.Equal("Gene Kranz", StaffCatalog.ForRole("controller").Name);   // controller falls back to the flight director
                Assert.True(StaffCatalog.ForRole("finance") == null, "no Administration leader: finance is vacant");
                Assert.True(StaffCatalog.ForRole("science") == null);
            });
            Assert.Equal(7, StaffCatalog.All.Count);                            // stock again outside RP-1
            Assert.True(StaffCatalog.IsActive("staff:gene"));
        }

        [Test] public static void Rp1_PromptIsTheRealLeader()
        {
            Rp1(() =>
            {
                StaffCatalog.SetRp1Leaders(new List<Rp1Leader> { Korolev, Kranz });
                var k = StaffCatalog.Find("staff:rp1.leaderKorolev");
                var req = PromptBuilder.BuildStaffRequest(k, new CharacterState { Id = k.CharacterId }, new AgencyMemory(), Rp1Snapshot(Korolev, Kranz), "What engine should we build?");
                Assert.Contains("You are Sergei Korolev, appointed Chief Designer", req.SystemPrompt);
                Assert.Contains("Sergei Korolev biography from RP-1.", req.SystemPrompt);
                Assert.Contains("-5% engine research time", req.SystemPrompt);
                Assert.Contains("Gene Kranz (Flight Director)", req.SystemPrompt);
                Assert.Contains("No kerbals", req.SystemPrompt);
                Assert.NotContains("Kerbal Space Center", req.SystemPrompt);
                Assert.NotContains("recognisably Kerbal", req.SystemPrompt);
                var brief = req.Messages[req.Messages.Count - 1].Content;
                Assert.Contains("#LEADERSHIP", brief);
                Assert.Contains("Chief Scientist: vacant", brief);
                Assert.Contains("Aerojet (Main Contractor: -10% engine cost)", brief);
                Assert.Contains("#LAUNCH COMPLEXES at Cape Canaveral", brief);
                Assert.Contains("LC-1 (Pad) max 20 t not human-rated | engineers 40/60 | build queue 2", brief);
                Assert.Contains("confidence=1,234 engineers=85 (unassigned 5) researchers=12 applicants=3 programs=1/3 slots", brief);

                var crew = Rp1Snapshot().Crew[0];
                var astro = PromptBuilder.AstronautIdentity(crew, new CharacterState());
                Assert.NotContains("kerbal", astro);
            });
            // stock prompt unchanged
            var gene = StaffCatalog.Find("staff:gene");
            var stock = PromptBuilder.BuildStaffRequest(gene, new CharacterState { Id = gene.CharacterId }, new AgencyMemory(), Snapshot(), "hi");
            Assert.Contains("at the Kerbal Space Center", stock.SystemPrompt);
            Assert.NotContains("#LEADERSHIP", stock.Messages[stock.Messages.Count - 1].Content);
        }

        [Test] public static void Rp1_ProgramsInBriefingAndDeadlineComms()
        {
            Rp1(() =>
            {
                var s = Rp1Snapshot(KorolevAdmin);
                StaffCatalog.SetRp1Leaders(s.Rp1.Leaders);
                var brief = ContextBuilder.BuildForSections(ContextSection.Contracts | ContextSection.Agency, "program status", s, new AgencyMemory(), 20000);
                Assert.Contains("#PROGRAMS active(1)", brief);
                Assert.Contains("X-Plane Research [crewed] | deadline in", brief);
                Assert.Contains("funding paid 120,000/800,000", brief);
                Assert.Contains("completed: Suborbital Rocket Development", brief);

                var raised = new CommsScheduler().Evaluate(s, new AgencyMemory(), On(), 1000, 1);
                var dl = raised.FirstOrDefault(r => r.Subject.StartsWith("Program deadline"));
                Assert.True(dl != null, "deadline request");
                Assert.Equal("staff:rp1.leaderKorolev", dl.CharacterId);
                Assert.False(raised.Any(r => r.CharacterId != null && r.CharacterId.StartsWith("staff:") && !r.CharacterId.StartsWith("staff:rp1.")), "no stock staff in RP-1");

                StaffCatalog.SetRp1Leaders(new List<Rp1Leader>());
                var none = new CommsScheduler().Evaluate(Rp1Snapshot(), new AgencyMemory(), On(), 1000, 1);
                Assert.False(none.Any(r => r.CharacterId.StartsWith("staff:")), "vacant leadership: nobody from management calls");
            });
        }

        [Test] public static void Rp1_AppointmentsHandoverAndMeetings()
        {
            Rp1(() =>
            {
                var m = new AgencyMemory();
                Func<double, string> date = ut => "Day " + (int)(ut / 86400);
                var s = Rp1Snapshot(Korolev, Kranz);
                var c1 = Rp1Roster.Sync(m, s.Rp1, 2000, date);
                Assert.Equal(2, c1.Count);
                Assert.Equal(0, Rp1Roster.Sync(m, s.Rp1, 3000, date).Count);   // nothing changed
                var g = new GroupConversation { Title = "Design review", Participants = { "staff:rp1.leaderKorolev", "staff:rp1.leaderKranz" }, NomineeId = "staff:rp1.leaderKorolev", Floor = "nominated" };
                m.Groups.Add(g);

                // Glushko replaces Korolev as Chief Designer
                var c2 = Rp1Roster.Sync(m, Rp1Snapshot(Glushko, Kranz).Rp1, 90000, date);
                Assert.True(c2.Contains("Sergei Korolev left the post of Chief Designer."));
                Assert.True(c2.Contains("Valentin Glushko was appointed Chief Designer, succeeding Sergei Korolev."));
                Assert.False(g.Participants.Contains("staff:rp1.leaderKorolev"));
                Assert.Equal("", g.NomineeId);
                Assert.True(m.Events.Any(e => e.Type == EventType.Appointment && e.Text.Contains("Glushko")));
                var gl = StaffCatalog.Find("staff:rp1.leaderGlushko");
                Assert.Contains("succeeding Sergei Korolev", Rp1Roster.Handover(m, gl));
                Assert.False(StaffCatalog.IsActive("staff:rp1.leaderKorolev"));
                Assert.Equal("Sergei Korolev", StaffCatalog.Find("staff:rp1.leaderKorolev").Name);   // history stays readable

                // Korolev returns as head of Administration: same person, same memory, knows his earlier post
                Rp1Roster.Sync(m, Rp1Snapshot(Glushko, Kranz, KorolevAdmin).Rp1, 200000, date);
                var kAdmin = StaffCatalog.Find("staff:rp1.leaderKorolev");
                Assert.Equal("Administration", kAdmin.Department);
                Assert.Contains("previously served this program as Chief Designer", Rp1Roster.Handover(m, kAdmin));

                var back = MemorySerializer.Load(MemorySerializer.Save(m));
                Assert.Equal(m.Appointments.Count, back.Appointments.Count);
                Assert.Equal("Day 0", back.Appointments.First(a => a.Name == "Valentin Glushko").FromDate);   // RP-1 DateActivated, not the sync time
                Assert.True(back.Appointments.First(a => a.Name == "Sergei Korolev" && a.Department == "Engineering").ToUT.HasValue);
            });
        }

        [Test] public static void Rp1_DepartedLeaderCannotBeAskedAndModeratorUsesRoles()
        {
            Rp1(() =>
            {
                var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
                var s = Rp1Snapshot(KorolevAdmin, Kranz, Glushko);
                StaffCatalog.SetRp1Leaders(s.Rp1.Leaders);
                var mgr = new ConversationManager(svc, new Game { Snap = s }, new AgencyMemory());

                // moderator: a general question goes to the head of the program, an engine question to the chief designer
                var parts = new List<string> { "staff:rp1.leaderKranz", "staff:rp1.leaderGlushko", "staff:rp1.leaderKorolev" };
                Func<string, string> nameOf = mgr.NameOf;
                var inp = new ModeratorInput { Participants = parts, Turns = new List<ConversationTurn> { new ConversationTurn { FromPlayer = true, Text = "Good morning, where do we stand?" } }, NameOf = nameOf, Snapshot = s, Skipped = new List<string>(), NominatedSinceDirector = new List<string>() };
                Assert.Equal("staff:rp1.leaderKorolev", Moderator.Nominate(inp).Id);
                inp.Turns[0].Text = "Can the new engine design and its thrust handle a heavier booster stage?";
                Assert.Equal("staff:rp1.leaderGlushko", Moderator.Nominate(inp).Id);

                // Glushko leaves: his chat stays readable but can't be continued
                var session = mgr.ForCharacterId("staff:rp1.leaderGlushko");
                StaffCatalog.SetRp1Leaders(new List<Rp1Leader> { KorolevAdmin, Kranz });
                session.Ask("Status of the engine?");
                Assert.Equal(0, t.Requests.Count);
                Assert.Contains("no longer holds a post", session.LastError.ErrorMessage);
                Assert.Equal("Valentin Glushko", mgr.NameOf("staff:rp1.leaderGlushko"));
            });
        }

        // Same members as LegionIX.SpaceCenterIdentity.Agency
        private static class FakeAgency
        {
            public static bool Configured = true;
            public static string N = "ESA", F = "European Space Agency";
            public static bool IsConfigured { get { return Configured; } }
            public static string Id { get { return "d7784feb-b077-4a28-8d1f-799340f88e48"; } }
            public static string Name { get { return N; } }
            public static string FullName { get { return F; } }
        }

        private static class WrongAgency { public static string Name { get { return "X"; } } }

        [Test] public static void AgencyIdentity_IsReadWhenNamed()
        {
            Assert.True(AgencyIdentityLink.Connect(null) == null);
            Assert.True(AgencyIdentityLink.Connect(typeof(WrongAgency)) == null);
            var link = AgencyIdentityLink.Connect(typeof(FakeAgency));
            try
            {
                var s = Snapshot(); link.Read(s);
                Assert.Equal("ESA (European Space Agency)", s.AgencyLabel);
                Assert.Equal("d7784feb-b077-4a28-8d1f-799340f88e48", s.AgencyId);

                FakeAgency.N = FakeAgency.F = "Asgard Space Agency";
                s = Snapshot(); link.Read(s);
                Assert.Equal("Asgard Space Agency", s.AgencyLabel);

                FakeAgency.Configured = false;
                s = Snapshot(); link.Read(s);
                Assert.Equal("", s.AgencyLabel);
                Assert.True(s.AgencyId.Length > 0);
            }
            finally { FakeAgency.Configured = true; FakeAgency.N = "ESA"; FakeAgency.F = "European Space Agency"; }
        }

        [Test] public static void AgencyIdentity_ReachesEveryKindOfConversation()
        {
            foreach (var named in new[] { true, false })
            {
                var t = new FakeTransport(); ManualClock c; var svc = Svc(t, out c);
                var s = Snapshot();
                if (named) AgencyIdentityLink.Connect(typeof(FakeAgency)).Read(s);
                var mgr = new ConversationManager(svc, new Game { Snap = s }, new AgencyMemory());
                var gene = StaffCatalog.Find("staff:gene");
                var val = s.FindCrew("Valentina Kerman");
                var state = mgr.Memory.GetOrCreate("staff:gene", CharacterKind.Staff, gene.Name);
                var g = mgr.ForGroup(mgr.CreateGroup("Test", new[] { "staff:gene", "kerbal:Valentina Kerman" }));
                var prompts = new List<string>
                {
                    PromptBuilder.BuildStaffRequest(gene, state, mgr.Memory, s, "Who do we work for?").SystemPrompt,
                    PromptBuilder.BuildAstronautRequest(val, state, mgr.Memory, s, "Who do we work for?").SystemPrompt,
                    g.BuildEconomicalRequest(s, new List<string> { "staff:gene" }, "Hello", false).SystemPrompt,
                    g.BuildIndependentRequest(s, "staff:gene", "Hello", false).SystemPrompt,
                    g.BuildIndependentRequest(s, "kerbal:Valentina Kerman", "Hello", false).SystemPrompt,
                };
                foreach (var p in prompts) Assert.Equal(named, p.Contains("Your agency is called ESA (European Space Agency)."));
                Assert.Equal(named, ContextBuilder.BuildForStaff(gene, "status", s, mgr.Memory).Contains("name=ESA (European Space Agency)"));
            }
        }
    }
}

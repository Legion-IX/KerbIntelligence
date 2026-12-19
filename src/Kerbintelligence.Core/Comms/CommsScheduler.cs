using System;
using System.Collections.Generic;
using System.Globalization;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core.Comms
{
    /// <summary>
    /// Decides — locally, deterministically, without any LLM call — when a character asks to speak with the Director.
    /// Every trigger is grounded in the live snapshot or the recorded event log; the facts that fired it are stored with
    /// the request and only turned into dialogue when the Director accepts the call.
    /// </summary>
    public sealed class CommsScheduler
    {
        public sealed class Candidate
        {
            public string CharacterId, Kind, Subject, Facts, DedupeKey;
            public CommPriority Priority;
            public double Probability;
        }

        private readonly Dictionary<string, double> _lastRaisedReal = new Dictionary<string, double>(); // characterId → real seconds
        private double _lastGlobalReal = -1e9;
        private string _lastEventIdSeen;

        public const double CriticalResourceFraction = 0.05;
        public const double LowResourceFraction = 0.15;
        public static readonly string[] LifeSupport = { "Food", "Water", "Oxygen", "ElectricCharge" };

        private static readonly Dictionary<string, float> StaffTalkativeness = new Dictionary<string, float>
        {
            { "flight", 1.0f }, { "controller", 1.2f }, { "design", 0.8f }, { "science", 1.1f },
            { "finance", 0.9f }, { "pr", 1.0f }, { "ops", 0.7f }, { "admin", 0.9f },
        };

        /// <summary>
        /// Evaluate triggers and add new requests to memory. Returns the requests raised this call.
        /// </summary>
        /// <param name="nowReal">Real-time seconds (monotonic).</param>
        /// <param name="warpRate">Current time-warp multiplier.</param>
        public List<CommRequest> Evaluate(GameStateSnapshot s, AgencyMemory m, KiOptions o, double nowReal, float warpRate)
        {
            var raised = new List<CommRequest>();
            if (!o.CommsEnabled || s == null || m == null) return raised;
            ExpireOld(m, s.UT);

            var candidates = new List<Candidate>();
            ResourceTriggers(s, candidates);
            CommsLossTriggers(s, candidates);
            KerbalismTriggers(s, candidates);
            EventTriggers(s, m, candidates);
            AgencyTriggers(s, m, candidates);
            CrewTriggers(s, m, o, candidates);

            // highest priority first, so critical reports are never crowded out
            var order = new Dictionary<Candidate, int>();
            for (int i = 0; i < candidates.Count; i++) order[candidates[i]] = i;
            candidates.Sort((x, y) => x.Priority != y.Priority ? y.Priority.CompareTo(x.Priority) : order[x].CompareTo(order[y])); // stable
            var seenEvent = new HashSet<string>();
            foreach (var c in candidates)
            {
                if (string.IsNullOrEmpty(c.CharacterId)) continue;   // role vacant (RP-1 slot without a leader)
                // one person never gets two requests about the same event (RP-1 roles can share a holder)
                string root = c.DedupeKey.EndsWith(":walt") || c.DedupeKey.EndsWith(":gene") ? c.DedupeKey.Substring(0, c.DedupeKey.LastIndexOf(':')) : c.DedupeKey;
                if (!seenEvent.Add(c.CharacterId + "|" + root)) continue;
                if (m.CommHistory.ContainsKey(c.DedupeKey)) continue;
                bool critical = c.Priority == CommPriority.Critical;
                if (!critical && warpRate > o.CommsWarpSuppressAbove) continue;
                if (!critical && m.MutedCharacters.Contains(c.CharacterId)) continue;
                if (!critical && PendingCount(m) >= o.CommsMaxPending) continue;
                if (HasPendingFrom(m, c.CharacterId, c.Kind)) continue;
                double last;
                if (!critical && _lastRaisedReal.TryGetValue(c.CharacterId, out last) && nowReal - last < o.CommsCharacterCooldownMinutes * 60) continue;
                if (!critical && nowReal - _lastGlobalReal < o.CommsGlobalCooldownMinutes * 60) continue;

                double p = Math.Min(1.0, c.Probability * o.CommsChattiness * Talkativeness(c.CharacterId, s));
                if (critical) p = 1.0;
                // same key + same real-time hour → same roll, so repeated evaluations can't "re-roll" a trigger
                if (Roll(m.SaveId, c.DedupeKey, nowReal) >= p) continue;

                var req = new CommRequest
                {
                    CharacterId = c.CharacterId, Kind = c.Kind, Subject = c.Subject, Facts = c.Facts, DedupeKey = c.DedupeKey,
                    Priority = c.Priority, Status = CommStatus.Pending, CreatedUT = s.UT, CreatedRealUtc = DateTime.UtcNow,
                };
                m.Comms.Add(req);
                Remember(m, c.DedupeKey, s.UT);
                _lastRaisedReal[c.CharacterId] = nowReal;
                if (!critical) _lastGlobalReal = nowReal;
                raised.Add(req);
                m.Touch();
            }
            return raised;
        }

        // ------------------------------------------------------------------ trigger families

        private static void ResourceTriggers(GameStateSnapshot s, List<Candidate> outList)
        {
            foreach (var v in s.Vessels)
            {
                if (v.Crew.Count == 0 || !ContextBuilder.IsCraft(v)) continue;
                if (v.CommConnected == false) continue; // they cannot call
                foreach (var r in v.Resources)
                {
                    if (Array.IndexOf(LifeSupport, r.Name) < 0 || r.Max <= 0) continue;
                    double f = r.Amount / r.Max;
                    if (f >= LowResourceFraction) continue;
                    bool crit = f < CriticalResourceFraction;
                    string speaker = PickCrew(s, v, preferAnxious: true);
                    if (speaker == null) continue;
                    outList.Add(new Candidate
                    {
                        CharacterId = AstronautPersona.CharacterId(speaker),
                        Kind = "resource-warning",
                        Priority = crit ? CommPriority.Critical : CommPriority.High,
                        Subject = r.Name + " at " + Pct(f) + " aboard " + v.Name,
                        Facts = v.Name + " (crew: " + string.Join(", ", v.Crew.ToArray()) + ") has " + r.Name + " at " + Pct(f) + " (" + ContextBuilder.Amount(r.Amount) + " of " + ContextBuilder.Amount(r.Max) + ").",
                        DedupeKey = "res:" + v.Id + ":" + r.Name + ":" + (crit ? "crit" : "low"),
                        Probability = crit ? 1.0 : 0.85,
                    });
                }
            }
        }

        private static void CommsLossTriggers(GameStateSnapshot s, List<Candidate> outList)
        {
            foreach (var v in s.Vessels)
            {
                if (v.CommConnected != false || !ContextBuilder.IsCraft(v)) continue;
                bool crewed = v.Crew.Count > 0;
                outList.Add(new Candidate
                {
                    CharacterId = R("controller"),
                    Kind = "report",
                    Priority = crewed ? CommPriority.High : CommPriority.Normal,
                    Subject = "Lost contact with " + v.Name,
                    Facts = "Mission Control has no communication link with " + v.Name + " (" + (crewed ? "crewed: " + string.Join(", ", v.Crew.ToArray()) : "uncrewed") + "), currently " + v.Situation.ToLowerInvariant().Replace('_', ' ') + " at " + v.Body + ".",
                    DedupeKey = "los:" + v.Id,
                    Probability = crewed ? 0.9 : 0.35,
                });
            }
        }

        private static void KerbalismTriggers(GameStateSnapshot s, List<Candidate> outList)
        {
            foreach (var v in s.Vessels)
            {
                var k = v.Kerbalism;
                if (k == null || v.Crew.Count == 0 || v.CommConnected == false) continue;
                string speaker = PickCrew(s, v, preferAnxious: true);
                if (speaker == null) continue;
                string id = AstronautPersona.CharacterId(speaker);
                if (k.StormInProgress == true)
                    outList.Add(Make(id, "radiation", CommPriority.Critical, "Solar storm hitting " + v.Name,
                        "A solar storm is in progress at " + v.Name + "." + RadText(k), "rad:storm:" + v.Id + ":" + (long)(s.UT / s.Calendar.DaySeconds), 1.0));
                else if (k.HabitatRadiationRadPerHour.HasValue && k.HabitatRadiationRadPerHour.Value > 0.05)
                    outList.Add(Make(id, "radiation", k.HabitatRadiationRadPerHour.Value > 0.5 ? CommPriority.Critical : CommPriority.High,
                        "High radiation aboard " + v.Name, v.Name + " habitat radiation is high." + RadText(k), "rad:high:" + v.Id, 0.9));
                else if (k.InnerBelt == true || k.OuterBelt == true)
                    outList.Add(Make(id, "radiation", CommPriority.Normal, v.Name + " is inside a radiation belt",
                        v.Name + " is inside the " + (k.InnerBelt == true ? "inner" : "outer") + " radiation belt of " + v.Body + "." + RadText(k), "rad:belt:" + v.Id, 0.6));
                if (k.Malfunction == true)
                    outList.Add(Make(R("ops"), "failure", k.Critical == true ? CommPriority.Critical : CommPriority.High,
                        "Malfunction on " + v.Name, "Kerbalism reports a " + (k.Critical == true ? "critical " : "") + "component malfunction aboard " + v.Name + ".", "malf:" + v.Id, 0.9));
            }
            foreach (var c in s.Crew)
            {
                if (c.Kerbalism == null || c.Status == "Dead" || c.Status == "Missing") continue;
                foreach (var r in c.Kerbalism.Rules)
                {
                    if (!r.Danger.HasValue || r.Value < r.Danger.Value) continue;
                    var v = string.IsNullOrEmpty(c.VesselId) ? null : s.FindVessel(c.VesselId);
                    if (v != null && v.CommConnected == false) continue;
                    outList.Add(Make(AstronautPersona.CharacterId(c.Name), "health", CommPriority.Critical, c.Name + ": " + r.Name + " at danger level",
                        c.Name + "'s Kerbalism " + r.Name + " value is " + r.Value.ToString("0.###", CultureInfo.InvariantCulture) + ", at or above the danger threshold " + r.Danger.Value.ToString("0.###", CultureInfo.InvariantCulture) +
                        (r.Fatal.HasValue ? " (fatal at " + r.Fatal.Value.ToString("0.###", CultureInfo.InvariantCulture) + ")" : "") + ".",
                        "health:" + c.Name + ":" + r.Name + ":danger", 1.0));
                }
            }
        }

        private void EventTriggers(GameStateSnapshot s, AgencyMemory m, List<Candidate> outList)
        {
            // only events recorded since the scheduler last looked
            int start = 0;
            if (_lastEventIdSeen != null)
            {
                start = m.Events.Count;
                for (int i = m.Events.Count - 1; i >= 0; i--) if (m.Events[i].Id == _lastEventIdSeen) { start = i + 1; break; }
            }
            else start = m.Events.Count; // first run after load: don't replay history
            if (m.Events.Count > 0) _lastEventIdSeen = m.Events[m.Events.Count - 1].Id;

            for (int i = start; i < m.Events.Count; i++)
            {
                var e = m.Events[i];
                string key = "evt:" + e.Id;
                switch (e.Type)
                {
                    case EventType.Landing:
                        foreach (var k in e.Kerbals)
                            outList.Add(Make(AstronautPersona.CharacterId(k), "science-report", CommPriority.Normal, k + " reports from " + e.Body, e.Text, key + ":" + k, 0.7));
                        if (e.Kerbals.Count == 0) outList.Add(Make(R("science"), "science-report", CommPriority.Low, "Landing on " + e.Body, e.Text, key, 0.4));
                        break;
                    case EventType.CrewKilled:
                        outList.Add(Make(R("pr"), "concern", CommPriority.High, "Public reaction: " + e.Text, e.Text, key + ":walt", 0.9));
                        outList.Add(Make(R("flight"), "concern", CommPriority.High, (StaffCatalog.ForRole("flight") != null ? StaffCatalog.ForRole("flight").Title : "Flight Director") + " on: " + e.Text, e.Text, key + ":gene", 0.8));
                        break;
                    case EventType.VesselLost:
                        outList.Add(Make(R("flight"), "report", CommPriority.Normal, e.Text, e.Text, key, 0.5));
                        break;
                    case EventType.Milestone:
                        outList.Add(Make(R("pr"), "recommendation", CommPriority.Low, "Milestone: " + e.Text, e.Text, key, 0.4));
                        break;
                    case EventType.ContractCompleted:
                        outList.Add(Make(R("finance"), "report", CommPriority.Low, e.Text, e.Text, key, 0.25));
                        break;
                    case EventType.TechResearched:
                        outList.Add(Make(R("design"), "report", CommPriority.Low, e.Text, e.Text, key, 0.3));
                        break;
                    case EventType.Discovery:
                        outList.Add(Make(R("controller"), "report", CommPriority.Normal, e.Text, e.Text, key, 0.6));
                        break;
                    case EventType.SoiChange:
                        foreach (var k in e.Kerbals)
                            outList.Add(Make(AstronautPersona.CharacterId(k), "check-in", CommPriority.Low, k + ": arrived at " + e.Body, e.Text, key + ":" + k, 0.35));
                        break;
                }
            }
        }

        private static void AgencyTriggers(GameStateSnapshot s, AgencyMemory m, List<Candidate> outList)
        {
            double day = s.Calendar.DaySeconds > 0 ? s.Calendar.DaySeconds : 21600;
            long tenDays = (long)(s.UT / (10 * day));
            int active = 0, offered = 0;
            foreach (var c in s.Contracts) { if (c.State == "Active") active++; else if (c.State == "Offered") offered++; }
            if (active == 0 && offered > 0)
                outList.Add(Make(R("flight"), "recommendation", CommPriority.Normal, "No active contracts",
                    "The agency has no active contracts and " + offered + " offered.", "gene:idle:" + tenDays, 0.4));

            if (s.Rp1 != null)
            {
                // RP-1: research is time-based and funding comes from programs, so the stock science/funds nudges don't apply.
                foreach (var pr in s.Rp1.ActivePrograms)
                {
                    if (!pr.DeadlineUT.HasValue || pr.ObjectivesCompletedUT.HasValue) continue;
                    double left = pr.DeadlineUT.Value - s.UT;
                    double year = s.Calendar.YearSeconds > 0 ? s.Calendar.YearSeconds : 31536000;
                    if (left > 0 && left < year / 4)
                        outList.Add(Make(R("admin"), "concern", left < year / 12 ? CommPriority.High : CommPriority.Normal, "Program deadline: " + pr.Title,
                            "The " + pr.Title + " program's objectives are not complete and its deadline is in " + ContextBuilder.Duration(left, s) + ".", "program:deadline:" + pr.Name + ":" + (left < year / 12 ? "1" : "3"), 0.6));
                }
            }
            else if (s.Science.HasValue && s.ResearchableTech.Count > 0)
            {
                var cheapest = s.ResearchableTech[0];
                foreach (var t in s.ResearchableTech) if (t.Cost < cheapest.Cost) cheapest = t;
                if (s.Science.Value >= cheapest.Cost)
                    outList.Add(Make(R("design"), "recommendation", CommPriority.Low, "Research available: " + cheapest.Title,
                        "Science balance " + ContextBuilder.F1(s.Science.Value) + " covers " + cheapest.Title + " (" + ContextBuilder.F0(cheapest.Cost) + ").", "tech:" + cheapest.Id, 0.35));
            }

            if (s.Rp1 == null && s.Funds.HasValue && s.GameMode == "CAREER" && s.Funds.Value < 25000)
                outList.Add(Make(R("finance"), "concern", CommPriority.High, "Funds are low",
                    "Funds are " + ContextBuilder.F0(s.Funds.Value) + ".", "funds:low:" + tenDays, 0.6));

            foreach (var o in s.SpaceObjects)
            {
                foreach (var p in o.Predictions)
                {
                    if (p.Transition != "ENCOUNTER" || p.ToBody != s.HomeBody) continue;
                    outList.Add(Make(R("controller"), "report", p.Impact ? CommPriority.Critical : CommPriority.Normal,
                        o.Name + " will enter " + p.ToBody + "'s SOI",
                        o.Name + " (" + o.Kind + (o.SizeClass.Length > 0 ? ", class " + o.SizeClass : "") + ") is predicted (est.) to enter " + p.ToBody + "'s sphere of influence in " +
                        ContextBuilder.Duration(p.AtUT - s.UT, s) + (p.PeriapsisAlt.HasValue ? ", periapsis altitude " + ContextBuilder.Dist(p.PeriapsisAlt.Value) : "") + (p.Impact ? " — IMPACT TRAJECTORY" : "") + ".",
                        "encounter:" + o.Id + ":" + p.ToBody, 0.7));
                }
            }
        }

        private static void CrewTriggers(GameStateSnapshot s, AgencyMemory m, KiOptions o, List<Candidate> outList)
        {
            double day = s.Calendar.DaySeconds > 0 ? s.Calendar.DaySeconds : 21600;
            foreach (var c in s.Crew)
            {
                if (c.Type != "Crew" || c.Status == "Dead" || c.Status == "Missing") continue;
                string id = AstronautPersona.CharacterId(c.Name);
                CharacterState st;
                m.Characters.TryGetValue(id, out st);
                double lastTalk = st != null ? st.LastTalkedUT : -1;
                var v = string.IsNullOrEmpty(c.VesselId) ? null : s.FindVessel(c.VesselId);

                if (v != null && v.MissionTime.HasValue && v.MissionTime.Value > 10 * day && v.CommConnected != false)
                {
                    bool overdue = lastTalk < 0 || s.UT - lastTalk > 7 * day;
                    if (overdue)
                    {
                        float stress = st != null ? st.Stress : 0.3f;
                        outList.Add(Make(id, "check-in", CommPriority.Low, c.Name + " checking in from " + v.Name,
                            c.Name + " has been aboard " + v.Name + " (" + v.Situation.ToLowerInvariant().Replace('_', ' ') + " at " + v.Body + ") for " +
                            ContextBuilder.Duration(v.MissionTime.Value, s) + " and has not spoken with the Director " + (lastTalk < 0 ? "yet" : "for " + ContextBuilder.Duration(s.UT - lastTalk, s)) + ".",
                            "checkin:" + c.Name + ":" + (long)(v.MissionTime.Value / (7 * day)), 0.12 + 0.25 * stress));
                    }
                }
                else if (v == null && c.Status == "Available" && !c.Inactive)
                {
                    int flights = c.FlightsCompleted ?? 0;
                    long month = (long)(s.UT / (30 * day));
                    outList.Add(Make(id, "assignment-request", CommPriority.Low, c.Name + " asks about a flight assignment",
                        c.Name + " (" + c.Trait + ", level " + c.Level + ", " + flights + " flights) is at KSC without an assignment.",
                        "assign:" + c.Name + ":" + month, 0.03 + 0.1 * c.Courage));
                }

                if (o.CommsCasualChats && (v == null || v.CommConnected != false))
                {
                    long fiveDays = (long)(s.UT / (5 * day));
                    outList.Add(Make(id, "casual", CommPriority.Low, c.Name + " wants a quick word",
                        c.Name + " just wants a short informal chat with the Director" + (v != null ? " from " + v.Name : " at KSC") + ".",
                        "casual:" + c.Name + ":" + fiveDays, 0.01 + 0.02 * c.Stupidity));
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Character id of whoever currently holds a role (stock staff, or the appointed RP-1 leader); null if vacant.</summary>
        private static string R(string role)
        {
            var sd = StaffCatalog.ForRole(role);
            return sd != null ? sd.CharacterId : null;
        }

        private static Candidate Make(string id, string kind, CommPriority p, string subject, string facts, string key, double prob)
        {
            return new Candidate { CharacterId = id, Kind = kind, Priority = p, Subject = subject, Facts = facts, DedupeKey = key, Probability = prob };
        }

        private static string RadText(KerbalismVesselData k)
        {
            return " Kerbalism readings: " + ContextBuilder.KerbalismVessel(k) + ".";
        }

        private static string Pct(double f) { return (f * 100).ToString("0", CultureInfo.InvariantCulture) + "%"; }

        /// <summary>The crew member most likely to raise a concern: lowest courage, ties by name.</summary>
        private static string PickCrew(GameStateSnapshot s, VesselInfo v, bool preferAnxious)
        {
            CrewInfo best = null;
            foreach (var name in v.Crew)
            {
                var c = s.FindCrew(name);
                if (c == null || c.Type != "Crew") continue;
                if (best == null || (preferAnxious ? c.Courage < best.Courage : c.Courage > best.Courage) ||
                    (Math.Abs(c.Courage - best.Courage) < 1e-6 && string.CompareOrdinal(c.Name, best.Name) < 0)) best = c;
            }
            return best != null ? best.Name : (v.Crew.Count > 0 ? v.Crew[0] : null);
        }

        private static float Talkativeness(string id, GameStateSnapshot s)
        {
            float f;
            var sd = StaffCatalog.Find(id);
            if (sd != null && StaffTalkativeness.TryGetValue(sd.Role ?? "", out f)) return f;
            if (id.StartsWith("kerbal:"))
            {
                var c = s.FindCrew(id.Substring(7));
                if (c != null) return 0.7f + 0.3f * (1f - c.Courage) + 0.3f * c.Stupidity;
            }
            return 1f;
        }

        private static int PendingCount(AgencyMemory m)
        {
            int n = 0;
            foreach (var c in m.Comms) if (c.Status == CommStatus.Pending || c.Status == CommStatus.Snoozed) n++;
            return n;
        }

        private static bool HasPendingFrom(AgencyMemory m, string characterId, string kind)
        {
            foreach (var c in m.Comms)
                if ((c.Status == CommStatus.Pending || c.Status == CommStatus.Snoozed) && c.CharacterId == characterId && c.Kind == kind) return true;
            return false;
        }

        private static void Remember(AgencyMemory m, string key, double ut)
        {
            m.CommHistory[key] = ut;
            if (m.CommHistory.Count > 600)
            {
                // drop the oldest quarter
                var all = new List<KeyValuePair<string, double>>(m.CommHistory);
                all.Sort((a, b) => a.Value.CompareTo(b.Value));
                for (int i = 0; i < all.Count / 4; i++) m.CommHistory.Remove(all[i].Key);
            }
        }

        private static void ExpireOld(AgencyMemory m, double ut)
        {
            const double maxAgeSeconds = 30 * 21600; // 30 Kerbin days of game time
            foreach (var c in m.Comms)
                if ((c.Status == CommStatus.Pending || c.Status == CommStatus.Snoozed) && c.Priority != CommPriority.Critical && ut - c.CreatedUT > maxAgeSeconds)
                    c.Status = CommStatus.Expired;
            // keep the inbox bounded
            if (m.Comms.Count > 60) m.Comms.RemoveAll(c => c.Status == CommStatus.Dismissed || c.Status == CommStatus.Expired || c.Status == CommStatus.Accepted);
        }

        /// <summary>Deterministic pseudo-random number in [0,1) from the save, the trigger and the real-time hour.</summary>
        public static double Roll(string saveId, string key, double nowReal)
        {
            uint h = AstronautPersona.StableHash(saveId + "|" + key + "|" + ((long)(nowReal / 3600)).ToString(CultureInfo.InvariantCulture));
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return (h & 0xFFFFFF) / (double)0x1000000;
        }

        // ------------------------------------------------------------------ inbox actions

        public static IEnumerable<CommRequest> Visible(AgencyMemory m)
        {
            var now = DateTime.UtcNow;
            foreach (var c in m.Comms)
            {
                if (c.Status == CommStatus.Pending) yield return c;
                else if (c.Status == CommStatus.Snoozed && now >= c.SnoozeUntilRealUtc) { c.Status = CommStatus.Pending; yield return c; }
            }
        }

        public static void Snooze(AgencyMemory m, CommRequest c, double minutes)
        {
            c.Status = CommStatus.Snoozed;
            c.SnoozeUntilRealUtc = DateTime.UtcNow.AddMinutes(minutes);
            m.Touch();
        }

        public static void Dismiss(AgencyMemory m, CommRequest c) { c.Status = CommStatus.Dismissed; m.Touch(); }

        public static void Mute(AgencyMemory m, string characterId)
        {
            if (!m.MutedCharacters.Contains(characterId)) m.MutedCharacters.Add(characterId);
            foreach (var c in m.Comms)
                if (c.CharacterId == characterId && c.Priority != CommPriority.Critical && (c.Status == CommStatus.Pending || c.Status == CommStatus.Snoozed)) c.Status = CommStatus.Dismissed;
            m.Touch();
        }

        public static void Unmute(AgencyMemory m, string characterId) { m.MutedCharacters.Remove(characterId); m.Touch(); }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core.Context
{
    /// <summary>
    /// Builds the compact live-data briefing for one request. Only sections relevant to the speaker's role and
    /// to the question are included, within a character budget. Conventions used in the output:
    ///   alt = altitude above the reference body's sea level · r = distance from its centre
    ///   speeds are relative to the named reference body · "unknown" = the game did not provide it
    ///   "(est.)" = a prediction (patched conics), not an observation
    /// </summary>
    public static class ContextBuilder
    {
        public const int DefaultBudgetChars = 6000;

        public const string Legend =
            "Briefing conventions: alt = altitude above sea level of the reference body; r = distance from its centre; " +
            "speeds are relative to the named body; 'unknown' = no data; '(est.)' = prediction, not observation; " +
            "history lines are past events, everything else is current.";

        private static readonly KeyValuePair<string[], ContextSection>[] Keywords =
        {
            Kw(ContextSection.Contracts, "contract", "program", "mission", "next", "objective", "offer", "deadline", "payout", "reward", "task", "plan"),
            Kw(ContextSection.Technology, "tech", "research", "unlock", "part", "engine", "node", "develop", "docking port", "pod", "capsule"),
            Kw(ContextSection.Vessels, "vessel", "ship", "craft", "station", "orbit", "satellite", "probe", "lander", "rover", "base", "fuel", "resource",
               "apoapsis", "periapsis", "fleet", "spacecraft", "flight", "dock", "supply", "supplies", "food", "oxygen", "radiation", "shield", "encounter", "rendezvous"),
            Kw(ContextSection.Crew, "crew", "astronaut", "kerbonaut", "kerbal", "pilot", "engineer", "scientist", "roster", "who ", "recruit", "health", "stress"),
            Kw(ContextSection.Agency, "fund", "budget", "money", "afford", "cost", "reputation", "confidence", "salary", "hire", "hiring", "staff", "leader", "appoint"),
            Kw(ContextSection.Facilities, "facility", "building", "launchpad", "launch pad", "runway", "upgrade", "vab", "sph", "hangar", "tracking station", "astronaut complex", "launch complex", "complex", "build queue", "integration", "tooling", "rollout"),
            Kw(ContextSection.History, "history", "before", "previous", "last ", "happened", "accident", "lost", "crash", "first", "record", "achieve", "so far", "decid"),
            Kw(ContextSection.Bodies, "planet", "moon", "body", "where", "explore", "visit", "land on", "system", "gravity", "atmosphere", "delta", "transfer", "Δv", "dv "),
            Kw(ContextSection.SpaceObjects, "asteroid", "comet", "ast.", "space object", "rock", "potato", "intercept", "impact"),
            Kw(ContextSection.ScienceData, "science", "experiment", "biome", "data", "sample", "scan"),
        };

        private static KeyValuePair<string[], ContextSection> Kw(ContextSection s, params string[] words)
        {
            return new KeyValuePair<string[], ContextSection>(words, s);
        }

        public static ContextSection SectionsFor(ContextSection defaults, string question, GameStateSnapshot s)
        {
            var sections = defaults;
            string q = (question ?? "").ToLowerInvariant();
            foreach (var kw in Keywords)
                foreach (var w in kw.Key)
                    if (q.Contains(w.ToLowerInvariant())) { sections |= kw.Value; break; }
            foreach (var b in s.Bodies) if (Mentions(q, b.Name)) sections |= ContextSection.Bodies | ContextSection.Vessels;
            foreach (var v in s.Vessels) if (Mentions(q, v.Name)) sections |= ContextSection.Vessels;
            foreach (var o in s.SpaceObjects) if (Mentions(q, o.Name) || Mentions(q, Strip(o.Name))) sections |= ContextSection.SpaceObjects;
            foreach (var c in s.Crew) if (Mentions(q, FirstName(c.Name))) sections |= ContextSection.Crew;
            return sections;
        }

        public static bool Mentions(string lowerText, string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 3) return false;
            return lowerText.Contains(name.ToLowerInvariant());
        }

        private static string Strip(string objectName)
        {
            // "Ast. Leia (OPB-090)" → "Leia"
            string n = objectName ?? "";
            if (n.StartsWith("Ast. ")) n = n.Substring(5);
            int p = n.IndexOf(" (", StringComparison.Ordinal);
            return p > 0 ? n.Substring(0, p) : n;
        }

        public static string FirstName(string full)
        {
            int i = (full ?? "").IndexOf(' ');
            return i > 0 ? full.Substring(0, i) : full;
        }

        // ------------------------------------------------------------------ staff

        public static string BuildForStaff(StaffDefinition staff, string question, GameStateSnapshot s, AgencyMemory memory, int budget = DefaultBudgetChars)
        {
            return BuildForSections(SectionsFor(staff.Sections, question, s), question, s, memory, budget);
        }

        public static string BuildForSections(ContextSection sections, string question, GameStateSnapshot s, AgencyMemory memory, int budget = DefaultBudgetChars)
        {
            var sb = new StringBuilder();
            string q = (question ?? "").ToLowerInvariant();
            AppendAgency(sb, s);
            if (s.Rp1 != null) AppendRp1Leadership(sb, s);
            if (s.Rp1 != null && (sections & ContextSection.Contracts) != 0) AppendRp1Programs(sb, s, false);
            if (s.Rp1 != null && (sections & (ContextSection.Facilities | ContextSection.Vessels)) != 0) AppendRp1LaunchComplexes(sb, s);
            if ((sections & ContextSection.Facilities) != 0) AppendFacilities(sb, s);
            if ((sections & ContextSection.Contracts) != 0) AppendContracts(sb, s, 12, 8, false);
            if ((sections & ContextSection.Technology) != 0) AppendTech(sb, s, false);
            if ((sections & ContextSection.Vessels) != 0) AppendVessels(sb, s, q, null, 20, false);
            if ((sections & ContextSection.SpaceObjects) != 0) AppendSpaceObjects(sb, s, q);
            if ((sections & ContextSection.Crew) != 0) AppendCrew(sb, s, q, 30, false);
            if ((sections & ContextSection.Bodies) != 0) AppendBodies(sb, s, q);
            if ((sections & ContextSection.ScienceData) != 0) AppendScience(sb, s);
            if ((sections & ContextSection.History) != 0) AppendHistory(sb, memory, 20);
            AppendMods(sb, s);
            AppendUnavailable(sb, s);
            return Fit(sb.ToString(), budget);
        }

        // ------------------------------------------------------------------ astronauts

        public static string BuildForAstronaut(CrewInfo me, string question, GameStateSnapshot s, AgencyMemory memory, int budget = DefaultBudgetChars)
        {
            var sb = new StringBuilder();
            string q = (question ?? "").ToLowerInvariant();
            VesselInfo vessel = string.IsNullOrEmpty(me.VesselId) ? null : s.FindVessel(me.VesselId);
            bool atKsc = vessel == null && me.Status == "Available";
            bool inContact = atKsc || vessel == null || vessel.CommConnected != false;

            sb.Append("#YOU (live, ").Append(s.Date).Append(")\n");
            sb.Append(me.Name).Append(" | ").Append(me.Trait).Append(" L").Append(me.Level)
              .Append(" | flights ").Append(me.FlightsCompleted.HasValue ? me.FlightsCompleted.Value.ToString(CultureInfo.InvariantCulture) : "unknown")
              .Append(" | status ").Append(me.Status).Append(me.Inactive ? " (inactive/recovering)" : "").Append('\n');
            if (atKsc) sb.Append("Location: ").Append(s.Rp1 != null ? (s.Rp1.SpaceCenter.Length > 0 ? s.Rp1.SpaceCenter : "the space center") : "Kerbal Space Center").Append(", not assigned to a vessel.\n");
            if (me.RetireUT.HasValue) sb.Append("Retirement: ").Append(me.RetireUT.Value > s.UT ? "due in " + Duration(me.RetireUT.Value - s.UT, s) : "due now").Append('\n');
            else if (vessel != null)
            {
                sb.Append(me.OnEva ? "Location: on EVA.\n" : "Location: aboard " + vessel.Name + ".\n");
                AppendVesselLine(sb, s, vessel, true);
                var mates = new List<string>();
                foreach (var c in vessel.Crew) if (c != me.Name) mates.Add(c);
                sb.Append("Crewmates aboard: ").Append(mates.Count == 0 ? "none" : string.Join(", ", mates.ToArray())).Append('\n');
            }
            else if (me.Status == "Assigned") sb.Append("Location: assigned to a vessel whose details are not available right now.\n");
            if (me.Kerbalism != null && me.Kerbalism.Rules.Count > 0) sb.Append("Your health (Kerbalism): ").Append(KerbalismRules(me.Kerbalism)).Append('\n');
            if (me.CareerLog.Count > 0) sb.Append("Career log (past): ").Append(string.Join("; ", Tail(me.CareerLog, 20).ToArray())).Append('\n');
            if (!inContact) sb.Append("NO COMMUNICATION LINK with KSC right now: you have heard no news since contact was lost.\n");
            sb.Append('\n');

            if (inContact)
            {
                sb.Append("#AGENCY NEWS YOU HAVE HEARD\n");
                if (s.Reputation.HasValue) sb.Append("program reputation ").Append(F0(s.Reputation.Value)).Append('\n');
                if (s.Rp1 != null) { AppendRp1Leadership(sb, s); AppendRp1Programs(sb, s, true); }
                var sections = SectionsFor(ContextSection.History, question, s);
                if ((sections & ContextSection.Contracts) != 0 || atKsc) AppendContracts(sb, s, 8, atKsc ? 5 : 0, true);
                if ((sections & ContextSection.Vessels) != 0) AppendVessels(sb, s, q, me.VesselId, 12, true);
                if ((sections & ContextSection.SpaceObjects) != 0) AppendSpaceObjects(sb, s, q);
                if ((sections & ContextSection.Crew) != 0) AppendCrew(sb, s, q, 25, true);
                if ((sections & ContextSection.Technology) != 0) AppendTech(sb, s, true);
                if ((sections & ContextSection.Bodies) != 0 || vessel != null) AppendBodies(sb, s, q + " " + (vessel != null ? vessel.Body.ToLowerInvariant() : ""));
                AppendHistory(sb, memory, 12);
            }
            sb.Append("#NOT KNOWN TO YOU: agency finances in detail, management discussions, anything not listed.\n");
            return Fit(sb.ToString(), budget);
        }

        // ------------------------------------------------------------------ sections

        private static void AppendAgency(StringBuilder sb, GameStateSnapshot s)
        {
            sb.Append("#AGENCY (live, ").Append(s.Date).Append(")\n");
            if (s.AgencyName.Length > 0) sb.Append("name=").Append(s.AgencyLabel).Append('\n');
            sb.Append("mode=").Append(s.GameMode)
              .Append(" funds=").Append(s.Funds.HasValue ? F0(s.Funds.Value) : "n/a")
              .Append(" science=").Append(s.Science.HasValue ? F1(s.Science.Value) : "n/a")
              .Append(" rep=").Append(s.Reputation.HasValue ? F0(s.Reputation.Value) : "n/a")
              .Append(" home=").Append(s.HomeBody)
              .Append(" day=").Append((s.Calendar.DaySeconds / 3600).ToString("0.##", CultureInfo.InvariantCulture)).Append("h").Append('\n');
            int active = 0, crewTotal = 0;
            foreach (var c in s.Contracts) if (c.State == "Active") active++;
            foreach (var c in s.Crew) if (c.Type == "Crew" && c.Status != "Dead" && c.Status != "Missing") crewTotal++;
            sb.Append("activeContracts=").Append(active).Append(" astronauts=").Append(crewTotal)
              .Append(" vesselsInFlight=").Append(CountRealVessels(s))
              .Append(" trackedSpaceObjects=").Append(CountTracked(s))
              .Append(" tech=").Append(s.ResearchedTechCount.HasValue ? s.ResearchedTechCount.Value.ToString(CultureInfo.InvariantCulture) : "unknown")
              .Append(s.TotalTechCount.HasValue ? "/" + s.TotalTechCount.Value : "").Append('\n');
            if (s.Rp1 != null)
            {
                var r = s.Rp1;
                sb.Append("RP-1: confidence=").Append(r.Confidence.HasValue ? F0(r.Confidence.Value) : "unknown")
                  .Append(" engineers=").Append(N(r.Engineers)).Append(r.UnassignedEngineers.HasValue ? " (unassigned " + r.UnassignedEngineers.Value + ")" : "")
                  .Append(" researchers=").Append(N(r.Researchers))
                  .Append(" applicants=").Append(N(r.Applicants))
                  .Append(" programs=").Append(r.ActivePrograms.Count).Append(r.ProgramSlots.HasValue ? "/" + r.ProgramSlots.Value + " slots" : "")
                  .Append(" completedPrograms=").Append(r.CompletedPrograms.Count).Append('\n');
            }
            sb.Append('\n');
        }

        private static string N(int? v) { return v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "unknown"; }

        // ------------------------------------------------------------------ RP-1

        private static void AppendRp1Leadership(StringBuilder sb, GameStateSnapshot s)
        {
            var r = s.Rp1;
            sb.Append("#LEADERSHIP (RP-1 appointments)\n");
            foreach (var l in r.Leaders)
            {
                if (!StaffCatalog.IsRp1PersonDepartment(l.Department)) continue;
                sb.Append("- ").Append(l.SlotTitle).Append(": ").Append(l.Name);
                if (l.AppointedUT.HasValue && l.AppointedUT.Value > 0) sb.Append(" (appointed ").Append(Duration(Math.Max(0, s.UT - l.AppointedUT.Value), s)).Append(" ago)");
                sb.Append('\n');
            }
            foreach (var v in r.VacantSlots) sb.Append("- ").Append(v).Append(": vacant\n");
            if (r.Contractors.Count > 0)
            {
                var names = new List<string>();
                foreach (var c in r.Contractors) names.Add(c.Name + " (" + c.SlotTitle + (c.Effects.Count > 0 ? ": " + string.Join("; ", c.Effects.ToArray()) : "") + ")");
                sb.Append("Contractors: ").Append(string.Join(" | ", names.ToArray())).Append('\n');
            }
            sb.Append('\n');
        }

        private static void AppendRp1Programs(StringBuilder sb, GameStateSnapshot s, bool briefOnly)
        {
            var r = s.Rp1;
            sb.Append("#PROGRAMS active(").Append(r.ActivePrograms.Count).Append(")\n");
            foreach (var p in r.ActivePrograms)
            {
                sb.Append("- ").Append(p.Title).Append(p.HumanSpaceflight ? " [crewed]" : "");
                if (p.ObjectivesCompletedUT.HasValue) sb.Append(" | objectives COMPLETE, ready to close");
                else if (p.DeadlineUT.HasValue) sb.Append(" | deadline ").Append(p.DeadlineUT.Value > s.UT ? "in " + Duration(p.DeadlineUT.Value - s.UT, s) : "PASSED " + Duration(s.UT - p.DeadlineUT.Value, s) + " ago");
                if (!briefOnly)
                {
                    if (p.TotalFunding.HasValue) sb.Append(" | funding paid ").Append(p.FundsPaidOut.HasValue ? F0(p.FundsPaidOut.Value) : "unknown").Append('/').Append(F0(p.TotalFunding.Value));
                    if (p.Objectives.Length > 0) sb.Append(" | objectives: ").Append(p.Objectives);
                }
                sb.Append('\n');
            }
            if (r.CompletedPrograms.Count > 0)
            {
                var names = new List<string>();
                foreach (var p in r.CompletedPrograms) names.Add(p.Title);
                sb.Append("completed: ").Append(string.Join(", ", names.ToArray())).Append('\n');
            }
            sb.Append('\n');
        }

        private static void AppendRp1LaunchComplexes(StringBuilder sb, GameStateSnapshot s)
        {
            var r = s.Rp1;
            if (r.LaunchComplexes.Count == 0) return;
            sb.Append("#LAUNCH COMPLEXES").Append(r.SpaceCenter.Length > 0 ? " at " + r.SpaceCenter : "").Append('\n');
            foreach (var lc in r.LaunchComplexes)
            {
                sb.Append("- ").Append(lc.Name).Append(lc.Type.Length > 0 ? " (" + lc.Type + ")" : "");
                if (lc.MassMax.HasValue) sb.Append(" max ").Append(F1(lc.MassMax.Value)).Append(" t");
                if (lc.HumanRated.HasValue) sb.Append(lc.HumanRated.Value ? " human-rated" : " not human-rated");
                if (lc.Operational == false) sb.Append(" NOT OPERATIONAL");
                sb.Append(" | engineers ").Append(N(lc.Engineers)).Append(lc.MaxEngineers.HasValue ? "/" + lc.MaxEngineers.Value : "");
                if (lc.BuildQueue.HasValue) sb.Append(" | build queue ").Append(lc.BuildQueue.Value);
                sb.Append('\n');
            }
            sb.Append('\n');
        }

        private static int CountTracked(GameStateSnapshot s)
        {
            int n = 0;
            foreach (var o in s.SpaceObjects) if (o.Tracked) n++;
            return n;
        }

        private static int CountRealVessels(GameStateSnapshot s)
        {
            int n = 0;
            foreach (var v in s.Vessels) if (IsCraft(v)) n++;
            return n;
        }

        public static bool IsCraft(VesselInfo v)
        {
            switch (v.Type)
            {
                case "Debris": case "SpaceObject": case "Unknown": case "Flag": case "EVA":
                case "DeployedScienceController": case "DeployedSciencePart": case "DroppedPart": case "DeployedGroundPart":
                    return false;
                default: return true;
            }
        }

        private static void AppendFacilities(StringBuilder sb, GameStateSnapshot s)
        {
            if (s.Facilities.Count == 0) return;
            sb.Append("#FACILITIES ");
            var parts = new List<string>();
            foreach (var f in s.Facilities) parts.Add(f.Name + " " + f.Level + "/" + f.MaxLevel);
            sb.Append(string.Join(" | ", parts.ToArray())).Append("\n\n");
        }

        private static void AppendContracts(StringBuilder sb, GameStateSnapshot s, int maxActive, int maxOffered, bool briefOnly)
        {
            var active = new List<ContractInfo>();
            var offered = new List<ContractInfo>();
            foreach (var c in s.Contracts) { if (c.State == "Active") active.Add(c); else if (c.State == "Offered") offered.Add(c); }
            sb.Append("#CONTRACTS active(").Append(active.Count).Append(")\n");
            for (int i = 0; i < active.Count && i < maxActive; i++) AppendContract(sb, s, active[i], briefOnly, true);
            if (maxOffered > 0)
            {
                sb.Append("offered(").Append(offered.Count).Append(")\n");
                for (int i = 0; i < offered.Count && i < maxOffered; i++) AppendContract(sb, s, offered[i], briefOnly, false);
            }
            sb.Append('\n');
        }

        private static void AppendContract(StringBuilder sb, GameStateSnapshot s, ContractInfo c, bool briefOnly, bool showObjectives)
        {
            sb.Append("- \"").Append(c.Title).Append('"');
            if (!briefOnly)
            {
                sb.Append(" reward ").Append(F0(c.FundsReward)).Append('f');
                if (c.FundsAdvance > 0) sb.Append(" (+").Append(F0(c.FundsAdvance)).Append(" adv)");
                if (c.ScienceReward > 0) sb.Append(" +").Append(F1(c.ScienceReward)).Append("sci");
                if (c.ReputationReward > 0) sb.Append(" +").Append(F0(c.ReputationReward)).Append("rep");
                if (c.FundsFailure > 0) sb.Append(" penalty ").Append(F0(c.FundsFailure)).Append('f');
                if (c.DeadlineUT > 0 && c.DeadlineUT > s.UT) sb.Append(" deadline in ").Append(Duration(c.DeadlineUT - s.UT, s));
                if (!string.IsNullOrEmpty(c.Agent)) sb.Append(" [").Append(c.Agent).Append(']');
            }
            if (showObjectives && c.Objectives.Count > 0)
            {
                sb.Append(" | obj: ");
                int n = 0;
                foreach (var o in c.Objectives)
                {
                    if (n++ >= (briefOnly ? 3 : 6)) { sb.Append("…"); break; }
                    if (n > 1) sb.Append("; ");
                    sb.Append(o);
                }
            }
            sb.Append('\n');
        }

        private static void AppendTech(StringBuilder sb, GameStateSnapshot s, bool briefOnly)
        {
            sb.Append("#TECH researched ").Append(s.ResearchedTechCount.HasValue ? s.ResearchedTechCount.Value.ToString(CultureInfo.InvariantCulture) : "unknown")
              .Append(s.TotalTechCount.HasValue ? "/" + s.TotalTechCount.Value : "").Append(": ")
              .Append(s.ResearchedTech.Count == 0 ? (s.ResearchedTechCount.HasValue ? "none" : "unknown") : string.Join(", ", Tail(s.ResearchedTech, briefOnly ? 12 : 40).ToArray())).Append('\n');
            if (!briefOnly && s.ResearchableTech.Count > 0)
            {
                sb.Append("next available (cost sci):");
                int n = 0;
                foreach (var t in s.ResearchableTech)
                {
                    if (n++ >= 12) break;
                    sb.Append("\n- ").Append(t.Title).Append(" (").Append(F0(t.Cost)).Append(')');
                    if (t.SampleParts.Count > 0) sb.Append(": ").Append(string.Join(", ", t.SampleParts.ToArray()));
                }
                sb.Append('\n');
            }
            sb.Append('\n');
        }

        private static void AppendVessels(StringBuilder sb, GameStateSnapshot s, string q, string excludeId, int max, bool briefOnly)
        {
            var list = new List<VesselInfo>();
            foreach (var v in s.Vessels) if (v.Id != excludeId && IsCraft(v)) list.Add(v);
            list.Sort((a, b) =>
            {
                int ma = Mentions(q, a.Name) ? 0 : 1, mb = Mentions(q, b.Name) ? 0 : 1;
                if (ma != mb) return ma - mb;
                return b.Crew.Count.CompareTo(a.Crew.Count);
            });
            sb.Append("#VESSELS in flight (").Append(list.Count).Append(")\n");
            for (int i = 0; i < list.Count && i < max; i++)
            {
                var v = list[i];
                bool detailed = !briefOnly && (Mentions(q, v.Name) || i < 6);
                if (detailed) AppendVesselLine(sb, s, v, false);
                else sb.Append("- ").Append(v.Name).Append(" [").Append(v.Type).Append("] ").Append(Sit(v))
                       .Append(v.Crew.Count > 0 ? " crew " + string.Join(",", FirstNames(v.Crew)) : "").Append('\n');
            }
            if (list.Count > max) sb.Append("… ").Append(list.Count - max).Append(" more\n");
            sb.Append('\n');
        }

        private static string[] FirstNames(List<string> names)
        {
            var r = new string[names.Count];
            for (int i = 0; i < names.Count; i++) r[i] = FirstName(names[i]);
            return r;
        }

        private static void AppendVesselLine(StringBuilder sb, GameStateSnapshot s, VesselInfo v, bool own)
        {
            sb.Append(own ? "Vessel: " : "- ").Append(v.Name).Append(" [").Append(v.Type).Append("] ").Append(Sit(v));
            if (v.Orbit != null && (v.Situation == "ORBITING" || v.Situation == "ESCAPING" || v.Situation == "SUB_ORBITAL" || v.Situation == "FLYING"))
                sb.Append(" | ").Append(OrbitText(v.Orbit, s));
            if (v.Latitude.HasValue && (v.Situation == "LANDED" || v.Situation == "SPLASHED" || v.Situation == "PRELAUNCH"))
                sb.Append(" | lat ").Append(F2(v.Latitude.Value)).Append(" lon ").Append(F2(v.Longitude ?? 0));
            sb.Append('\n');
            sb.Append("  crew ").Append(v.Crew.Count == 0 ? "none (uncrewed)" : string.Join(", ", v.Crew.ToArray()))
              .Append(" cap ").Append(v.CrewCapacity.HasValue ? v.CrewCapacity.Value.ToString(CultureInfo.InvariantCulture) : "unknown")
              .Append(" | parts ").Append(v.PartCount.HasValue ? v.PartCount.Value.ToString(CultureInfo.InvariantCulture) : "unknown")
              .Append(" | MET ").Append(v.MissionTime.HasValue ? Duration(v.MissionTime.Value, s) : "unknown")
              .Append(" | comms ").Append(v.CommConnected == true ? "linked" : v.CommConnected == false ? "NO LINK" : "unknown");
            if (v.CommNote.Length > 0) sb.Append(" (").Append(v.CommNote).Append(')');
            sb.Append('\n');
            if (v.Docking != null && (v.Docking.PortsEngaged > 0 || v.Docking.PortsFree > 0))
            {
                sb.Append("  docking: ").Append(v.Docking.PortsEngaged).Append(" pair(s) engaged");
                if (v.Docking.DockedWith.Count > 0) sb.Append(" (docked: ").Append(string.Join(", ", v.Docking.DockedWith.ToArray())).Append(')');
                sb.Append(", ").Append(v.Docking.PortsFree).Append(" free port(s)\n");
            }
            if (v.Resources.Count > 0)
            {
                sb.Append("  res ");
                int n = 0;
                foreach (var r in v.Resources)
                {
                    if (n++ >= 14) { sb.Append("…"); break; }
                    sb.Append(r.Name).Append(' ').Append(Amount(r.Amount)).Append('/').Append(Amount(r.Max)).Append("; ");
                }
                sb.Append('\n');
            }
            if (v.Kerbalism != null) sb.Append("  kerbalism: ").Append(KerbalismVessel(v.Kerbalism)).Append('\n');
            if (v.Equipment.Count > 0) sb.Append("  equipment: ").Append(string.Join(", ", v.Equipment.ToArray())).Append('\n');
            foreach (var p in v.Predictions) sb.Append("  next ").Append(PredictionText(p, s)).Append('\n');
        }

        public static string OrbitText(OrbitInfo o, GameStateSnapshot s)
        {
            var sb = new StringBuilder();
            sb.Append("orbit(").Append(o.ReferenceBody).Append(") ");
            sb.Append("Ap alt ").Append(o.ApoapsisAlt.HasValue && !o.Hyperbolic ? Dist(o.ApoapsisAlt.Value) : (o.Hyperbolic ? "n/a (hyperbolic)" : "unknown"));
            sb.Append(", Pe alt ").Append(o.PeriapsisAlt.HasValue ? Dist(o.PeriapsisAlt.Value) : "unknown");
            if (o.Inclination.HasValue) sb.Append(", inc ").Append(F1(o.Inclination.Value)).Append('°');
            if (o.Eccentricity.HasValue) sb.Append(", e ").Append(o.Eccentricity.Value.ToString("0.0000", CultureInfo.InvariantCulture));
            if (o.SemiMajorAxis.HasValue) sb.Append(", sma(r) ").Append(Dist(o.SemiMajorAxis.Value));
            if (o.Period.HasValue && !o.Hyperbolic && o.Period.Value > 0) sb.Append(", period ").Append(Duration(o.Period.Value, s));
            if (o.TimeToAp.HasValue && !o.Hyperbolic) sb.Append(", Ap in ").Append(Duration(o.TimeToAp.Value, s));
            if (o.TimeToPe.HasValue) sb.Append(", Pe in ").Append(Duration(o.TimeToPe.Value, s));
            if (o.Speed.HasValue) sb.Append(", speed ").Append(F0(o.Speed.Value)).Append(" m/s rel. ").Append(o.ReferenceBody);
            return sb.ToString();
        }

        public static string PredictionText(OrbitPrediction p, GameStateSnapshot s)
        {
            var sb = new StringBuilder();
            sb.Append(p.Transition).Append(' ');
            sb.Append(p.Transition == "ESCAPE" ? "from " + p.FromBody + " into " + p.ToBody : p.ToBody + " SOI");
            sb.Append(" in ").Append(Duration(p.AtUT - s.UT, s));
            if (p.PeriapsisAlt.HasValue)
            {
                sb.Append(", then Pe alt ").Append(Dist(p.PeriapsisAlt.Value)).Append(" at ").Append(p.ToBody);
                if (p.PeriapsisUT.HasValue) sb.Append(" in ").Append(Duration(p.PeriapsisUT.Value - s.UT, s));
                if (p.Impact) sb.Append(" — BELOW SURFACE (impact course)");
            }
            sb.Append(" (est.)");
            return sb.ToString();
        }

        private static void AppendSpaceObjects(StringBuilder sb, GameStateSnapshot s, string q)
        {
            var list = new List<SpaceObjectInfo>();
            foreach (var o in s.SpaceObjects) if (o.Tracked) list.Add(o);
            sb.Append("#SPACE OBJECTS tracked (").Append(list.Count).Append(") — asteroids/comets with known orbits\n");
            list.Sort((a, b) =>
            {
                int ma = Mentions(q, a.Name) || Mentions(q, Strip(a.Name)) ? 0 : 1, mb = Mentions(q, b.Name) || Mentions(q, Strip(b.Name)) ? 0 : 1;
                if (ma != mb) return ma - mb;
                double ea = a.Predictions.Count > 0 ? a.Predictions[0].AtUT : double.MaxValue, eb = b.Predictions.Count > 0 ? b.Predictions[0].AtUT : double.MaxValue;
                return ea.CompareTo(eb);
            });
            for (int i = 0; i < list.Count && i < 10; i++)
            {
                var o = list[i];
                sb.Append("- ").Append(o.Name).Append(" [").Append(o.Kind);
                if (o.SizeClass.Length > 0) sb.Append(" class ").Append(o.SizeClass);
                if (o.SizeDescription.Length > 0) sb.Append(" ").Append(o.SizeDescription);
                sb.Append("]");
                if (o.SignalLifetimeDays.HasValue) sb.Append(" tracking signal lasts ~").Append(F1(o.SignalLifetimeDays.Value)).Append(" d unless observed");
                sb.Append('\n');
                if (o.Orbit != null) sb.Append("  ").Append(OrbitText(o.Orbit, s)).Append('\n');
                foreach (var p in o.Predictions) sb.Append("  next ").Append(PredictionText(p, s)).Append('\n');
            }
            int untracked = s.SpaceObjects.Count - list.Count;
            if (untracked > 0) sb.Append(untracked).Append(" more object(s) detected but not tracked (orbit unknown).\n");
            sb.Append('\n');
        }

        private static void AppendCrew(StringBuilder sb, GameStateSnapshot s, string q, int max, bool briefOnly)
        {
            var list = new List<CrewInfo>();
            foreach (var c in s.Crew) if (c.Type == "Crew" || c.Type == "Tourist") list.Add(c);
            list.Sort((a, b) =>
            {
                int ma = Mentions(q, FirstName(a.Name)) ? 0 : 1, mb = Mentions(q, FirstName(b.Name)) ? 0 : 1;
                if (ma != mb) return ma - mb;
                return string.CompareOrdinal(a.Status, b.Status);
            });
            sb.Append("#ROSTER (").Append(list.Count).Append(")\n");
            for (int i = 0; i < list.Count && i < max; i++)
            {
                var c = list[i];
                sb.Append("- ").Append(c.Name).Append(": ").Append(c.Trait).Append(" L").Append(c.Level).Append(' ').Append(c.Status);
                if (!string.IsNullOrEmpty(c.VesselName)) sb.Append(c.OnEva ? " EVA " : " @").Append(c.VesselName);
                if (!briefOnly)
                {
                    sb.Append(" | cou ").Append(F2(c.Courage)).Append(" stu ").Append(F2(c.Stupidity));
                    if (c.Badass) sb.Append(" badass");
                    if (c.Veteran) sb.Append(" veteran");
                    sb.Append(" | flights ").Append(c.FlightsCompleted.HasValue ? c.FlightsCompleted.Value.ToString(CultureInfo.InvariantCulture) : "unknown");
                    if (c.RetireUT.HasValue) sb.Append(" | retires ").Append(c.RetireUT.Value > s.UT ? "in " + Duration(c.RetireUT.Value - s.UT, s) : "now");
                    if (c.Kerbalism != null && c.Kerbalism.Rules.Count > 0) sb.Append(" | health ").Append(KerbalismRules(c.Kerbalism));
                    if (Mentions(q, FirstName(c.Name)) && c.CareerLog.Count > 0) sb.Append(" | log ").Append(string.Join("; ", Tail(c.CareerLog, 12).ToArray()));
                }
                sb.Append('\n');
            }
            if (list.Count > max) sb.Append("… ").Append(list.Count - max).Append(" more\n");
            sb.Append('\n');
        }

        private static void AppendBodies(StringBuilder sb, GameStateSnapshot s, string q)
        {
            // Physics only for bodies that matter here: mentioned, hosting our vessels/objects of interest, or home.
            var wanted = new HashSet<string>();
            foreach (var b in s.Bodies) if (Mentions(q, b.Name)) wanted.Add(b.Name);
            foreach (var v in s.Vessels) if (IsCraft(v) && (Mentions(q, v.Name) || v.IsActive)) wanted.Add(v.Body);
            if (wanted.Count == 0) wanted.Add(s.HomeBody);
            sb.Append("#BODIES (game's own values)\n");
            int n = 0;
            foreach (var b in s.Bodies)
            {
                if (!wanted.Contains(b.Name)) continue;
                if (n++ >= 6) break;
                sb.Append("- ").Append(b.Name);
                if (b.Parent.Length > 0) sb.Append(" (orbits ").Append(b.Parent).Append(')');
                if (b.IsStar) sb.Append(" star");
                sb.Append(": R ").Append(Dist(b.Radius));
                if (b.SurfaceGravity.HasValue) sb.Append(", g ").Append(F2(b.SurfaceGravity.Value)).Append(" m/s²");
                if (b.GravParameter.HasValue) sb.Append(", GM ").Append(b.GravParameter.Value.ToString("0.###e+0", CultureInfo.InvariantCulture));
                if (b.SoiRadius.HasValue && !b.IsStar) sb.Append(", SOI r ").Append(Dist(b.SoiRadius.Value));
                sb.Append(b.HasAtmosphere ? ", atmosphere to " + (b.AtmosphereHeight.HasValue ? Dist(b.AtmosphereHeight.Value) : "unknown") : ", no atmosphere");
                if (b.HasOcean) sb.Append(", ocean");
                if (b.RotationPeriod.HasValue) sb.Append(", rotation ").Append(Duration(b.RotationPeriod.Value, s)).Append(b.TidallyLocked ? " (tidally locked)" : "");
                if (b.EscapeVelocity.HasValue) sb.Append(", escape ").Append(F0(b.EscapeVelocity.Value)).Append(" m/s");
                double lowAlt = (b.AtmosphereHeight ?? 0) + Math.Max(10000, b.Radius * 0.02);
                var lo = b.LowOrbitSpeed(lowAlt);
                if (lo.HasValue && !b.IsStar) sb.Append(", circular speed at ").Append(Dist(lowAlt)).Append(" alt ").Append(F0(lo.Value)).Append(" m/s");
                var sync = b.SynchronousAltitude;
                if (sync.HasValue && sync.Value > 0) sb.Append(", synchronous alt ").Append(Dist(sync.Value));
                if (b.Orbit != null && b.Orbit.SemiMajorAxis.HasValue) sb.Append(", sma(r) ").Append(Dist(b.Orbit.SemiMajorAxis.Value));
                if (b.Achievements.Count > 0) sb.Append(" | agency: ").Append(string.Join(", ", b.Achievements.ToArray()));
                if (b.ScanCoverage.Count > 0) sb.Append(" | SCANsat ").Append(string.Join(", ", b.ScanCoverage.ToArray()));
                sb.Append('\n');
            }
            var others = new List<string>();
            foreach (var b in s.Bodies) if (!wanted.Contains(b.Name) && !b.IsStar) others.Add(b.Name);
            if (others.Count > 0) sb.Append("other bodies: ").Append(string.Join(", ", others.ToArray())).Append('\n');
            sb.Append('\n');
        }

        private static void AppendScience(StringBuilder sb, GameStateSnapshot s)
        {
            if (s.ScienceCollected.Count == 0) return;
            sb.Append("#SCIENCE collected/cap by body: ");
            var parts = new List<string>();
            foreach (var b in s.ScienceCollected) parts.Add(b.Body + " " + F0(b.Collected) + "/" + F0(b.Cap) + " (" + b.Subjects + " subj)");
            sb.Append(string.Join(" | ", parts.ToArray())).Append("\n\n");
        }

        private static void AppendHistory(StringBuilder sb, AgencyMemory m, int max)
        {
            if (m == null) return;
            sb.Append("#HISTORY (past events, recorded since Kerbintelligence was installed)\n");
            if (m.EventArchiveSummary.Length > 0) sb.Append("older: ").Append(m.EventArchiveSummary).Append('\n');
            if (m.Events.Count == 0) sb.Append("none recorded yet\n");
            for (int i = Math.Max(0, m.Events.Count - max); i < m.Events.Count; i++)
                sb.Append("- ").Append(m.Events[i].Text).Append('\n');
            int shown = 0;
            for (int i = m.Missions.Count - 1; i >= 0 && shown < 8; i--, shown++)
            {
                if (shown == 0) sb.Append("missions:\n");
                var mi = m.Missions[i];
                sb.Append("- ").Append(mi.Name).Append(": ").Append(mi.Outcome)
                  .Append(mi.Crew.Count > 0 ? " | crew " + string.Join(", ", mi.Crew.ToArray()) : " | uncrewed")
                  .Append(mi.BodiesVisited.Count > 0 ? " | " + string.Join(" > ", mi.BodiesVisited.ToArray()) : "").Append('\n');
            }
            for (int i = Math.Max(0, m.Decisions.Count - 5); i < m.Decisions.Count; i++)
            {
                if (i == Math.Max(0, m.Decisions.Count - 5)) sb.Append("agency decisions:\n");
                sb.Append("- ").Append(m.Decisions[i].Text).Append(" (").Append(m.Decisions[i].Status).Append(")\n");
            }
            sb.Append('\n');
        }

        private static void AppendMods(StringBuilder sb, GameStateSnapshot s)
        {
            var m = s.Mods;
            if (m.Notes.Count == 0) return;
            sb.Append("#GAME RULES/MODS: ").Append(string.Join("; ", m.Notes.ToArray())).Append("\n\n");
        }

        private static void AppendUnavailable(StringBuilder sb, GameStateSnapshot s)
        {
            sb.Append("#UNAVAILABLE: ");
            if (s.Unavailable.Count > 0) sb.Append(string.Join("; ", s.Unavailable.ToArray())).Append("; ");
            sb.Append("anything not listed above.\n");
        }

        public static string KerbalismRules(KerbalismCrewData d)
        {
            var parts = new List<string>();
            foreach (var r in d.Rules)
            {
                string level = "";
                if (r.Fatal.HasValue && r.Value >= r.Fatal.Value) level = " FATAL";
                else if (r.Danger.HasValue && r.Value >= r.Danger.Value) level = " DANGER";
                else if (r.Warning.HasValue && r.Value >= r.Warning.Value) level = " warning";
                parts.Add(r.Name + " " + r.Value.ToString("0.###", CultureInfo.InvariantCulture) +
                          (r.Fatal.HasValue ? " of fatal " + r.Fatal.Value.ToString("0.###", CultureInfo.InvariantCulture) : "") + level);
            }
            return string.Join(", ", parts.ToArray());
        }

        public static string KerbalismVessel(KerbalismVesselData k)
        {
            var parts = new List<string>();
            if (k.RadiationRadPerHour.HasValue) parts.Add("env radiation " + Rad(k.RadiationRadPerHour.Value));
            if (k.HabitatRadiationRadPerHour.HasValue) parts.Add("inside habitat " + Rad(k.HabitatRadiationRadPerHour.Value));
            if (k.Shielding.HasValue) parts.Add("shielding " + F0(k.Shielding.Value * 100) + "%");
            if (k.InnerBelt == true) parts.Add("INSIDE INNER BELT");
            if (k.OuterBelt == true) parts.Add("INSIDE OUTER BELT");
            if (k.Magnetosphere == true) parts.Add("in magnetosphere");
            if (k.StormInProgress == true) parts.Add("SOLAR STORM IN PROGRESS");
            else if (k.StormIncoming == true) parts.Add("solar storm incoming");
            if (k.Pressure.HasValue) parts.Add("habitat pressure " + F0(k.Pressure.Value * 100) + "%");
            if (k.Co2Level.HasValue) parts.Add("CO2 " + (k.Co2Level.Value * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%");
            if (k.LivingSpace.HasValue) parts.Add("living space " + F2(k.LivingSpace.Value));
            if (k.Comfort.HasValue) parts.Add("comfort " + F2(k.Comfort.Value));
            if (k.Malfunction == true) parts.Add(k.Critical == true ? "CRITICAL MALFUNCTION" : "malfunction");
            return parts.Count == 0 ? "no data" : string.Join(", ", parts.ToArray());
        }

        private static string Rad(double radPerHour)
        {
            if (radPerHour < 0.01) return (radPerHour * 1000).ToString("0.##", CultureInfo.InvariantCulture) + " mrad/h";
            return radPerHour.ToString("0.###", CultureInfo.InvariantCulture) + " rad/h";
        }

        private static string Sit(VesselInfo v)
        {
            string sit = (v.Situation ?? "").Replace('_', ' ').ToLowerInvariant();
            return sit + (string.IsNullOrEmpty(v.Body) ? "" : (v.Situation == "ESCAPING" ? " from " : " at ") + v.Body);
        }

        // ------------------------------------------------------------------ formatting

        private static List<string> Tail(List<string> l, int n)
        {
            return l.Count <= n ? l : l.GetRange(l.Count - n, n);
        }

        public static string Fit(string text, int budget)
        {
            if (text.Length <= budget) return text;
            // cut at a line boundary so no half-numbers are sent
            int cut = text.LastIndexOf('\n', Math.Max(0, budget - 40));
            if (cut < budget / 2) cut = budget;
            return text.Substring(0, cut) + "\n[briefing truncated to the context budget; ask about a specific item for detail]\n";
        }

        public static string F0(double v) { return v.ToString("#,0", CultureInfo.InvariantCulture); }
        public static string F1(double v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }
        public static string F2(double v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
        public static string Amount(double v) { return v >= 100 ? F0(v) : F1(v); }

        public static string Dist(double m)
        {
            double a = Math.Abs(m);
            if (a >= 1e9) return (m / 1e9).ToString("0.###", CultureInfo.InvariantCulture) + " Gm";
            if (a >= 1e6) return (m / 1e6).ToString("0.###", CultureInfo.InvariantCulture) + " Mm";
            if (a >= 1e3) return (m / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + " km";
            return m.ToString("0", CultureInfo.InvariantCulture) + " m";
        }

        public static double DayLength = 21600, YearLength = 9201600;

        public static string Duration(double seconds, GameStateSnapshot s)
        {
            if (s != null) { DayLength = s.Calendar.DaySeconds; YearLength = s.Calendar.YearSeconds; }
            return Duration(seconds);
        }

        public static string Duration(double seconds)
        {
            double day = DayLength > 0 ? DayLength : 21600, year = YearLength > 0 ? YearLength : 9201600;
            bool neg = seconds < 0;
            seconds = Math.Abs(seconds);
            string r;
            if (seconds < 3600) r = ((int)(seconds / 60)).ToString(CultureInfo.InvariantCulture) + " min";
            else if (seconds < day) r = (seconds / 3600).ToString("0.#", CultureInfo.InvariantCulture) + " h";
            else if (seconds < year) r = (seconds / day).ToString("0.#", CultureInfo.InvariantCulture) + " d";
            else r = (seconds / year).ToString("0.##", CultureInfo.InvariantCulture) + " y";
            return neg ? "-" + r + " (past)" : r;
        }
    }
}

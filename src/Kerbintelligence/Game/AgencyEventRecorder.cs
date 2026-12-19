using System;
using System.Collections.Generic;
using Contracts;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Memory;
using Kerbintelligence.Core.Util;
using Kerbintelligence.Persistence;
using KSPAchievements;
using Upgradeables;

namespace Kerbintelligence.Game
{
    /// <summary>
    /// Turns stock GameEvents into agency history, mission records and astronauts' personal memories.
    /// Subscribed once by the persistent addon; every handler is defensive because mods fire these events too.
    /// </summary>
    public sealed class AgencyEventRecorder
    {
        private bool _subscribed;

        private static AgencyMemory Mem { get { return KerbintelligenceScenario.Memory; } }

        private static double UT
        {
            get { try { return Planetarium.fetch != null ? Planetarium.GetUniversalTime() : 0; } catch { return 0; } }
        }

        public void Subscribe()
        {
            if (_subscribed) return;
            _subscribed = true;
            GameEvents.onLaunch.Add(OnLaunch);
            GameEvents.onVesselRecovered.Add(OnRecovered);
            GameEvents.onVesselTerminated.Add(OnTerminated);
            GameEvents.onCrewKilled.Add(OnCrewKilled);
            GameEvents.onKerbalStatusChange.Add(OnKerbalStatus);
            GameEvents.Contract.onAccepted.Add(OnContractAccepted);
            GameEvents.Contract.onCompleted.Add(OnContractCompleted);
            GameEvents.Contract.onFailed.Add(OnContractFailed);
            GameEvents.OnTechnologyResearched.Add(OnTech);
            GameEvents.OnKSCFacilityUpgraded.Add(OnFacility);
            GameEvents.OnProgressComplete.Add(OnProgress);
            GameEvents.onVesselSOIChanged.Add(OnSoi);
            GameEvents.onVesselSituationChange.Add(OnSituation);
            GameEvents.onPartCouple.Add(OnCouple);
            GameEvents.onCrewTransferred.Add(OnCrewTransfer);
            GameEvents.onCrewOnEva.Add(OnEva);
            GameEvents.onVesselsUndocking.Add(OnUndocking);
            GameEvents.OnScienceRecieved.Add(OnScience);
            GameEvents.onKnowledgeChanged.Add(OnKnowledge);
        }

        public void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;
            GameEvents.onLaunch.Remove(OnLaunch);
            GameEvents.onVesselRecovered.Remove(OnRecovered);
            GameEvents.onVesselTerminated.Remove(OnTerminated);
            GameEvents.onCrewKilled.Remove(OnCrewKilled);
            GameEvents.onKerbalStatusChange.Remove(OnKerbalStatus);
            GameEvents.Contract.onAccepted.Remove(OnContractAccepted);
            GameEvents.Contract.onCompleted.Remove(OnContractCompleted);
            GameEvents.Contract.onFailed.Remove(OnContractFailed);
            GameEvents.OnTechnologyResearched.Remove(OnTech);
            GameEvents.OnKSCFacilityUpgraded.Remove(OnFacility);
            GameEvents.OnProgressComplete.Remove(OnProgress);
            GameEvents.onVesselSOIChanged.Remove(OnSoi);
            GameEvents.onVesselSituationChange.Remove(OnSituation);
            GameEvents.onPartCouple.Remove(OnCouple);
            GameEvents.onCrewTransferred.Remove(OnCrewTransfer);
            GameEvents.onCrewOnEva.Remove(OnEva);
            GameEvents.onVesselsUndocking.Remove(OnUndocking);
            GameEvents.OnScienceRecieved.Remove(OnScience);
            GameEvents.onKnowledgeChanged.Remove(OnKnowledge);
        }

        private static void Safe(string what, Action a)
        {
            if (Mem == null) return;
            try { a(); }
            catch (Exception e) { Log.Warn("Events", "Recording " + what + " failed: " + e.Message); }
        }

        private static void Add(EventType type, string text, string vessel = "", string body = "", IEnumerable<string> kerbals = null)
        {
            var e = new AgencyEvent { UT = UT, Type = type, Text = KSPUtil.PrintDate(UT, true, false) + ": " + text, Vessel = vessel ?? "", Body = body ?? "" };
            if (kerbals != null) e.Kerbals.AddRange(kerbals);
            Mem.AddEvent(e);
            Log.Info("Events", text);
        }

        private static void PersonalMemory(string kerbal, MemoryKind kind, string text, float importance, float dStress = 0, float dConfidence = 0)
        {
            var c = Mem.GetOrCreate(AstronautPersona.CharacterId(kerbal), CharacterKind.Astronaut, kerbal);
            ConversationMemory.AddMemory(c, new MemoryItem { UT = UT, Kind = kind, Text = KSPUtil.PrintDate(UT, true, false) + ": " + text, Importance = importance });
            c.Stress = AstronautPersona.Clamp01(c.Stress + dStress);
            c.Confidence = AstronautPersona.Clamp01(c.Confidence + dConfidence);
            Mem.Touch();
        }

        private static List<string> CrewOf(Vessel v)
        {
            var l = new List<string>();
            if (v == null) return l;
            foreach (var p in v.GetVesselCrew()) if (p != null) l.Add(p.name);
            return l;
        }

        // ------------------------------------------------------------------ handlers

        private void OnLaunch(EventReport r)
        {
            Safe("launch", () =>
            {
                var v = FlightGlobals.ActiveVessel;
                if (v == null) return;
                string id = v.id.ToString();
                if (Mem.FindMission(id) != null) return;
                var crew = CrewOf(v);
                var name = v.GetDisplayName();
                Mem.Missions.Add(new MissionRecord { VesselId = id, Name = name, LaunchUT = UT, Crew = crew, BodiesVisited = { v.mainBody != null ? v.mainBody.bodyName : "" } });
                Add(EventType.Launch, "Launched " + name + (crew.Count > 0 ? " with " + string.Join(", ", crew.ToArray()) : " (uncrewed)"), name, v.mainBody != null ? v.mainBody.bodyName : "", crew);
                foreach (var k in crew) PersonalMemory(k, MemoryKind.Mission, "Launched aboard " + name + ".", 0.6f, 0.05f, 0.02f);
            });
        }

        private void OnRecovered(ProtoVessel pv, bool quick)
        {
            Safe("recovery", () =>
            {
                if (pv == null) return;
                var crew = new List<string>();
                foreach (var p in pv.GetVesselCrew()) if (p != null) crew.Add(p.name);
                var m = Mem.FindMission(pv.vesselID.ToString());
                string where = pv.situation.ToString().ToLowerInvariant();
                if (m != null && m.EndUT < 0) { m.EndUT = UT; m.Outcome = "Recovered (" + where + ")"; }
                if (crew.Count == 0 && m == null) return; // ignore routine debris/probe recoveries we never tracked
                Add(EventType.Recovery, "Recovered " + pv.vesselName + (crew.Count > 0 ? " with " + string.Join(", ", crew.ToArray()) : ""), pv.vesselName, "", crew);
                foreach (var k in crew) PersonalMemory(k, MemoryKind.Mission, "Came home safely: " + pv.vesselName + " was recovered.", 0.6f, -0.15f, 0.08f);
            });
        }

        private void OnTerminated(ProtoVessel pv)
        {
            Safe("termination", () =>
            {
                if (pv == null || pv.vesselType == VesselType.Debris || pv.vesselType == VesselType.SpaceObject) return;
                var m = Mem.FindMission(pv.vesselID.ToString());
                if (m != null && m.EndUT < 0) { m.EndUT = UT; m.Outcome = "Terminated from Tracking Station"; }
                Add(EventType.VesselLost, pv.vesselName + " was terminated from the Tracking Station", pv.vesselName);
            });
        }

        private void OnCrewKilled(EventReport r)
        {
            Safe("crew loss", () =>
            {
                string name = r != null ? r.sender : null;
                if (string.IsNullOrEmpty(name)) return;
                Add(EventType.CrewKilled, name + " was killed" + (r.origin != null && r.origin.vessel != null ? " aboard " + r.origin.vessel.GetDisplayName() : ""), "", "", new[] { name });
                // everyone who knew them is affected
                foreach (var c in Mem.Characters.Values)
                {
                    if (c.Id == AstronautPersona.CharacterId(name)) continue;
                    if (c.Kind == CharacterKind.Astronaut) { c.Stress = AstronautPersona.Clamp01(c.Stress + 0.15f); c.Confidence = AstronautPersona.Clamp01(c.Confidence - 0.05f); }
                }
                Mem.Touch();
            });
        }

        private void OnKerbalStatus(ProtoCrewMember pcm, ProtoCrewMember.RosterStatus from, ProtoCrewMember.RosterStatus to)
        {
            Safe("roster change", () =>
            {
                if (pcm == null || pcm.type != ProtoCrewMember.KerbalType.Crew) return;
                if (to == ProtoCrewMember.RosterStatus.Missing && from != ProtoCrewMember.RosterStatus.Missing)
                    Add(EventType.CrewKilled, pcm.name + " is missing", "", "", new[] { pcm.name });
            });
        }

        private void OnContractAccepted(Contract c) { Safe("contract", () => { if (c != null) Add(EventType.ContractAccepted, "Accepted contract \"" + c.Title + "\""); }); }
        private void OnContractCompleted(Contract c) { Safe("contract", () => { if (c != null) Add(EventType.ContractCompleted, "Completed contract \"" + c.Title + "\""); }); }
        private void OnContractFailed(Contract c) { Safe("contract", () => { if (c != null) Add(EventType.ContractFailed, "Failed contract \"" + c.Title + "\""); }); }

        private void OnTech(GameEvents.HostTargetAction<RDTech, RDTech.OperationResult> a)
        {
            Safe("technology", () =>
            {
                if (a.target != RDTech.OperationResult.Successful || a.host == null) return;
                Add(EventType.TechResearched, "Researched " + KSP.Localization.Localizer.Format(a.host.title ?? a.host.techID));
            });
        }

        private void OnFacility(UpgradeableFacility f, int level)
        {
            Safe("facility", () => { if (f != null) Add(EventType.FacilityUpgraded, "Upgraded " + f.id + " to level " + (level + 1)); });
        }

        private void OnProgress(ProgressNode node)
        {
            Safe("milestone", () =>
            {
                if (node == null || node.Id == null || node.Id.StartsWith("Records")) return; // altitude/speed/distance records fire constantly
                string body = "";
                if (ProgressTracking.Instance != null && ProgressTracking.Instance.celestialBodyNodes != null)
                {
                    foreach (var t in ProgressTracking.Instance.celestialBodyNodes)
                    {
                        if (t == null || t.Body == null) continue;
                        if (ReferenceEquals(t.flyBy, node) || ReferenceEquals(t.orbit, node) || ReferenceEquals(t.landing, node) ||
                            ReferenceEquals(t.flagPlant, node) || ReferenceEquals(t.spacewalk, node) || ReferenceEquals(t.returnFromOrbit, node) ||
                            ReferenceEquals(t.science, node))
                        { body = t.Body.bodyName; break; }
                    }
                }
                Add(EventType.Milestone, "Milestone reached: " + node.Id + (body.Length > 0 ? " (" + body + ")" : ""), "", body);
            });
        }

        private void OnSoi(GameEvents.HostedFromToAction<Vessel, CelestialBody> a)
        {
            Safe("SOI change", () =>
            {
                if (a.host == null || a.to == null) return;
                var m = Mem.FindMission(a.host.id.ToString());
                if (m == null) return;
                if (!m.BodiesVisited.Contains(a.to.bodyName)) m.BodiesVisited.Add(a.to.bodyName);
                var crew = CrewOf(a.host);
                Add(EventType.SoiChange, a.host.GetDisplayName() + " entered the sphere of influence of " + a.to.bodyName, a.host.GetDisplayName(), a.to.bodyName, crew);
                foreach (var k in crew) PersonalMemory(k, MemoryKind.Mission, "Arrived at " + a.to.bodyName + " aboard " + a.host.GetDisplayName() + ".", 0.5f);
            });
        }

        private void OnSituation(GameEvents.HostedFromToAction<Vessel, Vessel.Situations> a)
        {
            Safe("situation", () =>
            {
                var v = a.host;
                if (v == null || v.mainBody == null || v.vesselType == VesselType.Debris || v.vesselType == VesselType.Flag) return;
                bool landedNow = a.to == Vessel.Situations.LANDED || a.to == Vessel.Situations.SPLASHED;
                bool wasFlying = a.from == Vessel.Situations.FLYING || a.from == Vessel.Situations.SUB_ORBITAL || a.from == Vessel.Situations.ORBITING;
                if (!landedNow || !wasFlying || v.mainBody.isHomeWorld) return;
                var crew = CrewOf(v);
                Add(EventType.Landing, v.GetDisplayName() + (a.to == Vessel.Situations.SPLASHED ? " splashed down on " : " landed on ") + v.mainBody.bodyName, v.GetDisplayName(), v.mainBody.bodyName, crew);
                foreach (var k in crew) PersonalMemory(k, MemoryKind.Mission, "Landed on " + v.mainBody.bodyName + " aboard " + v.GetDisplayName() + ".", 0.8f, 0.05f, 0.05f);
            });
        }

        private readonly Dictionary<string, double> _scienceRecent = new Dictionary<string, double>();

        private void OnCrewTransfer(GameEvents.HostedFromToAction<ProtoCrewMember, Part> a)
        {
            Safe("crew transfer", () =>
            {
                if (a.host == null || a.from == null || a.to == null || a.from.vessel == null || a.to.vessel == null) return;
                if (a.from.vessel == a.to.vessel) return; // moving seats inside one vessel is not news
                string from = a.from.vessel.GetDisplayName(), to = a.to.vessel.GetDisplayName();
                Add(EventType.CrewTransfer, a.host.name + " transferred from " + from + " to " + to, to, a.to.vessel.mainBody != null ? a.to.vessel.mainBody.bodyName : "", new[] { a.host.name });
                PersonalMemory(a.host.name, MemoryKind.Mission, "Transferred from " + from + " to " + to + ".", 0.5f);
            });
        }

        private void OnEva(GameEvents.FromToAction<Part, Part> a)
        {
            Safe("EVA", () =>
            {
                if (a.to == null || a.to.vessel == null || a.from == null || a.from.vessel == null) return;
                string who = a.to.vessel.GetDisplayName();
                var body = a.from.vessel.mainBody;
                if (body == null) return;
                string where = a.from.vessel.situation == Vessel.Situations.LANDED || a.from.vessel.situation == Vessel.Situations.SPLASHED ? "on " + body.bodyName : "near " + body.bodyName;
                Add(EventType.Eva, who + " went on EVA from " + a.from.vessel.GetDisplayName() + " " + where, a.from.vessel.GetDisplayName(), body.bodyName, new[] { who });
                PersonalMemory(who, MemoryKind.Mission, "Went on EVA from " + a.from.vessel.GetDisplayName() + " " + where + ".", 0.55f, 0.02f, 0.03f);
            });
        }

        private void OnUndocking(Vessel oldVessel, Vessel newVessel)
        {
            Safe("undocking", () =>
            {
                if (oldVessel == null || newVessel == null) return;
                string n1 = oldVessel.GetDisplayName(), n2 = newVessel.GetDisplayName();
                Add(EventType.Undocking, n2 + " undocked from " + n1, n2, newVessel.mainBody != null ? newVessel.mainBody.bodyName : "", CrewOf(newVessel));
                string id = newVessel.id.ToString();
                if (Mem.FindMission(id) == null)
                    Mem.Missions.Add(new MissionRecord { VesselId = id, Name = n2, LaunchUT = UT, Crew = CrewOf(newVessel), Outcome = "Undocked from " + n1, BodiesVisited = { newVessel.mainBody != null ? newVessel.mainBody.bodyName : "" } });
            });
        }

        private void OnScience(float amount, ScienceSubject subject, ProtoVessel pv, bool reverse)
        {
            Safe("science", () =>
            {
                if (subject == null || amount < 0.5f) return;
                // aggregate per subject: one log line per subject per game day at most
                string key = subject.id + "|" + (long)(UT / 21600);
                double prev;
                _scienceRecent.TryGetValue(key, out prev);
                _scienceRecent[key] = prev + amount;
                if (prev > 0) return;
                if (_scienceRecent.Count > 500) _scienceRecent.Clear();
                Add(EventType.Science, "Received " + amount.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " science: " + subject.title + (pv != null ? " (" + pv.vesselName + ")" : ""), pv != null ? pv.vesselName : "");
            });
        }

        private void OnKnowledge(GameEvents.HostedFromToAction<IDiscoverable, DiscoveryLevels> a)
        {
            Safe("discovery", () =>
            {
                // fires when tracking an object reveals its orbit; only record the step to "orbit known"
                if ((a.to & DiscoveryLevels.StateVectors) == 0 || (a.from & DiscoveryLevels.StateVectors) != 0) return;
                var v = a.host as Vessel;
                if (v == null || v.vesselType != VesselType.SpaceObject) return;
                Add(EventType.Discovery, "Started tracking " + v.GetDisplayName(), v.GetDisplayName(), v.mainBody != null ? v.mainBody.bodyName : "");
            });
        }

        private void OnCouple(GameEvents.FromToAction<Part, Part> a)
        {
            Safe("docking", () =>
            {
                if (a.from == null || a.to == null || a.from.vessel == null || a.to.vessel == null) return;
                if (a.from.FindModuleImplementing<ModuleDockingNode>() == null) return; // only real docking, not KAS/decoupler re-attach
                string n1 = a.from.vessel.GetDisplayName(), n2 = a.to.vessel.GetDisplayName();
                var crew = CrewOf(a.from.vessel);
                crew.AddRange(CrewOf(a.to.vessel));
                // the docking vessel merges into the target: close its record instead of leaving it "in progress"
                var merged = Mem.FindMission(a.from.vessel.id.ToString());
                if (merged != null && merged.EndUT < 0) { merged.EndUT = UT; merged.Outcome = "Docked with " + n2 + " (now part of that vessel)"; }
                Add(EventType.Docking, n1 + " docked with " + n2, n2, a.to.vessel.mainBody != null ? a.to.vessel.mainBody.bodyName : "", crew);
                foreach (var k in crew) PersonalMemory(k, MemoryKind.Mission, "Took part in docking " + n1 + " with " + n2 + ".", 0.6f, 0f, 0.04f);
            });
        }
    }
}

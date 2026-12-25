using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using CommNet;
using Contracts;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Util;
using KSP.Localization;
using UnityEngine;

namespace Kerbintelligence.Game
{
    /// <summary>
    /// Reads the live save into a GameStateSnapshot. Main thread only. Each section is isolated: if one subsystem
    /// is missing in the current scene (or a mod changes it), that section is reported as unavailable instead of
    /// failing the whole snapshot, and unknown values stay null rather than 0.
    /// </summary>
    public sealed class GameStateCollector : IGameContextProvider
    {
        private GameStateSnapshot _cache;
        private float _cacheTime = -100f;
        private const float CacheSeconds = 2f;

        // static per game: tech tree and part lookup
        private static List<TechNodeDef> _techTree;
        private static Dictionary<string, List<string>> _partsByTech;
        private static string _techTreeKey;

        // encounter predictions are comparatively expensive: cache per object for a few real seconds
        private readonly Dictionary<string, KeyValuePair<float, List<OrbitPrediction>>> _predictionCache = new Dictionary<string, KeyValuePair<float, List<OrbitPrediction>>>();

        private sealed class TechNodeDef
        {
            public string Id, Title;
            public float Cost;
            public bool AnyParent;
            public List<string> Parents = new List<string>();
        }

        public double CurrentUT
        {
            get
            {
                try { return Planetarium.fetch != null ? Planetarium.GetUniversalTime() : (HighLogic.CurrentGame != null ? HighLogic.CurrentGame.UniversalTime : 0); }
                catch { return 0; }
            }
        }

        public string FormatDate(double ut)
        {
            try { return KSPUtil.PrintDate(ut, true, false); } catch { return "UT " + ut.ToString("0", CultureInfo.InvariantCulture); }
        }

        public void Invalidate() { _cache = null; }

        private readonly AgencyIdentityLink _identity = AgencyIdentityLink.Connect(ModPresence.FindType(AgencyIdentityLink.TypeName));

        /// <summary>True when Space Center Identity is installed and readable.</summary>
        public bool HasAgencyIdentity { get { return _identity != null; } }

        public GameStateSnapshot Collect()
        {
            if (_cache != null && Time.realtimeSinceStartup - _cacheTime < CacheSeconds) return _cache;
            var s = new GameStateSnapshot();
            var game = HighLogic.CurrentGame;
            if (game == null)
            {
                s.Unavailable.Add("No game is loaded.");
                return s;
            }
            s.Scene = HighLogic.LoadedScene.ToString();
            Section(s, "agency status", () => CollectAgency(s, game));
            if (_identity != null) Section(s, "agency name", () => _identity.Read(s));
            Section(s, "mod environment", () => CollectMods(s));
            Section(s, "KSC facility levels", () => CollectFacilities(s));
            Section(s, "technology tree", () => CollectTech(s, game));
            Section(s, "science records", () => CollectScience(s));
            Section(s, "contracts", () => CollectContracts(s));
            var crewVessel = new Dictionary<string, Vessel>();
            Section(s, "vessels", () => CollectVessels(s, game, crewVessel));
            Section(s, "tracked asteroids and comets", () => CollectSpaceObjects(s));
            Section(s, "astronaut roster", () => CollectCrew(s, game, crewVessel));
            Section(s, "celestial bodies", () => CollectBodies(s));
            if (AgencyProfile.IsRp1) Section(s, "RP-1 agency state", () => CollectRp1(s));
            _cache = s;
            _cacheTime = Time.realtimeSinceStartup;
            return s;
        }

        private static void Section(GameStateSnapshot s, string name, Action a)
        {
            try { a(); }
            catch (Exception e)
            {
                s.Unavailable.Add(name + " could not be read in this scene");
                Log.Warn("GameState", "Reading " + name + " failed: " + e.Message);
            }
        }

        // ------------------------------------------------------------------ agency, calendar, mods

        private static void CollectAgency(GameStateSnapshot s, global::Game game)
        {
            s.GameMode = game.Mode.ToString();
            s.SaveTitle = game.Title ?? "";
            s.UT = Planetarium.fetch != null ? Planetarium.GetUniversalTime() : game.UniversalTime;
            s.Date = KSPUtil.PrintDate(s.UT, true, false);
            try
            {
                var f = KSPUtil.dateTimeFormatter;
                if (f != null) { s.Calendar.DaySeconds = f.Day; s.Calendar.YearSeconds = f.Year; }
                s.Calendar.KerbinTime = GameSettings.KERBIN_TIME;
                ContextBuilder.DayLength = s.Calendar.DaySeconds;
                ContextBuilder.YearLength = s.Calendar.YearSeconds;
            }
            catch { }
            try
            {
                var home = FlightGlobals.GetHomeBody();
                if (home != null) s.HomeBody = home.bodyName;
                if (FlightGlobals.Bodies != null && FlightGlobals.Bodies.Count > 0) s.SunBody = FlightGlobals.Bodies[0].bodyName;
            }
            catch { }
            if (Funding.Instance != null) s.Funds = Funding.Instance.Funds;
            if (ResearchAndDevelopment.Instance != null) s.Science = ResearchAndDevelopment.Instance.Science;
            if (Reputation.Instance != null) s.Reputation = Reputation.Instance.reputation;
        }

        private static readonly string[] StockBodies = { "Sun", "Moho", "Eve", "Gilly", "Kerbin", "Mun", "Minmus", "Duna", "Ike", "Dres", "Jool", "Laythe", "Vall", "Tylo", "Bop", "Pol", "Eeloo" };

        /// <summary>True when the last snapshot could see RP-1's leaders (the strategy system is loaded in this scene).</summary>
        public static bool LastRp1LeadersKnown { get; private set; }
        private static List<Rp1Leader> _lastLeaders, _lastContractors;
        private static List<string> _lastVacant;

        /// <summary>Forget cached RP-1 leadership (new game loaded).</summary>
        public static void ResetRp1Cache() { _lastLeaders = null; _lastContractors = null; _lastVacant = null; LastRp1LeadersKnown = false; }

        private static void CollectRp1(GameStateSnapshot s)
        {
            bool known;
            s.Rp1 = Rp1Bridge.Read(s, out known);
            LastRp1LeadersKnown = known;
            if (known)
            {
                _lastLeaders = new List<Rp1Leader>(s.Rp1.Leaders);
                _lastContractors = new List<Rp1Leader>(s.Rp1.Contractors);
                _lastVacant = new List<string>(s.Rp1.VacantSlots);
            }
            else if (_lastLeaders != null)
            {
                // strategy system not loaded in this scene: keep the last known leadership rather than reporting it vacant
                s.Rp1.Leaders.AddRange(_lastLeaders);
                s.Rp1.Contractors.AddRange(_lastContractors);
                s.Rp1.VacantSlots.AddRange(_lastVacant);
            }
            else s.Unavailable.Add("RP-1 leaders (Administration data not loaded in this scene yet)");
        }

        private static void CollectMods(GameStateSnapshot s)
        {
            var m = s.Mods;
            m.Kerbalism = ModPresence.Kerbalism && KerbalismBridge.Available;
            m.KerbalismRadiation = m.Kerbalism && KerbalismBridge.RadiationEnabled;
            m.Principia = ModPresence.Principia;
            m.Kopernicus = ModPresence.Kopernicus;
            m.CustomAsteroids = ModPresence.CustomAsteroids;
            m.SCANsat = ModPresence.SCANsat;
            m.KOS = ModPresence.KOS;
            m.MechJeb = ModPresence.MechJeb;
            m.CommunityTechTree = ModPresence.CommunityTechTree;
            m.UnKerballedStart = ModPresence.UnKerballedStart;
            m.Rp1 = AgencyProfile.IsRp1;

            var bodies = FlightGlobals.Bodies;
            int extra = 0;
            if (bodies != null) foreach (var b in bodies) if (Array.IndexOf(StockBodies, b.bodyName) < 0) extra++;
            m.ModifiedSystem = extra > 0 || (bodies != null && bodies.Count != StockBodies.Length);

            if (m.Rp1) m.Notes.Add("Realistic Progression One career: real Earth and solar system, funding comes from programs, research and vehicle builds take time and staff (engineers/researchers), leaders are appointed in Administration");
            if (m.ModifiedSystem) m.Notes.Add("modified planetary system (" + (bodies != null ? bodies.Count : 0) + " bodies" + (m.Kopernicus ? ", Kopernicus" : "") + "): use only the body values listed, not stock knowledge");
            if (m.Principia) m.Notes.Add("Principia N-body physics is active: orbits are osculating snapshots and SOI/encounter predictions are not computed");
            else m.Notes.Add("orbits follow patched conics");
            if (m.Kerbalism) m.Notes.Add("Kerbalism life support" + (m.KerbalismRadiation ? " with radiation" : "") + " (crew need food/water/oxygen, habitat, comfort)");
            if (m.CommunityTechTree) m.Notes.Add("Community Tech Tree");
            if (m.UnKerballedStart) m.Notes.Add("UnKerballed Start: the program began with uncrewed probes");
            if (m.CustomAsteroids) m.Notes.Add("Custom Asteroids populations");
            if (m.SCANsat) m.Notes.Add("SCANsat mapping");
            if (m.KOS) m.Notes.Add("kOS autopilot scripting available");
            if (m.MechJeb) m.Notes.Add("MechJeb autopilot available");
            m.Notes.Add("calendar: " + (s.Calendar.DaySeconds / 3600).ToString("0.##", CultureInfo.InvariantCulture) + " h days, " +
                        (s.Calendar.YearSeconds / s.Calendar.DaySeconds).ToString("0", CultureInfo.InvariantCulture) + " days/year");
        }

        private static readonly KeyValuePair<SpaceCenterFacility, string>[] FacilityNames =
        {
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.LaunchPad, "Launch Pad"),
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.Runway, "Runway"),
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.VehicleAssemblyBuilding, "VAB"),
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.SpaceplaneHangar, "SPH"),
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.TrackingStation, "Tracking Station"),
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.AstronautComplex, "Astronaut Complex"),
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.MissionControl, "Mission Control"),
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.ResearchAndDevelopment, "R&D"),
            new KeyValuePair<SpaceCenterFacility, string>(SpaceCenterFacility.Administration, "Administration"),
        };

        private static void CollectFacilities(GameStateSnapshot s)
        {
            foreach (var kv in FacilityNames)
            {
                int maxIndex = ScenarioUpgradeableFacilities.GetFacilityLevelCount(kv.Key);
                if (maxIndex < 0) continue;
                float norm = ScenarioUpgradeableFacilities.GetFacilityLevel(kv.Key);
                int idx = Mathf.RoundToInt(norm * maxIndex);
                s.Facilities.Add(new FacilityInfo { Name = kv.Value, Level = idx + 1, MaxLevel = maxIndex + 1 });
            }
            if (s.Facilities.Count == 0) s.Unavailable.Add("KSC facility levels (not loaded in this scene)");
        }

        // ------------------------------------------------------------------ technology

        /// <summary>
        /// The active tree is the file named by Career.TechTreeUrl (Module Manager writes CTT etc. to
        /// GameData/ModuleManager.TechTree, which is not part of the game database). Falls back to the database.
        /// </summary>
        private static void EnsureTechTree(global::Game game)
        {
            string url = "";
            try { url = game.Parameters.Career.TechTreeUrl ?? ""; } catch { }
            string key = (game.Title ?? "") + "|" + url;
            if (_techTree != null && _techTreeKey == key) return;
            _techTree = new List<TechNodeDef>();
            _techTreeKey = key;

            ConfigNode tree = null;
            string source = "";
            try
            {
                if (url.Length > 0)
                {
                    string path = Path.Combine(KSPUtil.ApplicationRootPath, url.Replace('\\', '/'));
                    if (File.Exists(path))
                    {
                        var root = ConfigNode.Load(path);
                        // stock and Module Manager trees use a "TechTree" root node; accept the legacy name too
                        tree = root != null ? (root.GetNode("TechTree") ?? root.GetNode("TECH_TREE") ?? (root.HasNode("RDNode") ? root : null)) : null;
                        source = url;
                    }
                }
            }
            catch (Exception e) { Log.Warn("GameState", "Tech tree file " + url + " unreadable: " + e.Message); }
            if (tree == null)
            {
                int best = -1;
                foreach (var name in new[] { "TechTree", "TECH_TREE" })
                    foreach (var t in GameDatabase.Instance.GetConfigNodes(name))
                    {
                        int n = t.GetNodes("RDNode").Length;
                        if (n > best) { tree = t; best = n; source = "game database"; }
                    }
            }
            if (tree != null)
            {
                foreach (var rd in tree.GetNodes("RDNode"))
                {
                    var t = new TechNodeDef { Id = rd.GetValue("id") ?? "" };
                    if (t.Id.Length == 0) continue;
                    t.Title = Localizer.Format(rd.GetValue("title") ?? t.Id);
                    float c; float.TryParse(rd.GetValue("cost") ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out c);
                    t.Cost = c;
                    bool any; bool.TryParse(rd.GetValue("anyToUnlock") ?? "false", out any);
                    t.AnyParent = any;
                    foreach (var p in rd.GetNodes("Parent"))
                    {
                        var pid = p.GetValue("parentID");
                        if (!string.IsNullOrEmpty(pid)) t.Parents.Add(pid);
                    }
                    _techTree.Add(t);
                }
            }
            Log.Info("GameState", "Tech tree: " + _techTree.Count + " nodes from " + (source.Length > 0 ? source : "nowhere"));

            _partsByTech = new Dictionary<string, List<string>>();
            foreach (var ap in PartLoader.LoadedPartsList)
            {
                if (ap == null || ap.TechHidden || string.IsNullOrEmpty(ap.TechRequired)) continue;
                List<string> l;
                if (!_partsByTech.TryGetValue(ap.TechRequired, out l)) { l = new List<string>(); _partsByTech[ap.TechRequired] = l; }
                l.Add(ap.title);
            }
        }

        private static void CollectTech(GameStateSnapshot s, global::Game game)
        {
            if (ResearchAndDevelopment.Instance == null)
            {
                s.Unavailable.Add("technology research is not tracked in this game mode");
                return;
            }
            EnsureTechTree(game);
            if (_techTree.Count == 0)
            {
                s.Unavailable.Add("the technology tree definition could not be found");
                return;
            }
            var researched = new HashSet<string>();
            foreach (var t in _techTree)
                if (ResearchAndDevelopment.GetTechnologyState(t.Id) == RDTech.State.Available) { researched.Add(t.Id); s.ResearchedTech.Add(t.Title); }
            s.ResearchedTechCount = researched.Count;
            s.TotalTechCount = _techTree.Count;

            var candidates = new List<TechNodeDef>();
            foreach (var t in _techTree)
            {
                if (researched.Contains(t.Id) || t.Parents.Count == 0) continue;
                int met = 0;
                foreach (var p in t.Parents) if (researched.Contains(p)) met++;
                if (t.AnyParent ? met > 0 : met == t.Parents.Count) candidates.Add(t);
            }
            candidates.Sort((a, b) => a.Cost.CompareTo(b.Cost));
            foreach (var t in candidates)
            {
                var info = new TechInfo { Id = t.Id, Title = t.Title, Cost = t.Cost };
                List<string> parts;
                if (_partsByTech.TryGetValue(t.Id, out parts))
                    for (int i = 0; i < parts.Count && i < 4; i++) info.SampleParts.Add(parts[i]);
                s.ResearchableTech.Add(info);
            }
        }

        private static void CollectScience(GameStateSnapshot s)
        {
            if (ResearchAndDevelopment.Instance == null) return;
            var subjects = ResearchAndDevelopment.GetSubjects();
            if (subjects == null) return;
            var names = new List<string>();
            foreach (var b in FlightGlobals.Bodies) names.Add(b.bodyName);
            names.Sort((a, b) => b.Length.CompareTo(a.Length)); // longest first: "Kerbin" before "Ker…"
            var by = new Dictionary<string, ScienceByBody>();
            foreach (var sub in subjects)
            {
                if (sub == null || string.IsNullOrEmpty(sub.id)) continue;
                int at = sub.id.IndexOf('@');
                if (at < 0) continue;
                string rest = sub.id.Substring(at + 1);
                string body = null;
                foreach (var n in names) if (rest.StartsWith(n, StringComparison.Ordinal)) { body = n; break; }
                if (body == null) continue;
                ScienceByBody e;
                if (!by.TryGetValue(body, out e)) { e = new ScienceByBody { Body = body }; by[body] = e; }
                e.Collected += sub.science;
                e.Cap += sub.scienceCap;
                e.Subjects++;
            }
            foreach (var e in by.Values) s.ScienceCollected.Add(e);
            s.ScienceCollected.Sort((a, b) => b.Collected.CompareTo(a.Collected));
        }

        // ------------------------------------------------------------------ contracts

        private static void CollectContracts(GameStateSnapshot s)
        {
            if (ContractSystem.Instance == null)
            {
                s.Unavailable.Add("contracts (not available in this mode or scene)");
                return;
            }
            foreach (var c in ContractSystem.Instance.Contracts)
            {
                if (c == null) continue;
                var st = c.ContractState;
                if (st != Contract.State.Active && st != Contract.State.Offered) continue;
                var info = new ContractInfo
                {
                    Title = c.Title ?? "",
                    State = st.ToString(),
                    Agent = c.Agent != null ? c.Agent.Name : "",
                    Prestige = c.Prestige.ToString(),
                    FundsAdvance = c.FundsAdvance,
                    FundsReward = c.FundsCompletion,
                    FundsFailure = c.FundsFailure,
                    ScienceReward = c.ScienceCompletion,
                    ReputationReward = c.ReputationCompletion,
                    DeadlineUT = c.DateDeadline,
                    ExpiryUT = c.DateExpire,
                };
                try
                {
                    foreach (var p in c.AllParameters)
                    {
                        if (p == null || string.IsNullOrEmpty(p.Title)) continue;
                        info.Objectives.Add(p.Title + (p.Optional ? " (opt.)" : "") + (st == Contract.State.Active ? " [" + p.State + "]" : ""));
                        if (info.Objectives.Count >= 8) break;
                    }
                }
                catch (Exception e) { Log.Debug("GameState", "Contract parameters unreadable for '" + c.Title + "': " + e.Message); }
                s.Contracts.Add(info);
            }
        }

        // ------------------------------------------------------------------ orbits & predictions

        public static OrbitInfo Describe(Orbit o, double ut)
        {
            if (o == null || o.referenceBody == null) return null;
            var info = new OrbitInfo
            {
                ReferenceBody = o.referenceBody.bodyName,
                Eccentricity = o.eccentricity,
                Inclination = o.inclination,
                SemiMajorAxis = o.semiMajorAxis,
                LAN = o.LAN,
                ArgPe = o.argumentOfPeriapsis,
                PeriapsisAlt = o.PeA,
                Hyperbolic = o.eccentricity >= 1,
            };
            if (!info.Hyperbolic)
            {
                info.ApoapsisAlt = o.ApA;
                info.Period = o.period;
                info.TimeToAp = o.timeToAp;
            }
            info.TimeToPe = o.timeToPe;
            try
            {
                info.Speed = o.getOrbitalSpeedAt(ut);
                info.Radius = o.getRelativePositionAtUT(ut).magnitude;
            }
            catch { }
            return info;
        }

        /// <summary>
        /// Next SOI transitions for an orbit, using the game's own patched-conic solver on a copy of the orbit.
        /// Disabled when Principia replaces the solver (its predictions are not patched conics).
        /// </summary>
        private List<OrbitPrediction> Predict(string key, Orbit src, double ut)
        {
            var result = new List<OrbitPrediction>();
            if (src == null || src.referenceBody == null || ModPresence.Principia) return result;
            KeyValuePair<float, List<OrbitPrediction>> cached;
            if (_predictionCache.TryGetValue(key, out cached) && Time.realtimeSinceStartup - cached.Key < 20f) return cached.Value;
            try
            {
                var p = new Orbit(src.inclination, src.eccentricity, src.semiMajorAxis, src.LAN, src.argumentOfPeriapsis, src.meanAnomalyAtEpoch, src.epoch, src.referenceBody);
                p.StartUT = ut;
                p.UpdateFromUT(ut);
                var pars = new PatchedConics.SolverParameters();
                for (int i = 0; i < 3; i++)
                {
                    var next = new Orbit();
                    PatchedConics.CalculatePatch(p, next, p.StartUT, pars, null);
                    if (p.patchEndTransition != Orbit.PatchTransitionType.ENCOUNTER && p.patchEndTransition != Orbit.PatchTransitionType.ESCAPE) break;
                    if (next.referenceBody == null) break;
                    var pred = new OrbitPrediction
                    {
                        Transition = p.patchEndTransition.ToString(),
                        FromBody = p.referenceBody.bodyName,
                        ToBody = next.referenceBody.bodyName,
                        AtUT = p.EndUT,
                    };
                    try
                    {
                        next.UpdateFromUT(next.StartUT);
                        pred.PeriapsisAlt = next.PeA;
                        if (next.timeToPe > 0 && (next.eccentricity < 1 || next.timeToPe < 1e9)) pred.PeriapsisUT = next.StartUT + next.timeToPe;
                        pred.Impact = next.PeA < 0;
                    }
                    catch { }
                    result.Add(pred);
                    if (pred.Impact) break;
                    p = next;
                }
            }
            catch (Exception e) { Log.Debug("GameState", "Prediction failed for " + key + ": " + e.Message); }
            _predictionCache[key] = new KeyValuePair<float, List<OrbitPrediction>>(Time.realtimeSinceStartup, result);
            return result;
        }

        // ------------------------------------------------------------------ vessels

        private void CollectVessels(GameStateSnapshot s, global::Game game, Dictionary<string, Vessel> crewVessel)
        {
            bool commNet = game.Parameters.Difficulty.EnableCommNet;
            bool commReliable = HighLogic.LoadedScene == GameScenes.FLIGHT || HighLogic.LoadedScene == GameScenes.TRACKSTATION;
            double ut = s.UT > 0 ? s.UT : game.UniversalTime;
            List<Vessel> vessels = null;
            try { vessels = FlightGlobals.Vessels; } catch { vessels = null; }
            if (vessels == null || vessels.Count == 0)
            {
                CollectProtoVessels(s, game);
                return;
            }
            Vessel active = null;
            try { active = FlightGlobals.ActiveVessel; } catch { }
            foreach (var v in vessels)
            {
                if (v == null || v.vesselType == VesselType.SpaceObject) continue;
                var info = new VesselInfo
                {
                    Id = v.id.ToString(),
                    Name = v.GetDisplayName(),
                    Type = v.vesselType.ToString(),
                    Situation = v.situation.ToString(),
                    Body = v.mainBody != null ? v.mainBody.bodyName : "",
                    Loaded = v.loaded,
                    IsActive = v == active,
                };
                if (v.launchTime > 0 && ut > v.launchTime) info.MissionTime = ut - v.launchTime;
                else if (v.missionTime > 0) info.MissionTime = v.missionTime;
                if (v.orbit != null) info.Orbit = Describe(v.orbit, ut);
                info.Latitude = v.latitude;
                info.Longitude = v.longitude;
                info.Altitude = v.altitude;

                foreach (var pcm in v.GetVesselCrew())
                {
                    if (pcm == null) continue;
                    info.Crew.Add(pcm.name);
                    crewVessel[pcm.name] = v;
                }

                bool craft = v.vesselType != VesselType.Debris && v.vesselType != VesselType.Flag && v.vesselType != VesselType.Unknown;
                if (craft) ReadParts(v, info);
                if (craft && (v.situation == Vessel.Situations.ORBITING || v.situation == Vessel.Situations.ESCAPING || v.situation == Vessel.Situations.SUB_ORBITAL))
                    info.Predictions = Predict(info.Id, v.orbit, ut);

                if (!commNet) info.CommNote = "CommNet disabled";
                else if (!commReliable) info.CommNote = "link state only tracked in flight/tracking station";
                else
                {
                    try
                    {
                        var conn = v.Connection as CommNetVessel;
                        if (conn != null) info.CommConnected = conn.IsConnected;
                    }
                    catch { }
                }
                if (craft && ModPresence.Kerbalism) info.Kerbalism = KerbalismBridge.ForVessel(v, info.Crew.Count > 0);
                s.Vessels.Add(info);
            }
        }

        /// <summary>Crew capacity, part count, resources, docking ports (with partner names) and notable equipment.</summary>
        private static void ReadParts(Vessel v, VesselInfo info)
        {
            var totals = new Dictionary<string, ResourceInfo>();
            var dock = new DockingInfo();
            int capacity = 0, dockedHalves = 0;
            bool kos = false, mechjeb = false;
            string kosBoot = null;
            if (v.loaded)
            {
                info.PartCount = v.parts.Count;
                foreach (var p in v.parts)
                {
                    capacity += p.CrewCapacity;
                    foreach (PartResource r in p.Resources) AddResource(totals, r.resourceName, r.amount, r.maxAmount);
                    foreach (PartModule m in p.Modules)
                    {
                        var dn = m as ModuleDockingNode;
                        if (dn != null)
                        {
                            string st = dn.state ?? "";
                            // "PreAttached" = joined in the editor, not a docking. Each port remembers the vessel its own part
                            // came from, so the partner's name is whichever stored name is not this vessel's.
                            if (st.StartsWith("Docked"))
                            {
                                dockedHalves++;
                                if (dn.vesselInfo != null && !string.IsNullOrEmpty(dn.vesselInfo.name)) AddPartner(dock, Localizer.Format(dn.vesselInfo.name), info.Name);
                            }
                            else if (st.StartsWith("Ready")) dock.PortsFree++;
                            continue;
                        }
                        string mn = m.moduleName ?? "";
                        if (mn == "kOSProcessor") { kos = true; if (kosBoot == null) kosBoot = ReadField(m, "bootFile"); }
                        else if (mn == "MechJebCore") mechjeb = true;
                    }
                }
            }
            else if (v.protoVessel != null)
            {
                info.PartCount = v.protoVessel.protoPartSnapshots.Count;
                foreach (var pp in v.protoVessel.protoPartSnapshots)
                {
                    if (pp.partInfo != null && pp.partInfo.partPrefab != null) capacity += pp.partInfo.partPrefab.CrewCapacity;
                    foreach (var r in pp.resources) AddResource(totals, r.resourceName, r.amount, r.maxAmount);
                    foreach (var m in pp.modules)
                    {
                        if (m.moduleName == "ModuleDockingNode" && m.moduleValues != null)
                        {
                            var st = m.moduleValues.GetValue("state") ?? "";
                            if (st.StartsWith("Docked"))
                            {
                                dockedHalves++;
                                var dv = m.moduleValues.GetNode("DOCKEDVESSEL");
                                var n = dv != null ? dv.GetValue("vesselName") : null;
                                if (!string.IsNullOrEmpty(n)) AddPartner(dock, Localizer.Format(n), info.Name);
                            }
                            else if (st.StartsWith("Ready")) dock.PortsFree++;
                        }
                        else if (m.moduleName == "kOSProcessor") { kos = true; if (kosBoot == null && m.moduleValues != null) kosBoot = m.moduleValues.GetValue("bootFile"); }
                        else if (m.moduleName == "MechJebCore") mechjeb = true;
                    }
                }
            }
            info.CrewCapacity = capacity;
            // both halves of a docked pair report "Docked"
            dock.PortsEngaged = (dockedHalves + 1) / 2;
            if (dock.PortsEngaged > 0 || dock.PortsFree > 0) info.Docking = dock;
            foreach (var r in totals.Values) info.Resources.Add(r);
            info.Resources.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            if (kos) info.Equipment.Add("kOS processor" + (string.IsNullOrEmpty(kosBoot) || kosBoot == "None" ? "" : " (boot " + kosBoot + ")"));
            if (mechjeb) info.Equipment.Add("MechJeb");
        }

        private static void AddPartner(DockingInfo dock, string name, string ownName)
        {
            if (string.IsNullOrEmpty(name) || name == ownName || dock.DockedWith.Contains(name)) return;
            dock.DockedWith.Add(name);
        }

        private static string ReadField(object o, string name)
        {
            try
            {
                var f = o.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                return f != null ? f.GetValue(o) as string : null;
            }
            catch { return null; }
        }

        private static void CollectProtoVessels(GameStateSnapshot s, global::Game game)
        {
            if (game.flightState == null) { s.Unavailable.Add("vessel data (not available in this scene)"); return; }
            foreach (var pv in game.flightState.protoVessels)
            {
                if (pv == null || pv.vesselType == VesselType.SpaceObject) continue;
                var info = new VesselInfo
                {
                    Id = pv.vesselID.ToString(),
                    Name = pv.vesselName,
                    Type = pv.vesselType.ToString(),
                    Situation = pv.situation.ToString(),
                    PartCount = pv.protoPartSnapshots.Count,
                };
                if (pv.missionTime > 0) info.MissionTime = pv.missionTime;
                try
                {
                    var bodies = FlightGlobals.Bodies;
                    if (pv.orbitSnapShot != null && bodies != null && pv.orbitSnapShot.ReferenceBodyIndex >= 0 && pv.orbitSnapShot.ReferenceBodyIndex < bodies.Count)
                        info.Body = bodies[pv.orbitSnapShot.ReferenceBodyIndex].bodyName;
                }
                catch { }
                foreach (var pcm in pv.GetVesselCrew()) if (pcm != null) info.Crew.Add(pcm.name);
                var totals = new Dictionary<string, ResourceInfo>();
                foreach (var pp in pv.protoPartSnapshots) foreach (var r in pp.resources) AddResource(totals, r.resourceName, r.amount, r.maxAmount);
                foreach (var r in totals.Values) info.Resources.Add(r);
                s.Vessels.Add(info);
            }
            s.Unavailable.Add("orbital elements in the editor (ask from the Space Center, Tracking Station or in flight)");
        }

        private static void AddResource(Dictionary<string, ResourceInfo> totals, string name, double amount, double max)
        {
            if (string.IsNullOrEmpty(name) || max <= 0) return;
            ResourceInfo r;
            if (!totals.TryGetValue(name, out r)) { r = new ResourceInfo { Name = name }; totals[name] = r; }
            r.Amount += amount;
            r.Max += max;
        }

        // ------------------------------------------------------------------ asteroids & comets (stock tracking API)

        private void CollectSpaceObjects(GameStateSnapshot s)
        {
            List<Vessel> vessels = null;
            try { vessels = FlightGlobals.Vessels; } catch { }
            if (vessels == null) return;
            double ut = s.UT;
            foreach (var v in vessels)
            {
                if (v == null || v.vesselType != VesselType.SpaceObject) continue;
                var di = v.DiscoveryInfo;
                var o = new SpaceObjectInfo { Id = v.id.ToString(), Name = v.GetDisplayName() };
                bool comet = false;
                try
                {
                    if (v.protoVessel != null)
                        foreach (var pp in v.protoVessel.protoPartSnapshots)
                            if (pp.partName != null && pp.partName.IndexOf("Comet", StringComparison.OrdinalIgnoreCase) >= 0) comet = true;
                }
                catch { }
                o.Kind = comet ? "Comet" : "Asteroid";
                if (di != null)
                {
                    o.Tracked = di.HaveKnowledgeAbout(DiscoveryLevels.StateVectors);
                    o.Tracking = di.Level.ToString();
                    if (di.HaveKnowledgeAbout(DiscoveryLevels.Appearance))
                    {
                        o.SizeClass = di.objectSize.ToString();
                        try { o.SizeDescription = Localizer.Format(DiscoveryInfo.GetSizeClassDescription(di.objectSize)); } catch { }
                    }
                    try
                    {
                        if (di.unobservedLifetime > 0 && di.unobservedLifetime < 1e12) o.SignalLifetimeDays = di.unobservedLifetime / Math.Max(1, s.Calendar.DaySeconds);
                    }
                    catch { }
                }
                if (o.Tracked && v.orbit != null)
                {
                    o.Orbit = Describe(v.orbit, ut);
                    o.Predictions = Predict(o.Id, v.orbit, ut);
                }
                s.SpaceObjects.Add(o);
            }
        }

        // ------------------------------------------------------------------ crew

        private static void CollectCrew(GameStateSnapshot s, global::Game game, Dictionary<string, Vessel> crewVessel)
        {
            var roster = game.CrewRoster;
            if (roster == null) { s.Unavailable.Add("astronaut roster"); return; }
            foreach (var pcm in roster.Crew) AddCrew(s, pcm, "Crew", crewVessel);
            foreach (var pcm in roster.Tourist) AddCrew(s, pcm, "Tourist", crewVessel);
        }

        private static void AddCrew(GameStateSnapshot s, ProtoCrewMember pcm, string type, Dictionary<string, Vessel> crewVessel)
        {
            if (pcm == null) return;
            var c = new CrewInfo
            {
                Name = pcm.name,
                Trait = pcm.trait ?? "",
                Level = pcm.experienceLevel,
                Status = pcm.rosterStatus.ToString(),
                Type = type,
                Courage = pcm.courage,
                Stupidity = pcm.stupidity,
                Badass = pcm.isBadass,
                Veteran = pcm.veteran,
                Gender = pcm.gender.ToString(),
                Inactive = pcm.inactive,
            };
            Vessel v;
            if (crewVessel.TryGetValue(pcm.name, out v))
            {
                c.VesselId = v.id.ToString();
                c.VesselName = v.GetDisplayName();
                c.OnEva = v.isEVA;
            }
            else
            {
                foreach (var vi in s.Vessels)
                    if (vi.Crew.Contains(pcm.name)) { c.VesselId = vi.Id; c.VesselName = vi.Name; c.OnEva = vi.Type == "EVA"; break; }
            }
            try
            {
                if (pcm.careerLog != null)
                {
                    c.FlightsCompleted = pcm.careerLog.Flight;
                    foreach (var e in pcm.careerLog.Entries)
                        c.CareerLog.Add("flight " + (e.flight + 1) + ": " + e.type + (string.IsNullOrEmpty(e.target) ? "" : " " + e.target));
                }
            }
            catch { }
            if (ModPresence.Kerbalism) c.Kerbalism = KerbalismBridge.ForKerbal(pcm.name);
            if (AgencyProfile.IsRp1 && c.Type == "Crew" && c.Status != "Dead" && c.Status != "Missing") c.RetireUT = Rp1Bridge.RetireUT(pcm.name);
            s.Crew.Add(c);
        }

        // ------------------------------------------------------------------ bodies (read from the game: any planet pack)

        private static void CollectBodies(GameStateSnapshot s)
        {
            List<CelestialBody> bodies = null;
            try { bodies = FlightGlobals.Bodies; } catch { }
            if (bodies == null || bodies.Count == 0) { s.Unavailable.Add("celestial bodies (not loaded in this scene)"); return; }
            double ut = s.UT;
            foreach (var b in bodies)
            {
                if (b == null) continue;
                var info = new BodyInfo
                {
                    Name = b.bodyName,
                    Parent = b.referenceBody != null && b.referenceBody != b ? b.referenceBody.bodyName : "",
                    Radius = b.Radius,
                    HasAtmosphere = b.atmosphere,
                    IsStar = b.isStar,
                    HasOcean = b.ocean,
                    TidallyLocked = b.tidallyLocked,
                    GravParameter = b.gravParameter,
                    SurfaceGravity = b.GeeASL * 9.80665,
                };
                if (b.atmosphere) info.AtmosphereHeight = b.atmosphereDepth;
                if (!b.isStar && b.sphereOfInfluence > 0 && b.sphereOfInfluence < 1e15) info.SoiRadius = b.sphereOfInfluence;
                if (b.rotates && b.rotationPeriod > 0) info.RotationPeriod = b.rotationPeriod;
                if (b.orbit != null && b.referenceBody != b) info.Orbit = Describe(b.orbit, ut);
                try
                {
                    if (ProgressTracking.Instance != null)
                    {
                        var tree = ProgressTracking.Instance.GetBodyTree(b);
                        if (tree != null)
                        {
                            if (tree.flyBy != null && tree.flyBy.IsComplete) info.Achievements.Add("flyby");
                            if (tree.orbit != null && tree.orbit.IsComplete) info.Achievements.Add("orbit");
                            if (tree.landing != null && tree.landing.IsComplete) info.Achievements.Add("landing");
                            if (tree.flagPlant != null && tree.flagPlant.IsComplete) info.Achievements.Add("flag planted");
                            if (tree.spacewalk != null && tree.spacewalk.IsComplete) info.Achievements.Add("EVA");
                            if (tree.returnFromOrbit != null && tree.returnFromOrbit.IsComplete) info.Achievements.Add("returned from orbit");
                        }
                    }
                }
                catch { }
                if (ModPresence.SCANsat) info.ScanCoverage = ScansatBridge.Coverage(b);
                s.Bodies.Add(info);
            }
        }

        // ------------------------------------------------------------------ astronaut stats

        public AstronautStats GetAstronautStats(string kerbalName)
        {
            var game = HighLogic.CurrentGame;
            if (game == null || game.CrewRoster == null) return null;
            ProtoCrewMember pcm = null;
            foreach (var k in game.CrewRoster.Crew) if (k.name == kerbalName) { pcm = k; break; }
            if (pcm == null) foreach (var k in game.CrewRoster.Tourist) if (k.name == kerbalName) { pcm = k; break; }
            if (pcm == null) return null;
            return new AstronautStats
            {
                Name = pcm.name,
                Trait = pcm.trait,
                ExperienceLevel = pcm.experienceLevel,
                Experience = pcm.experience,
                Courage = pcm.courage,
                Stupidity = pcm.stupidity,
                IsBadass = pcm.isBadass,
                Veteran = pcm.veteran,
                Gender = pcm.gender.ToString(),
                RosterStatus = pcm.rosterStatus.ToString(),
                KerbalType = pcm.type.ToString(),
            };
        }
    }
}

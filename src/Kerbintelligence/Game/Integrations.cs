using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Game
{
    /// <summary>Detects optional mods by loaded assembly name or GameData folder. Never references their types directly.</summary>
    public static class ModPresence
    {
        private static Dictionary<string, bool> _cache = new Dictionary<string, bool>();

        public static bool Kerbalism { get { return Assembly("Kerbalism"); } }
        public static bool KOS { get { return Assembly("kOS"); } }
        public static bool MechJeb { get { return Assembly("MechJeb2"); } }
        public static bool ClickThroughBlocker { get { return Assembly("ClickThroughBlocker"); } }
        public static bool SCANsat { get { return Assembly("SCANsat"); } }
        public static bool Principia { get { return Assembly("principia.ksp_plugin_adapter") || Assembly("ksp_plugin_adapter"); } }
        public static bool Kopernicus { get { return Assembly("Kopernicus"); } }
        public static bool CustomAsteroids { get { return Assembly("CustomAsteroids"); } }
        public static bool CommunityTechTree { get { return Folder("CommunityTechTree"); } }
        public static bool UnKerballedStart { get { return Folder("UnKerballedStart"); } }
        /// <summary>Realistic Progression One (its plugin assembly is RP0.dll).</summary>
        public static bool Rp1 { get { return Assembly("RP-0") || Assembly("RP0"); } }

        private static bool Assembly(string name)
        {
            bool v;
            string key = "a:" + name;
            if (_cache.TryGetValue(key, out v)) return v;
            v = false;
            foreach (var a in AssemblyLoader.loadedAssemblies)
                if ((a.name != null && a.name.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
                    (a.dllName != null && a.dllName.Equals(name, StringComparison.OrdinalIgnoreCase))) { v = true; break; }
            _cache[key] = v;
            return v;
        }

        private static bool Folder(string name)
        {
            bool v;
            string key = "f:" + name;
            if (_cache.TryGetValue(key, out v)) return v;
            try { v = Directory.Exists(Path.Combine(KSPUtil.ApplicationRootPath, "GameData/" + name)); } catch { v = false; }
            _cache[key] = v;
            return v;
        }

        public static Type FindType(string fullName)
        {
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                try
                {
                    var t = a.assembly.GetType(fullName, false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }
    }

    /// <summary>
    /// Kerbalism 3.x public API (KERBALISM.API, verified against the 3.44.0 source) plus read-only access to the
    /// per-kerbal rule accumulators (KERBALISM.DB.kerbals / Profile.rules). All reflection, all optional.
    /// Units: API.Radiation returns rad/s (Kerbalism displays ×3600 as rad/h).
    /// </summary>
    public static class KerbalismBridge
    {
        private static bool _resolved, _ok;
        private static MethodInfo _radiationEnabled, _radiation, _habRadiation, _shielding, _pressure, _poisoning, _living, _comfort, _volume,
                                  _innerBelt, _outerBelt, _magneto, _stormIncoming, _stormInProgress, _malfunction, _critical;
        private static FieldInfo _dbKerbals, _profileRules;

        public static bool Available { get { Resolve(); return _ok; } }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            if (!ModPresence.Kerbalism) return;
            try
            {
                var api = ModPresence.FindType("KERBALISM.API");
                if (api == null) { Log.Warn("Integrations", "Kerbalism found but KERBALISM.API is missing; Kerbalism data disabled."); return; }
                Func<string, Type[], MethodInfo> m = (n, args) => api.GetMethod(n, BindingFlags.Public | BindingFlags.Static, null, args, null);
                var v = new[] { typeof(Vessel) };
                _radiationEnabled = m("RadiationEnabled", Type.EmptyTypes);
                _radiation = m("Radiation", v); _habRadiation = m("HabitatRadiation", v); _shielding = m("Shielding", v);
                _pressure = m("Pressure", v); _poisoning = m("Poisoning", v); _living = m("LivingSpace", v); _comfort = m("Comfort", v); _volume = m("Volume", v);
                _innerBelt = m("InnerBelt", v); _outerBelt = m("OuterBelt", v); _magneto = m("Magnetosphere", v);
                _stormIncoming = m("StormIncoming", v); _stormInProgress = m("StormInProgress", v);
                _malfunction = m("Malfunction", v); _critical = m("Critical", v);
                var db = ModPresence.FindType("KERBALISM.DB");
                if (db != null) _dbKerbals = db.GetField("kerbals", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                var profile = ModPresence.FindType("KERBALISM.Profile");
                if (profile != null) _profileRules = profile.GetField("rules", BindingFlags.Public | BindingFlags.Static);
                _ok = _radiation != null;
                Log.Info("Integrations", "Kerbalism API " + (_ok ? "connected" : "incomplete") + (_dbKerbals != null ? ", crew health readable" : ""));
            }
            catch (Exception e)
            {
                Log.Warn("Integrations", "Kerbalism API unusable: " + e.Message);
                _ok = false;
            }
        }

        public static bool RadiationEnabled
        {
            get { Resolve(); try { return _ok && _radiationEnabled != null && (bool)_radiationEnabled.Invoke(null, null); } catch { return false; } }
        }

        private static double? D(MethodInfo mi, Vessel v) { try { return mi == null ? (double?)null : (double)mi.Invoke(null, new object[] { v }); } catch { return null; } }
        private static bool? B(MethodInfo mi, Vessel v) { try { return mi == null ? (bool?)null : (bool)mi.Invoke(null, new object[] { v }); } catch { return null; } }

        public static KerbalismVesselData ForVessel(Vessel v, bool crewed)
        {
            Resolve();
            if (!_ok || v == null) return null;
            var d = new KerbalismVesselData();
            if (RadiationEnabled)
            {
                var r = D(_radiation, v); if (r.HasValue) d.RadiationRadPerHour = r.Value * 3600.0;
                if (crewed) { var h = D(_habRadiation, v); if (h.HasValue) d.HabitatRadiationRadPerHour = h.Value * 3600.0; }
                d.InnerBelt = B(_innerBelt, v); d.OuterBelt = B(_outerBelt, v); d.Magnetosphere = B(_magneto, v);
                d.StormIncoming = B(_stormIncoming, v); d.StormInProgress = B(_stormInProgress, v);
            }
            if (crewed)
            {
                d.Shielding = D(_shielding, v);
                d.Pressure = D(_pressure, v); d.Co2Level = D(_poisoning, v);
                d.LivingSpace = D(_living, v); d.Comfort = D(_comfort, v); d.Volume = D(_volume, v);
                // Kerbalism returns 0 when a feature is disabled in the profile: don't present that as a reading
                if (d.Volume.HasValue && d.Volume.Value <= 0) { d.Volume = null; d.Pressure = null; d.LivingSpace = null; d.Comfort = null; d.Co2Level = null; }
            }
            d.Malfunction = B(_malfunction, v); d.Critical = B(_critical, v);
            return d;
        }

        /// <summary>Accumulated rule values (e.g. radiation dose, stress) for one kerbal, with the profile's thresholds.</summary>
        public static KerbalismCrewData ForKerbal(string name)
        {
            Resolve();
            if (!_ok || _dbKerbals == null) return null;
            try
            {
                var dict = _dbKerbals.GetValue(null) as IDictionary;
                if (dict == null || !dict.Contains(name)) return null; // never create entries (DB.Kerbal() would)
                var kd = dict[name];
                var rulesField = kd.GetType().GetField("rules", BindingFlags.Public | BindingFlags.Instance);
                var rules = rulesField != null ? rulesField.GetValue(kd) as IDictionary : null;
                if (rules == null || rules.Count == 0) return null;
                var thresholds = Thresholds();
                var result = new KerbalismCrewData();
                foreach (DictionaryEntry e in rules)
                {
                    var problemField = e.Value.GetType().GetField("problem", BindingFlags.Public | BindingFlags.Instance);
                    if (problemField == null) continue;
                    var rule = new KerbalismRule { Name = e.Key as string ?? "", Value = Convert.ToDouble(problemField.GetValue(e.Value)) };
                    double[] t;
                    if (thresholds.TryGetValue(rule.Name, out t)) { rule.Warning = t[0]; rule.Danger = t[1]; rule.Fatal = t[2]; }
                    result.Rules.Add(rule);
                }
                return result.Rules.Count > 0 ? result : null;
            }
            catch (Exception e)
            {
                Log.Debug("Integrations", "Kerbalism crew data unreadable for " + name + ": " + e.Message);
                return null;
            }
        }

        private static Dictionary<string, double[]> _thresholds;
        private static Dictionary<string, double[]> Thresholds()
        {
            if (_thresholds != null) return _thresholds;
            _thresholds = new Dictionary<string, double[]>();
            try
            {
                var list = _profileRules != null ? _profileRules.GetValue(null) as IEnumerable : null;
                if (list == null) return _thresholds;
                foreach (var r in list)
                {
                    var t = r.GetType();
                    Func<string, double> f = n => { var fi = t.GetField(n); return fi != null ? Convert.ToDouble(fi.GetValue(r)) : double.NaN; };
                    var nameField = t.GetField("name");
                    string name = nameField != null ? nameField.GetValue(r) as string : null;
                    if (name != null) _thresholds[name] = new[] { f("warning_threshold"), f("danger_threshold"), f("fatal_threshold") };
                }
            }
            catch { }
            return _thresholds;
        }
    }

    /// <summary>SCANsat coverage via SCANsat.SCANUtil.GetCoverage(int, CelestialBody) (verified against the 22.3 source).</summary>
    public static class ScansatBridge
    {
        private static bool _resolved;
        private static MethodInfo _coverage;
        // SCANtype flags from SCANsat 22.x
        private static readonly KeyValuePair<string, int>[] Types =
        {
            new KeyValuePair<string, int>("altimetry", 3), new KeyValuePair<string, int>("biome", 8),
            new KeyValuePair<string, int>("visual", 4 | 64), new KeyValuePair<string, int>("resources", 128 | 256),
        };

        public static List<string> Coverage(CelestialBody b)
        {
            var r = new List<string>();
            if (!_resolved)
            {
                _resolved = true;
                if (ModPresence.SCANsat)
                {
                    var t = ModPresence.FindType("SCANsat.SCANUtil");
                    if (t != null) _coverage = t.GetMethod("GetCoverage", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int), typeof(CelestialBody) }, null);
                    Log.Info("Integrations", "SCANsat coverage " + (_coverage != null ? "available" : "API not found"));
                }
            }
            if (_coverage == null || b == null) return r;
            foreach (var kv in Types)
            {
                try
                {
                    double pct = (double)_coverage.Invoke(null, new object[] { kv.Value, b });
                    if (pct > 0.05) r.Add(kv.Key + " " + pct.ToString("0") + "%");
                }
                catch { }
            }
            return r;
        }
    }
}

namespace Kerbintelligence.Game
{
    /// <summary>
    /// Reads Realistic Progression One state. Leaders come from the stock strategy system (RP-1 defines them as STRATEGY
    /// configs with departments); programs, staffing, launch complexes, confidence and retirement come from RP0.dll by
    /// reflection (members verified against RP-1 4.8.1.0). Every read is optional: a missing member leaves the value unknown.
    /// </summary>
    public static class Rp1Bridge
    {
        public static readonly string[] ContractorDepartments = { "MainContractor", "Contractor1", "Contractor2" };

        private static readonly Dictionary<string, string> SlotTitles = new Dictionary<string, string>
        {
            { "Administration", "Administration" }, { "Engineering", "Chief Designer" }, { "FlightDirector", "Flight Director" },
            { "Science", "Chief Scientist" }, { "MainContractor", "Main Contractor" }, { "Contractor1", "Contractor 1" }, { "Contractor2", "Contractor 2" },
        };

        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static bool _warned;

        /// <summary>Fill <paramref name="s"/>.Rp1. Leaders are left untouched (LeadersKnown false) if the strategy system isn't loaded in this scene.</summary>
        public static Rp1Info Read(GameStateSnapshot s, out bool leadersKnown)
        {
            var info = new Rp1Info();
            leadersKnown = ReadLeaders(info);
            Try("staffing", () => ReadStaffing(info));
            Try("programs", () => ReadPrograms(info));
            Try("confidence", () =>
            {
                var t = ModPresence.FindType("RP0.Confidence");
                var v = t != null ? Member(null, t, "CurrentConfidence") : null;
                if (v != null) info.Confidence = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            });
            return info;
        }

        private static bool ReadLeaders(Rp1Info info)
        {
            var sys = Strategies.StrategySystem.Instance;
            if (sys == null || sys.Strategies == null) return false;
            var filled = new HashSet<string>();
            foreach (var st in sys.Strategies)
            {
                if (st == null || !st.IsActive || st.Config == null) continue;
                string dept = st.Config.DepartmentName ?? "";
                bool person = StaffCatalog.IsRp1PersonDepartment(dept);
                bool contractor = Array.IndexOf(ContractorDepartments, dept) >= 0;
                if (!person && !contractor) continue;     // Programs department and anything else
                var l = new Rp1Leader
                {
                    StrategyName = st.Config.Name ?? "",
                    Name = Clean(st.Config.Title ?? st.Title ?? ""),
                    Department = dept,
                    SlotTitle = SlotTitle(st, dept),
                    Biography = Clean(st.Config.Description ?? ""),
                    AppointedUT = st.DateActivated > 0 ? (double?)st.DateActivated : null,
                };
                // groupTag = "<department>,<person tag>": the person tag is shared by one person's posts in different departments
                try
                {
                    var tags = st.GroupTags;
                    if (tags != null) foreach (var t in tags) { var tt = (t ?? "").Trim(); if (tt.Length > 0 && tt != dept) { l.PersonKey = tt; break; } }
                }
                catch { }
                if (l.PersonKey.Length == 0) l.PersonKey = l.StrategyName;
                try
                {
                    if (st.Effects != null)
                        foreach (var e in st.Effects)
                        {
                            string d = e != null ? Clean(e.Description ?? "") : "";
                            if (d.Length > 0 && !l.Effects.Contains(d)) l.Effects.Add(d.Length > 160 ? d.Substring(0, 160) : d);
                        }
                }
                catch { }
                if (person) { info.Leaders.Add(l); filled.Add(dept); }
                else info.Contractors.Add(l);
            }
            foreach (var dept in StaffCatalog.Rp1PersonDepartments)
                if (!filled.Contains(dept)) info.VacantSlots.Add(SlotTitles[dept]);
            return true;
        }

        private static string SlotTitle(Strategies.Strategy st, string dept)
        {
            try { if (st.Department != null && !string.IsNullOrEmpty(st.Department.Title)) return st.Department.Title; } catch { }
            string t;
            return SlotTitles.TryGetValue(dept, out t) ? t : dept;
        }

        private static void ReadStaffing(Rp1Info info)
        {
            var t = ModPresence.FindType("RP0.SpaceCenterManagement");
            var scm = t != null ? Member(null, t, "Instance") : null;
            if (scm == null) return;
            info.Researchers = Int(Member(scm, t, "Researchers"));
            info.Applicants = Int(Member(scm, t, "Applicants"));
            info.Engineers = Int(Member(scm, t, "TotalEngineers"));
            var sc = Member(scm, t, "ActiveSC");
            if (sc == null) return;
            var sct = sc.GetType();
            info.SpaceCenter = Str(Member(sc, sct, "KSCName"));
            info.UnassignedEngineers = Int(Member(sc, sct, "UnassignedEngineers"));
            var lcs = Member(sc, sct, "LaunchComplexes") as IEnumerable;
            if (lcs == null) return;
            foreach (var lc in lcs)
            {
                if (lc == null) continue;
                var lt = lc.GetType();
                var x = new Rp1LaunchComplex
                {
                    Name = Str(Member(lc, lt, "Name")),
                    Type = Str(Member(lc, lt, "LCType")),
                    Engineers = Int(Member(lc, lt, "Engineers")),
                    MaxEngineers = Int(Member(lc, lt, "MaxEngineers")),
                    MassMax = Dbl(Member(lc, lt, "MassMax")),
                    HumanRated = Bool(Member(lc, lt, "IsHumanRated")),
                    Operational = Bool(Member(lc, lt, "IsOperational")),
                };
                var bl = Member(lc, lt, "BuildList") as IEnumerable;
                if (bl != null) { int n = 0; foreach (var _ in bl) n++; x.BuildQueue = n; }
                info.LaunchComplexes.Add(x);
            }
        }

        private static void ReadPrograms(Rp1Info info)
        {
            var t = ModPresence.FindType("RP0.Programs.ProgramHandler");
            var ph = t != null ? Member(null, t, "Instance") : null;
            if (ph == null) return;
            info.ProgramSlots = Int(Member(ph, t, "ActiveProgramSlots"));
            AddPrograms(Member(ph, t, "ActivePrograms") as IEnumerable, info.ActivePrograms);
            AddPrograms(Member(ph, t, "CompletedPrograms") as IEnumerable, info.CompletedPrograms);
        }

        private static void AddPrograms(IEnumerable src, List<Rp1Program> dst)
        {
            if (src == null) return;
            foreach (var p in src)
            {
                if (p == null) continue;
                var pt = p.GetType();
                dst.Add(new Rp1Program
                {
                    Name = Str(Member(p, pt, "name")),
                    Title = Clean(Str(Member(p, pt, "title"))),
                    Objectives = Clean(Str(Member(p, pt, "objectivesPrettyText"))),
                    HumanSpaceflight = Bool(Member(p, pt, "isHSF")) == true,
                    AcceptedUT = Ut(Member(p, pt, "acceptedUT")),
                    DeadlineUT = Ut(Member(p, pt, "deadlineUT")),
                    ObjectivesCompletedUT = Ut(Member(p, pt, "objectivesCompletedUT")),
                    CompletedUT = Ut(Member(p, pt, "completedUT")),
                    TotalFunding = Dbl(Member(p, pt, "totalFunding")),
                    FundsPaidOut = Dbl(Member(p, pt, "fundsPaidOut")),
                    NominalYears = Dbl(Member(p, pt, "nominalDurationYears")),
                });
            }
        }

        private static MethodInfo _retire;
        private static object _crewHandlerType;

        /// <summary>UT at which an astronaut retires under RP-1, or null.</summary>
        public static double? RetireUT(string kerbal)
        {
            try
            {
                if (_crewHandlerType == null)
                {
                    var t = ModPresence.FindType("RP0.Crew.CrewHandler");
                    _crewHandlerType = (object)t ?? typeof(void);
                    if (t != null) _retire = t.GetMethod("GetRetireTime", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(string) }, null);
                }
                var ct = _crewHandlerType as Type;
                if (_retire == null || ct == null || ct == typeof(void)) return null;
                var inst = Member(null, ct, "Instance");
                if (inst == null) return null;
                return Ut(_retire.Invoke(inst, new object[] { kerbal }));
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ reflection helpers

        private static object Member(object obj, Type t, string name)
        {
            try
            {
                var p = t.GetProperty(name, All);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(obj, null);
                var f = t.GetField(name, All);
                if (f != null) return f.GetValue(obj);
            }
            catch (Exception e)
            {
                if (!_warned) { _warned = true; Log.Warn("RP-1", "Reading " + t.Name + "." + name + " failed: " + e.Message); }
            }
            return null;
        }

        private static void Try(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { Log.Warn("RP-1", "Reading RP-1 " + what + " failed: " + e.Message); }
        }

        private static int? Int(object v) { try { return v == null ? (int?)null : Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return null; } }
        private static double? Dbl(object v) { try { return v == null ? (double?)null : Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return null; } }
        private static bool? Bool(object v) { return v is bool ? (bool?)(bool)v : null; }
        private static string Str(object v) { return v == null ? "" : v.ToString(); }
        /// <summary>RP-1 uses 0 (or negative) for "not set".</summary>
        private static double? Ut(object v) { var d = Dbl(v); return d.HasValue && d.Value > 0 ? d : null; }

        /// <summary>Strip Unity rich-text tags and collapse whitespace.</summary>
        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            bool inTag = false, space = false;
            foreach (char c in s)
            {
                if (c == '<') { inTag = true; continue; }
                if (inTag) { if (c == '>') inTag = false; continue; }
                if (char.IsWhiteSpace(c)) { if (!space && sb.Length > 0) sb.Append(' '); space = true; continue; }
                space = false;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }
    }
}

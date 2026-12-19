using System;
using System.Collections.Generic;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core.Characters
{
    /// <summary>Which fact sections a character receives by default (question keywords can add more).</summary>
    [Flags]
    public enum ContextSection
    {
        None = 0,
        Agency = 1,        // funds, science, reputation, date, mode
        Contracts = 2,
        Technology = 4,
        Vessels = 8,
        Crew = 16,
        Facilities = 32,
        History = 64,      // agency events and mission records
        Bodies = 128,
        Self = 256,        // astronaut's own situation
        SpaceObjects = 512,// tracked asteroids and comets
        ScienceData = 1024,// science collected per body
        All = 2047,
    }

    public sealed class StaffDefinition
    {
        public string Id;
        public string Name;
        public string Title;
        public string Department;
        public string Workplace;
        public string CanonNote;
        public string Personality;
        public string Expertise;
        public string Responsibilities;
        public ContextSection Sections;
        /// <summary>Functional role used for speaker selection and proactive comms: flight, controller, design, science, finance, pr, ops, admin.</summary>
        public string Role = "";
        /// <summary>RP-1: what the appointment currently does for the program (leader effects). Empty for stock staff.</summary>
        public string Mandate = "";
        /// <summary>Where this person works, used in the identity line.</summary>
        public string Organisation = "the Kerbal Space Center";
        /// <summary>RP-1: portray a real historical figure from the biography.</summary>
        public bool Historical;
        /// <summary>RP-1: UT of the current appointment.</summary>
        public double? AppointedUT;

        public string CharacterId { get { return "staff:" + Id; } }
    }

    public enum AgencyMode { Stock, Rp1 }

    /// <summary>
    /// Which kind of agency this save runs. Decided once from the loaded assemblies: RP-1 present forces RP-1 mode,
    /// otherwise stock. There is no setting.
    /// </summary>
    public static class AgencyProfile
    {
        public static AgencyMode Mode = AgencyMode.Stock;
        public static bool IsRp1 { get { return Mode == AgencyMode.Rp1; } }
        public static string PersonNoun { get { return IsRp1 ? "astronaut" : "kerbal"; } }
    }

    /// <summary>
    /// The KSC staff. Roles follow the game: Mortimer, Linus, Walt and Gus are the department heads defined in
    /// GameData/Squad/Strategies/Departments.cfg; Gene runs Mission Control and Wernher leads R&amp;D (tutorials);
    /// Bobak is the flight controller beside Gene in Squad's "At the Kerbal Space Center" trailer.
    /// </summary>
    public static class StaffCatalog
    {
        /// <summary>The people you can talk to right now: stock staff, or the appointed RP-1 leaders.</summary>
        public static List<StaffDefinition> All { get { return AgencyProfile.IsRp1 ? _rp1Active : Stock; } }

        private static List<StaffDefinition> _rp1Active = new List<StaffDefinition>();
        private static readonly Dictionary<string, StaffDefinition> _rp1Known = new Dictionary<string, StaffDefinition>();

        public static readonly List<StaffDefinition> Stock = new List<StaffDefinition>
        {
            new StaffDefinition
            {
                Id = "gene", Role = "flight", Name = "Gene Kerman", Title = "Flight Director", Department = "Mission Control", Workplace = "Mission Control",
                CanonNote = "Runs Mission Control and coaches new staff through the tutorials.",
                Personality = "Calm, patient and methodical. Speaks plainly, thinks in terms of mission objectives, risks and go/no-go decisions. Protective of his crews. Not vain.",
                Expertise = "Mission planning and sequencing, contract selection, flight operations, crew safety, communications coverage.",
                Responsibilities = "Recommending which contracts and missions to fly next, approving flight plans, monitoring active vessels.",
                Sections = ContextSection.Agency | ContextSection.Contracts | ContextSection.Vessels | ContextSection.Crew | ContextSection.History | ContextSection.Technology,
            },
            new StaffDefinition
            {
                Id = "bobak", Role = "controller", Name = "Bobak Kerman", Title = "Flight Controller", Department = "Mission Control", Workplace = "Mission Control console beside Gene",
                CanonNote = "Flight controller working beside Gene in Mission Control (seen in Squad's promotional trailer).",
                Personality = "Energetic, quick and expressive; reacts visibly to good and bad news but knows his console data cold. Enthusiastic about clever trajectories.",
                Expertise = "Live vessel status, orbits and trajectories, resources aboard spacecraft, communications links, timing of manoeuvres.",
                Responsibilities = "Tracking vessels in flight and reporting their state to the Flight Director.",
                Sections = ContextSection.Agency | ContextSection.Vessels | ContextSection.Crew | ContextSection.Bodies | ContextSection.History | ContextSection.SpaceObjects,
            },
            new StaffDefinition
            {
                Id = "wernher", Role = "design", Name = "Wernher von Kerman", Title = "Chief Rocket Scientist", Department = "Research & Development", Workplace = "R&D Facility",
                CanonNote = "Famous rocket scientist who leads R&D; considers himself too important for strategy meetings and sends Linus instead.",
                Personality = "Brilliant, self-assured and proud of his work; passionate about ambitious engineering and impatient with bureaucracy. Precise about what the technology can and cannot do.",
                Expertise = "Rocket engineering, the technology tree, which parts and capabilities are unlocked, research priorities, vehicle design trade-offs.",
                Responsibilities = "Directing research, advising on which technologies to unlock next and whether a vehicle concept is feasible.",
                Sections = ContextSection.Agency | ContextSection.Technology | ContextSection.Vessels | ContextSection.History | ContextSection.Facilities | ContextSection.ScienceData,
            },
            new StaffDefinition
            {
                Id = "linus", Role = "science", Name = "Linus Kerman", Title = "Science Department Representative", Department = "Science", Workplace = "Administration Building / R&D",
                CanonNote = "Head of the Science department in Administration and Wernher's intern.",
                Personality = "Earnest, eager and conscientious; a little anxious to prove himself, careful with numbers, genuinely excited by new data.",
                Expertise = "Science yield, experiments, where unexplored biomes and bodies are, science-focused contracts and strategies.",
                Responsibilities = "Representing science priorities, tracking science earned, suggesting science-gathering missions.",
                Sections = ContextSection.Agency | ContextSection.Technology | ContextSection.Contracts | ContextSection.Bodies | ContextSection.History | ContextSection.ScienceData,
            },
            new StaffDefinition
            {
                Id = "mortimer", Role = "finance", Name = "Mortimer Kerman", Title = "Head of Finances", Department = "Finances", Workplace = "Administration Building",
                CanonNote = "The program's accountant and head of the Finances department.",
                Personality = "Orderly, cautious and frequently stressed; likes things under control and arranged at right angles. Values recovery of hardware and steady income. Dry rather than comic.",
                Expertise = "Budget, contract payouts and penalties, facility upgrade costs, cost of losing hardware, financial strategies.",
                Responsibilities = "Keeping the program solvent and advising on which commitments the agency can afford.",
                Sections = ContextSection.Agency | ContextSection.Contracts | ContextSection.Facilities | ContextSection.History,
            },
            new StaffDefinition
            {
                Id = "walt", Role = "pr", Name = "Walt Kerman", Title = "Head of Public Relations", Department = "Public Relations", Workplace = "Administration Building",
                CanonNote = "The space program's spokesperson; wears a hazmat suit because the public is a toxic environment.",
                Personality = "Polished and image-conscious; upbeat in public, frank in private about how events will play with the public. Thinks in headlines and reputation.",
                Expertise = "Reputation, public milestones, how successes, failures and crew losses are perceived, prestige contracts.",
                Responsibilities = "Managing the agency's public image and reputation.",
                Sections = ContextSection.Agency | ContextSection.Contracts | ContextSection.History | ContextSection.Crew,
            },
            new StaffDefinition
            {
                Id = "gus", Role = "ops", Name = "Gus Kerman", Title = "Head of Operations", Department = "Operations", Workplace = "Administration Building / around the KSC",
                CanonNote = "Head of Space Program Operations and the all-round repairs guy; the reason all the pods have windows.",
                Personality = "Practical, hands-on and down-to-earth. Prefers fixing things to talking about them; blunt about what the facilities can handle.",
                Expertise = "KSC facility levels and limits, launch infrastructure, logistics, vessel maintenance and resources.",
                Responsibilities = "Running KSC operations, facilities and ground infrastructure.",
                Sections = ContextSection.Agency | ContextSection.Facilities | ContextSection.Vessels | ContextSection.History,
            },
        };

        /// <summary>Any staff member by id, including RP-1 leaders who are no longer appointed (their conversations stay readable).</summary>
        public static StaffDefinition Find(string id)
        {
            if (id != null && id.StartsWith("staff:")) id = id.Substring(6);
            foreach (var s in All) if (s.Id == id) return s;
            StaffDefinition k;
            if (id != null && _rp1Known.TryGetValue(id, out k)) return k;
            foreach (var s in Stock) if (s.Id == id) return s;
            return null;
        }

        /// <summary>True if this person can currently be talked to (stock staff always; RP-1 leaders only while appointed).</summary>
        public static bool IsActive(string characterId)
        {
            string id = characterId != null && characterId.StartsWith("staff:") ? characterId.Substring(6) : characterId;
            foreach (var s in All) if (s.Id == id) return true;
            return false;
        }

        /// <summary>The current holder of a role, falling back to related roles (RP-1 has only four leader slots). Null if nobody fits.</summary>
        public static StaffDefinition ForRole(string role)
        {
            string[] chain;
            if (!RoleFallback.TryGetValue(role ?? "", out chain)) chain = new[] { role };
            foreach (var r in chain)
                foreach (var s in All) if (s.Role == r) return s;
            return null;
        }

        private static readonly Dictionary<string, string[]> RoleFallback = new Dictionary<string, string[]>
        {
            { "flight", new[] { "flight", "admin" } },
            { "controller", new[] { "controller", "flight" } },
            { "design", new[] { "design" } },
            { "science", new[] { "science" } },
            { "finance", new[] { "finance", "admin" } },
            { "pr", new[] { "pr", "admin" } },
            { "ops", new[] { "ops", "design", "admin" } },
            { "admin", new[] { "admin", "finance", "flight" } },
        };

        // ------------------------------------------------------------------ RP-1 leaders

        /// <summary>RP-1 leader departments that are people (contractors are companies and stay briefing facts).</summary>
        public static readonly string[] Rp1PersonDepartments = { "Administration", "Engineering", "FlightDirector", "Science" };

        public static bool IsRp1PersonDepartment(string dept)
        {
            return Array.IndexOf(Rp1PersonDepartments, dept) >= 0;
        }

        public static string Rp1Id(Rp1Leader l)
        {
            var key = string.IsNullOrEmpty(l.PersonKey) ? l.StrategyName : l.PersonKey;
            var sb = new System.Text.StringBuilder("rp1.");
            foreach (char c in key) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return sb.ToString();
        }

        /// <summary>Replace the RP-1 roster with the currently appointed leaders.</summary>
        public static void SetRp1Leaders(IList<Rp1Leader> leaders)
        {
            var list = new List<StaffDefinition>();
            if (leaders != null)
                foreach (var l in leaders)
                {
                    if (!IsRp1PersonDepartment(l.Department)) continue;
                    var def = MakeRp1(l);
                    _rp1Known[def.Id] = def;
                    list.Add(def);
                }
            list.Sort((a, b) => Array.IndexOf(Rp1PersonDepartments, a.Department).CompareTo(Array.IndexOf(Rp1PersonDepartments, b.Department)));
            _rp1Active = list;
        }

        /// <summary>Department name of each active RP-1 leader's definition is stored in <see cref="StaffDefinition.Department"/>.</summary>
        public static StaffDefinition MakeRp1(Rp1Leader l)
        {
            var d = new StaffDefinition
            {
                Id = Rp1Id(l),
                Name = l.Name,
                Title = string.IsNullOrEmpty(l.SlotTitle) ? l.Department : l.SlotTitle,
                Department = l.Department,
                Organisation = "the space program",
                Historical = true,
                AppointedUT = l.AppointedUT,
                CanonNote = string.IsNullOrEmpty(l.Biography) ? "" : l.Biography,
                Personality = "Speak and decide as " + l.Name + " the real historical figure: their known temperament, priorities, background and manner, applied to this program. You are not a kerbal.",
                Mandate = l.Effects.Count == 0 ? "" : string.Join("; ", l.Effects.ToArray()),
            };
            switch (l.Department)
            {
                case "Administration":
                    d.Role = "admin"; d.Workplace = "Administration";
                    d.Expertise = "Running the space program: programs and their funding, budget and salaries, confidence and reputation, hiring, priorities.";
                    d.Responsibilities = "Leading the space program, choosing and completing programs, balancing budget, staffing and reputation.";
                    d.Sections = ContextSection.Agency | ContextSection.Contracts | ContextSection.Facilities | ContextSection.History | ContextSection.Crew;
                    break;
                case "Engineering":
                    d.Role = "design"; d.Workplace = "Engineering";
                    d.Expertise = "Launch vehicle and spacecraft design, engines and propulsion, tooling and integration, launch complexes, technology development.";
                    d.Responsibilities = "Heading engineering: vehicle designs, research priorities, launch complex capability and build schedules.";
                    d.Sections = ContextSection.Agency | ContextSection.Technology | ContextSection.Vessels | ContextSection.Facilities | ContextSection.History;
                    break;
                case "FlightDirector":
                    d.Role = "flight"; d.Workplace = "Mission Control";
                    d.Expertise = "Flight operations, mission planning, trajectories, crew safety and training, go/no-go decisions.";
                    d.Responsibilities = "Heading Mission Control: flight plans, active missions, crew assignments and safety.";
                    d.Sections = ContextSection.Agency | ContextSection.Contracts | ContextSection.Vessels | ContextSection.Crew | ContextSection.History | ContextSection.Bodies | ContextSection.SpaceObjects;
                    break;
                default:
                    d.Role = "science"; d.Workplace = "Science";
                    d.Expertise = "Space science: experiments, instruments, scientific satellites and probes, research priorities.";
                    d.Responsibilities = "Heading space science: which experiments and destinations return the most knowledge.";
                    d.Sections = ContextSection.Agency | ContextSection.Technology | ContextSection.Contracts | ContextSection.Bodies | ContextSection.ScienceData | ContextSection.History;
                    break;
            }
            return d;
        }
    }

    /// <summary>Live astronaut stats as reported by the game (filled by the plugin from ProtoCrewMember).</summary>
    public sealed class AstronautStats
    {
        public string Name = "";
        public string Trait = "";        // Pilot / Engineer / Scientist / Tourist / modded
        public int ExperienceLevel;
        public float Experience;
        public float Courage;
        public float Stupidity;
        public bool IsBadass;
        public bool Veteran;
        public string Gender = "";
        public string RosterStatus = "";
        public string KerbalType = "";
    }

    public static class AstronautPersona
    {
        private static readonly string[] Flavours =
        {
            "dry sense of humour", "quiet and observant", "talkative", "methodical, trusts checklists", "competitive",
            "steady optimist", "loves the view from orbit", "team-minded, looks out for crewmates", "curious about everything",
            "plain-spoken", "perfectionist about procedures", "keeps a detailed personal log",
        };

        /// <summary>Stable FNV-1a hash so personalities are identical across sessions and platforms.</summary>
        public static uint StableHash(string s)
        {
            uint h = 2166136261;
            foreach (char c in s ?? "") { h ^= c; h *= 16777619; }
            return h;
        }

        public static string CharacterId(string kerbalName) { return "kerbal:" + kerbalName; }

        /// <summary>Initialise personality once, derived from the game's real stats plus a stable flavour.</summary>
        public static void Initialise(CharacterState c, AstronautStats s)
        {
            if (c.Initialised) return;
            c.Traits.Clear();
            if (s.Courage >= 0.7f) c.Traits.Add("bold, volunteers for risky flights");
            else if (s.Courage <= 0.3f) c.Traits.Add("cautious, wants to understand the risks first");
            else c.Traits.Add("measured about risk");

            if (s.Stupidity >= 0.7f) c.Traits.Add("impulsive and occasionally misses details");
            else if (s.Stupidity <= 0.3f) c.Traits.Add("sharp and analytical");

            if (s.IsBadass) c.Traits.Add("unflappable under pressure");
            if (s.Veteran) c.Traits.Add("one of the program's veteran astronauts");

            uint h = StableHash(s.Name);
            c.Traits.Add(Flavours[h % (uint)Flavours.Length]);

            string trait = (s.Trait ?? "").ToLowerInvariant();
            if (trait == "pilot") c.Ambition = s.Courage >= 0.5f ? (AgencyProfile.IsRp1 ? "command a crewed landing beyond the Moon" : "command a crewed landing beyond Kerbin's moons") : "become the program's most reliable pilot";
            else if (trait == "engineer") c.Ambition = (h & 1) == 0 ? "help build and maintain a permanent space station" : "keep a surface base running far from home";
            else if (trait == "scientist") c.Ambition = (h & 1) == 0 ? (AgencyProfile.IsRp1 ? "collect science from a world nobody has visited" : "collect science from a world no kerbal has visited") : "run long-duration research aboard a station";
            else if (trait == "tourist") c.Ambition = "see space with their own eyes";
            else c.Ambition = "make a name in the space program";

            c.Confidence = Clamp01(0.3f + 0.1f * s.ExperienceLevel + 0.2f * s.Courage + (s.IsBadass ? 0.1f : 0f));
            c.Stress = Clamp01(0.15f + 0.15f * (1f - s.Courage));
            c.Initialised = true;
        }

        public static float Clamp01(float v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }

        public static string DescribeLevel(float v, string low, string mid, string high)
        {
            return v < 0.34f ? low : (v < 0.67f ? mid : high);
        }
    }
}

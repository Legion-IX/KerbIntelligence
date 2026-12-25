using System.Collections.Generic;

namespace Kerbintelligence.Core.Context
{
    /// <summary>
    /// Plain-data picture of the save, filled from live KSP systems by the plugin's GameStateCollector.
    /// Rule: a value the collector could not read is null (rendered "unknown"), never 0.
    /// </summary>
    public sealed class GameStateSnapshot
    {
        public string GameMode = "";
        public string SaveTitle = "";
        /// <summary>From Space Center Identity; blank when it is not installed or the agency has no name.</summary>
        public string AgencyName = "";
        public string AgencyFullName = "";
        public string AgencyId = "";
        public double UT;
        public string Date = "";
        public string Scene = "";
        public string HomeBody = "Kerbin";
        public string SunBody = "";

        public double? Funds;
        public float? Science;
        public float? Reputation;

        public CalendarInfo Calendar = new CalendarInfo();
        public List<FacilityInfo> Facilities = new List<FacilityInfo>();
        public int? ResearchedTechCount;
        public int? TotalTechCount;
        public List<string> ResearchedTech = new List<string>();
        public List<TechInfo> ResearchableTech = new List<TechInfo>();
        public List<ContractInfo> Contracts = new List<ContractInfo>();
        public List<CrewInfo> Crew = new List<CrewInfo>();
        public List<VesselInfo> Vessels = new List<VesselInfo>();
        public List<SpaceObjectInfo> SpaceObjects = new List<SpaceObjectInfo>();
        public List<BodyInfo> Bodies = new List<BodyInfo>();
        public List<ScienceByBody> ScienceCollected = new List<ScienceByBody>();
        public ModEnvironment Mods = new ModEnvironment();
        /// <summary>Realistic Progression One state; null when RP-1 is not loaded.</summary>
        public Rp1Info Rp1;

        public List<string> Unavailable = new List<string>();

        /// <summary>"ESA (European Space Agency)", or just the name when there is no separate full name. Blank when unnamed.</summary>
        public string AgencyLabel
        {
            get { return AgencyName.Length == 0 || AgencyFullName.Length == 0 || AgencyFullName == AgencyName ? AgencyName : AgencyName + " (" + AgencyFullName + ")"; }
        }

        public VesselInfo FindVessel(string id)
        {
            foreach (var v in Vessels) if (v.Id == id) return v;
            return null;
        }

        public CrewInfo FindCrew(string name)
        {
            foreach (var c in Crew) if (c.Name == name) return c;
            return null;
        }

        public BodyInfo FindBody(string name)
        {
            foreach (var b in Bodies) if (b.Name == name) return b;
            return null;
        }
    }

    /// <summary>RP-1 agency state, read by reflection from RP0.dll and the stock strategy system.</summary>
    public sealed class Rp1Info
    {
        /// <summary>Leaders currently appointed (Administration, Chief Designer, Flight Director, Chief Scientist).</summary>
        public List<Rp1Leader> Leaders = new List<Rp1Leader>();
        /// <summary>Leader slots with nobody appointed, by slot title.</summary>
        public List<string> VacantSlots = new List<string>();
        /// <summary>Main contractor and contractors currently engaged.</summary>
        public List<Rp1Leader> Contractors = new List<Rp1Leader>();
        public List<Rp1Program> ActivePrograms = new List<Rp1Program>();
        public List<Rp1Program> CompletedPrograms = new List<Rp1Program>();
        public int? ProgramSlots;
        public double? Confidence;
        public int? Engineers, Researchers, Applicants, UnassignedEngineers;
        public string SpaceCenter = "";
        public List<Rp1LaunchComplex> LaunchComplexes = new List<Rp1LaunchComplex>();
    }

    public sealed class Rp1Leader
    {
        /// <summary>Strategy name, e.g. leaderKorolevAdmin.</summary>
        public string StrategyName = "";
        /// <summary>Person tag shared by all of one person's slots, e.g. leaderKorolev (falls back to the strategy name).</summary>
        public string PersonKey = "";
        public string Name = "";
        /// <summary>RP-1 department name: Administration, Engineering, FlightDirector, Science, MainContractor, Contractor1/2.</summary>
        public string Department = "";
        /// <summary>Department title shown in game, e.g. "Chief Designer".</summary>
        public string SlotTitle = "";
        public string Biography = "";
        public List<string> Effects = new List<string>();
        public double? AppointedUT;
    }

    public sealed class Rp1Program
    {
        public string Name = "", Title = "", Objectives = "";
        public bool HumanSpaceflight;
        public double? AcceptedUT, DeadlineUT, ObjectivesCompletedUT, CompletedUT, TotalFunding, FundsPaidOut, NominalYears;
    }

    public sealed class Rp1LaunchComplex
    {
        public string Name = "", Type = "";
        public double? MassMax;
        public bool? HumanRated, Operational;
        public int? Engineers, MaxEngineers, BuildQueue;
    }

    public sealed class CalendarInfo
    {
        public double DaySeconds = 21600;
        public double YearSeconds = 9201600;
        public bool KerbinTime = true;
    }

    /// <summary>Which optional mods are present and what they changed. Filled by the plugin's integration layer.</summary>
    public sealed class ModEnvironment
    {
        public bool Rp1;
        public bool Kerbalism, KerbalismRadiation, Principia, Kopernicus, CustomAsteroids, SCANsat, KOS, MechJeb, CommunityTechTree, UnKerballedStart;
        /// <summary>True if the body list differs from stock (Kopernicus, OPM, Kcalbeloh …).</summary>
        public bool ModifiedSystem;
        public List<string> Notes = new List<string>();
    }

    public sealed class FacilityInfo
    {
        public string Name = "";
        public int Level;     // 1-based
        public int MaxLevel;
    }

    public sealed class TechInfo
    {
        public string Id = "";
        public string Title = "";
        public float Cost;
        public List<string> SampleParts = new List<string>();
    }

    public sealed class ContractInfo
    {
        public string Title = "";
        public string State = "";        // Active / Offered
        public string Agent = "";
        public string Prestige = "";
        public double FundsAdvance, FundsReward, FundsFailure;
        public float ScienceReward, ReputationReward;
        public double DeadlineUT, ExpiryUT;
        public List<string> Objectives = new List<string>();
    }

    public sealed class KerbalismCrewData
    {
        /// <summary>Rule name → accumulated value, with the profile's thresholds (Kerbalism "rules", e.g. radiation, stress).</summary>
        public List<KerbalismRule> Rules = new List<KerbalismRule>();
    }

    public sealed class KerbalismRule
    {
        public string Name = "";
        public double Value;
        public double? Warning, Danger, Fatal;
    }

    public sealed class CrewInfo
    {
        public string Name = "";
        public string Trait = "";
        public int Level;
        public string Status = "";       // Available / Assigned / Dead / Missing
        public string Type = "";         // Crew / Tourist
        public float Courage, Stupidity;
        public bool Badass, Veteran;
        public string Gender = "";
        public string VesselId = "";
        public string VesselName = "";
        public bool OnEva;
        public bool Inactive;
        public List<string> CareerLog = new List<string>();
        public int? FlightsCompleted;
        /// <summary>RP-1: UT at which this astronaut retires (null when unknown or not RP-1).</summary>
        public double? RetireUT;
        public KerbalismCrewData Kerbalism;  // null when Kerbalism is absent or has no data
    }

    public sealed class OrbitInfo
    {
        public string ReferenceBody = "";
        /// <summary>Altitudes are above the reference body's sea level; radii are from its centre.</summary>
        public double? ApoapsisAlt, PeriapsisAlt, SemiMajorAxis, Eccentricity, Inclination, Period, LAN, ArgPe;
        public double? TimeToAp, TimeToPe;
        /// <summary>Speed relative to <see cref="ReferenceBody"/>.</summary>
        public double? Speed;
        public double? Radius;
        public bool Hyperbolic;
    }

    /// <summary>A predicted SOI transition. Always an estimate (patched conics), absent when Principia is active.</summary>
    public sealed class OrbitPrediction
    {
        public string Transition = "";    // ENCOUNTER / ESCAPE
        public string FromBody = "";
        public string ToBody = "";
        public double AtUT;
        public double? PeriapsisAlt;      // in ToBody, after the transition
        public double? PeriapsisUT;
        public bool Impact;               // periapsis below ToBody's surface
    }

    public sealed class DockingInfo
    {
        public int PortsEngaged;          // docked pairs
        public int PortsFree;
        public List<string> DockedWith = new List<string>(); // names of the vessels that were docked (from docking ports)
    }

    public sealed class KerbalismVesselData
    {
        public double? RadiationRadPerHour;        // environment
        public double? HabitatRadiationRadPerHour; // inside habitat after shielding
        public double? Shielding;                  // 0..1
        public double? Pressure;                   // normalised habitat pressure 0..1
        public double? Co2Level;                   // Kerbalism "poisoning" 0..1
        public double? LivingSpace, Comfort, Volume;
        public bool? InnerBelt, OuterBelt, Magnetosphere, StormIncoming, StormInProgress, Malfunction, Critical;
    }

    public sealed class VesselInfo
    {
        public string Id = "";
        public string Name = "";
        public string Type = "";
        public string Situation = "";
        public string Body = "";
        public bool Loaded;
        public bool IsActive;
        public double? MissionTime;
        public OrbitInfo Orbit;
        public double? Latitude, Longitude, Altitude;
        public List<string> Crew = new List<string>();
        public int? CrewCapacity;
        public int? PartCount;
        public List<ResourceInfo> Resources = new List<ResourceInfo>();
        public bool? CommConnected;
        public string CommNote = "";
        public DockingInfo Docking;
        public List<OrbitPrediction> Predictions = new List<OrbitPrediction>();
        public List<string> Equipment = new List<string>();   // e.g. "kOS processor (boot: boot.ks)", "MechJeb"
        public KerbalismVesselData Kerbalism;
    }

    public sealed class SpaceObjectInfo
    {
        public string Id = "";
        public string Name = "";
        public string Kind = "Asteroid";   // Asteroid / Comet
        public string SizeClass = "";      // A..I, or "" if not known
        public string SizeDescription = "";
        public string Tracking = "";       // KSP discovery level
        public bool Tracked;               // orbit known (state vectors)
        public double? SignalLifetimeDays;
        public OrbitInfo Orbit;
        public List<OrbitPrediction> Predictions = new List<OrbitPrediction>();
    }

    public sealed class ResourceInfo
    {
        public string Name = "";
        public double Amount, Max;
    }

    /// <summary>Physical data read from the game's own body definitions (works with any planet pack).</summary>
    public sealed class BodyInfo
    {
        public string Name = "";
        public string Parent = "";
        public double Radius;
        public bool HasAtmosphere;
        public double? AtmosphereHeight;
        public double? SurfaceGravity;     // m/s²
        public double? GravParameter;      // m³/s²
        public double? SoiRadius;
        public double? RotationPeriod;
        public bool TidallyLocked;
        public bool HasOcean;
        public bool IsStar;
        public OrbitInfo Orbit;            // around Parent
        public List<string> Achievements = new List<string>();
        public List<string> ScanCoverage = new List<string>(); // SCANsat, e.g. "altimetry 34%"

        public double? EscapeVelocity { get { return GravParameter.HasValue && Radius > 0 ? (double?)System.Math.Sqrt(2 * GravParameter.Value / Radius) : null; } }

        public double? LowOrbitSpeed(double altitude)
        {
            if (!GravParameter.HasValue) return null;
            return System.Math.Sqrt(GravParameter.Value / (Radius + altitude));
        }

        /// <summary>Altitude of a synchronous orbit, if it lies inside the SOI.</summary>
        public double? SynchronousAltitude
        {
            get
            {
                if (!GravParameter.HasValue || !RotationPeriod.HasValue || RotationPeriod.Value <= 0) return null;
                double t = RotationPeriod.Value;
                double r = System.Math.Pow(GravParameter.Value * t * t / (4 * System.Math.PI * System.Math.PI), 1.0 / 3.0);
                if (SoiRadius.HasValue && r > SoiRadius.Value) return null;
                return r - Radius;
            }
        }
    }

    public sealed class ScienceByBody
    {
        public string Body = "";
        public double Collected;
        public double Cap;
        public int Subjects;
    }
}

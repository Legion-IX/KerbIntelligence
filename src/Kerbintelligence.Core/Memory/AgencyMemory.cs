using System;
using System.Collections.Generic;
using System.Globalization;

namespace Kerbintelligence.Core.Memory
{
    public enum CharacterKind { Staff, Astronaut }

    public enum MemoryKind { Conversation, Mission, Event, Opinion, Relationship }

    public sealed class ConversationTurn
    {
        public bool FromPlayer;
        /// <summary>Character id of the speaker in group chats ("" for the Director or one-to-one chats).</summary>
        public string Speaker = "";
        /// <summary>The reply stopped at the provider's token limit.</summary>
        public bool Truncated;
        /// <summary>The character started this conversation (proactive communication).</summary>
        public bool Unsolicited;
        public string Text = "";
        public double UT;
        public DateTime RealTimeUtc = DateTime.UtcNow;
    }

    public sealed class MemoryItem
    {
        public double UT;
        public MemoryKind Kind;
        public string Text = "";
        public float Importance = 0.5f;
    }

    public sealed class Relationship
    {
        public string TargetId = "";
        /// <summary>-1 (hostile) .. +1 (close).</summary>
        public float Affinity;
        public string Note = "";
    }

    public sealed class CharacterState
    {
        public string Id = "";
        public CharacterKind Kind;
        public string DisplayName = "";
        /// <summary>Stable personality descriptors chosen when the character is first created.</summary>
        public List<string> Traits = new List<string>();
        public string Ambition = "";
        public float Confidence = 0.5f;
        public float Stress = 0.2f;
        public string LongTermSummary = "";
        public List<ConversationTurn> Turns = new List<ConversationTurn>();
        public List<MemoryItem> Memories = new List<MemoryItem>();
        public Dictionary<string, Relationship> Relationships = new Dictionary<string, Relationship>();
        public double LastTalkedUT = -1;
        public int ConversationCount;
        /// <summary>True when this record has had its personality initialised (traits fixed).</summary>
        public bool Initialised;
    }

    public enum EventType
    {
        Launch, Recovery, VesselLost, CrewKilled, CrewRescued, ContractAccepted, ContractCompleted, ContractFailed,
        TechResearched, FacilityUpgraded, Milestone, Docking, Landing, SoiChange, Note,
        Undocking, CrewTransfer, Science, Discovery, Decision, Eva, Appointment
    }

    /// <summary>RP-1: one leader's tenure in a slot.</summary>
    public sealed class Rp1Appointment
    {
        public string PersonId = "";     // staff id without prefix, e.g. rp1.leaderKorolev
        public string Name = "";
        public string Department = "";   // Administration / Engineering / FlightDirector / Science
        public string SlotTitle = "";
        public double FromUT;
        public string FromDate = "";
        public double? ToUT;
    }

    /// <summary>A persistent multi-character conversation.</summary>
    public sealed class GroupConversation
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 10);
        public string Title = "Meeting";
        public List<string> Participants = new List<string>();   // character ids
        public List<ConversationTurn> Turns = new List<ConversationTurn>();
        public string Summary = "";      // folded older turns
        /// <summary>Short deterministic digest shared into participants' individual memory.</summary>
        public string Digest = "";
        public string Mode = "Moderated";
        public double CreatedUT;
        public double LastUT;

        // ---- Moderated mode floor state (persisted so a pending nomination survives save/load)
        /// <summary>Character who wants to speak, awaiting the Director's go-ahead; empty when none.</summary>
        public string NomineeId = "";
        public string NomineeReason = "";
        /// <summary>open | nominated | director | concluded | paused</summary>
        public string Floor = "open";
        /// <summary>Character replies since the Director last spoke (bounded by options).</summary>
        public int AutoTurns;
        /// <summary>Skipped since the Director last spoke: not nominated again until the Director speaks.</summary>
        public List<string> Skipped = new List<string>();
        /// <summary>Nominated since the Director last spoke (repeat-nomination damper).</summary>
        public List<string> Nominated = new List<string>();
        /// <summary>Next speaker suggested by the last reply's hidden tag (participant id, "none" or empty).</summary>
        public string NextHint = "";
    }

    public enum CommPriority { Low, Normal, High, Critical }
    public enum CommStatus { Pending, Snoozed, Accepted, Dismissed, Expired }

    /// <summary>An incoming conversation request raised by the local trigger scheduler (no LLM involved).</summary>
    public sealed class CommRequest
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 10);
        public string CharacterId = "";
        public string Kind = "";          // check-in, resource-warning, recommendation, ...
        public string Subject = "";       // short UI line
        /// <summary>The real game facts that triggered the request; given to the model when the Director accepts.</summary>
        public string Facts = "";
        public string DedupeKey = "";
        public CommPriority Priority = CommPriority.Normal;
        public CommStatus Status = CommStatus.Pending;
        public double CreatedUT;
        public DateTime SnoozeUntilRealUtc = DateTime.MinValue;
        public DateTime CreatedRealUtc = DateTime.UtcNow;
    }

    public sealed class AgencyEvent
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 12);
        public double UT;
        public EventType Type;
        public string Text = "";
        public string Vessel = "";
        public string Body = "";
        public List<string> Kerbals = new List<string>();
    }

    public sealed class MissionRecord
    {
        public string VesselId = "";
        public string Name = "";
        public double LaunchUT;
        public double EndUT = -1;
        public string Outcome = "In progress";
        public List<string> Crew = new List<string>();
        public List<string> BodiesVisited = new List<string>();
    }

    public sealed class AgencyDecision
    {
        public double UT;
        public string Text = "";
        public string ProposedBy = "";
        public string Status = "Noted";
    }

    /// <summary>All per-save Kerbintelligence state. Serialised into the save via the ScenarioModule.</summary>
    public sealed class AgencyMemory
    {
        public const int CurrentSchemaVersion = 2;
        public const int MaxEvents = 400;

        public int SchemaVersion = CurrentSchemaVersion;
        public string SaveId = Guid.NewGuid().ToString("N");
        public Dictionary<string, CharacterState> Characters = new Dictionary<string, CharacterState>();
        public List<AgencyEvent> Events = new List<AgencyEvent>();
        public string EventArchiveSummary = "";
        public List<MissionRecord> Missions = new List<MissionRecord>();
        public List<AgencyDecision> Decisions = new List<AgencyDecision>();
        public List<string> StrategicObjectives = new List<string>();
        public List<GroupConversation> Groups = new List<GroupConversation>();
        public List<CommRequest> Comms = new List<CommRequest>();
        /// <summary>Dedupe keys of communications already raised, with the UT they were raised (bounded).</summary>
        public Dictionary<string, double> CommHistory = new Dictionary<string, double>();
        /// <summary>Characters the Director muted for proactive communications.</summary>
        public List<string> MutedCharacters = new List<string>();
        /// <summary>RP-1 leadership history (appointments and departures), oldest first.</summary>
        public List<Rp1Appointment> Appointments = new List<Rp1Appointment>();

        /// <summary>In-memory change counter (not persisted); lets the scenario tell a fresh load from a stale one.</summary>
        public int Revision;
        public void Touch() { Revision++; }

        public CharacterState GetOrCreate(string id, CharacterKind kind, string displayName)
        {
            CharacterState c;
            if (!Characters.TryGetValue(id, out c))
            {
                c = new CharacterState { Id = id, Kind = kind, DisplayName = displayName };
                Characters[id] = c;
                Touch();
            }
            if (!string.IsNullOrEmpty(displayName)) c.DisplayName = displayName;
            return c;
        }

        public void AddEvent(AgencyEvent e)
        {
            Events.Add(e);
            Touch();
            if (Events.Count > MaxEvents)
            {
                // Fold the oldest quarter into a compact archive line so long careers stay bounded.
                int n = MaxEvents / 4;
                var counts = new Dictionary<EventType, int>();
                for (int i = 0; i < n; i++)
                {
                    int v; counts.TryGetValue(Events[i].Type, out v); counts[Events[i].Type] = v + 1;
                }
                var parts = new List<string>();
                foreach (var kv in counts) parts.Add(kv.Value + "× " + kv.Key);
                EventArchiveSummary = (EventArchiveSummary.Length > 0 ? EventArchiveSummary + "; " : "") +
                    "UT " + Events[0].UT.ToString("0", CultureInfo.InvariantCulture) + "–" + Events[n - 1].UT.ToString("0", CultureInfo.InvariantCulture) + ": " + string.Join(", ", parts.ToArray());
                if (EventArchiveSummary.Length > 2000) EventArchiveSummary = EventArchiveSummary.Substring(EventArchiveSummary.Length - 2000);
                Events.RemoveRange(0, n);
            }
        }

        public GroupConversation FindGroup(string id)
        {
            foreach (var g in Groups) if (g.Id == id) return g;
            return null;
        }

        public void AddDecision(string text, string by, double ut)
        {
            Decisions.Add(new AgencyDecision { UT = ut, Text = text, ProposedBy = by, Status = "Decided" });
            if (Decisions.Count > 100) Decisions.RemoveAt(0);
            AddEvent(new AgencyEvent { UT = ut, Type = EventType.Decision, Text = "Decision: " + text });
        }

        public MissionRecord FindMission(string vesselId)
        {
            for (int i = Missions.Count - 1; i >= 0; i--) if (Missions[i].VesselId == vesselId) return Missions[i];
            return null;
        }
    }
}

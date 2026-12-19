using System;
using System.Collections.Generic;
using System.Globalization;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Core.Memory
{
    /// <summary>AgencyMemory ⇄ DataNode, with versioned migrations. Unknown nodes are ignored, not fatal.</summary>
    public static class MemorySerializer
    {
        public const string RootName = "KERBINTELLIGENCE_MEMORY";

        public static DataNode Save(AgencyMemory m)
        {
            var root = new DataNode(RootName);
            root.Add("schemaVersion", AgencyMemory.CurrentSchemaVersion);
            root.Add("saveId", m.SaveId);
            root.Add("eventArchive", m.EventArchiveSummary);
            foreach (var o in m.StrategicObjectives) root.Add("objective", o);

            foreach (var c in m.Characters.Values)
            {
                var n = root.AddNode("CHARACTER");
                n.Add("id", c.Id);
                n.Add("kind", c.Kind.ToString());
                n.Add("name", c.DisplayName);
                n.Add("initialised", c.Initialised);
                foreach (var t in c.Traits) n.Add("trait", t);
                n.Add("ambition", c.Ambition);
                n.Add("confidence", c.Confidence);
                n.Add("stress", c.Stress);
                n.Add("summary", c.LongTermSummary);
                n.Add("lastTalkedUT", c.LastTalkedUT);
                n.Add("conversationCount", c.ConversationCount);
                foreach (var t in c.Turns) SaveTurn(n, t);
                foreach (var mem in c.Memories)
                {
                    var mn = n.AddNode("MEMORY");
                    mn.Add("ut", mem.UT);
                    mn.Add("kind", mem.Kind.ToString());
                    mn.Add("importance", mem.Importance);
                    mn.Add("text", mem.Text);
                }
                foreach (var r in c.Relationships.Values)
                {
                    var rn = n.AddNode("RELATIONSHIP");
                    rn.Add("target", r.TargetId);
                    rn.Add("affinity", r.Affinity);
                    rn.Add("note", r.Note);
                }
            }

            foreach (var e in m.Events)
            {
                var n = root.AddNode("EVENT");
                n.Add("id", e.Id);
                n.Add("ut", e.UT);
                n.Add("type", e.Type.ToString());
                n.Add("text", e.Text);
                n.Add("vessel", e.Vessel);
                n.Add("body", e.Body);
                foreach (var k in e.Kerbals) n.Add("kerbal", k);
            }

            foreach (var mi in m.Missions)
            {
                var n = root.AddNode("MISSION");
                n.Add("vesselId", mi.VesselId);
                n.Add("name", mi.Name);
                n.Add("launchUT", mi.LaunchUT);
                n.Add("endUT", mi.EndUT);
                n.Add("outcome", mi.Outcome);
                foreach (var k in mi.Crew) n.Add("crew", k);
                foreach (var b in mi.BodiesVisited) n.Add("body", b);
            }

            foreach (var g in m.Groups)
            {
                var n = root.AddNode("GROUP");
                n.Add("id", g.Id);
                n.Add("title", g.Title);
                n.Add("summary", g.Summary);
                n.Add("digest", g.Digest);
                n.Add("mode", g.Mode);
                n.Add("createdUT", g.CreatedUT);
                n.Add("lastUT", g.LastUT);
                n.Add("nominee", g.NomineeId);
                n.Add("nomineeReason", g.NomineeReason);
                n.Add("floor", g.Floor);
                n.Add("autoTurns", g.AutoTurns);
                n.Add("nextHint", g.NextHint);
                foreach (var p in g.Skipped) n.Add("skipped", p);
                foreach (var p in g.Nominated) n.Add("nominated", p);
                foreach (var p in g.Participants) n.Add("participant", p);
                foreach (var t in g.Turns) SaveTurn(n, t);
            }

            foreach (var c in m.Comms)
            {
                var n = root.AddNode("COMM");
                n.Add("id", c.Id);
                n.Add("character", c.CharacterId);
                n.Add("kind", c.Kind);
                n.Add("subject", c.Subject);
                n.Add("facts", c.Facts);
                n.Add("dedupe", c.DedupeKey);
                n.Add("priority", c.Priority.ToString());
                n.Add("status", c.Status.ToString());
                n.Add("createdUT", c.CreatedUT);
                n.Add("snoozeReal", c.SnoozeUntilRealUtc.ToString("o", CultureInfo.InvariantCulture));
                n.Add("real", c.CreatedRealUtc.ToString("o", CultureInfo.InvariantCulture));
            }
            if (m.CommHistory.Count > 0)
            {
                var h = root.AddNode("COMM_HISTORY");
                foreach (var kv in m.CommHistory) h.AddNode("ENTRY").Add("key", kv.Key).Add("ut", kv.Value);
            }
            foreach (var mc in m.MutedCharacters) root.Add("muted", mc);

            foreach (var a in m.Appointments)
            {
                var n = root.AddNode("APPOINTMENT");
                n.Add("person", a.PersonId);
                n.Add("name", a.Name);
                n.Add("dept", a.Department);
                n.Add("slot", a.SlotTitle);
                n.Add("from", a.FromUT);
                n.Add("fromDate", a.FromDate);
                if (a.ToUT.HasValue) n.Add("to", a.ToUT.Value);
            }
            foreach (var d in m.Decisions)
            {
                var n = root.AddNode("DECISION");
                n.Add("ut", d.UT);
                n.Add("text", d.Text);
                n.Add("by", d.ProposedBy);
                n.Add("status", d.Status);
            }
            return root;
        }

        public static AgencyMemory Load(DataNode root)
        {
            var m = new AgencyMemory();
            if (root == null) return m;
            int version = root.GetInt("schemaVersion", 0);
            if (version > AgencyMemory.CurrentSchemaVersion)
                Log.Warn("Memory", "Save was written by a newer Kerbintelligence (schema " + version + "); unknown data will be ignored.");
            root = MemoryMigrations.Migrate(root, version);

            m.SaveId = root.Get("saveId") ?? m.SaveId;
            m.EventArchiveSummary = root.Get("eventArchive", "");
            m.StrategicObjectives = root.GetAll("objective");

            foreach (var n in root.GetNodes("CHARACTER"))
            {
                var c = new CharacterState
                {
                    Id = n.Get("id", ""),
                    Kind = ParseEnum(n.Get("kind"), CharacterKind.Astronaut),
                    DisplayName = n.Get("name", ""),
                    Initialised = n.GetBool("initialised"),
                    Traits = n.GetAll("trait"),
                    Ambition = n.Get("ambition", ""),
                    Confidence = (float)n.GetDouble("confidence", 0.5),
                    Stress = (float)n.GetDouble("stress", 0.2),
                    LongTermSummary = n.Get("summary", ""),
                    LastTalkedUT = n.GetDouble("lastTalkedUT", -1),
                    ConversationCount = n.GetInt("conversationCount"),
                };
                if (string.IsNullOrEmpty(c.Id)) continue;
                foreach (var tn in n.GetNodes("TURN")) c.Turns.Add(LoadTurn(tn));
                foreach (var mn in n.GetNodes("MEMORY"))
                    c.Memories.Add(new MemoryItem { UT = mn.GetDouble("ut"), Kind = ParseEnum(mn.Get("kind"), MemoryKind.Event), Importance = (float)mn.GetDouble("importance", 0.5), Text = mn.Get("text", "") });
                foreach (var rn in n.GetNodes("RELATIONSHIP"))
                {
                    var r = new Relationship { TargetId = rn.Get("target", ""), Affinity = (float)rn.GetDouble("affinity"), Note = rn.Get("note", "") };
                    if (r.TargetId.Length > 0) c.Relationships[r.TargetId] = r;
                }
                m.Characters[c.Id] = c;
            }

            foreach (var n in root.GetNodes("EVENT"))
            {
                m.Events.Add(new AgencyEvent
                {
                    Id = n.Get("id") ?? Guid.NewGuid().ToString("N").Substring(0, 12),
                    UT = n.GetDouble("ut"),
                    Type = ParseEnum(n.Get("type"), EventType.Note),
                    Text = n.Get("text", ""),
                    Vessel = n.Get("vessel", ""),
                    Body = n.Get("body", ""),
                    Kerbals = n.GetAll("kerbal"),
                });
            }

            foreach (var n in root.GetNodes("MISSION"))
            {
                m.Missions.Add(new MissionRecord
                {
                    VesselId = n.Get("vesselId", ""),
                    Name = n.Get("name", ""),
                    LaunchUT = n.GetDouble("launchUT"),
                    EndUT = n.GetDouble("endUT", -1),
                    Outcome = n.Get("outcome", ""),
                    Crew = n.GetAll("crew"),
                    BodiesVisited = n.GetAll("body"),
                });
            }

            foreach (var n in root.GetNodes("GROUP"))
            {
                var g = new GroupConversation
                {
                    Id = n.Get("id") ?? Guid.NewGuid().ToString("N").Substring(0, 10),
                    Title = n.Get("title", "Meeting"),
                    Summary = n.Get("summary", ""),
                    Digest = n.Get("digest", ""),
                    Mode = n.Get("mode", "Economical"),
                    CreatedUT = n.GetDouble("createdUT"),
                    LastUT = n.GetDouble("lastUT"),
                    Participants = n.GetAll("participant"),
                    NomineeId = n.Get("nominee", ""),
                    NomineeReason = n.Get("nomineeReason", ""),
                    Floor = n.Get("floor", "open"),
                    AutoTurns = n.GetInt("autoTurns", 0),
                    NextHint = n.Get("nextHint", ""),
                    Skipped = n.GetAll("skipped"),
                    Nominated = n.GetAll("nominated"),
                };
                foreach (var tn in n.GetNodes("TURN")) g.Turns.Add(LoadTurn(tn));
                m.Groups.Add(g);
            }

            foreach (var n in root.GetNodes("COMM"))
            {
                DateTime real;
                if (!DateTime.TryParse(n.Get("real", ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out real)) real = DateTime.UtcNow;
                m.Comms.Add(new CommRequest
                {
                    Id = n.Get("id") ?? Guid.NewGuid().ToString("N").Substring(0, 10),
                    CharacterId = n.Get("character", ""),
                    Kind = n.Get("kind", ""),
                    Subject = n.Get("subject", ""),
                    Facts = n.Get("facts", ""),
                    DedupeKey = n.Get("dedupe", ""),
                    Priority = ParseEnum(n.Get("priority"), CommPriority.Normal),
                    Status = ParseEnum(n.Get("status"), CommStatus.Pending),
                    CreatedUT = n.GetDouble("createdUT"),
                    SnoozeUntilRealUtc = ParseDate(n.Get("snoozeReal", "")),
                    CreatedRealUtc = real,
                });
            }
            var hist = root.GetNode("COMM_HISTORY");
            if (hist != null) foreach (var e in hist.GetNodes("ENTRY")) m.CommHistory[e.Get("key", "")] = e.GetDouble("ut");
            m.MutedCharacters = root.GetAll("muted");

            foreach (var n in root.GetNodes("APPOINTMENT"))
                m.Appointments.Add(new Rp1Appointment
                {
                    PersonId = n.Get("person", ""), Name = n.Get("name", ""), Department = n.Get("dept", ""), SlotTitle = n.Get("slot", ""),
                    FromUT = n.GetDouble("from"), FromDate = n.Get("fromDate", ""), ToUT = n.Get("to") != null ? (double?)n.GetDouble("to") : null,
                });
            foreach (var n in root.GetNodes("DECISION"))
                m.Decisions.Add(new AgencyDecision { UT = n.GetDouble("ut"), Text = n.Get("text", ""), ProposedBy = n.Get("by", ""), Status = n.Get("status", "") });

            m.SchemaVersion = AgencyMemory.CurrentSchemaVersion;
            return m;
        }

        private static DateTime ParseDate(string s)
        {
            DateTime d;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d) ? d : DateTime.MinValue;
        }

        private static void SaveTurn(DataNode parent, ConversationTurn t)
        {
            var tn = parent.AddNode("TURN");
            tn.Add("player", t.FromPlayer);
            if (!string.IsNullOrEmpty(t.Speaker)) tn.Add("speaker", t.Speaker);
            if (t.Truncated) tn.Add("truncated", true);
            if (t.Unsolicited) tn.Add("unsolicited", true);
            tn.Add("ut", t.UT);
            tn.Add("real", t.RealTimeUtc.ToString("o", CultureInfo.InvariantCulture));
            tn.Add("text", t.Text);
        }

        private static ConversationTurn LoadTurn(DataNode tn)
        {
            DateTime real;
            if (!DateTime.TryParse(tn.Get("real", ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out real)) real = DateTime.UtcNow;
            return new ConversationTurn
            {
                FromPlayer = tn.GetBool("player"),
                Speaker = tn.Get("speaker", ""),
                Truncated = tn.GetBool("truncated"),
                Unsolicited = tn.GetBool("unsolicited"),
                UT = tn.GetDouble("ut"),
                RealTimeUtc = real,
                Text = tn.Get("text", ""),
            };
        }

        private static T ParseEnum<T>(string s, T fallback) where T : struct
        {
            T v;
            return s != null && Enum.TryParse(s, true, out v) ? v : fallback;
        }
    }

    /// <summary>
    /// Ordered schema migrations. Each step transforms the raw node tree from version N to N+1 so that
    /// the loader only ever reads the current layout.
    /// </summary>
    public static class MemoryMigrations
    {
        private static readonly List<Func<DataNode, DataNode>> Steps = new List<Func<DataNode, DataNode>>
        {
            // 0 → 1: pre-release builds had no version number; layout is identical.
            root => root,
            // 1 → 2: adds GROUP, COMM, COMM_HISTORY, muted and optional TURN fields; v1 data is valid as-is.
            root => root,
        };

        public static DataNode Migrate(DataNode root, int fromVersion)
        {
            for (int v = Math.Max(0, fromVersion); v < AgencyMemory.CurrentSchemaVersion && v < Steps.Count; v++)
            {
                Log.Info("Memory", "Migrating agency memory schema " + v + " → " + (v + 1));
                root = Steps[v](root);
            }
            return root;
        }
    }
}

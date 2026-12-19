using System;
using System.Collections.Generic;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core.Characters
{
    /// <summary>
    /// Keeps the RP-1 leadership in step with the game: who is appointed now, the tenure history used for handovers,
    /// agency events for appointments and departures, and meetings that lose a departed leader.
    /// </summary>
    public static class Rp1Roster
    {
        /// <summary>
        /// Update the live roster and memory from the latest RP-1 state. Returns the human-readable changes (empty if none).
        /// </summary>
        public static List<string> Sync(AgencyMemory m, Rp1Info info, double ut, Func<double, string> formatDate)
        {
            var changes = new List<string>();
            if (info == null) return changes;
            StaffCatalog.SetRp1Leaders(info.Leaders);

            var current = new Dictionary<string, Rp1Leader>();
            foreach (var l in info.Leaders)
                if (StaffCatalog.IsRp1PersonDepartment(l.Department)) current[StaffCatalog.Rp1Id(l) + "|" + l.Department] = l;

            // departures: open tenures that are no longer current
            foreach (var a in m.Appointments)
            {
                if (a.ToUT.HasValue || current.ContainsKey(a.PersonId + "|" + a.Department)) continue;
                a.ToUT = ut;
                string text = a.Name + " left the post of " + a.SlotTitle + ".";
                m.AddEvent(new AgencyEvent { UT = ut, Type = EventType.Appointment, Text = Stamp(formatDate, ut) + text });
                changes.Add(text);
                RemoveFromMeetings(m, "staff:" + a.PersonId, a.Name, ut);
            }

            // arrivals
            foreach (var kv in current)
            {
                var l = kv.Value;
                string pid = StaffCatalog.Rp1Id(l);
                bool open = false;
                foreach (var a in m.Appointments) if (!a.ToUT.HasValue && a.PersonId == pid && a.Department == l.Department) { open = true; break; }
                if (open) continue;
                double from = l.AppointedUT.HasValue && l.AppointedUT.Value > 0 ? l.AppointedUT.Value : ut;
                m.Appointments.Add(new Rp1Appointment { PersonId = pid, Name = l.Name, Department = l.Department, SlotTitle = l.SlotTitle, FromUT = from, FromDate = formatDate != null ? formatDate(from) : "" });
                string prev = Predecessor(m, l.Department, pid);
                string text = l.Name + " was appointed " + l.SlotTitle + (prev != null ? ", succeeding " + prev : "") + ".";
                m.AddEvent(new AgencyEvent { UT = from, Type = EventType.Appointment, Text = Stamp(formatDate, from) + text });
                changes.Add(text);
            }
            if (m.Appointments.Count > 200) m.Appointments.RemoveRange(0, m.Appointments.Count - 200);
            if (changes.Count > 0) m.Touch();
            return changes;
        }

        /// <summary>Most recent earlier holder of a slot, other than <paramref name="exceptId"/>.</summary>
        public static string Predecessor(AgencyMemory m, string department, string exceptId)
        {
            for (int i = m.Appointments.Count - 1; i >= 0; i--)
            {
                var a = m.Appointments[i];
                if (a.Department == department && a.PersonId != exceptId && a.ToUT.HasValue) return a.Name;
            }
            return null;
        }

        /// <summary>Handover note for a leader's prompt: when they took the post and from whom.</summary>
        public static string Handover(AgencyMemory m, StaffDefinition staff)
        {
            if (m == null || staff == null || !staff.Historical) return "";
            Rp1Appointment mine = null;
            foreach (var a in m.Appointments) if (!a.ToUT.HasValue && a.PersonId == staff.Id && a.Department == staff.Department) mine = a;
            if (mine == null) return "";
            string prev = Predecessor(m, staff.Department, staff.Id);
            string s = "You took the post of " + staff.Title + (mine.FromDate.Length > 0 ? " on " + mine.FromDate : "") +
                       (prev != null ? ", succeeding " + prev + ". Their conversations with the Director are not yours; the agency history and decisions are your handover." : ".");
            var earlier = new List<string>();
            foreach (var a in m.Appointments) if (a.PersonId == staff.Id && a.ToUT.HasValue) earlier.Add(a.SlotTitle);
            if (earlier.Count > 0) s += " You previously served this program as " + string.Join(", ", earlier.ToArray()) + ".";
            return s;
        }

        private static void RemoveFromMeetings(AgencyMemory m, string characterId, string name, double ut)
        {
            foreach (var g in m.Groups)
            {
                if (!g.Participants.Remove(characterId)) continue;
                g.Turns.Add(new ConversationTurn { FromPlayer = true, Speaker = "system", Text = name + " left the agency's leadership and the meeting.", UT = ut });
                if (g.NomineeId == characterId) { g.NomineeId = ""; g.NomineeReason = ""; g.Floor = "director"; }
                g.Skipped.Remove(characterId);
            }
        }

        private static string Stamp(Func<double, string> formatDate, double ut)
        {
            return formatDate != null ? formatDate(ut) + ": " : "";
        }
    }
}

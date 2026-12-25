using System;
using System.Collections.Generic;
using System.Globalization;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Persistence;
using UnityEngine;

namespace Kerbintelligence.UI
{
    public sealed class DashboardWindow : Window
    {
        private Vector2 _scroll;
        private string _problem;
        private float _problemCheckedAt = -100f;

        public DashboardWindow(WindowManager wm) : base(wm, "dashboard", "Kerbintelligence", new Rect(80, 80, 420, 520)) { MinSize = new Vector2(360, 360); }

        public override void Close()
        {
            base.Close();
            if (KerbintelligenceAddon.Instance != null) KerbintelligenceAddon.Instance.OnDashboardClosed();
        }

        protected override void DrawBody()
        {
            var addon = KerbintelligenceAddon.Instance;
            var settings = addon.Llm.Settings;
            var profile = settings.ForPurpose(LlmPurpose.Dialogue);
            if (Time.realtimeSinceStartup - _problemCheckedAt > 1f)
            {
                _problem = LlmService.ValidateProfile(profile);
                _problemCheckedAt = Time.realtimeSinceStartup;
            }
            string problem = _problem;

            _scroll = GUILayout.BeginScrollView(_scroll);
            GUILayout.Label("Language model", Styles.Bold);
            if (profile != null) GUILayout.Label(profile.DisplayName + " · " + profile.Type + " · " + (string.IsNullOrEmpty(profile.Model) ? "(no model)" : profile.Model), Styles.Wrap);
            if (problem != null)
            {
                GUILayout.Label("Not ready: " + problem, Styles.Warn);
                if (GUILayout.Button("Open provider settings")) addon.OpenSettings();
            }
            else
            {
                double spent = addon.Llm.SpentUsd(profile.Id);
                GUILayout.Label("Ready" + (addon.Llm.PendingCount > 0 ? " · " + addon.Llm.PendingCount + " request(s) in progress" : "") +
                                (spent > 0 ? " · this session $" + spent.ToString("0.####", CultureInfo.InvariantCulture) : ""), Styles.Good);
            }

            GUILayout.Space(8);
            GUILayout.Label("Agency", Styles.Bold);
            if (KerbintelligenceScenario.Memory == null) GUILayout.Label("Load a game to talk to your staff and astronauts.", Styles.Warn);
            else
            {
                var s = addon.Collector.Collect();
                if (s.AgencyName.Length > 0) GUILayout.Label(s.AgencyLabel, Styles.Wrap);
                GUILayout.Label(s.Date + " · " + s.GameMode, Styles.Wrap);
                var parts = new List<string>();
                if (s.Funds.HasValue) parts.Add("Funds " + ContextBuilder.F0(s.Funds.Value));
                if (s.Science.HasValue) parts.Add("Science " + ContextBuilder.F1(s.Science.Value));
                if (s.Reputation.HasValue) parts.Add("Rep " + ContextBuilder.F0(s.Reputation.Value));
                if (parts.Count > 0) GUILayout.Label(string.Join(" · ", parts.ToArray()), Styles.Wrap);
                int active = 0, offered = 0;
                foreach (var c in s.Contracts) { if (c.State == "Active") active++; else offered++; }
                int craft = 0;
                foreach (var v in s.Vessels) if (ContextBuilder.IsCraft(v)) craft++;
                GUILayout.Label(active + " active / " + offered + " offered contracts · " + craft + " vessels in flight · " + s.Crew.Count + " on roster", Styles.Small);
            }

            GUILayout.Space(8);
            bool inGame = KerbintelligenceScenario.Memory != null;
            GUI.enabled = inGame;
            bool critical;
            int pending = addon.PendingCommsCount(out critical);
            if (pending > 0)
            {
                if (GUILayout.Button((critical ? "CRITICAL — " : "") + "Incoming calls (" + pending + ")", critical ? Styles.BadgeCritical : Styles.Badge, GUILayout.Height(32))) addon.OpenInbox();
            }
            else if (SettingsStore.Options.CommsEnabled && GUILayout.Button("Communications")) addon.OpenInbox();
            if (GUILayout.Button("KSC personnel")) addon.OpenStaff();
            if (GUILayout.Button("Astronauts")) addon.OpenAstronauts();
            if (GUILayout.Button("Meetings (group chats)")) addon.OpenMeetings();
            if (GUILayout.Button("Agency log")) addon.OpenAgencyLog();
            GUI.enabled = true;
            if (GUILayout.Button("Settings")) addon.OpenSettings();
            if (GUILayout.Button("Diagnostics")) addon.OpenDiagnostics();
            GUILayout.EndScrollView();
        }
    }

    public sealed class StaffWindow : Window
    {
        private Vector2 _scroll;
        public StaffWindow(WindowManager wm) : base(wm, "staff", AgencyProfile.IsRp1 ? "Program Leadership" : "KSC Personnel", new Rect(480, 80, 480, 600)) { MinSize = new Vector2(380, 300); }

        protected override void DrawBody()
        {
            var mem = KerbintelligenceScenario.Memory;
            if (mem == null) { GUILayout.Label("No game loaded.", Styles.Warn); return; }
            _scroll = GUILayout.BeginScrollView(_scroll);
            if (AgencyProfile.IsRp1)
            {
                GUILayout.Label("RP-1: your leaders are whoever you appoint in the Administration building.", Styles.Dim);
                var snap = KerbintelligenceAddon.Instance.Collector.Collect();
                if (snap.Rp1 != null)
                {
                    foreach (var v in snap.Rp1.VacantSlots)
                    {
                        GUILayout.BeginVertical(GUI.skin.box);
                        GUILayout.Label(v + ": vacant", Styles.Bold);
                        GUILayout.Label("Appoint a leader in the Administration building to talk to them.", Styles.Small);
                        GUILayout.EndVertical();
                    }
                    if (snap.Rp1.Contractors.Count > 0)
                    {
                        var names = new System.Collections.Generic.List<string>();
                        foreach (var c in snap.Rp1.Contractors) names.Add(c.Name + " (" + c.SlotTitle + ")");
                        GUILayout.Label("Contractors: " + string.Join(", ", names.ToArray()), Styles.Small);
                    }
                }
            }
            foreach (var staff in StaffCatalog.All)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.BeginHorizontal();
                GUILayout.BeginVertical();
                GUILayout.Label(staff.Name, Styles.Bold);
                GUILayout.Label(staff.Title + " · " + staff.Department, Styles.Small);
                Core.Memory.CharacterState st;
                if (mem.Characters.TryGetValue(staff.CharacterId, out st) && st.ConversationCount > 0)
                    GUILayout.Label(st.ConversationCount + " exchanges so far", Styles.Small);
                GUILayout.EndVertical();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Talk", GUILayout.Width(70), GUILayout.Height(32))) KerbintelligenceAddon.Instance.OpenStaffChat(staff);
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }
            GUILayout.EndScrollView();
        }
    }

    public sealed class AstronautWindow : Window
    {
        private Vector2 _scroll;
        private string _filter = "";
        private bool _showLost;

        public AstronautWindow(WindowManager wm) : base(wm, "astronauts", "Astronauts", new Rect(480, 120, 540, 620)) { MinSize = new Vector2(420, 300); }

        protected override void DrawBody()
        {
            if (KerbintelligenceScenario.Memory == null) { GUILayout.Label("No game loaded.", Styles.Warn); return; }
            var snap = KerbintelligenceAddon.Instance.Collector.Collect();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(40));
            _filter = Ui.TextField("astro_filter", _filter);
            _showLost = GUILayout.Toggle(_showLost, "Lost/KIA", GUILayout.Width(80));
            if (GUILayout.Button("Refresh", GUILayout.Width(70))) KerbintelligenceAddon.Instance.Collector.Invalidate();
            GUILayout.EndHorizontal();

            var list = new List<CrewInfo>(snap.Crew);
            list.Sort((a, b) =>
            {
                int ra = Rank(a.Status), rb = Rank(b.Status);
                return ra != rb ? ra - rb : string.CompareOrdinal(a.Name, b.Name);
            });

            _scroll = GUILayout.BeginScrollView(_scroll);
            int shown = 0;
            foreach (var c in list)
            {
                bool lost = c.Status == "Dead" || c.Status == "Missing";
                if (lost && !_showLost) continue;
                if (_filter.Length > 0 && c.Name.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    c.Trait.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    (c.VesselName ?? "").IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown++;
                GUILayout.BeginHorizontal(GUI.skin.box);
                GUILayout.BeginVertical();
                GUILayout.Label(c.Name + (c.Type == "Tourist" ? " (tourist)" : ""), Styles.Bold);
                GUILayout.Label(c.Trait + " · level " + c.Level + " · " + Where(c, snap), Styles.Small);
                GUILayout.EndVertical();
                GUILayout.FlexibleSpace();
                GUI.enabled = !lost;
                if (GUILayout.Button("Talk", GUILayout.Width(70), GUILayout.Height(32))) KerbintelligenceAddon.Instance.OpenKerbalChat(c.Name, c.Trait);
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }
            if (shown == 0) GUILayout.Label("No astronauts match.", Styles.Small);
            GUILayout.EndScrollView();
        }

        private static int Rank(string status)
        {
            switch (status) { case "Assigned": return 0; case "Available": return 1; case "Missing": return 2; default: return 3; }
        }

        private static string Where(CrewInfo c, GameStateSnapshot s)
        {
            if (c.Status == "Dead") return "killed in action";
            if (c.Status == "Missing") return "missing";
            if (!string.IsNullOrEmpty(c.VesselId))
            {
                var v = s.FindVessel(c.VesselId);
                string sit = v != null ? (v.Situation ?? "").Replace('_', ' ').ToLowerInvariant() + " at " + v.Body : "";
                return (c.OnEva ? "on EVA" : "aboard " + c.VesselName) + (sit.Length > 0 ? " (" + sit + ")" : "");
            }
            if (c.Status == "Assigned") return "assigned to a vessel";
            return c.Inactive ? "at KSC (recovering)" : "at KSC";
        }
    }

    public sealed class AgencyLogWindow : Window
    {
        private Vector2 _scroll;
        private int _tab;
        public AgencyLogWindow(WindowManager wm) : base(wm, "agencylog", "Agency Log", new Rect(520, 140, 600, 560)) { MinSize = new Vector2(420, 300); }

        protected override void DrawBody()
        {
            var mem = KerbintelligenceScenario.Memory;
            if (mem == null) { GUILayout.Label("No game loaded.", Styles.Warn); return; }
            _tab = GUILayout.Toolbar(_tab, new[] { "Events", "Missions" });
            _scroll = GUILayout.BeginScrollView(_scroll);
            if (_tab == 0)
            {
                if (mem.Events.Count == 0) GUILayout.Label("No events recorded yet. Kerbintelligence records launches, landings, dockings, recoveries, losses, contracts, research and facility upgrades from now on.", Styles.Small);
                for (int i = mem.Events.Count - 1; i >= 0; i--)
                {
                    var e = mem.Events[i];
                    GUILayout.Label("[" + e.Type + "] " + e.Text, e.Type == Core.Memory.EventType.CrewKilled || e.Type == Core.Memory.EventType.VesselLost || e.Type == Core.Memory.EventType.ContractFailed ? Styles.Warn : Styles.Wrap);
                }
                if (mem.EventArchiveSummary.Length > 0) GUILayout.Label("Archived: " + mem.EventArchiveSummary, Styles.Small);
            }
            else
            {
                if (mem.Missions.Count == 0) GUILayout.Label("No missions recorded yet.", Styles.Small);
                for (int i = mem.Missions.Count - 1; i >= 0; i--)
                {
                    var m = mem.Missions[i];
                    GUILayout.BeginVertical(GUI.skin.box);
                    GUILayout.Label(m.Name + " — " + m.Outcome, Styles.Bold);
                    GUILayout.Label("Launched " + KSPUtil.PrintDate(m.LaunchUT, true, false) +
                                    (m.Crew.Count > 0 ? " · crew: " + string.Join(", ", m.Crew.ToArray()) : " · uncrewed") +
                                    (m.BodiesVisited.Count > 0 ? " · " + string.Join(" -> ", m.BodiesVisited.ToArray()) : ""), Styles.Small);
                    GUILayout.EndVertical();
                }
            }
            GUILayout.EndScrollView();
        }
    }
}

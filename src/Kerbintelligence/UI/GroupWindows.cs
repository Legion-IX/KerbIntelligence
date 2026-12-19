using System;
using System.Collections.Generic;
using System.Linq;
using Kerbintelligence.Core;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Comms;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Memory;
using Kerbintelligence.Persistence;
using UnityEngine;
using EventType = UnityEngine.EventType;

namespace Kerbintelligence.UI
{
    /// <summary>Lists group conversations and creates new ones with a participant picker.</summary>
    public sealed class MeetingsWindow : Window
    {
        private Vector2 _scroll, _pickScroll;
        private bool _creating;
        private string _title = "";
        private readonly HashSet<string> _picked = new HashSet<string>();
        private string _confirmDelete;

        public MeetingsWindow(WindowManager wm) : base(wm, "meetings", "Meetings — group conversations", new Rect(420, 90, 520, 560)) { MinSize = new Vector2(400, 320); }

        protected override void DrawBody()
        {
            var mem = KerbintelligenceScenario.Memory;
            if (mem == null) { GUILayout.Label("No game loaded.", Styles.Warn); return; }
            var addon = KerbintelligenceAddon.Instance;

            if (_creating) { DrawCreate(addon); return; }

            if (GUILayout.Button("New meeting...", GUILayout.Height(30))) { _creating = true; _picked.Clear(); _title = ""; }
            GUILayout.Label("Moderated meetings: one person speaks at a time and only when you let them. Economical/Independent: at most " + SettingsStore.Options.GroupMaxResponders + " replies per message.", Styles.Dim);
            _scroll = GUILayout.BeginScrollView(_scroll);
            if (mem.Groups.Count == 0) GUILayout.Label("No meetings yet.", Styles.Dim);
            for (int i = mem.Groups.Count - 1; i >= 0; i--)
            {
                var g = mem.Groups[i];
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.BeginHorizontal();
                GUILayout.BeginVertical();
                GUILayout.Label(g.Title, Styles.Bold);
                GUILayout.Label(string.Join(", ", g.Participants.Select(p => ContextBuilder.FirstName(addon.Conversations.NameOf(p))).ToArray()) +
                                " · " + g.Turns.Count + " messages · " + g.Mode, Styles.Dim);
                GUILayout.EndVertical();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Open", GUILayout.Width(70), GUILayout.Height(30))) addon.OpenGroup(g);
                if (_confirmDelete == g.Id)
                {
                    if (GUILayout.Button("Delete!", GUILayout.Width(70))) { addon.Conversations.DeleteGroup(g); _confirmDelete = null; }
                }
                else if (GUILayout.Button("x", GUILayout.Width(26))) _confirmDelete = g.Id;
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }
            GUILayout.EndScrollView();
        }

        private void DrawCreate(KerbintelligenceAddon addon)
        {
            GUILayout.Label("New meeting", Styles.Header);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Topic", GUILayout.Width(60));
            _title = Ui.TextField("meet_title", _title);
            GUILayout.EndHorizontal();
            GUILayout.Label("Participants (" + _picked.Count + ")", Styles.Bold);
            _pickScroll = GUILayout.BeginScrollView(_pickScroll, GUILayout.ExpandHeight(true));
            GUILayout.Label(AgencyProfile.IsRp1 ? "Leadership (appointed)" : "KSC personnel", Styles.Dim);
            foreach (var s in StaffCatalog.All) Pick(s.CharacterId, s.Name + " — " + s.Title);
            GUILayout.Label("Astronauts", Styles.Dim);
            var snap = addon.Collector.Collect();
            foreach (var c in snap.Crew)
            {
                if (c.Status == "Dead" || c.Status == "Missing") continue;
                Pick(AstronautPersona.CharacterId(c.Name), c.Name + " — " + c.Trait + (string.IsNullOrEmpty(c.VesselName) ? " (KSC)" : " (" + c.VesselName + ")"));
            }
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            GUI.enabled = _picked.Count >= 2;
            if (GUILayout.Button("Create", GUILayout.Height(30)))
            {
                var g = addon.Conversations.CreateGroup(string.IsNullOrEmpty(_title.Trim()) ? "Meeting" : _title.Trim(), _picked.ToList());
                _creating = false;
                addon.OpenGroup(g);
            }
            GUI.enabled = true;
            if (GUILayout.Button("Cancel", GUILayout.Height(30))) _creating = false;
            GUILayout.EndHorizontal();
            if (_picked.Count < 2) GUILayout.Label("Pick at least two people.", Styles.Dim);
        }

        private void Pick(string id, string label)
        {
            bool on = _picked.Contains(id);
            bool now = GUILayout.Toggle(on, " " + label);
            if (now && !on) _picked.Add(id);
            if (!now && on) _picked.Remove(id);
        }
    }

    public sealed class GroupChatWindow : Window
    {
        private readonly GroupSession _session;
        private string _input = "";
        private Vector2 _scroll, _addScroll, _ctxScroll;
        private bool _adding, _showContext, _scrollToEnd = true;
        private int _lastCount = -1;
        private readonly string _field;

        public GroupChatWindow(WindowManager wm, GroupSession s)
            : base(wm, "group:" + s.Group.Id, "Meeting — " + s.Group.Title, new Rect(Screen.width * 0.5f - 360, Screen.height * 0.1f, 720, 740))
        {
            _session = s;
            _field = "group_" + s.Group.Id;
            MinSize = new Vector2(480, 420);
            s.Changed += () => _scrollToEnd = true;
        }

        protected override void DrawBody()
        {
            var addon = KerbintelligenceAddon.Instance;
            var g = _session.Group;
            var names = addon.Conversations;

            // participants bar
            GUILayout.BeginHorizontal();
            foreach (var p in g.Participants.ToArray())
            {
                GUILayout.Label(ContextBuilder.FirstName(names.NameOf(p)), Styles.Speaker, GUILayout.ExpandWidth(false));
                if (g.Participants.Count > 2 && !_session.Busy && GUILayout.Button("x", Styles.TinyButton, GUILayout.Width(20))) _session.RemoveParticipant(p);
                GUILayout.Space(6);
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(_adding ? "Done" : "+ Add", Styles.TinyButton, GUILayout.Width(60))) _adding = !_adding;
            GUILayout.EndHorizontal();

            if (_adding) DrawAdd(addon);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Mode:", Styles.Dim, GUILayout.ExpandWidth(false));
            var mode = Ui.EnumButtons(_session.Mode, GroupMode.Moderated, GroupMode.Economical, GroupMode.Independent);
            if (mode != _session.Mode && !_session.Busy) _session.Mode = mode;
            GUILayout.FlexibleSpace();
            _showContext = GUILayout.Toggle(_showContext, "Briefing", GUI.skin.button, GUILayout.Width(90));
            GUILayout.EndHorizontal();
            GUILayout.Label(_session.Mode == GroupMode.Moderated
                ? "Moderated: whoever has the most reason to speak asks for the floor; you decide. Only accepted speakers cost a request."
                : _session.Mode == GroupMode.Economical
                ? "Economical: one request voices everyone who answers (cheapest)."
                : "Independent: each person reasons in a separate request and sees the previous replies (costs more).", Styles.Dim);

            if (_showContext)
            {
                _ctxScroll = GUILayout.BeginScrollView(_ctxScroll, GUILayout.Height(Rect.height * 0.25f));
                GUILayout.Label(_session.LastContextPreview ?? "Send a message to see what is sent.", Styles.Mono);
                GUILayout.EndScrollView();
            }

            if (g.Turns.Count != _lastCount) { _lastCount = g.Turns.Count; _scrollToEnd = true; }
            float w = Rect.width - 48;
            _scroll = GUILayout.BeginScrollView(_scroll, false, true, GUILayout.ExpandHeight(true));
            if (!string.IsNullOrEmpty(g.Summary)) GUILayout.Label("Earlier: " + g.Summary, Styles.Dim);
            if (g.Turns.Count == 0) GUILayout.Label("Address everyone, or use @Name to ask someone directly (e.g. @Gene @Wernher).", Styles.Dim);
            foreach (var t in g.Turns) ChatView.DrawTurn(t, t.FromPlayer ? "Director" : names.NameOf(t.Speaker), w, false);
            if (_session.Busy && _session.Mode != GroupMode.Moderated) GUILayout.Label(string.IsNullOrEmpty(_session.Status) ? "..." : _session.Status, Styles.Dim);
            GUILayout.EndScrollView();
            if (_scrollToEnd && Event.current.type == EventType.Repaint) { _scroll.y = float.MaxValue; _scrollToEnd = false; }

            if (_session.LastError != null) ChatView.ErrorBox(_session.LastError, "the meeting", true, _session.Retry, _session.DismissError);

            bool moderated = _session.Mode == GroupMode.Moderated;
            if (moderated) DrawFloor(names);

            // In Moderated mode the Director can always send: it interrupts whoever is being generated.
            if (ChatView.Composer(_field, ref _input, moderated ? "Speak as the Director... (@Name to address someone)" : "Message the meeting... (@Name to address someone)", moderated ? false : _session.Busy, 64 * SettingsStore.Options.UiScale, () =>
            {
                GUI.enabled = !_session.Busy && g.Participants.Count >= 2 && g.Turns.Count > 0;
                if (!moderated && GUILayout.Button(new GUIContent("Continue", "Let them discuss among themselves for " + SettingsStore.Options.GroupMaxContinueRounds + " round(s)"))) _session.ContinueDiscussion();
                GUI.enabled = !_session.Busy && _input.Trim().Length > 0;
                if (GUILayout.Button(new GUIContent("Decide", "Record the text in the box as an agency decision (log + everyone's memory)")))
                {
                    _session.RecordDecision(_input.Trim());
                    _input = "";
                }
                GUI.enabled = true;
                if (_session.Busy && GUILayout.Button(moderated ? "Interrupt" : "Cancel")) _session.Cancel();
            }))
            {
                var t = _input.Trim();
                _input = "";
                _session.Send(t);
            }
        }

        private bool _picking;

        /// <summary>Moderated floor: "X wants to speak" with Let speak / Skip / someone else / I'll speak / End meeting.</summary>
        private void DrawFloor(Kerbintelligence.Core.Context.ConversationManager names)
        {
            var g = _session.Group;
            GUILayout.BeginVertical(Styles.BubbleSystem);
            if (_session.Busy)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(string.IsNullOrEmpty(_session.Status) ? "..." : _session.Status, Styles.Dim);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Interrupt", "Stop this reply; nothing of it is kept and you have the floor"), GUILayout.Width(90))) _session.Interrupt();
                GUILayout.EndHorizontal();
            }
            else if (_session.HasNominee)
            {
                GUILayout.Label(names.NameOf(g.NomineeId) + " wants to speak", Styles.Header);
                if (!string.IsNullOrEmpty(g.NomineeReason)) GUILayout.Label(g.NomineeReason, Styles.Dim);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent("Let them speak", "Generate only this person's reply"), Styles.SendButton, GUILayout.Height(30))) { _picking = false; _session.AcceptNominee(); }
                if (GUILayout.Button(new GUIContent("Skip", "No reply is generated for them; they won't ask again until you speak"), GUILayout.Height(30))) { _picking = false; _session.SkipNominee(); }
                if (GUILayout.Button(_picking ? "Someone else ▴" : "Someone else ▾", GUILayout.Height(30))) _picking = !_picking;
                if (GUILayout.Button(new GUIContent("I'll speak", "Keep the floor; type below"), GUILayout.Height(30))) { _picking = false; _session.DirectorTakesFloor(); GUI.FocusControl(WindowManager.FieldPrefix + _field); }
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.BeginHorizontal();
                string ft = _session.FloorText;
                GUILayout.Label(string.IsNullOrEmpty(ft) ? (g.Turns.Count == 0 ? "Open the meeting with a message." : "You have the floor.") : ft, Styles.Dim);
                GUILayout.FlexibleSpace();
                GUI.enabled = g.Participants.Count >= 2 && g.Turns.Count > 0 && g.Floor != "adjourned";
                if (GUILayout.Button(new GUIContent("Invite discussion", "Let whoever has the most reason to speak ask for the floor (fresh budget of replies)"))) _session.InviteDiscussion();
                GUI.enabled = g.Turns.Count > 0;
                if (GUILayout.Button(_picking ? "Ask someone ▴" : "Ask someone ▾")) _picking = !_picking;
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }
            if (_picking && !_session.Busy)
            {
                GUILayout.BeginHorizontal();
                foreach (var p in g.Participants.ToArray())
                {
                    if (p == g.NomineeId && _session.HasNominee) continue;
                    if (GUILayout.Button(ContextBuilder.FirstName(names.NameOf(p)), Styles.TinyButton)) { _picking = false; _session.GiveFloorTo(p); }
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            if (g.Floor != "adjourned" && g.Turns.Count > 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("End meeting", "Adjourn: nobody is nominated until you speak again"), Styles.TinyButton, GUILayout.Width(100))) { _picking = false; _session.EndMeeting(); }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();
        }

        private void DrawAdd(KerbintelligenceAddon addon)
        {
            var g = _session.Group;
            _addScroll = GUILayout.BeginScrollView(_addScroll, GUI.skin.box, GUILayout.Height(150));
            foreach (var s in StaffCatalog.All)
                if (!g.Participants.Contains(s.CharacterId) && GUILayout.Button(s.Name + " — " + s.Title, Styles.TinyButton)) _session.AddParticipant(s.CharacterId);
            foreach (var c in addon.Collector.Collect().Crew)
            {
                if (c.Status == "Dead" || c.Status == "Missing") continue;
                var id = AstronautPersona.CharacterId(c.Name);
                if (!g.Participants.Contains(id) && GUILayout.Button(c.Name + " — " + c.Trait, Styles.TinyButton)) _session.AddParticipant(id);
            }
            GUILayout.EndScrollView();
        }
    }

    /// <summary>Incoming conversation requests raised by the proactive communications scheduler.</summary>
    public sealed class InboxWindow : Window
    {
        private Vector2 _scroll;

        public InboxWindow(WindowManager wm) : base(wm, "inbox", "Communications", new Rect(300, 100, 520, 480)) { MinSize = new Vector2(400, 260); }

        protected override void DrawBody()
        {
            var mem = KerbintelligenceScenario.Memory;
            if (mem == null) { GUILayout.Label("No game loaded.", Styles.Warn); return; }
            var addon = KerbintelligenceAddon.Instance;
            var opt = SettingsStore.Options;
            if (!opt.CommsEnabled)
            {
                GUILayout.Label("Proactive communications are switched off. Characters only talk when you open a conversation.", Styles.Dim);
                if (GUILayout.Button("Open options to enable")) addon.OpenSettings(1);
            }

            var items = CommsScheduler.Visible(mem).ToList();
            items.Sort((a, b) => b.Priority != a.Priority ? b.Priority.CompareTo(a.Priority) : b.CreatedRealUtc.CompareTo(a.CreatedRealUtc));
            _scroll = GUILayout.BeginScrollView(_scroll);
            if (items.Count == 0) GUILayout.Label("No incoming requests.", Styles.Dim);
            foreach (var c in items)
            {
                GUILayout.BeginVertical(Styles.BubbleCharacter);
                GUILayout.BeginHorizontal();
                var style = c.Priority == CommPriority.Critical ? Styles.Error : c.Priority == CommPriority.High ? Styles.Warn : Styles.Bold;
                GUILayout.Label("[" + c.Priority.ToString().ToUpperInvariant() + "] " + addon.Conversations.NameOf(c.CharacterId), style);
                GUILayout.FlexibleSpace();
                GUILayout.Label(Ui.Ago(c.CreatedRealUtc) + " · " + c.Kind, Styles.Dim);
                GUILayout.EndHorizontal();
                GUILayout.Label(c.Subject, Styles.Wrap);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Accept", Styles.SendButton, GUILayout.Width(90))) addon.AcceptComm(c);
                if (GUILayout.Button("Later", GUILayout.Width(70))) CommsScheduler.Snooze(mem, c, 15);
                if (GUILayout.Button("Dismiss", GUILayout.Width(80))) CommsScheduler.Dismiss(mem, c);
                if (GUILayout.Button(new GUIContent("Mute", "No more non-critical requests from this character"), GUILayout.Width(70))) CommsScheduler.Mute(mem, c.CharacterId);
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }
            if (mem.MutedCharacters.Count > 0)
            {
                GUILayout.Space(8);
                GUILayout.Label("Muted (critical reports still come through):", Styles.Dim);
                foreach (var id in mem.MutedCharacters.ToArray())
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(addon.Conversations.NameOf(id), Styles.Small);
                    if (GUILayout.Button("Unmute", Styles.TinyButton, GUILayout.Width(70))) CommsScheduler.Unmute(mem, id);
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.EndScrollView();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Json;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Memory;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Core.Context
{
    /// <summary>
    /// A multi-character conversation. Bounded by design: one Director message gets at most
    /// <see cref="KiOptions.GroupMaxResponders"/> replies; characters only talk among themselves when the
    /// Director presses Continue, for at most <see cref="KiOptions.GroupMaxContinueRounds"/> rounds.
    /// </summary>
    public sealed class GroupSession
    {
        public readonly GroupConversation Group;
        private readonly ConversationManager _mgr;

        public bool Busy { get; private set; }
        public string PendingText { get; private set; }
        public LlmResult LastError { get; private set; }
        public string Status { get; private set; }
        public string LastContextPreview { get; private set; }
        public event Action Changed;

        private int _jobId = -1;
        private bool _pendingIsContinue;
        private int _roundsLeft;
        private readonly Queue<string> _independentQueue = new Queue<string>();
        private string _currentDirectorText;

        internal GroupSession(ConversationManager mgr, GroupConversation g)
        {
            _mgr = mgr;
            Group = g;
            Status = "";
        }

        public GroupMode Mode
        {
            get { return Group.Mode == "Independent" ? GroupMode.Independent : Group.Mode == "Moderated" ? GroupMode.Moderated : GroupMode.Economical; }
            set
            {
                if (value == Mode || Busy) return;   // switch between replies, never mid-request
                Group.Mode = value.ToString();
                ResetFloor(value == GroupMode.Moderated ? "director" : "open");
                _mgr.Memory.Touch();
                Raise();
            }
        }

        private void Raise() { var c = Changed; if (c != null) c(); }

        // ------------------------------------------------------------------ participants

        public void AddParticipant(string id)
        {
            if (Group.Participants.Contains(id)) return;
            Group.Participants.Add(id);
            Group.Turns.Add(new ConversationTurn { FromPlayer = true, Speaker = "system", Text = _mgr.NameOf(id) + " joined the discussion.", UT = _mgr.Game.CurrentUT });
            _mgr.Memory.Touch();
            Raise();
        }

        public void RemoveParticipant(string id)
        {
            if (!Group.Participants.Remove(id)) return;
            Group.Turns.Add(new ConversationTurn { FromPlayer = true, Speaker = "system", Text = _mgr.NameOf(id) + " left the discussion.", UT = _mgr.Game.CurrentUT });
            if (Mode == GroupMode.Moderated && Group.NomineeId == id && !Busy) NominateNext(false);
            _mgr.Memory.Touch();
            Raise();
        }

        /// <summary>Character ids mentioned with @Name (first or full name), in order of appearance.</summary>
        public static List<string> Mentions(string text, IList<string> participants, Func<string, string> nameOf)
        {
            var found = new List<KeyValuePair<int, string>>();
            string lower = (text ?? "").ToLowerInvariant();
            foreach (var id in participants)
            {
                string full = nameOf(id).ToLowerInvariant();
                string first = ContextBuilder.FirstName(nameOf(id)).ToLowerInvariant();
                int idx = -1;
                foreach (var alias in new[] { "@" + full, "@" + first, "@" + first.Replace(" ", "") })
                {
                    int i = lower.IndexOf(alias, StringComparison.Ordinal);
                    if (i >= 0 && (idx < 0 || i < idx)) idx = i;
                }
                if (idx >= 0) found.Add(new KeyValuePair<int, string>(idx, id));
            }
            found.Sort((a, b) => a.Key.CompareTo(b.Key));
            var r = new List<string>();
            foreach (var kv in found) r.Add(kv.Value);
            return r;
        }

        /// <summary>Pick who answers: mentioned characters, else the most relevant roles, else whoever spoke least recently.</summary>
        public List<string> ChooseResponders(string text, int max, GameStateSnapshot snap)
        {
            var mentioned = Mentions(text, Group.Participants, _mgr.NameOf);
            if (mentioned.Count > 0) return mentioned.Count > max ? mentioned.GetRange(0, max) : mentioned;

            var asked = ContextBuilder.SectionsFor(ContextSection.None, text, snap);
            var scored = new List<KeyValuePair<double, string>>();
            for (int i = 0; i < Group.Participants.Count; i++)
            {
                string id = Group.Participants[i];
                double score = 0;
                var staff = StaffCatalog.Find(id);
                var mask = staff != null ? staff.Sections : (ContextSection.Self | ContextSection.Vessels | ContextSection.Crew);
                score += CountBits((int)(mask & asked));
                if (ContextBuilder.Mentions((text ?? "").ToLowerInvariant(), ContextBuilder.FirstName(_mgr.NameOf(id)))) score += 3;
                score -= RecentSpeakingWeight(id) * 0.5;        // spread the floor
                score -= i * 0.01;                              // stable tie-break
                scored.Add(new KeyValuePair<double, string>(score, id));
            }
            scored.Sort((a, b) => b.Key.CompareTo(a.Key));
            var r = new List<string>();
            foreach (var kv in scored) { if (r.Count >= max) break; r.Add(kv.Value); }
            return r;
        }

        private double RecentSpeakingWeight(string id)
        {
            int n = 0;
            for (int i = Group.Turns.Count - 1, seen = 0; i >= 0 && seen < 8; i--, seen++)
                if (Group.Turns[i].Speaker == id) n++;
            return n;
        }

        private static int CountBits(int v) { int c = 0; while (v != 0) { c += v & 1; v >>= 1; } return c; }

        // ------------------------------------------------------------------ actions

        public void Send(string text)
        {
            text = (text ?? "").Trim();
            if (Mode == GroupMode.Moderated) { DirectorSpeaks(text); return; }
            if (text.Length == 0 || Busy || Group.Participants.Count == 0) return;
            PendingText = text;
            _pendingIsContinue = false;
            _roundsLeft = 1;
            Start(text, false);
        }

        /// <summary>Let the characters respond to each other (no new Director message). Bounded by options.</summary>
        public void ContinueDiscussion()
        {
            if (Mode == GroupMode.Moderated) { InviteDiscussion(); return; }
            if (Busy || Group.Participants.Count < 2) return;
            PendingText = null;
            _pendingIsContinue = true;
            _roundsLeft = Math.Max(1, _mgr.Options.GroupMaxContinueRounds);
            Start("(The Director listens. Continue the discussion among yourselves: respond to each other's points, agree or disagree where your roles differ, and converge on a recommendation. Do not repeat earlier statements.)", true);
        }

        public void Retry()
        {
            if (Busy || LastError == null) return;
            if (Mode == GroupMode.Moderated)
            {
                if (!string.IsNullOrEmpty(_modSpeaker)) { var who = _modSpeaker; GiveFloorTo(who); }
                else if (!string.IsNullOrEmpty(PendingText)) { var t = PendingText; DirectorSpeaks(t); }
                return;
            }
            if (_pendingIsContinue) ContinueDiscussion();
            else if (!string.IsNullOrEmpty(PendingText)) { var t = PendingText; Send(t); }
        }

        public void Cancel()
        {
            if (Mode == GroupMode.Moderated) { Interrupt(); return; }
            if (_jobId >= 0) _mgr.Llm.Cancel(_jobId);
            _independentQueue.Clear();
        }

        public void DismissError() { LastError = null; PendingText = null; Raise(); }

        /// <summary>Record a decision in the shared agency log and in every participant's memory.</summary>
        public void RecordDecision(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return;
            double ut = _mgr.Game.CurrentUT;
            _mgr.Memory.AddDecision(text, "Director (" + Group.Title + ")", ut);
            foreach (var id in Group.Participants)
            {
                var st = _mgr.Memory.GetOrCreate(id, id.StartsWith("staff:") ? CharacterKind.Staff : CharacterKind.Astronaut, _mgr.NameOf(id));
                ConversationMemory.AddMemory(st, new MemoryItem { UT = ut, Kind = MemoryKind.Event, Importance = 0.8f, Text = _mgr.Game.FormatDate(ut) + ": Director decided in \"" + Group.Title + "\": " + text });
            }
            Group.Turns.Add(new ConversationTurn { FromPlayer = true, Speaker = "system", Text = "Decision recorded: " + text, UT = ut });
            _mgr.Memory.Touch();
            Raise();
        }

        private void Start(string directorText, bool isContinue)
        {
            Busy = true;
            LastError = null;
            _currentDirectorText = directorText;
            GameStateSnapshot snap;
            try { snap = _mgr.Game.Collect(); }
            catch (Exception e) { Fail(LlmResult.Fail(LlmErrorKind.Configuration, "Could not read game state: " + e.Message)); return; }

            List<string> responders;
            if (isContinue)
            {
                // everyone except whoever spoke last, most-recent speakers last
                responders = new List<string>(Group.Participants);
                responders.Sort((a, b) => RecentSpeakingWeight(a).CompareTo(RecentSpeakingWeight(b)));
                if (responders.Count > _mgr.Options.GroupMaxResponders) responders = responders.GetRange(0, _mgr.Options.GroupMaxResponders);
            }
            else responders = ChooseResponders(directorText, _mgr.Options.GroupMaxResponders, snap);

            if (!isContinue)
            {
                Group.Turns.Add(new ConversationTurn { FromPlayer = true, Text = directorText, UT = _mgr.Game.CurrentUT });
                PendingText = null;
                _mgr.Memory.Touch();
            }
            Raise();

            if (Mode == GroupMode.Economical) RunEconomical(snap, responders, directorText, isContinue);
            else
            {
                _independentQueue.Clear();
                foreach (var r in responders) _independentQueue.Enqueue(r);
                RunNextIndependent(snap, isContinue);
            }
        }

        // ------------------------------------------------------------------ economical: one structured request

        private void RunEconomical(GameStateSnapshot snap, List<string> responders, string directorText, bool isContinue)
        {
            var req = BuildEconomicalRequest(snap, responders, directorText, isContinue);
            LastContextPreview = req.SystemPrompt + "\n\n" + req.Messages[req.Messages.Count - 1].Content;
            Status = "Waiting for " + string.Join(", ", Names(responders)) + "…";
            Raise();
            var mem = _mgr.Memory;
            _jobId = _mgr.Llm.Submit(req, res =>
            {
                _jobId = -1;
                if (!ReferenceEquals(mem, _mgr.Memory)) { Busy = false; Raise(); return; }
                if (!res.Success) { Fail(res); return; }
                var replies = ParseReplies(res.Text, Group.Participants, _mgr.NameOf, _mgr.Options.GroupMaxResponders);
                if (replies.Count == 0)
                {
                    Fail(new LlmResult { Success = false, Error = LlmErrorKind.ParseFailure, ErrorMessage = "The model's group reply could not be split into speakers. Try again or switch the meeting to Independent mode.", Endpoint = res.Endpoint, HttpStatus = res.HttpStatus });
                    return;
                }
                double ut = _mgr.Game.CurrentUT;
                for (int i = 0; i < replies.Count; i++)
                    Group.Turns.Add(new ConversationTurn { Speaker = replies[i].Key, Text = replies[i].Value, UT = ut, Truncated = res.Truncated && i == replies.Count - 1 });
                AfterRound();
            });
        }

        public ChatRequest BuildEconomicalRequest(GameStateSnapshot snap, List<string> responders, string directorText, bool isContinue)
        {
            var o = _mgr.Options;
            var sys = new StringBuilder();
            sys.Append("You voice several people in a meeting at " + PromptBuilder.Place + " with the Director. Write each person's reply in their own voice.\n" + PromptBuilder.AgencyIdentity(snap) + "\nPARTICIPANTS\n");
            foreach (var id in Group.Participants)
            {
                var staff = StaffCatalog.Find(id);
                sys.Append("- id=").Append(id).Append(" | ").Append(_mgr.NameOf(id));
                if (staff != null)
                {
                    sys.Append(", ").Append(staff.Title).Append(": ").Append(staff.Personality).Append(" Expertise: ").Append(staff.Expertise);
                    if (staff.Historical && !string.IsNullOrEmpty(staff.CanonNote)) sys.Append(" Biography: ").Append(staff.CanonNote.Length > 300 ? staff.CanonNote.Substring(0, 300) + "…" : staff.CanonNote);
                    sys.Append('\n');
                }
                else
                {
                    var crew = snap.FindCrew(id.Substring(7));
                    var st = _mgr.Memory.GetOrCreate(id, CharacterKind.Astronaut, _mgr.NameOf(id));
                    sys.Append(", astronaut ").Append(crew != null ? crew.Trait + " L" + crew.Level : "").Append(": ")
                       .Append(st.Traits.Count > 0 ? string.Join("; ", st.Traits.ToArray()) : "professional")
                       .Append(". Knows only their own situation (below) and general news, not management detail.\n");
                }
            }
            sys.Append("\nMEETING RULES\n- People may build on, question or disagree with each other according to their roles and personalities.\n")
               .Append("- Each reply: 1–4 sentences unless asked for detail. Keep the meeting moving; no greetings rituals.\n")
               .Append("- Only the listed people speak. Never write lines for the Director.\n\n");
            sys.Append(PromptBuilder.StyleRules).Append(PromptBuilder.TruthRules).Append(ContextBuilder.Legend).Append("\n\n");
            sys.Append("OUTPUT FORMAT: only JSON, no prose around it: {\"replies\":[{\"speaker\":\"<id>\",\"text\":\"...\"}]}\n");

            // briefing: union of the responders' role sections, plus each astronaut's own situation
            var sections = ContextSection.Agency;
            foreach (var id in responders) { var s = StaffCatalog.Find(id); if (s != null) sections |= s.Sections; }
            string briefing = ContextBuilder.BuildForSections(ContextBuilder.SectionsFor(sections, directorText + " " + LastLines(4), snap), directorText, snap, _mgr.Memory, o.ContextBudgetChars);
            foreach (var id in responders)
            {
                if (!id.StartsWith("kerbal:")) continue;
                var crew = snap.FindCrew(id.Substring(7));
                if (crew == null) continue;
                var own = ContextBuilder.BuildForAstronaut(crew, directorText, snap, _mgr.Memory, 1200);
                int cut = own.IndexOf("#AGENCY NEWS", StringComparison.Ordinal);
                briefing += "\n" + (cut > 0 ? own.Substring(0, cut) : own).Replace("#YOU", "#" + crew.Name.ToUpperInvariant() + " (only they know this first-hand)");
            }

            var user = new StringBuilder();
            user.Append(PromptBuilder.BriefingOpen).Append('\n').Append(briefing.TrimEnd()).Append('\n').Append(PromptBuilder.BriefingClose).Append("\n\n");
            if (!string.IsNullOrEmpty(Group.Summary)) user.Append("EARLIER IN THIS MEETING (summary): ").Append(Group.Summary).Append("\n\n");
            user.Append("TRANSCRIPT (most recent last):\n").Append(Transcript(o.RecentTurnsSent * 2, isContinue ? null : directorText)).Append('\n');
            if (isContinue) user.Append(directorText).Append('\n');
            user.Append("\nRespond now as: ").Append(string.Join(", ", responders.ToArray())).Append(" (in that order, ").Append(responders.Count).Append(" replies at most).");

            var req = new ChatRequest { Purpose = LlmPurpose.Dialogue, SystemPrompt = sys.ToString(), Tag = "group:" + Group.Id };
            req.Messages.Add(new ChatMessage("user", user.ToString()));
            return req;
        }

        // ------------------------------------------------------------------ independent: one request per responder

        private void RunNextIndependent(GameStateSnapshot snap, bool isContinue)
        {
            if (_independentQueue.Count == 0) { AfterRound(); return; }
            string id = _independentQueue.Dequeue();
            ChatRequest req;
            try { req = BuildIndependentRequest(snap, id, _currentDirectorText, isContinue); }
            catch (Exception e) { Fail(LlmResult.Fail(LlmErrorKind.Configuration, "Could not build request for " + _mgr.NameOf(id) + ": " + e.Message)); return; }
            if (req == null) { RunNextIndependent(snap, isContinue); return; }
            LastContextPreview = req.SystemPrompt + "\n\n" + req.Messages[req.Messages.Count - 1].Content;
            Status = _mgr.NameOf(id) + " is thinking…";
            Raise();
            var mem = _mgr.Memory;
            _jobId = _mgr.Llm.Submit(req, res =>
            {
                _jobId = -1;
                if (!ReferenceEquals(mem, _mgr.Memory)) { Busy = false; Raise(); return; }
                if (!res.Success) { _independentQueue.Clear(); Fail(res); return; }
                Group.Turns.Add(new ConversationTurn { Speaker = id, Text = StripSpeakerPrefix(res.Text, _mgr.NameOf(id)), UT = _mgr.Game.CurrentUT, Truncated = res.Truncated });
                _mgr.Memory.Touch();
                Raise();
                RunNextIndependent(snap, isContinue);
            });
        }

        public ChatRequest BuildIndependentRequest(GameStateSnapshot snap, string id, string directorText, bool isContinue, bool moderated = false)
        {
            var o = _mgr.Options;
            var sys = new StringBuilder();
            string briefing;
            var staff = StaffCatalog.Find(id);
            CharacterState st;
            if (staff != null && !StaffCatalog.IsActive(id)) return null;   // RP-1 leader who has left the post
            if (staff != null)
            {
                st = _mgr.Memory.GetOrCreate(id, CharacterKind.Staff, staff.Name);
                sys.Append(PromptBuilder.StaffIdentity(staff)).Append(PromptBuilder.AgencyIdentity(snap));
                briefing = ContextBuilder.BuildForStaff(staff, directorText + " " + LastLines(4), snap, _mgr.Memory, o.ContextBudgetChars);
            }
            else
            {
                var crew = snap.FindCrew(id.Substring(7));
                if (crew == null) return null;
                st = _mgr.Memory.GetOrCreate(id, CharacterKind.Astronaut, crew.Name);
                sys.Append(PromptBuilder.AstronautIdentity(crew, st)).Append(PromptBuilder.AgencyIdentity(snap));
                briefing = ContextBuilder.BuildForAstronaut(crew, directorText + " " + LastLines(4), snap, _mgr.Memory, o.ContextBudgetChars);
            }
            sys.Append("You are in a meeting with the Director and: ");
            var others = new List<string>();
            foreach (var p in Group.Participants) if (p != id) others.Add(_mgr.NameOf(p));
            sys.Append(string.Join(", ", others.ToArray())).Append(".\nReply only as yourself, without a name prefix. You may respond to, question or disagree with what others said.\n\n");
            if (moderated) sys.Append(ModeratedRules);
            sys.Append(PromptBuilder.StyleRules).Append(PromptBuilder.TruthRules).Append("LENGTH: 1–4 sentences unless asked for detail.\n").Append(ContextBuilder.Legend).Append("\n\n");
            PromptBuilder.AppendMemories(sys, st, _mgr.Memory);

            var user = new StringBuilder();
            user.Append(PromptBuilder.BriefingOpen).Append('\n').Append(briefing.TrimEnd()).Append('\n').Append(PromptBuilder.BriefingClose).Append("\n\n");
            if (!string.IsNullOrEmpty(Group.Summary)) user.Append("EARLIER IN THIS MEETING (summary): ").Append(Group.Summary).Append("\n\n");
            user.Append("TRANSCRIPT (most recent last):\n").Append(Transcript(o.RecentTurnsSent * 2, null)).Append('\n');
            if (isContinue) user.Append(directorText).Append('\n');
            if (moderated && !string.IsNullOrEmpty(Group.NomineeReason) && Group.NomineeId == id) user.Append("\n(You have the floor: ").Append(Group.NomineeReason).Append(".)");
            user.Append("\nYour reply, ").Append(_mgr.NameOf(id)).Append(':');

            var req = new ChatRequest { Purpose = LlmPurpose.Dialogue, SystemPrompt = sys.ToString(), Tag = "group:" + Group.Id + ":" + id };
            req.Messages.Add(new ChatMessage("user", user.ToString()));
            return req;
        }


        // ------------------------------------------------------------------ moderated: one nominated speaker at a time

        /// <summary>Static (cacheable) instructions for a speaker who has been given the floor.</summary>
        public const string ModeratedRules =
            "MODERATED MEETING\n" +
            "- The Director chairs and has given you the floor. Say what you have reason to say (answer a question put to you, give your area's view, or raise a real disagreement), then stop. Do not speak for anyone else.\n" +
            "- If you have nothing new to add, say so in one short sentence.\n" +
            "- End your reply with one hidden line, exactly: [[next: <first name of the participant with the most reason to speak next, or none> | <reason, at most 8 words>]]\n" +
            "  Name someone you asked a question, whose area your point affects, or who you expect to disagree. Write none if the point is settled or the Director should decide. The Director never sees this line.\n\n";

        private string _modSpeaker;        // whose reply is being generated (or failed and can be retried)
        private int _modGen;               // invalidates callbacks of interrupted requests

        /// <summary>Human-readable floor state for the UI.</summary>
        public string FloorText
        {
            get
            {
                switch (Group.Floor)
                {
                    case "nominated": return _mgr.NameOf(Group.NomineeId) + " wants to speak";
                    case "concluded": return "Nobody has anything further to add.";
                    case "paused": return "The floor returns to the Director (" + Group.AutoTurns + " replies since your last message).";
                    case "adjourned": return "Meeting adjourned.";
                    case "director": return "You have the floor.";
                    default: return "";
                }
            }
        }

        public bool HasNominee { get { return Group.Floor == "nominated" && !string.IsNullOrEmpty(Group.NomineeId) && Group.Participants.Contains(Group.NomineeId); } }

        private void ResetFloor(string floor)
        {
            Group.NomineeId = "";
            Group.NomineeReason = "";
            Group.Floor = floor;
            Group.AutoTurns = 0;
            Group.Skipped.Clear();
            Group.Nominated.Clear();
            Group.NextHint = "";
        }

        /// <summary>The Director speaks (always allowed: interrupts a speaker who is still being generated).</summary>
        public void DirectorSpeaks(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0 || Group.Participants.Count == 0) return;
            if (Busy) Interrupt();
            LastError = null;
            PendingText = null;
            Group.Turns.Add(new ConversationTurn { FromPlayer = true, Text = text, UT = _mgr.Game.CurrentUT });
            ResetFloor("open");
            _mgr.Memory.Touch();
            Raise();

            bool direct = Mentions(text, Group.Participants, _mgr.NameOf).Count > 0;
            if (_mgr.Options.ModeratedLlmNomination && !direct && Group.Participants.Count > 2) RequestLlmNomination(text);
            else NominateNext(false);
        }

        /// <summary>Let the nominated character speak.</summary>
        public void AcceptNominee()
        {
            if (Busy || !HasNominee) return;
            GiveFloorTo(Group.NomineeId);
        }

        /// <summary>Skip the nominee; they are not nominated again until the Director speaks. No reply is generated for them.</summary>
        public void SkipNominee()
        {
            if (Busy || !HasNominee) return;
            if (!Group.Skipped.Contains(Group.NomineeId)) Group.Skipped.Add(Group.NomineeId);
            NominateNext(false);
        }

        /// <summary>The Director keeps the floor (nobody is asked to speak until the Director sends a message or picks someone).</summary>
        public void DirectorTakesFloor()
        {
            if (Busy) Interrupt();
            Group.NomineeId = "";
            Group.NomineeReason = "";
            Group.Floor = "director";
            _mgr.Memory.Touch();
            Raise();
        }

        /// <summary>Re-open the floor after a pause or conclusion: a fresh discussion budget, low bar for the first speaker.</summary>
        public void InviteDiscussion()
        {
            if (Busy || Group.Participants.Count < 2) return;
            Group.AutoTurns = 0;
            Group.Skipped.Clear();
            Group.Nominated.Clear();
            NominateNext(true);
        }

        /// <summary>Stop a reply that is still being generated. Nothing of it is kept.</summary>
        public void Interrupt()
        {
            _modGen++;
            if (_jobId >= 0) _mgr.Llm.Cancel(_jobId);
            _jobId = -1;
            _modSpeaker = null;
            Busy = false;
            Status = "";
            if (Group.Floor != "adjourned") { Group.Floor = "director"; Group.NomineeId = ""; Group.NomineeReason = ""; }
            _mgr.Memory.Touch();
            Raise();
        }

        /// <summary>Close the meeting: no more nominations until the Director speaks again.</summary>
        public void EndMeeting()
        {
            if (Busy) Interrupt();
            ResetFloor("adjourned");
            Group.Turns.Add(new ConversationTurn { FromPlayer = true, Speaker = "system", Text = "The Director adjourned the meeting.", UT = _mgr.Game.CurrentUT });
            Group.LastUT = _mgr.Game.CurrentUT;
            UpdateDigestAndMemories();
            Compact();
            _mgr.Memory.Touch();
            Raise();
        }

        /// <summary>Generate exactly one reply, for <paramref name="id"/> (the nominee or someone the Director picked).</summary>
        public void GiveFloorTo(string id)
        {
            if (Busy || !Group.Participants.Contains(id)) return;
            if (Group.NomineeId != id)
            {
                Group.NomineeId = id;
                Group.NomineeReason = "the Director asked them to speak";
                if (!Group.Nominated.Contains(id)) Group.Nominated.Add(id);
            }
            GameStateSnapshot snap;
            try { snap = _mgr.Game.Collect(); }
            catch (Exception e) { Fail(LlmResult.Fail(LlmErrorKind.Configuration, "Could not read game state: " + e.Message)); return; }
            ChatRequest req;
            try { req = BuildIndependentRequest(snap, id, LastDirectorText(), false, true); }
            catch (Exception e) { Fail(LlmResult.Fail(LlmErrorKind.Configuration, "Could not build request for " + _mgr.NameOf(id) + ": " + e.Message)); return; }
            if (req == null)
            {
                // e.g. an astronaut no longer on the roster: drop them from the floor quietly
                if (!Group.Skipped.Contains(id)) Group.Skipped.Add(id);
                NominateNext(false);
                return;
            }
            Busy = true;
            LastError = null;
            _modSpeaker = id;
            Group.Floor = "speaking";
            LastContextPreview = req.SystemPrompt + "\n\n" + req.Messages[req.Messages.Count - 1].Content;
            Status = _mgr.NameOf(id) + " is speaking…";
            Raise();
            int gen = ++_modGen;
            var mem = _mgr.Memory;
            _jobId = _mgr.Llm.Submit(req, res =>
            {
                if (gen != _modGen) return;          // interrupted: discard
                _jobId = -1;
                if (!ReferenceEquals(mem, _mgr.Memory)) { Busy = false; Raise(); return; }
                if (!res.Success) { Group.Floor = "nominated"; Fail(res); return; }
                string hint, why;
                string text = Moderator.StripNextTag(res.Text, Group.Participants, _mgr.NameOf, out hint, out why);
                text = StripSpeakerPrefix(text, _mgr.NameOf(id));
                if (text.Length == 0) text = "(nothing to add)";
                Group.Turns.Add(new ConversationTurn { Speaker = id, Text = text, UT = _mgr.Game.CurrentUT, Truncated = res.Truncated });
                Group.AutoTurns++;
                Group.NextHint = hint ?? "";
                _modSpeaker = null;
                Busy = false;
                Status = "";
                Group.LastUT = _mgr.Game.CurrentUT;
                UpdateDigestAndMemories();
                Compact();
                NominateNext(false);
            });
        }

        /// <summary>Pick the next speaker locally (no request). Sets the floor to nominated, concluded or paused.</summary>
        public Nomination NominateNext(bool invite)
        {
            GameStateSnapshot snap = null;
            try { snap = _mgr.Game.Collect(); } catch { }
            var input = new ModeratorInput
            {
                Participants = Group.Participants,
                Turns = Group.Turns,
                NameOf = _mgr.NameOf,
                Snapshot = snap,
                Skipped = Group.Skipped,
                NominatedSinceDirector = Group.Nominated,
                ModelHint = string.IsNullOrEmpty(Group.NextHint) ? null : Group.NextHint,
                AutoTurns = Group.AutoTurns,
                MaxAutoTurns = Math.Max(1, _mgr.Options.ModeratedMaxTurns),
                InviteOpen = invite,
            };
            var n = Moderator.Nominate(input);
            ApplyNomination(n, Group.AutoTurns >= input.MaxAutoTurns ? "paused" : "concluded");
            return n;
        }

        private void ApplyNomination(Nomination n, string emptyFloor)
        {
            if (n != null)
            {
                Group.NomineeId = n.Id;
                Group.NomineeReason = n.Reason;
                Group.Floor = "nominated";
                Group.Nominated.Add(n.Id);
            }
            else
            {
                Group.NomineeId = "";
                Group.NomineeReason = "";
                Group.Floor = emptyFloor;
            }
            Group.NextHint = "";
            Status = "";
            _mgr.Memory.Touch();
            Raise();
        }

        /// <summary>Optional: a small request asking the model who should answer the Director. Falls back to local scoring on any failure.</summary>
        private void RequestLlmNomination(string directorText)
        {
            var req = BuildNominationRequest(directorText);
            Busy = true;
            Status = "Finding who wants to speak…";
            Raise();
            int gen = ++_modGen;
            var mem = _mgr.Memory;
            _jobId = _mgr.Llm.Submit(req, res =>
            {
                if (gen != _modGen) return;
                _jobId = -1;
                Busy = false;
                if (!ReferenceEquals(mem, _mgr.Memory)) { Raise(); return; }
                string hint = null, reason = "";
                if (res.Success) ParseNomination(res.Text, Group.Participants, _mgr.NameOf, out hint, out reason);
                if (hint != null && hint != Moderator.HintNone)
                {
                    ApplyNomination(new Nomination { Id = hint, Reason = string.IsNullOrEmpty(reason) ? "has the most reason to answer" : reason }, "concluded");
                    return;
                }
                Group.NextHint = hint ?? "";
                NominateNext(false);       // local scoring, possibly nudged by "none"
            });
        }

        public ChatRequest BuildNominationRequest(string directorText)
        {
            var sys = new StringBuilder();
            sys.Append("You chair the turn-taking of a meeting at " + PromptBuilder.Place + ". Decide which ONE participant has the most reason to answer the Director's latest message: who was asked, whose responsibility it is, or who would object. Do not write any dialogue.\n\nPARTICIPANTS\n");
            foreach (var id in Group.Participants)
            {
                var staff = StaffCatalog.Find(id);
                sys.Append("- ").Append(ContextBuilder.FirstName(_mgr.NameOf(id))).Append(": ");
                sys.Append(staff != null ? staff.Title + ". " + staff.Expertise : "astronaut");
                sys.Append('\n');
            }
            sys.Append("\nOUTPUT: only JSON: {\"next\":\"<first name or none>\",\"reason\":\"<at most 8 words>\"}\n");
            var user = new StringBuilder();
            user.Append("TRANSCRIPT (most recent last):\n").Append(Transcript(8, null));
            var req = new ChatRequest { Purpose = LlmPurpose.Summarization, SystemPrompt = sys.ToString(), Tag = "group-nominate:" + Group.Id, MaxTokensOverride = 400 };
            req.Messages.Add(new ChatMessage("user", user.ToString()));
            return req;
        }

        public static void ParseNomination(string raw, IList<string> participants, Func<string, string> nameOf, out string hint, out string reason)
        {
            hint = null;
            reason = "";
            raw = (raw ?? "").Trim();
            int a = raw.IndexOf('{'), b = raw.LastIndexOf('}');
            JsonValue j;
            string err;
            if (a < 0 || b <= a || !JsonParser.TryParse(raw.Substring(a, b - a + 1), out j, out err)) return;
            string who = (j["next"].AsString ?? j["speaker"].AsString ?? "").Trim().Trim('@');
            reason = (j["reason"].AsString ?? "").Trim();
            if (reason.Length > 80) reason = reason.Substring(0, 80);
            string w = who.ToLowerInvariant();
            if (w == "none" || w == "nobody" || w == "director" || w.Length == 0) { hint = Moderator.HintNone; return; }
            hint = Moderator.Resolve(who, participants, nameOf);
        }

        private string LastDirectorText()
        {
            for (int i = Group.Turns.Count - 1; i >= 0; i--)
                if (Group.Turns[i].FromPlayer && Group.Turns[i].Speaker != "system") return Group.Turns[i].Text;
            return "";
        }

        // ------------------------------------------------------------------ shared

        private void AfterRound()
        {
            _roundsLeft--;
            Group.LastUT = _mgr.Game.CurrentUT;
            UpdateDigestAndMemories();
            Compact();
            _mgr.Memory.Touch();
            if (_pendingIsContinue && _roundsLeft > 0)
            {
                Raise();
                Start("(Continue the discussion for one more round; converge on a recommendation.)", true);
                return;
            }
            Busy = false;
            Status = "";
            _pendingIsContinue = false;
            Raise();
        }

        private void Fail(LlmResult res)
        {
            Busy = false;
            Status = "";
            LastError = res.Error == LlmErrorKind.Cancelled ? null : res;
            Raise();
        }

        private string LastLines(int n)
        {
            var sb = new StringBuilder();
            for (int i = Math.Max(0, Group.Turns.Count - n); i < Group.Turns.Count; i++) sb.Append(Group.Turns[i].Text).Append(' ');
            return sb.ToString();
        }

        private string Transcript(int maxTurns, string excludeLastDirectorText)
        {
            var sb = new StringBuilder();
            int start = Math.Max(0, Group.Turns.Count - maxTurns);
            for (int i = start; i < Group.Turns.Count; i++)
            {
                var t = Group.Turns[i];
                if (t.Speaker == "system") { sb.Append("[").Append(t.Text).Append("]\n"); continue; }
                sb.Append(t.FromPlayer ? "Director" : _mgr.NameOf(t.Speaker)).Append(": ").Append(t.Text).Append('\n');
            }
            if (sb.Length == 0) sb.Append("(meeting just started)\n");
            return sb.ToString();
        }

        private List<string> Names(List<string> ids)
        {
            var r = new List<string>();
            foreach (var id in ids) r.Add(ContextBuilder.FirstName(_mgr.NameOf(id)));
            return r;
        }

        private void UpdateDigestAndMemories()
        {
            // deterministic digest: last Director topic + who said what (short)
            ConversationTurn lastDirector = null;
            var said = new List<string>();
            for (int i = Group.Turns.Count - 1; i >= 0; i--)
            {
                var t = Group.Turns[i];
                if (t.FromPlayer && t.Speaker != "system") { lastDirector = t; break; }
                if (!t.FromPlayer) said.Insert(0, ContextBuilder.FirstName(_mgr.NameOf(t.Speaker)) + ": " + Short(t.Text, 90));
            }
            string topic = lastDirector != null ? Short(lastDirector.Text, 100) : "open discussion";
            Group.Digest = _mgr.Game.FormatDate(_mgr.Game.CurrentUT) + " — topic: " + topic + (said.Count > 0 ? " | " + string.Join(" | ", said.ToArray()) : "");
            if (Group.Digest.Length > 600) Group.Digest = Group.Digest.Substring(0, 600) + "…";
        }

        private void Compact()
        {
            const int max = 60, fold = 30;
            if (Group.Turns.Count <= max) return;
            var sb = new StringBuilder();
            for (int i = 0; i < fold; i++)
            {
                var t = Group.Turns[i];
                if (t.FromPlayer && t.Speaker != "system") sb.Append("Director asked: ").Append(Short(t.Text, 80)).Append("; ");
            }
            Group.Turns.RemoveRange(0, fold);
            Group.Summary = (Group.Summary + " " + sb).Trim();
            if (Group.Summary.Length > 2000) Group.Summary = "…" + Group.Summary.Substring(Group.Summary.Length - 2000);
        }

        private static string Short(string s, int n)
        {
            s = (s ?? "").Replace('\n', ' ').Trim();
            return s.Length > n ? s.Substring(0, n) + "…" : s;
        }

        public static string StripSpeakerPrefix(string text, string name)
        {
            text = (text ?? "").Trim();
            foreach (var prefix in new[] { name + ":", ContextBuilder.FirstName(name) + ":", "**" + name + ":**", "**" + ContextBuilder.FirstName(name) + ":**" })
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return text.Substring(prefix.Length).Trim();
            return text;
        }

        /// <summary>
        /// Split a structured group reply into (speakerId, text) pairs. Accepts the requested JSON, JSON inside a code fence,
        /// a bare array, or "Name: text" lines as a fallback. Unknown speakers are dropped.
        /// </summary>
        public static List<KeyValuePair<string, string>> ParseReplies(string raw, IList<string> participants, Func<string, string> nameOf, int max)
        {
            var result = new List<KeyValuePair<string, string>>();
            raw = (raw ?? "").Trim();
            int a = raw.IndexOf('{'), b = raw.LastIndexOf('}');
            int aa = raw.IndexOf('['), bb = raw.LastIndexOf(']');
            JsonValue j = null;
            string err;
            if (a >= 0 && b > a && JsonParser.TryParse(raw.Substring(a, b - a + 1), out j, out err) && j["replies"].IsArray) j = j["replies"];
            else if (aa >= 0 && bb > aa && JsonParser.TryParse(raw.Substring(aa, bb - aa + 1), out j, out err) && j.IsArray) { }
            else j = null;

            if (j != null)
            {
                foreach (var item in j.Items)
                {
                    string sp = ResolveSpeaker(item["speaker"].AsString ?? item["name"].AsString ?? item["id"].AsString, participants, nameOf);
                    string text = item["text"].AsString ?? item["reply"].AsString ?? "";
                    if (sp != null && text.Trim().Length > 0) result.Add(new KeyValuePair<string, string>(sp, StripSpeakerPrefix(text, nameOf(sp))));
                    if (result.Count >= max) break;
                }
                return result;
            }

            // fallback: "Name: text" paragraphs
            string current = null;
            var buf = new StringBuilder();
            foreach (var line0 in raw.Split('\n'))
            {
                string line = line0.Trim().Trim('*');
                int colon = line.IndexOf(':');
                string sp = colon > 0 && colon < 40 ? ResolveSpeaker(line.Substring(0, colon).Trim('*', ' '), participants, nameOf) : null;
                if (sp != null)
                {
                    if (current != null && buf.ToString().Trim().Length > 0) result.Add(new KeyValuePair<string, string>(current, buf.ToString().Trim()));
                    current = sp;
                    buf.Length = 0;
                    buf.Append(line.Substring(colon + 1).Trim('*', ' '));
                }
                else if (current != null) buf.Append('\n').Append(line0);
            }
            if (current != null && buf.ToString().Trim().Length > 0) result.Add(new KeyValuePair<string, string>(current, buf.ToString().Trim()));
            if (result.Count > max) result.RemoveRange(max, result.Count - max);
            return result;
        }

        private static string ResolveSpeaker(string s, IList<string> participants, Func<string, string> nameOf)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            foreach (var id in participants)
            {
                if (string.Equals(id, s, StringComparison.OrdinalIgnoreCase)) return id;
                string n = nameOf(id);
                if (string.Equals(n, s, StringComparison.OrdinalIgnoreCase) || string.Equals(ContextBuilder.FirstName(n), s, StringComparison.OrdinalIgnoreCase)) return id;
            }
            return null;
        }
    }
}

using System;
using System.Collections.Generic;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Memory;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Core.Context
{
    /// <summary>Supplies live game data to conversations; implemented by the plugin.</summary>
    public interface IGameContextProvider
    {
        GameStateSnapshot Collect();
        AstronautStats GetAstronautStats(string kerbalName);
        double CurrentUT { get; }
        string FormatDate(double ut);
    }

    /// <summary>
    /// One conversation with one character. A turn is persisted only when a real final answer arrives;
    /// failures are surfaced as diagnostics and never replaced with stand-in dialogue.
    /// </summary>
    public sealed class ConversationSession
    {
        public readonly string CharacterId;
        public readonly StaffDefinition Staff;  // null for astronauts
        public readonly string KerbalName;      // null for staff

        public bool Busy { get; private set; }
        public string PendingQuestion { get; private set; }
        public LlmResult LastError { get; private set; }
        public string LastContextPreview { get; private set; }
        public event Action Changed;

        private readonly ConversationManager _mgr;
        private int _jobId = -1;
        private enum PendingKind { Question, Continue, Initiate }
        private PendingKind _pendingKind;
        private CommRequest _pendingComm;

        internal ConversationSession(ConversationManager mgr, string characterId, StaffDefinition staff, string kerbalName)
        {
            _mgr = mgr;
            CharacterId = characterId;
            Staff = staff;
            KerbalName = kerbalName;
        }

        public string DisplayName { get { return Staff != null ? Staff.Name : KerbalName; } }

        public CharacterState State { get { return _mgr.StateFor(CharacterId, Staff, KerbalName); } }

        public bool CanContinue
        {
            get { var t = State.Turns; return !Busy && t.Count > 0 && !t[t.Count - 1].FromPlayer && t[t.Count - 1].Truncated; }
        }

        public void Ask(string question)
        {
            question = (question ?? "").Trim();
            if (question.Length == 0 || Busy) return;
            PendingQuestion = question;
            Send(PendingKind.Question, question, null);
        }

        /// <summary>Ask the character to finish a reply that was cut off at the token limit.</summary>
        public void Continue()
        {
            if (!CanContinue) return;
            Send(PendingKind.Continue, "(Your previous reply was cut off. Continue exactly where it stopped; do not repeat anything.)", null);
        }

        /// <summary>The Director accepted an incoming call: the character opens the conversation, grounded in the trigger facts.</summary>
        public void Initiate(CommRequest comm)
        {
            if (Busy || comm == null) return;
            string text = "(The Director accepted your incoming call. You asked to talk because of these real circumstances: " + comm.Facts +
                          " Open the conversation in your own voice and keep it short. Do not invent events beyond these facts and the briefing.)";
            Send(PendingKind.Initiate, text, comm);
        }

        private void Send(PendingKind kind, string directorText, CommRequest comm)
        {
            Busy = true;
            LastError = null;
            _pendingKind = kind;
            _pendingComm = comm;
            Raise();

            ChatRequest req;
            try
            {
                var snapshot = _mgr.Game.Collect();
                var state = State;
                string contextQuestion = kind == PendingKind.Question ? directorText : (comm != null ? comm.Facts : LastPlayerText(state));
                if (Staff != null && !StaffCatalog.IsActive(Staff.CharacterId)) { Fail(LlmResult.Fail(LlmErrorKind.Configuration, Staff.Name + " no longer holds a post at the agency (RP-1 leadership changed). Their conversation history is kept for reference.")); return; }
                if (Staff != null) req = PromptBuilder.BuildStaffRequest(Staff, state, _mgr.Memory, snapshot, contextQuestion, _mgr.Options);
                else
                {
                    var crew = snapshot.FindCrew(KerbalName);
                    if (crew == null) { Fail(LlmResult.Fail(LlmErrorKind.Configuration, KerbalName + " is no longer on the roster of this save.")); return; }
                    req = PromptBuilder.BuildAstronautRequest(crew, state, _mgr.Memory, snapshot, contextQuestion, _mgr.Options);
                }
                if (kind != PendingKind.Question)
                {
                    // replace the final message: same briefing, different instruction
                    var last = req.Messages[req.Messages.Count - 1];
                    int cut = last.Content.LastIndexOf("\n\nDirector: ", StringComparison.Ordinal);
                    string briefing = cut > 0 ? last.Content.Substring(0, cut) : last.Content;
                    req.Messages[req.Messages.Count - 1] = new ChatMessage("user", briefing + "\n\n" + directorText);
                    req.Tag += kind == PendingKind.Continue ? ":continue" : ":incoming";
                }
                LastContextPreview = req.SystemPrompt + "\n\n" + req.Messages[req.Messages.Count - 1].Content;
            }
            catch (Exception e)
            {
                Log.Error("Conversation", "Could not build context for " + DisplayName + ": " + e);
                Fail(LlmResult.Fail(LlmErrorKind.Configuration, "Could not read game state: " + e.Message));
                return;
            }

            var memoryAtSubmit = _mgr.Memory;
            _jobId = _mgr.Llm.Submit(req, res =>
            {
                _jobId = -1;
                if (!ReferenceEquals(memoryAtSubmit, _mgr.Memory))
                {
                    Log.Warn("Conversation", "Discarded a reply for " + DisplayName + " because a different save was loaded.");
                    Busy = false; PendingQuestion = null; Raise();
                    return;
                }
                if (!res.Success) { Fail(res); return; }
                Complete(res);
            });
        }

        private static string LastPlayerText(CharacterState s)
        {
            for (int i = s.Turns.Count - 1; i >= 0; i--) if (s.Turns[i].FromPlayer) return s.Turns[i].Text;
            return "";
        }

        public void Retry()
        {
            if (Busy) return;
            if (_pendingKind == PendingKind.Initiate && _pendingComm != null) { Initiate(_pendingComm); return; }
            if (_pendingKind == PendingKind.Continue) { LastError = null; Continue(); return; }
            if (string.IsNullOrEmpty(PendingQuestion)) return;
            var q = PendingQuestion;
            PendingQuestion = null;
            Ask(q);
        }

        public bool CanRetry { get { return !Busy && LastError != null && (!string.IsNullOrEmpty(PendingQuestion) || _pendingKind != PendingKind.Question); } }

        public void Cancel()
        {
            if (_jobId >= 0) _mgr.Llm.Cancel(_jobId);
        }

        public void DismissError()
        {
            LastError = null;
            PendingQuestion = null;
            _pendingKind = PendingKind.Question;
            Raise();
        }

        private void Fail(LlmResult res)
        {
            Busy = false;
            LastError = res;
            if (res.Error == LlmErrorKind.Cancelled) { LastError = null; PendingQuestion = null; _pendingKind = PendingKind.Question; }
            Raise();
        }

        private void Complete(LlmResult res)
        {
            var st = State;
            double ut = _mgr.Game.CurrentUT;
            if (_pendingKind == PendingKind.Continue && st.Turns.Count > 0)
            {
                var last = st.Turns[st.Turns.Count - 1];
                last.Text = last.Text.TrimEnd() + (last.Text.EndsWith(" ") ? "" : " ") + res.Text.TrimStart();
                last.Truncated = res.Truncated;
            }
            else
            {
                if (_pendingKind == PendingKind.Question)
                    st.Turns.Add(new ConversationTurn { FromPlayer = true, Text = PendingQuestion, UT = ut });
                st.Turns.Add(new ConversationTurn { FromPlayer = false, Text = res.Text, UT = ut, Truncated = res.Truncated, Unsolicited = _pendingKind == PendingKind.Initiate });
                st.ConversationCount++;
            }
            st.LastTalkedUT = ut;
            _mgr.Memory.Touch();
            Busy = false;
            PendingQuestion = null;
            LastError = null;
            _pendingKind = PendingKind.Question;
            _pendingComm = null;
            _mgr.CompactIfNeeded(st);
            Raise();
        }

        internal void Raise() { var c = Changed; if (c != null) c(); }
    }

    public sealed class ConversationManager
    {
        public readonly LlmService Llm;
        public readonly IGameContextProvider Game;
        public KiOptions Options = new KiOptions();
        public AgencyMemory Memory { get; private set; }
        private readonly Dictionary<string, ConversationSession> _sessions = new Dictionary<string, ConversationSession>();
        private readonly Dictionary<string, GroupSession> _groups = new Dictionary<string, GroupSession>();
        private readonly HashSet<string> _compacting = new HashSet<string>();

        public ConversationManager(LlmService llm, IGameContextProvider game, AgencyMemory memory)
        {
            Llm = llm;
            Game = game;
            Memory = memory ?? new AgencyMemory();
        }

        /// <summary>Switch to another save's memory (scenario load). Open sessions are dropped.</summary>
        public void SetMemory(AgencyMemory memory)
        {
            if (ReferenceEquals(memory, Memory)) return;
            Memory = memory ?? new AgencyMemory();
            foreach (var s in _sessions.Values) s.Cancel();
            foreach (var g in _groups.Values) g.Cancel();
            _sessions.Clear();
            _groups.Clear();
            _compacting.Clear();
        }

        internal CharacterState StateFor(string id, StaffDefinition staff, string kerbalName)
        {
            var st = Memory.GetOrCreate(id, staff != null ? CharacterKind.Staff : CharacterKind.Astronaut, staff != null ? staff.Name : kerbalName);
            if (!st.Initialised)
            {
                if (staff == null)
                {
                    var stats = Game.GetAstronautStats(kerbalName);
                    if (stats != null) AstronautPersona.Initialise(st, stats);
                }
                else { st.Traits.Clear(); st.Initialised = true; }
            }
            return st;
        }

        public ConversationSession ForStaff(StaffDefinition staff)
        {
            ConversationSession s;
            if (!_sessions.TryGetValue(staff.CharacterId, out s))
            {
                s = new ConversationSession(this, staff.CharacterId, staff, null);
                _sessions[staff.CharacterId] = s;
            }
            return s;
        }

        public ConversationSession ForKerbal(string kerbalName)
        {
            string id = AstronautPersona.CharacterId(kerbalName);
            ConversationSession s;
            if (!_sessions.TryGetValue(id, out s))
            {
                s = new ConversationSession(this, id, null, kerbalName);
                _sessions[id] = s;
            }
            return s;
        }

        public ConversationSession ForCharacterId(string id)
        {
            if (id.StartsWith("staff:"))
            {
                var st = StaffCatalog.Find(id);
                return st != null ? ForStaff(st) : null;
            }
            if (id.StartsWith("kerbal:")) return ForKerbal(id.Substring(7));
            return null;
        }

        public GroupSession ForGroup(GroupConversation g)
        {
            GroupSession s;
            if (!_groups.TryGetValue(g.Id, out s))
            {
                s = new GroupSession(this, g);
                _groups[g.Id] = s;
            }
            return s;
        }

        public GroupConversation CreateGroup(string title, IEnumerable<string> participantIds)
        {
            var g = new GroupConversation { Title = string.IsNullOrEmpty(title) ? "Meeting" : title, CreatedUT = Game.CurrentUT, LastUT = Game.CurrentUT, Mode = Options.GroupDefaultMode.ToString() };
            foreach (var p in participantIds) if (!g.Participants.Contains(p)) g.Participants.Add(p);
            Memory.Groups.Add(g);
            Memory.Touch();
            return g;
        }

        public void DeleteGroup(GroupConversation g)
        {
            GroupSession s;
            if (_groups.TryGetValue(g.Id, out s)) { s.Cancel(); _groups.Remove(g.Id); }
            Memory.Groups.Remove(g);
            Memory.Touch();
        }

        internal void CompactIfNeeded(CharacterState st)
        {
            if (!ConversationMemory.NeedsCompaction(st) || _compacting.Contains(st.Id)) return;
            var chunk = ConversationMemory.OldestChunk(st);
            var profile = Llm.Settings.ForPurpose(LlmPurpose.Summarization);
            if (LlmService.ValidateProfile(profile) != null)
            {
                ConversationMemory.ApplySummary(st, chunk, ConversationMemory.DeterministicDigest(st, chunk));
                return;
            }
            _compacting.Add(st.Id);
            var mem = Memory;
            Llm.Submit(ConversationMemory.BuildSummaryRequest(st, chunk), res =>
            {
                _compacting.Remove(st.Id);
                if (!ReferenceEquals(mem, Memory)) return;
                mem.Touch();
                if (res.Success) ConversationMemory.ApplySummary(st, chunk, res.Text);
                else
                {
                    Log.Warn("Memory", "Summary for " + st.DisplayName + " failed (" + res.DiagnosticSummary() + "); using deterministic digest.");
                    ConversationMemory.ApplySummary(st, chunk, ConversationMemory.DeterministicDigest(st, chunk));
                }
            });
        }

        /// <summary>Display name for a character id.</summary>
        public string NameOf(string id)
        {
            if (id == null) return "";
            if (id.StartsWith("staff:"))
            {
                var s = StaffCatalog.Find(id);
                if (s != null) return s.Name;
                CharacterState c;
                if (Memory != null && Memory.Characters.TryGetValue(id, out c) && !string.IsNullOrEmpty(c.DisplayName)) return c.DisplayName;
                return id;
            }
            if (id.StartsWith("kerbal:")) return id.Substring(7);
            return id;
        }
    }
}

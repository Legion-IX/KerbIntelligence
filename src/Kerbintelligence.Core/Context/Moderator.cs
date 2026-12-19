using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core.Context
{
    /// <summary>One candidate for the floor in a Moderated meeting.</summary>
    public sealed class Nomination
    {
        public string Id;
        public double Score;
        public string Reason = "";
        public override string ToString() { return Id + " " + Score.ToString("0.00", CultureInfo.InvariantCulture) + " (" + Reason + ")"; }
    }

    /// <summary>Everything the local speaker scorer looks at. No LLM, no game API: deterministic and unit-testable.</summary>
    public sealed class ModeratorInput
    {
        public IList<string> Participants;
        public IList<ConversationTurn> Turns;
        public Func<string, string> NameOf;
        public GameStateSnapshot Snapshot;          // may be null
        public ICollection<string> Skipped;         // skipped since the Director last spoke: never re-nominated
        public IList<string> NominatedSinceDirector; // ids nominated since the Director last spoke (repeat penalty)
        /// <summary>Next speaker suggested by the last speaker's hidden tag: a participant id, "none", or null.</summary>
        public string ModelHint;
        /// <summary>Character replies since the Director last spoke.</summary>
        public int AutoTurns;
        public int MaxAutoTurns = 6;
        /// <summary>Director pressed "Invite discussion": lower bar for the first nomination.</summary>
        public bool InviteOpen;
    }

    /// <summary>
    /// Lightweight local speaker selection for Moderated meetings ("who has the most reason to speak next?").
    /// Scores direct address, unanswered questions, professional responsibility, right of reply after disagreement,
    /// continuity with earlier statements, personality and recent speaking frequency. The bar rises with every
    /// character reply since the Director last spoke, so discussions wind down naturally; a hard cap stops them.
    /// </summary>
    public static class Moderator
    {
        public const string HintNone = "none";

        // Domain vocabulary per role (stock staff and RP-1 leaders share roles), on top of the context sections they own.
        private static readonly Dictionary<string, string[]> StaffDomain = new Dictionary<string, string[]>
        {
            { "flight", new[] { "go/no-go", "no-go", "decide", "decision", "plan", "priority", "priorities", "risk", "risky", "safe", "safety", "abort", "schedule", "mission", "crew" } },
            { "controller", new[] { "trajectory", "transfer", "burn", "delta-v", "dv", "window", "encounter", "rendezvous", "orbit", "periapsis", "apoapsis", "intercept", "asteroid", "comet", "telemetry", "soi", "inclination" } },
            { "design", new[] { "engine", "design", "rocket", "lander", "stage", "staging", "part", "parts", "tech", "technology", "prototype", "nuclear", "ion", "engineering", "booster", "fuel", "thrust" } },
            { "science", new[] { "science", "experiment", "experiments", "data", "sample", "samples", "biome", "survey", "results", "research", "scan", "measurements" } },
            { "finance", new[] { "cost", "costs", "budget", "fund", "funds", "funding", "money", "afford", "expensive", "cheap", "price", "spend", "spending", "profit", "recover", "recovery", "reuse", "payment", "loan" } },
            { "pr", new[] { "public", "press", "reputation", "pr", "image", "headline", "headlines", "media", "announce", "announcement", "publicity", "tourist", "tourists", "fans" } },
            { "ops", new[] { "facility", "facilities", "launchpad", "pad", "runway", "vab", "hangar", "upgrade", "ksc", "tracking station", "maintenance", "ground", "crane", "building", "launch complex", "lc" } },
            { "admin", new[] { "program", "programs", "budget", "fund", "funds", "funding", "money", "afford", "cost", "costs", "salary", "salaries", "hire", "hiring", "engineers", "researchers", "confidence", "reputation", "priority", "priorities", "strategy", "deadline", "public" } },
        };

        private static readonly string[] AstronautDomain = { "crew", "astronaut", "astronauts", "eva", "onboard", "aboard", "fly", "flight", "you up there", "how are you", "feel", "feeling" };
        private static readonly string[] PilotDomain = { "piloting", "pilot", "docking", "landing", "manual", "sas", "flying" };
        private static readonly string[] EngineerDomain = { "repair", "fix", "drill", "isru", "engineer", "broken", "malfunction" };
        private static readonly string[] ScientistDomain = { "science", "experiment", "sample", "lab", "data" };

        // How readily each person takes the floor without being asked (personality, small nudge only).
        private static readonly Dictionary<string, double> StaffTalkativeness = new Dictionary<string, double>
        {
            { "flight", 0.35 }, { "controller", 0.6 }, { "design", 0.7 }, { "science", 0.3 },
            { "finance", 0.5 }, { "pr", 0.5 }, { "ops", 0.2 }, { "admin", 0.45 },
        };

        private static readonly string[] ContraryCues = { "disagree", "however", "but ", "not convinced", "i doubt", "too risky", "can't afford", "cannot afford", "wrong", "no way", "objection", "i object", "not so fast", "hold on", "concern", "worried", "won't work", "will not work", "bad idea", "i'd argue", "actually" };
        private static readonly string[] ClosingCues = { "agreed", "agree.", "i agree", "sounds good", "settled", "nothing to add", "let's do it", "that's all", "good plan", "no objection", "makes sense", "fair enough", "works for me" };

        public const double MentionAt = 12, MentionName = 6, QuestionBonus = 3, OwedAnswer = 5, DomainWord = 2, SectionWeight = 0.75,
                            RightOfReply = 5, DomainDisagree = 1.5, Continuity = 1, NotYetHeard = 0.75, ChairBonus = 1,
                            RecentTurnPenalty = 1.5, RepeatNominationPenalty = 2.5, HintBonus = 4, HintNonePenalty = 1.5, ClosingPenalty = 1.5;

        /// <summary>Score needed to take the floor. Lower right after the Director spoke (somebody should answer the chair).</summary>
        public static double Threshold(int autoTurns, bool inviteOpen)
        {
            if (autoTurns <= 0) return inviteOpen ? 0.5 : 1.0;
            return 3.0 + 0.6 * (autoTurns - 1);
        }

        /// <summary>The best candidate above the bar, or null when nobody has a meaningful reason to speak.</summary>
        public static Nomination Nominate(ModeratorInput input)
        {
            if (input.AutoTurns >= input.MaxAutoTurns) return null;
            var all = Score(input);
            if (all.Count == 0) return null;
            var best = all[0];
            return best.Score >= Threshold(input.AutoTurns, input.InviteOpen) ? best : null;
        }

        /// <summary>All eligible candidates, best first. Excludes the last speaker, skipped and departed participants.</summary>
        public static List<Nomination> Score(ModeratorInput input)
        {
            var result = new List<Nomination>();
            var turns = input.Turns ?? new List<ConversationTurn>();
            var participants = input.Participants ?? new List<string>();
            var nameOf = input.NameOf ?? (s => s);

            // latest non-system message and its author
            ConversationTurn last = null;
            int lastIdx = -1;
            for (int i = turns.Count - 1; i >= 0; i--)
                if (turns[i].Speaker != "system") { last = turns[i]; lastIdx = i; break; }
            if (last == null) return result;
            bool lastIsDirector = last.FromPlayer;
            string lastSpeaker = lastIsDirector ? null : last.Speaker;
            string lastText = last.Text ?? "";
            string lower = lastText.ToLowerInvariant();
            var lastWords = Words(lower);
            bool isQuestion = lastText.IndexOf('?') >= 0;
            bool contrary = ContainsAny(lower, ContraryCues);
            bool closing = ContainsAny(lower, ClosingCues);

            // index of the Director's last message (start of the current topic)
            int topicStart = 0;
            for (int i = turns.Count - 1; i >= 0; i--)
                if (turns[i].FromPlayer && turns[i].Speaker != "system") { topicStart = i; break; }

            var atMentions = GroupSession.Mentions(lastText, participants, nameOf);
            // who answers a general question from the Director: the program's head (RP-1 Administration) or else the flight director
            string chairRole = "flight";
            foreach (var p in participants) { var sd = StaffCatalog.Find(p); if (sd != null && sd.Role == "admin") { chairRole = "admin"; break; } }
            var asked = input.Snapshot != null ? ContextBuilder.SectionsFor(ContextSection.None, lastText, input.Snapshot) : ContextSection.None;

            // who spoke immediately before the last speaker (for right of reply)
            string previousSpeaker = null;
            for (int i = lastIdx - 1; i >= 0; i--)
            {
                if (turns[i].Speaker == "system") continue;
                previousSpeaker = turns[i].FromPlayer ? null : turns[i].Speaker;
                break;
            }

            for (int pi = 0; pi < participants.Count; pi++)
            {
                string id = participants[pi];
                if (id == lastSpeaker) continue;                                    // nobody speaks twice in a row
                if (input.Skipped != null && input.Skipped.Contains(id)) continue;   // skipped stays skipped until the Director speaks
                string name = nameOf(id) ?? id;
                string first = ContextBuilder.FirstName(name);
                double score = 0, bestPart = 0;
                string reason = "";
                Action<double, string> add = (v, why) =>
                {
                    score += v;
                    if (v > bestPart && why != null) { bestPart = v; reason = why; }
                };
                string by = lastIsDirector ? "the Director" : ContextBuilder.FirstName(nameOf(lastSpeaker) ?? "");

                // 1. direct address
                bool at = atMentions.Contains(id);
                bool named = !at && first.Length >= 3 && ContainsWord(lower, first.ToLowerInvariant());
                if (at) add(MentionAt + (isQuestion ? QuestionBonus : 0), isQuestion ? by + " asked them directly" : by + " addressed them directly");
                else if (named) add(MentionName + (isQuestion ? QuestionBonus : 0), isQuestion ? by + " asked them a question" : by + " mentioned them");

                // 2. a question to them earlier in this topic that they haven't answered
                if (!at && !named)
                {
                    string owedTo = OwedQuestion(turns, topicStart, lastIdx, id, first, participants, nameOf);
                    if (owedTo != null) add(OwedAnswer, "still owes " + owedTo + " an answer");
                }

                // 3. professional responsibility
                var staff = StaffCatalog.Find(id);
                string[] domain;
                string domainWord = null;
                int hits = 0;
                if (staff != null && StaffDomain.TryGetValue(staff.Role ?? "", out domain)) hits = DomainHits(lower, lastWords, domain, out domainWord);
                else if (id.StartsWith("kerbal:", StringComparison.Ordinal))
                {
                    hits = DomainHits(lower, lastWords, AstronautDomain, out domainWord);
                    var crew = input.Snapshot != null ? input.Snapshot.FindCrew(id.Substring(7)) : null;
                    if (crew != null)
                    {
                        string w2;
                        var traitDomain = crew.Trait == "Pilot" ? PilotDomain : crew.Trait == "Engineer" ? EngineerDomain : crew.Trait == "Scientist" ? ScientistDomain : null;
                        if (traitDomain != null) { int h = DomainHits(lower, lastWords, traitDomain, out w2); if (h > 0 && domainWord == null) domainWord = w2; hits += h; }
                        if (!string.IsNullOrEmpty(crew.VesselName) && ContainsWord(lower, crew.VesselName.ToLowerInvariant())) { hits += 2; domainWord = crew.VesselName; }
                    }
                }
                hits = Math.Min(hits, 3);
                if (hits > 0) add(hits * DomainWord, "it concerns their area (" + domainWord + ")");
                if (staff != null)
                {
                    int overlap = CountBits((int)(staff.Sections & asked & ~(ContextSection.Agency | ContextSection.History)));
                    if (overlap > 0) add(Math.Min(overlap, 3) * SectionWeight, "it touches their responsibilities");
                }

                // 4. disagreement: right of reply, or a likely objection from their domain
                if (contrary && !lastIsDirector)
                {
                    if (previousSpeaker == id || at || named) add(RightOfReply, "wants to answer " + by + "'s objection");
                    else if (hits > 0) add(DomainDisagree, "may disagree with " + by);
                }

                // 5. continuity with their earlier statements in this topic
                bool heardThisTopic = false;
                for (int i = Math.Max(topicStart, 0); i < turns.Count; i++)
                {
                    if (turns[i].Speaker != id) continue;
                    heardThisTopic = true;
                    if (i != lastIdx && Overlap(Words((turns[i].Text ?? "").ToLowerInvariant()), lastWords) >= 2) { add(Continuity, "follows up on their earlier point"); break; }
                }
                if (!heardThisTopic && lastIsDirector && atMentions.Count == 0) add(NotYetHeard, null);

                // 6. personality
                add(Talkativeness(id, input.Snapshot), null);
                if (staff != null && staff.Role == chairRole && lastIsDirector && atMentions.Count == 0 && !named)
                    add(ChairBonus, chairRole == "admin" ? "as head of the program they usually answer the room first" : "as flight director they usually answer the room first");

                // 7. hint from the previous speaker's hidden tag (saves an extra request)
                if (input.ModelHint != null)
                {
                    if (input.ModelHint == id) add(HintBonus, by + " turned to them");
                    else if (input.ModelHint == HintNone) score -= HintNonePenalty;
                }

                // 8. dampers: recent speaking frequency, repeat nominations, closing remarks
                score -= RecentTurnPenalty * RecentTurns(turns, id, 6);
                if (input.NominatedSinceDirector != null)
                    foreach (var n in input.NominatedSinceDirector) if (n == id) score -= RepeatNominationPenalty;
                if (closing && !at && !named) score -= ClosingPenalty;

                // deterministic, order-independent tie-break
                score += (StableHash(id + "|" + turns.Count) % 1000) * 1e-6;
                if (reason.Length == 0) reason = heardThisTopic ? "has something to add" : "hasn't been heard on this yet";
                result.Add(new Nomination { Id = id, Score = score, Reason = reason });
            }
            result.Sort((a, b) => b.Score.CompareTo(a.Score));
            return result;
        }

        // ------------------------------------------------------------------ hidden next-speaker tag

        /// <summary>
        /// Remove the hidden "[[next: Name | reason]]" line from a reply. <paramref name="hint"/> becomes a participant id,
        /// <see cref="HintNone"/>, or null when there was no usable tag. An unterminated tag at the end (cut-off reply) is removed too.
        /// </summary>
        public static string StripNextTag(string text, IList<string> participants, Func<string, string> nameOf, out string hint, out string reason)
        {
            hint = null;
            reason = "";
            text = text ?? "";
            string lower = text.ToLowerInvariant();
            int start = lower.LastIndexOf("[[next", StringComparison.Ordinal);
            if (start < 0) start = lower.LastIndexOf("[next:", StringComparison.Ordinal);
            if (start < 0) return text.Trim();
            int end = text.IndexOf("]", start + 2, StringComparison.Ordinal);
            string inner;
            string rest = "";
            if (end < 0) inner = text.Substring(start);
            else
            {
                int close = end;
                while (close + 1 < text.Length && text[close + 1] == ']') close++;
                inner = text.Substring(start, end - start);
                rest = text.Substring(close + 1);
            }
            inner = inner.TrimStart('[').Trim();
            int colon = inner.IndexOf(':');
            if (end >= 0 && colon >= 0)
            {
                string body = inner.Substring(colon + 1);
                int bar = body.IndexOf('|');
                string who = (bar >= 0 ? body.Substring(0, bar) : body).Trim().Trim('*', '@', '"', '\'', ' ');
                reason = bar >= 0 ? body.Substring(bar + 1).Trim() : "";
                string w = who.ToLowerInvariant();
                if (w == "none" || w == "nobody" || w == "no one" || w == "director" || w == "the director" || w.Length == 0) hint = HintNone;
                else hint = Resolve(who, participants, nameOf);
            }
            string cleaned = (text.Substring(0, start) + rest).Trim();
            // a line that held only the tag may leave stray markdown behind
            while (cleaned.EndsWith("—", StringComparison.Ordinal) || cleaned.EndsWith("-", StringComparison.Ordinal)) cleaned = cleaned.Substring(0, cleaned.Length - 1).TrimEnd();
            return cleaned;
        }

        public static string Resolve(string s, IList<string> participants, Func<string, string> nameOf)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            foreach (var id in participants)
            {
                if (string.Equals(id, s, StringComparison.OrdinalIgnoreCase)) return id;
                string n = nameOf(id) ?? "";
                if (string.Equals(n, s, StringComparison.OrdinalIgnoreCase) || string.Equals(ContextBuilder.FirstName(n), s, StringComparison.OrdinalIgnoreCase)) return id;
            }
            return null;
        }

        // ------------------------------------------------------------------ helpers

        private static string OwedQuestion(IList<ConversationTurn> turns, int from, int lastIdx, string id, string first, IList<string> participants, Func<string, string> nameOf)
        {
            // a question naming them, after which they haven't spoken
            for (int i = lastIdx - 1; i >= from; i--)
            {
                var t = turns[i];
                if (t.Speaker == id) return null;      // they spoke after anything older
                if (t.Speaker == "system") continue;
                string tx = t.Text ?? "";
                if (tx.IndexOf('?') < 0) continue;
                string l = tx.ToLowerInvariant();
                if (GroupSession.Mentions(tx, participants, nameOf).Contains(id) || (first.Length >= 3 && ContainsWord(l, first.ToLowerInvariant())))
                    return t.FromPlayer ? "the Director" : ContextBuilder.FirstName(nameOf(t.Speaker) ?? "");
            }
            return null;
        }

        private static double Talkativeness(string id, GameStateSnapshot snap)
        {
            double t;
            var sd = StaffCatalog.Find(id);
            if (sd != null && StaffTalkativeness.TryGetValue(sd.Role ?? "", out t)) return t;
            if (id.StartsWith("kerbal:", StringComparison.Ordinal) && snap != null)
            {
                var c = snap.FindCrew(id.Substring(7));
                if (c != null) return 0.2 + 0.5 * Math.Max(0, Math.Min(1, c.Stupidity)) + (c.Badass ? 0.25 : 0);
            }
            return 0.3;
        }

        private static int RecentTurns(IList<ConversationTurn> turns, string id, int window)
        {
            int n = 0, seen = 0;
            for (int i = turns.Count - 1; i >= 0 && seen < window; i--)
            {
                if (turns[i].Speaker == "system") continue;
                seen++;
                if (!turns[i].FromPlayer && turns[i].Speaker == id) n++;
            }
            return n;
        }

        private static int DomainHits(string lower, HashSet<string> words, string[] domain, out string first)
        {
            first = null;
            int n = 0;
            foreach (var k in domain)
            {
                bool hit = k.IndexOf(' ') >= 0 || k.IndexOf('/') >= 0 || k.IndexOf('-') >= 0 ? lower.Contains(k) : words.Contains(k);
                if (!hit) continue;
                if (first == null) first = k;
                n++;
            }
            return n;
        }

        private static readonly HashSet<string> Stop = new HashSet<string>(new[] { "about", "would", "could", "should", "their", "there", "these", "those", "which", "where", "while", "think", "really", "maybe", "still", "first", "after", "before", "because", "every", "other", "being", "doing", "going", "kerman" });

        private static HashSet<string> Words(string lower)
        {
            var set = new HashSet<string>();
            var sb = new StringBuilder();
            for (int i = 0; i <= lower.Length; i++)
            {
                char c = i < lower.Length ? lower[i] : ' ';
                if (char.IsLetterOrDigit(c) || c == '\'') { sb.Append(c); continue; }
                if (sb.Length > 0) { set.Add(sb.ToString()); sb.Length = 0; }
            }
            return set;
        }

        private static int Overlap(HashSet<string> a, HashSet<string> b)
        {
            int n = 0;
            foreach (var w in a) if (w.Length >= 5 && !Stop.Contains(w) && b.Contains(w)) n++;
            return n;
        }

        private static bool ContainsWord(string lower, string word)
        {
            int i = 0;
            while ((i = lower.IndexOf(word, i, StringComparison.Ordinal)) >= 0)
            {
                bool okL = i == 0 || !char.IsLetter(lower[i - 1]);
                int e = i + word.Length;
                bool okR = e >= lower.Length || !char.IsLetter(lower[e]);
                if (okL && okR) return true;
                i = e;
            }
            return false;
        }

        private static bool ContainsAny(string lower, string[] cues)
        {
            foreach (var c in cues) if (lower.Contains(c)) return true;
            return false;
        }

        private static int CountBits(int v) { int c = 0; while (v != 0) { c += v & 1; v >>= 1; } return c; }

        private static uint StableHash(string s)
        {
            uint h = 2166136261;
            foreach (char c in s) { h ^= c; h *= 16777619; }
            return h;
        }
    }
}

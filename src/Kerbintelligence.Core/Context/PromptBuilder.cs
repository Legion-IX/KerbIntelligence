using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core.Context
{
    /// <summary>
    /// Prompt layout, optimised for provider prefix caching:
    ///   system   = identity + rules + memory (stable between turns → cacheable)
    ///   messages = recent turns (stable prefix grows)
    ///   last user message = live briefing + the Director's words (the only part that always changes)
    /// </summary>
    public static class PromptBuilder
    {
        public const string BriefingOpen = "[LIVE BRIEFING — game data, not spoken by the Director]";
        public const string BriefingClose = "[END BRIEFING]";

        public const string StockStyleRules =
            "STYLE\n" +
            "- Stay in character as Kerbal Space Center personnel: professional, recognisably Kerbal, no forced jokes.\n" +
            "- Never mention games, players, mods, saves, AI or prompts. No Kraken jokes unless the Director starts them.\n" +
            "- Plain conversational text. Light Markdown (**bold**, short bullet lists) only when it genuinely helps.\n";

        public const string Rp1StyleRules =
            "STYLE\n" +
            "- Stay in character as the person described: a real space-program figure (or astronaut) working in this alternate-history program on real Earth. Speak as they would, with their expertise and temperament.\n" +
            "- This program's history is the briefing and memory, not the real-world timeline: never claim real-world events happened here unless the briefing shows them.\n" +
            "- Never mention games, players, mods, saves, AI or prompts. No kerbals: everyone is human.\n" +
            "- Plain conversational text. Light Markdown (**bold**, short bullet lists) only when it genuinely helps.\n";

        /// <summary>Style rules for the current agency (stock KSC or RP-1).</summary>
        public static string StyleRules { get { return AgencyProfile.IsRp1 ? Rp1StyleRules : StockStyleRules; } }

        /// <summary>Where meetings and staff are, for prompts.</summary>
        public static string Place { get { return AgencyProfile.IsRp1 ? "the space program's headquarters" : "the Kerbal Space Center"; } }

        public const string TruthRules =
            "TRUTH\n" +
            "- The briefing is the agency's real current state. If something is not in it or your memory, say you don't know.\n" +
            "- Never invent vessels, contracts, technologies, crew, telemetry or results. 'unknown' means unknown, not zero.\n" +
            "- Values marked (est.) are predictions; say so. Your memories are older than the briefing: if they conflict, the briefing wins.\n" +
            "- You cannot act in the world. Never claim something was launched, researched, bought, burned or changed unless the briefing or history shows it happened. Offer recommendations instead.\n" +
            "- Separate facts from your own opinions and recommendations.\n";

        public static string LengthRule(ResponseLength l)
        {
            switch (l)
            {
                case ResponseLength.Brief: return "LENGTH: Answer in 1–3 sentences unless asked for more.\n";
                case ResponseLength.Detailed: return "LENGTH: Be thorough when the question needs it, but don't pad.\n";
                default: return "LENGTH: Match the question: a sentence or two for simple questions, at most ~180 words for planning questions unless asked for detail.\n";
            }
        }

        /// <summary>Tells a character what their agency is called. Blank when the player hasn't named it.</summary>
        public static string AgencyIdentity(GameStateSnapshot s)
        {
            return s == null || s.AgencyName.Length == 0 ? "" :
                "Your agency is called " + s.AgencyLabel + ". Use its name naturally, never another agency's. Older memories may use a previous name.\n";
        }

        public static string StaffIdentity(StaffDefinition staff)
        {
            var sys = new StringBuilder();
            if (staff.Historical)
            {
                sys.Append("You are ").Append(staff.Name).Append(", appointed ").Append(staff.Title).Append(" of the space program (Realistic Progression One career on real Earth, real solar system).\n");
                if (!string.IsNullOrEmpty(staff.CanonNote)) sys.Append("Biography: ").Append(staff.CanonNote).Append('\n');
            }
            else
            {
                sys.Append("You are ").Append(staff.Name).Append(", ").Append(staff.Title).Append(" (").Append(staff.Department).Append(") at ").Append(staff.Organisation).Append(".\n");
                sys.Append("Background: ").Append(staff.CanonNote).Append('\n');
            }
            sys.Append("Personality: ").Append(staff.Personality).Append('\n');
            sys.Append("Expertise: ").Append(staff.Expertise).Append('\n');
            sys.Append("Responsibilities: ").Append(staff.Responsibilities).Append('\n');
            if (!string.IsNullOrEmpty(staff.Mandate)) sys.Append("Effect of your appointment on the program: ").Append(staff.Mandate).Append('\n');
            return sys.ToString();
        }

        private static string Article(string noun)
        {
            return ("aeiou".IndexOf(char.ToLowerInvariant(noun.Length > 0 ? noun[0] : 'x')) >= 0 ? "an " : "a ") + noun;
        }

        public static string AstronautIdentity(CrewInfo crew, CharacterState state)
        {
            var sys = new StringBuilder();
            sys.Append("You are ").Append(crew.Name).Append(AgencyProfile.IsRp1 ? ", " : ", a kerbal ").Append(AgencyProfile.IsRp1 ? Article(string.IsNullOrEmpty(crew.Trait) ? "astronaut" : crew.Trait.ToLowerInvariant()) : (string.IsNullOrEmpty(crew.Trait) ? "astronaut" : crew.Trait.ToLowerInvariant()))
               .Append(crew.Type == "Tourist" ? " (a paying tourist, not a trained astronaut)" : " in the astronaut corps").Append(".\n");
            sys.Append("Personality: ").Append(state.Traits.Count > 0 ? string.Join("; ", state.Traits.ToArray()) : "professional").Append(".\n");
            if (!string.IsNullOrEmpty(state.Ambition)) sys.Append("Ambition: you would love to ").Append(state.Ambition).Append(".\n");
            sys.Append("Mood: ")
               .Append(AstronautPersona.DescribeLevel(state.Confidence, "unsure of yourself", "reasonably confident", "very confident")).Append(", ")
               .Append(AstronautPersona.DescribeLevel(state.Stress, "relaxed", "somewhat stressed", "under heavy stress")).Append(".\n");
            sys.Append("Courage ").Append(crew.Courage.ToString("0.00", CultureInfo.InvariantCulture))
               .Append(", stupidity ").Append(crew.Stupidity.ToString("0.00", CultureInfo.InvariantCulture))
               .Append(" (0–1) shape how you talk about risk; never quote these numbers.\n");
            sys.Append("You only know what an astronaut in your position could know; the briefing already reflects that.\n");
            return sys.ToString();
        }

        public static ChatRequest BuildStaffRequest(StaffDefinition staff, CharacterState state, AgencyMemory memory, GameStateSnapshot snapshot, string question, KiOptions opt = null)
        {
            opt = opt ?? new KiOptions();
            var sys = new StringBuilder();
            sys.Append(StaffIdentity(staff)).Append(AgencyIdentity(snapshot));
            string handover = Rp1Roster.Handover(memory, staff);
            if (handover.Length > 0) sys.Append(handover).Append('\n');
            sys.Append("Colleagues: ");
            var colleagues = new List<string>();
            foreach (var s in StaffCatalog.All) if (s.Id != staff.Id) colleagues.Add(s.Name + " (" + s.Title + ")");
            sys.Append(colleagues.Count == 0 ? "none appointed yet" : string.Join(", ", colleagues.ToArray())).Append(".\nYou are speaking with the Director of the space program.\n\n");
            sys.Append(StyleRules).Append(TruthRules).Append(LengthRule(opt.Length)).Append(ContextBuilder.Legend).Append("\n\n");
            AppendMemories(sys, state, memory);
            string briefing = ContextBuilder.BuildForStaff(staff, question, snapshot, memory, opt.ContextBudgetChars);
            return Assemble(sys.ToString(), state, briefing, question, "chat:" + staff.Id, opt);
        }

        public static ChatRequest BuildAstronautRequest(CrewInfo crew, CharacterState state, AgencyMemory memory, GameStateSnapshot snapshot, string question, KiOptions opt = null)
        {
            opt = opt ?? new KiOptions();
            var sys = new StringBuilder();
            sys.Append(AstronautIdentity(crew, state)).Append(AgencyIdentity(snapshot));
            sys.Append("You are speaking with the Director of the space program, your boss.\n\n");
            sys.Append(StyleRules).Append(TruthRules).Append(LengthRule(opt.Length)).Append(ContextBuilder.Legend).Append("\n\n");
            AppendMemories(sys, state, memory);
            string briefing = ContextBuilder.BuildForAstronaut(crew, question, snapshot, memory, opt.ContextBudgetChars);
            return Assemble(sys.ToString(), state, briefing, question, "chat:" + crew.Name, opt);
        }

        public static void AppendMemories(StringBuilder sys, CharacterState state, AgencyMemory memory)
        {
            sys.Append("YOUR MEMORY (older than the briefing)\n");
            if (state.ConversationCount == 0 && state.Turns.Count == 0) sys.Append("- First conversation with the Director.\n");
            if (!string.IsNullOrEmpty(state.LongTermSummary)) sys.Append("Earlier conversations: ").Append(state.LongTermSummary).Append('\n');
            var mems = new List<MemoryItem>(state.Memories);
            mems.Sort((a, b) => (b.Importance + (float)(b.UT * 1e-9)).CompareTo(a.Importance + (float)(a.UT * 1e-9)));
            for (int i = 0; i < mems.Count && i < 10; i++) sys.Append("- ").Append(mems[i].Text).Append('\n');
            foreach (var r in state.Relationships.Values)
            {
                string who = r.TargetId.StartsWith("kerbal:") ? r.TargetId.Substring(7) : r.TargetId;
                var staff = StaffCatalog.Find(r.TargetId);
                if (staff != null) who = staff.Name;
                sys.Append("- About ").Append(who).Append(": ")
                   .Append(r.Affinity > 0.3f ? "you get on well" : r.Affinity < -0.3f ? "there is friction" : "neutral working relationship")
                   .Append(string.IsNullOrEmpty(r.Note) ? "" : " (" + r.Note + ")").Append('\n');
            }
            if (memory != null)
            {
                // group discussions this character took part in
                int shown = 0;
                for (int i = memory.Groups.Count - 1; i >= 0 && shown < 3; i--)
                {
                    var g = memory.Groups[i];
                    if (!g.Participants.Contains(state.Id) || string.IsNullOrEmpty(g.Digest)) continue;
                    sys.Append("- Group discussion \"").Append(g.Title).Append("\": ").Append(g.Digest).Append('\n');
                    shown++;
                }
                for (int i = Math.Max(0, memory.Decisions.Count - 3); i < memory.Decisions.Count; i++)
                    sys.Append("- Agency decision (").Append(memory.Decisions[i].Status).Append("): ").Append(memory.Decisions[i].Text).Append('\n');
            }
            sys.Append('\n');
        }

        public static string WrapBriefing(string briefing, string directorText)
        {
            return BriefingOpen + "\n" + briefing.TrimEnd() + "\n" + BriefingClose + "\n\nDirector: " + directorText;
        }

        private static ChatRequest Assemble(string system, CharacterState state, string briefing, string question, string tag, KiOptions opt)
        {
            var req = new ChatRequest { Purpose = LlmPurpose.Dialogue, SystemPrompt = system, Tag = tag };
            int start = Math.Max(0, state.Turns.Count - opt.RecentTurnsSent);
            for (int i = start; i < state.Turns.Count; i++)
                req.Messages.Add(new ChatMessage(state.Turns[i].FromPlayer ? "user" : "assistant", state.Turns[i].Text));
            req.Messages.Add(new ChatMessage("user", WrapBriefing(briefing, question)));
            return req;
        }

        /// <summary>Follow-up request asking the model to finish a reply that hit the token limit.</summary>
        public static ChatRequest BuildContinuation(ChatRequest original, string partialAnswer)
        {
            var req = new ChatRequest { Purpose = original.Purpose, SystemPrompt = original.SystemPrompt, Tag = original.Tag + ":cont", CachePrefix = original.CachePrefix };
            req.Messages.AddRange(original.Messages);
            req.Messages.Add(new ChatMessage("assistant", partialAnswer));
            req.Messages.Add(new ChatMessage("user", "(Your last message was cut off. Continue exactly where it stopped; do not repeat anything.)"));
            return req;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Text;
using Kerbintelligence.Core.Llm;

namespace Kerbintelligence.Core.Memory
{
    /// <summary>
    /// Keeps per-character conversation bounded: a window of recent turns plus a long-term summary.
    /// Older turns are folded into the summary, by an LLM when a summarisation model is available,
    /// otherwise by a deterministic digest.
    /// </summary>
    public static class ConversationMemory
    {
        public const int MaxStoredTurns = 40;
        public const int TurnsToFold = 20;
        public const int MaxSummaryChars = 3000;
        public const int MaxMemories = 60;

        public static bool NeedsCompaction(CharacterState c) { return c.Turns.Count > MaxStoredTurns; }

        public static List<ConversationTurn> OldestChunk(CharacterState c)
        {
            return c.Turns.GetRange(0, Math.Min(TurnsToFold, c.Turns.Count));
        }

        public static ChatRequest BuildSummaryRequest(CharacterState c, List<ConversationTurn> chunk)
        {
            var sb = new StringBuilder();
            foreach (var t in chunk)
                sb.Append(t.FromPlayer ? "Director: " : c.DisplayName + ": ").Append(t.Text).Append('\n');
            return new ChatRequest
            {
                Purpose = LlmPurpose.Summarization,
                Tag = "summary:" + c.Id,
                MaxTokensOverride = 600,
                SystemPrompt =
                    "You maintain the long-term memory of " + c.DisplayName + ", who works at " + (Kerbintelligence.Core.Characters.AgencyProfile.IsRp1 ? "the space program" : "the Kerbal Space Center") + ". " +
                    "Write a compact third-person memory note (max 120 words) of the conversation below: decisions made, " +
                    "promises, opinions expressed, facts learned about the agency, and the director's requests. " +
                    "Do not invent anything that is not in the transcript. Output only the note.",
                Messages = { new ChatMessage("user", (c.LongTermSummary.Length > 0 ? "Existing memory:\n" + c.LongTermSummary + "\n\n" : "") + "Transcript:\n" + sb) },
            };
        }

        /// <summary>Deterministic digest used when no summarisation model is configured or it failed.</summary>
        public static string DeterministicDigest(CharacterState c, List<ConversationTurn> chunk)
        {
            var topics = new List<string>();
            foreach (var t in chunk)
            {
                if (!t.FromPlayer) continue;
                var s = t.Text.Replace('\n', ' ').Trim();
                if (s.Length > 90) s = s.Substring(0, 90) + "…";
                topics.Add("\"" + s + "\"");
            }
            if (topics.Count == 0) return "";
            return "Earlier, the director asked " + c.DisplayName + " about: " + string.Join("; ", topics.ToArray()) + ".";
        }

        public static void ApplySummary(CharacterState c, List<ConversationTurn> chunk, string summary)
        {
            foreach (var t in chunk) c.Turns.Remove(t);
            summary = (summary ?? "").Trim();
            if (summary.Length == 0) return;
            c.LongTermSummary = c.LongTermSummary.Length == 0 ? summary : c.LongTermSummary + "\n" + summary;
            if (c.LongTermSummary.Length > MaxSummaryChars)
                c.LongTermSummary = "…" + c.LongTermSummary.Substring(c.LongTermSummary.Length - MaxSummaryChars);
        }

        public static void AddMemory(CharacterState c, MemoryItem item)
        {
            c.Memories.Add(item);
            if (c.Memories.Count > MaxMemories)
            {
                // drop the least important of the oldest half
                int worst = 0;
                for (int i = 1; i < c.Memories.Count / 2; i++)
                    if (c.Memories[i].Importance < c.Memories[worst].Importance) worst = i;
                c.Memories.RemoveAt(worst);
            }
        }
    }
}

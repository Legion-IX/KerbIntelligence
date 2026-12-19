using System;
using Kerbintelligence.Core.Memory;

namespace Kerbintelligence.Core
{
    public enum ResponseLength { Brief, Normal, Detailed }
    public enum GroupMode { Moderated, Economical, Independent }

    /// <summary>
    /// Player-facing options (global, stored in settings.cfg next to provider profiles).
    /// Every new feature that costs tokens or interrupts the player has a switch here.
    /// </summary>
    public sealed class KiOptions
    {
        // ---- UI
        public float UiScale = 1.0f;

        // ---- cost / context
        /// <summary>Upper bound for the live-data briefing sent with each message, in characters (~4 chars per token).</summary>
        public int ContextBudgetChars = 6000;
        public ResponseLength Length = ResponseLength.Normal;
        /// <summary>How many earlier messages of a conversation are sent verbatim (older ones are summarised).</summary>
        public int RecentTurnsSent = 10;

        // ---- group chats
        public GroupMode GroupDefaultMode = GroupMode.Moderated;
        /// <summary>Moderated: most character replies after one Director message before the floor returns to the Director.</summary>
        public int ModeratedMaxTurns = 6;
        /// <summary>Moderated: after a Director message, ask the model (small extra request) who should answer. Off = local scoring only.</summary>
        public bool ModeratedLlmNomination = false;
        /// <summary>Most characters that answer one Director message.</summary>
        public int GroupMaxResponders = 3;
        /// <summary>Most rounds characters may continue among themselves per click of "Continue".</summary>
        public int GroupMaxContinueRounds = 1;

        // ---- proactive communications (feature 9) — OFF by default
        public bool CommsEnabled = false;
        /// <summary>Real-time minutes between unsolicited requests from the same character.</summary>
        public float CommsCharacterCooldownMinutes = 45f;
        /// <summary>Real-time minutes between any two non-critical requests.</summary>
        public float CommsGlobalCooldownMinutes = 10f;
        /// <summary>Most pending requests kept in the inbox; extra non-critical ones are dropped.</summary>
        public int CommsMaxPending = 5;
        /// <summary>Scales all trigger probabilities (0 = never, 1 = default, 2 = chatty).</summary>
        public float CommsChattiness = 1f;
        /// <summary>Above this time-warp rate only critical requests are raised.</summary>
        public float CommsWarpSuppressAbove = 10f;
        public bool CommsCasualChats = true;

        public const int CurrentVersion = 2;

        public DataNode Save()
        {
            var n = new DataNode("KERBINTELLIGENCE_OPTIONS");
            n.Add("optionsVersion", CurrentVersion);
            n.Add("uiScale", UiScale);
            n.Add("contextBudgetChars", ContextBudgetChars);
            n.Add("responseLength", Length.ToString());
            n.Add("recentTurnsSent", RecentTurnsSent);
            n.Add("groupDefaultMode", GroupDefaultMode.ToString());
            n.Add("groupMaxResponders", GroupMaxResponders);
            n.Add("groupMaxContinueRounds", GroupMaxContinueRounds);
            n.Add("moderatedMaxTurns", ModeratedMaxTurns);
            n.Add("moderatedLlmNomination", ModeratedLlmNomination);
            n.Add("commsEnabled", CommsEnabled);
            n.Add("commsCharacterCooldownMinutes", CommsCharacterCooldownMinutes);
            n.Add("commsGlobalCooldownMinutes", CommsGlobalCooldownMinutes);
            n.Add("commsMaxPending", CommsMaxPending);
            n.Add("commsChattiness", CommsChattiness);
            n.Add("commsWarpSuppressAbove", CommsWarpSuppressAbove);
            n.Add("commsCasualChats", CommsCasualChats);
            return n;
        }

        public static KiOptions Load(DataNode n)
        {
            var o = new KiOptions();
            if (n == null) return o;
            o.UiScale = Clamp((float)n.GetDouble("uiScale", 1), 0.7f, 2f);
            o.ContextBudgetChars = Math.Max(1500, Math.Min(40000, n.GetInt("contextBudgetChars", 6000)));
            o.Length = E(n.Get("responseLength"), ResponseLength.Normal);
            o.RecentTurnsSent = Math.Max(2, Math.Min(40, n.GetInt("recentTurnsSent", 10)));
            // v1 files stored the then-default "Economical" without the player choosing it; v2 makes Moderated the default.
            o.GroupDefaultMode = n.GetInt("optionsVersion", 1) < 2 ? GroupMode.Moderated : E(n.Get("groupDefaultMode"), GroupMode.Moderated);
            o.ModeratedMaxTurns = Math.Max(2, Math.Min(12, n.GetInt("moderatedMaxTurns", 6)));
            o.ModeratedLlmNomination = n.GetBool("moderatedLlmNomination", false);
            o.GroupMaxResponders = Math.Max(1, Math.Min(8, n.GetInt("groupMaxResponders", 3)));
            o.GroupMaxContinueRounds = Math.Max(1, Math.Min(5, n.GetInt("groupMaxContinueRounds", 1)));
            o.CommsEnabled = n.GetBool("commsEnabled", false);
            o.CommsCharacterCooldownMinutes = Clamp((float)n.GetDouble("commsCharacterCooldownMinutes", 45), 1, 1440);
            o.CommsGlobalCooldownMinutes = Clamp((float)n.GetDouble("commsGlobalCooldownMinutes", 10), 0, 1440);
            o.CommsMaxPending = Math.Max(1, Math.Min(20, n.GetInt("commsMaxPending", 5)));
            o.CommsChattiness = Clamp((float)n.GetDouble("commsChattiness", 1), 0, 3);
            o.CommsWarpSuppressAbove = Clamp((float)n.GetDouble("commsWarpSuppressAbove", 10), 1, 100000);
            o.CommsCasualChats = n.GetBool("commsCasualChats", true);
            return o;
        }

        private static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }

        private static T E<T>(string v, T fallback) where T : struct
        {
            T r;
            return v != null && Enum.TryParse(v, true, out r) ? r : fallback;
        }
    }
}

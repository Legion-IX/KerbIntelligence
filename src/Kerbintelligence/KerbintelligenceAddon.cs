using System;
using Kerbintelligence.Core.Characters;
using Kerbintelligence.Core.Comms;
using Kerbintelligence.Core.Context;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Memory;
using Kerbintelligence.Core.Util;
using Kerbintelligence.Game;
using Kerbintelligence.Net;
using Kerbintelligence.Persistence;
using Kerbintelligence.UI;
using KSP.UI.Screens;
using UnityEngine;

namespace Kerbintelligence
{
    internal sealed class UnityLogSink : ILogSink
    {
        public void Write(LogEntry e)
        {
            string line = "[Kerbintelligence] [" + e.Category + "] " + e.Message;
            if (e.Level == LogLevel.Error) Debug.LogError(line);
            else if (e.Level == LogLevel.Warning) Debug.LogWarning(line);
            else Debug.Log(line);
        }
    }

    /// <summary>
    /// Persistent root object (lives across scenes). Owns the LLM service, HTTP transport, game-state collector,
    /// conversations, event recorder and UI. Everything Unity/KSP-facing runs on the main thread from here.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class KerbintelligenceAddon : MonoBehaviour
    {
        public const string Version = "0.5.0";

        public static KerbintelligenceAddon Instance { get; private set; }

        public LlmService Llm { get; private set; }
        public GameStateCollector Collector { get; private set; }
        public ConversationManager Conversations { get; private set; }

        private UnityWebRequestTransport _transport;
        private AgencyEventRecorder _recorder;
        private WindowManager _windows;
        private ApplicationLauncherButton _button;
        private Texture2D _icon;
        private readonly UnityLogSink _sink = new UnityLogSink();
        private readonly CommsScheduler _comms = new CommsScheduler();
        private EventVoid _identityChanged;
        private float _nextCommsCheck;
        private readonly System.Diagnostics.Stopwatch _real = System.Diagnostics.Stopwatch.StartNew();

        public void Awake()
        {
            if (Instance != null) { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);

            Log.AddSink(_sink);
            // RP-1 is not a setting: if its assembly is loaded the agency runs in RP-1 mode, otherwise stock.
            AgencyProfile.Mode = ModPresence.Rp1 ? AgencyMode.Rp1 : AgencyMode.Stock;
            var settings = SettingsStore.Load();
            Log.MinimumLevel = SettingsStore.DebugLogging ? LogLevel.Debug : LogLevel.Info;
            foreach (var p in settings.Profiles) if (!string.IsNullOrEmpty(p.StoredApiKey)) SecretRedactor.Register(p.StoredApiKey);

            _transport = new UnityWebRequestTransport();
            Llm = new LlmService(_transport, new SystemClock(), settings);
            Collector = new GameStateCollector();
            Conversations = new ConversationManager(Llm, Collector, new AgencyMemory());
            Conversations.Options = SettingsStore.Options;
            _recorder = new AgencyEventRecorder();
            _recorder.Subscribe();
            _windows = new WindowManager();

            KerbintelligenceScenario.MemoryReplaced += OnMemoryReplaced;
            GameEvents.onGUIApplicationLauncherReady.Add(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(RemoveButton);
            GameEvents.onGameSceneLoadRequested.Add(OnSceneLoadRequested);
            GameEvents.onHideUI.Add(OnHideUI);
            GameEvents.onShowUI.Add(OnShowUI);
            _identityChanged = GameEvents.FindEvent<EventVoid>(AgencyIdentityLink.ChangedEventName);   // null without Space Center Identity
            if (_identityChanged != null) _identityChanged.Add(OnAgencyIdentityChanged);

            Log.Info("Core", "Kerbintelligence " + Version + " loaded. Kerbalism: " + ModPresence.Kerbalism + ", kOS: " + ModPresence.KOS +
                             ", MechJeb: " + ModPresence.MechJeb + ", SCANsat: " + ModPresence.SCANsat + ", Principia: " + ModPresence.Principia +
                             ", Kopernicus: " + ModPresence.Kopernicus + ", ClickThroughBlocker: " + ModPresence.ClickThroughBlocker +
                             ", Space Center Identity: " + Collector.HasAgencyIdentity +
                             ", proactive comms: " + (SettingsStore.Options.CommsEnabled ? "on" : "off") +
                             ", agency mode: " + (AgencyProfile.IsRp1 ? "RP-1 (leaders from the Administration building)" : "stock staff"));
        }

        public void OnDestroy()
        {
            if (Instance != this) return;
            KerbintelligenceScenario.MemoryReplaced -= OnMemoryReplaced;
            GameEvents.onGUIApplicationLauncherReady.Remove(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(RemoveButton);
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneLoadRequested);
            GameEvents.onHideUI.Remove(OnHideUI);
            GameEvents.onShowUI.Remove(OnShowUI);
            if (_identityChanged != null) _identityChanged.Remove(OnAgencyIdentityChanged);
            _recorder.Unsubscribe();
            _windows.ReleaseLocks();
            Llm.CancelAll();
            _transport.AbortAll();
            RemoveButton();
            Log.RemoveSink(_sink);
            Instance = null;
        }

        public void Update()
        {
            try
            {
                _transport.Poll();
                Llm.Tick();
                _windows.Update();
                TickRp1();
                TickComms();
            }
            catch (Exception e)
            {
                Log.Error("Core", "Update failed: " + e);
            }
        }

        public void OnGUI()
        {
            if (!SceneAllowsUI()) return;
            _windows.OnGUI();
        }

        private static bool SceneAllowsUI()
        {
            var s = HighLogic.LoadedScene;
            return s == GameScenes.SPACECENTER || s == GameScenes.FLIGHT || s == GameScenes.TRACKSTATION || s == GameScenes.EDITOR;
        }

        private float _nextRp1Check;

        /// <summary>RP-1: keep the leader roster and appointment history in step with the Administration building.</summary>
        private void TickRp1()
        {
            if (!AgencyProfile.IsRp1 || KerbintelligenceScenario.Memory == null || !SceneAllowsUI()) return;
            if (Time.realtimeSinceStartup < _nextRp1Check) return;
            _nextRp1Check = Time.realtimeSinceStartup + 5f;
            try
            {
                var snap = Collector.Collect();
                if (snap.Rp1 == null || !GameStateCollector.LastRp1LeadersKnown) return;
                var changes = Rp1Roster.Sync(KerbintelligenceScenario.Memory, snap.Rp1, snap.UT, Collector.FormatDate);
                foreach (var c in changes) Log.Info("RP-1", c);
            }
            catch (Exception e) { Log.Warn("RP-1", "Leader roster update failed: " + e.Message); }
        }

        /// <summary>Local, LLM-free trigger evaluation for proactive communications (only when enabled).</summary>
        private void TickComms()
        {
            var opt = SettingsStore.Options;
            if (!opt.CommsEnabled || KerbintelligenceScenario.Memory == null || !SceneAllowsUI()) return;
            if (Time.realtimeSinceStartup < _nextCommsCheck) return;
            _nextCommsCheck = Time.realtimeSinceStartup + 20f;
            try
            {
                float warp = 1f;
                try { warp = TimeWarp.CurrentRate; } catch { }
                var raised = _comms.Evaluate(Collector.Collect(), KerbintelligenceScenario.Memory, opt, _real.Elapsed.TotalSeconds, warp);
                foreach (var r in raised)
                {
                    Log.Info("Comms", "Incoming " + r.Priority + " request from " + Conversations.NameOf(r.CharacterId) + ": " + r.Subject);
                    if (r.Priority >= Kerbintelligence.Core.Memory.CommPriority.High)
                        ScreenMessages.PostScreenMessage((r.Priority == Kerbintelligence.Core.Memory.CommPriority.Critical ? "CRITICAL — " : "") +
                            "Incoming call from " + Conversations.NameOf(r.CharacterId) + ": " + r.Subject, r.Priority == Kerbintelligence.Core.Memory.CommPriority.Critical ? 10f : 6f, ScreenMessageStyle.UPPER_LEFT);
                }
            }
            catch (Exception e) { Log.Warn("Comms", "Trigger evaluation failed: " + e.Message); }
        }

        public int PendingCommsCount(out bool critical)
        {
            critical = false;
            int n = 0;
            var m = KerbintelligenceScenario.Memory;
            if (m == null) return 0;
            foreach (var c in CommsScheduler.Visible(m)) { n++; if (c.Priority == Kerbintelligence.Core.Memory.CommPriority.Critical) critical = true; }
            return n;
        }

        public void AcceptComm(Kerbintelligence.Core.Memory.CommRequest c)
        {
            var m = KerbintelligenceScenario.Memory;
            if (m == null) return;
            var session = Conversations.ForCharacterId(c.CharacterId);
            if (session == null) { CommsScheduler.Dismiss(m, c); return; }
            c.Status = Kerbintelligence.Core.Memory.CommStatus.Accepted;
            m.Touch();
            string subtitle = session.Staff != null ? session.Staff.Title : "";
            _windows.GetOrCreate("chat:" + session.CharacterId, () => new ConversationWindow(_windows, session, subtitle)).Open();
            session.Initiate(c);
        }

        // ------------------------------------------------------------------ scene / save lifecycle

        private void OnAgencyIdentityChanged() { Collector.Invalidate(); }

        private void OnMemoryReplaced(AgencyMemory m)
        {
            Conversations.SetMemory(m);
            Collector.Invalidate();
            if (AgencyProfile.IsRp1)
            {
                GameStateCollector.ResetRp1Cache();
                StaffCatalog.SetRp1Leaders(null);
                _nextRp1Check = 0;
            }
            // conversation windows belong to the previous save
            var stale = new System.Collections.Generic.List<string>();
            foreach (var w in _windows.All) if (w is ConversationWindow || w is GroupChatWindow) stale.Add(w.Key);
            foreach (var k in stale) _windows.Remove(k);
            _windows.ReleaseLocks();
        }

        private void OnSceneLoadRequested(GameScenes scene)
        {
            _windows.ReleaseLocks();
            Collector.Invalidate();
            if (scene == GameScenes.MAINMENU)
            {
                _windows.CloseAll();
                KerbintelligenceScenario.Clear();
            }
        }

        private void OnHideUI() { _windows.HiddenByF2 = true; _windows.ReleaseLocks(); }
        private void OnShowUI() { _windows.HiddenByF2 = false; }

        // ------------------------------------------------------------------ toolbar

        private void AddButton()
        {
            if (_button != null || ApplicationLauncher.Instance == null) return;
            if (_icon == null)
            {
                _icon = GameDatabase.Instance.GetTexture("Kerbintelligence/Textures/toolbar", false);
                if (_icon == null)
                {
                    Debug.LogError("[Kerbintelligence] Toolbar texture not found: Kerbintelligence/Textures/toolbar");
                    return;
                }
            }
            bool wasOpen = _windows.GetOrCreate("dashboard", () => new DashboardWindow(_windows)).Visible;
            _button = ApplicationLauncher.Instance.AddModApplication(
                OpenDashboard, CloseDashboard, null, null, null, null,
                ApplicationLauncher.AppScenes.SPACECENTER | ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW |
                ApplicationLauncher.AppScenes.TRACKSTATION | ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH,
                _icon);
            if (wasOpen && _button != null) _button.SetTrue(false);
        }

        private void RemoveButton()
        {
            if (_button == null) return;
            try { if (ApplicationLauncher.Instance != null) ApplicationLauncher.Instance.RemoveModApplication(_button); } catch { }
            _button = null;
        }

        private DashboardWindow Dashboard { get { return _windows.GetOrCreate("dashboard", () => new DashboardWindow(_windows)); } }
        private void OpenDashboard() { Dashboard.Open(); }
        private void CloseDashboard() { if (Dashboard.Visible) Dashboard.Close(); }

        /// <summary>Keeps the toolbar button in sync when the dashboard is closed with its own close button.</summary>
        public void OnDashboardClosed()
        {
            try { if (_button != null) _button.SetFalse(false); } catch { }
        }

        // ------------------------------------------------------------------ public UI entry points

        public void OpenSettings() { OpenSettings(0); }
        public void OpenSettings(int tab) { var w = _windows.GetOrCreate("settings", () => new SettingsWindow(_windows)); w.Tab = tab; w.Open(); }
        public void OpenMeetings() { _windows.GetOrCreate("meetings", () => new MeetingsWindow(_windows)).Open(); }
        public void OpenInbox() { _windows.GetOrCreate("inbox", () => new InboxWindow(_windows)).Open(); }

        public void OpenGroup(Kerbintelligence.Core.Memory.GroupConversation g)
        {
            if (KerbintelligenceScenario.Memory == null) return;
            var s = Conversations.ForGroup(g);
            _windows.GetOrCreate("group:" + g.Id, () => new GroupChatWindow(_windows, s)).Open();
        }
        public void OpenDiagnostics() { _windows.GetOrCreate("diagnostics", () => new DiagnosticsWindow(_windows)).Open(); }
        public void OpenStaff() { _windows.GetOrCreate("staff", () => new StaffWindow(_windows)).Open(); }
        public void OpenAstronauts() { _windows.GetOrCreate("astronauts", () => new AstronautWindow(_windows)).Open(); }
        public void OpenAgencyLog() { _windows.GetOrCreate("agencylog", () => new AgencyLogWindow(_windows)).Open(); }

        public void OpenStaffChat(StaffDefinition staff)
        {
            if (KerbintelligenceScenario.Memory == null) return;
            var session = Conversations.ForStaff(staff);
            _windows.GetOrCreate("chat:" + session.CharacterId, () => new ConversationWindow(_windows, session, staff.Title)).Open();
        }

        public void OpenKerbalChat(string name, string trait)
        {
            if (KerbintelligenceScenario.Memory == null) return;
            var session = Conversations.ForKerbal(name);
            _windows.GetOrCreate("chat:" + session.CharacterId, () => new ConversationWindow(_windows, session, trait)).Open();
        }

        public static void SaveSettings()
        {
            if (Instance == null) return;
            foreach (var p in Instance.Llm.Settings.Profiles) if (!string.IsNullOrEmpty(p.StoredApiKey)) SecretRedactor.Register(p.StoredApiKey);
            SettingsStore.Save(Instance.Llm.Settings);
        }

        public static void MarkMemoryChanged()
        {
            var m = KerbintelligenceScenario.Memory;
            if (m != null) m.Touch();
        }
    }
}

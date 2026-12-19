using System;
using System.IO;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Memory;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Persistence
{
    /// <summary>DataNode ⇄ ConfigNode with reversible escaping of free text.</summary>
    public static class ConfigNodeBridge
    {
        public static ConfigNode ToConfigNode(DataNode d)
        {
            var c = new ConfigNode(d.Name);
            foreach (var kv in d.Values) c.AddValue(kv.Key, ConfigText.Escape(kv.Value));
            foreach (var child in d.Nodes) c.AddNode(ToConfigNode(child));
            return c;
        }

        public static DataNode ToDataNode(ConfigNode c)
        {
            var d = new DataNode(c.name);
            foreach (ConfigNode.Value v in c.values) d.Add(v.name, ConfigText.Unescape(v.value));
            foreach (ConfigNode child in c.nodes) d.AddNode(ToDataNode(child));
            return d;
        }
    }

    /// <summary>
    /// Global (not per-save) settings: provider profiles, purpose routing and window layout in settings.cfg;
    /// stored API keys in secrets.cfg. Both live in GameData/Kerbintelligence/PluginData.
    /// </summary>
    public static class SettingsStore
    {
        public static string Dir { get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData/Kerbintelligence/PluginData"); } }
        public static string SettingsPath { get { return Path.Combine(Dir, "settings.cfg"); } }
        public static string SecretsPath { get { return Path.Combine(Dir, "secrets.cfg"); } }

        public static ConfigNode WindowLayout = new ConfigNode("WINDOWS");
        public static bool DebugLogging;
        public static Kerbintelligence.Core.KiOptions Options = new Kerbintelligence.Core.KiOptions();

        public static LlmSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsPath))
                {
                    Log.Info("Settings", "No settings file yet; creating defaults (OpenRouter profile).");
                    var s = SettingsSerializer.CreateDefault();
                    Save(s);
                    return s;
                }
                var root = ConfigNode.Load(SettingsPath);
                var settingsNode = root != null ? root.GetNode("KERBINTELLIGENCE_SETTINGS") : null;
                ConfigNode secretsNode = null;
                if (File.Exists(SecretsPath))
                {
                    var sr = ConfigNode.Load(SecretsPath);
                    secretsNode = sr != null ? sr.GetNode("KERBINTELLIGENCE_SECRETS") : null;
                }
                if (settingsNode == null)
                {
                    Log.Warn("Settings", "settings.cfg could not be parsed; using defaults. The old file was kept as settings.cfg.bad");
                    try { File.Copy(SettingsPath, SettingsPath + ".bad", true); } catch { }
                    return SettingsSerializer.CreateDefault();
                }
                var settings = SettingsSerializer.Load(ConfigNodeBridge.ToDataNode(settingsNode), secretsNode != null ? ConfigNodeBridge.ToDataNode(secretsNode) : null);
                var win = root.GetNode("WINDOWS");
                if (win != null) WindowLayout = win;
                var opt = root.GetNode("KERBINTELLIGENCE_OPTIONS");
                Options = Kerbintelligence.Core.KiOptions.Load(opt != null ? ConfigNodeBridge.ToDataNode(opt) : null);
                bool dbg;
                if (bool.TryParse(settingsNode.GetValue("debugLogging") ?? "false", out dbg)) DebugLogging = dbg;
                if (settings.Profiles.Count == 0) settings = SettingsSerializer.CreateDefault();
                return settings;
            }
            catch (Exception e)
            {
                Log.Error("Settings", "Failed to load settings: " + e.Message);
                return SettingsSerializer.CreateDefault();
            }
        }

        public static void Save(LlmSettings s)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var root = new ConfigNode();
                var settingsNode = ConfigNodeBridge.ToConfigNode(SettingsSerializer.Save(s));
                settingsNode.AddValue("debugLogging", DebugLogging.ToString());
                root.AddNode(settingsNode);
                root.AddNode(ConfigNodeBridge.ToConfigNode(Options.Save()));
                root.AddNode(WindowLayout);
                WriteAtomic(SettingsPath, root);

                var secrets = new ConfigNode();
                secrets.AddNode(ConfigNodeBridge.ToConfigNode(SettingsSerializer.SaveSecrets(s)));
                WriteAtomic(SecretsPath, secrets);
            }
            catch (Exception e)
            {
                Log.Error("Settings", "Failed to save settings: " + e.Message);
            }
        }

        private static void WriteAtomic(string path, ConfigNode node)
        {
            string tmp = path + ".tmp";
            node.Save(tmp);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }

    /// <summary>
    /// Per-save agency memory, stored inside the save file so quicksaves, reverts and save switching stay consistent.
    /// KSP recreates scenario modules on every scene change; the in-memory object is kept when the loaded node is
    /// the one we last wrote (normal scene change) and replaced when it isn't (quickload, revert, other save).
    /// </summary>
    [KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.SPACECENTER, GameScenes.FLIGHT, GameScenes.TRACKSTATION, GameScenes.EDITOR)]
    public sealed class KerbintelligenceScenario : ScenarioModule
    {
        private static AgencyMemory _memory;
        private static string _lastWrittenStamp;
        private static int _revisionAtWrite;

        public static AgencyMemory Memory { get { return _memory; } }
        public static event Action<AgencyMemory> MemoryReplaced;

        public override void OnLoad(ConfigNode node)
        {
            try
            {
                string stamp = node.GetValue("stamp");
                if (_memory != null && stamp != null && stamp == _lastWrittenStamp && _memory.Revision == _revisionAtWrite)
                {
                    // Same state we just saved on scene exit: keep the live object so in-flight replies still land.
                    // If anything changed since that write (e.g. F9 after chatting), fall through and reload.
                    return;
                }
                var memNode = node.GetNode(MemorySerializer.RootName);
                var mem = memNode != null ? MemorySerializer.Load(ConfigNodeBridge.ToDataNode(memNode)) : new AgencyMemory();
                Replace(mem);
                Log.Info("Memory", "Agency memory loaded: " + mem.Characters.Count + " characters, " + mem.Events.Count + " events" + (memNode == null ? " (new)" : ""));
            }
            catch (Exception e)
            {
                Log.Error("Memory", "Failed to load agency memory; starting empty for this session (the save's data is untouched until next save): " + e);
                Replace(new AgencyMemory());
            }
        }

        public override void OnSave(ConfigNode node)
        {
            if (_memory == null) return;
            try
            {
                _lastWrittenStamp = Guid.NewGuid().ToString("N");
                _revisionAtWrite = _memory.Revision;
                node.AddValue("stamp", _lastWrittenStamp);
                node.AddNode(ConfigNodeBridge.ToConfigNode(MemorySerializer.Save(_memory)));
            }
            catch (Exception e)
            {
                Log.Error("Memory", "Failed to save agency memory: " + e);
            }
        }

        private static void Replace(AgencyMemory m)
        {
            _memory = m;
            _lastWrittenStamp = null;
            var h = MemoryReplaced;
            if (h != null) h(m);
        }

        /// <summary>Called when returning to the main menu so nothing from the previous save leaks into the next.</summary>
        public static void Clear()
        {
            _memory = null;
            _lastWrittenStamp = null;
            var h = MemoryReplaced;
            if (h != null) h(null);
        }
    }
}

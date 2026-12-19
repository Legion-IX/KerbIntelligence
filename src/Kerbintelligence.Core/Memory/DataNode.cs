using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Kerbintelligence.Core.Memory
{
    /// <summary>
    /// Tree of name/value pairs that maps 1:1 onto KSP's ConfigNode. Keeps the persistence model testable
    /// without KSP. Values are stored *unescaped* here; escaping happens at the ConfigNode boundary.
    /// </summary>
    public sealed class DataNode
    {
        public string Name;
        public readonly List<KeyValuePair<string, string>> Values = new List<KeyValuePair<string, string>>();
        public readonly List<DataNode> Nodes = new List<DataNode>();

        public DataNode(string name) { Name = name; }

        public DataNode Add(string key, string value) { Values.Add(new KeyValuePair<string, string>(key, value ?? "")); return this; }
        public DataNode Add(string key, double value) { return Add(key, value.ToString("R", CultureInfo.InvariantCulture)); }
        public DataNode Add(string key, int value) { return Add(key, value.ToString(CultureInfo.InvariantCulture)); }
        public DataNode Add(string key, bool value) { return Add(key, value ? "True" : "False"); }

        public DataNode AddNode(string name) { var n = new DataNode(name); Nodes.Add(n); return n; }
        public void AddNode(DataNode n) { Nodes.Add(n); }

        public string Get(string key, string fallback = null)
        {
            foreach (var kv in Values) if (kv.Key == key) return kv.Value;
            return fallback;
        }

        public List<string> GetAll(string key)
        {
            var l = new List<string>();
            foreach (var kv in Values) if (kv.Key == key) l.Add(kv.Value);
            return l;
        }

        public double GetDouble(string key, double fallback = 0)
        {
            double d;
            var s = Get(key);
            return s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : fallback;
        }

        public int GetInt(string key, int fallback = 0)
        {
            int i;
            var s = Get(key);
            return s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i) ? i : fallback;
        }

        public bool GetBool(string key, bool fallback = false)
        {
            var s = Get(key);
            if (s == null) return fallback;
            return s.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        public DataNode GetNode(string name)
        {
            foreach (var n in Nodes) if (n.Name == name) return n;
            return null;
        }

        public IEnumerable<DataNode> GetNodes(string name)
        {
            foreach (var n in Nodes) if (n.Name == name) yield return n;
        }
    }

    /// <summary>
    /// Escaping for free text stored in ConfigNode values. ConfigNode breaks on newlines and braces and
    /// treats "//" as a comment start, so those are encoded reversibly.
    /// </summary>
    public static class ConfigText
    {
        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': break;
                    case '\t': sb.Append("\\t"); break;
                    case '{': sb.Append("\\("); break;
                    case '}': sb.Append("\\)"); break;
                    case '/': sb.Append("\\s"); break;
                    default: sb.Append(c); break;
                }
            }
            // ConfigNode trims values; protect significant leading/trailing spaces
            if (sb.Length > 0 && sb[0] == ' ') { sb.Remove(0, 1); sb.Insert(0, "\\_"); }
            if (sb.Length > 0 && sb[sb.Length - 1] == ' ') { sb.Remove(sb.Length - 1, 1); sb.Append("\\_"); }
            return sb.ToString();
        }

        public static string Unescape(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('\\') < 0) return s ?? "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length) { sb.Append(c); continue; }
                char n = s[++i];
                switch (n)
                {
                    case '\\': sb.Append('\\'); break;
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case '(': sb.Append('{'); break;
                    case ')': sb.Append('}'); break;
                    case 's': sb.Append('/'); break;
                    case '_': sb.Append(' '); break;
                    default: sb.Append('\\').Append(n); break;
                }
            }
            return sb.ToString();
        }
    }
}

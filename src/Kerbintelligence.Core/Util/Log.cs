using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Kerbintelligence.Core.Util
{
    public enum LogLevel { Debug, Info, Warning, Error }

    public struct LogEntry
    {
        public DateTime TimeUtc;
        public LogLevel Level;
        public string Category;
        public string Message;

        public override string ToString()
        {
            return TimeUtc.ToString("HH:mm:ss") + " [" + Level + "] [" + Category + "] " + Message;
        }
    }

    public interface ILogSink { void Write(LogEntry entry); }

    /// <summary>
    /// Central logger. Every message passes through <see cref="SecretRedactor"/> before reaching any sink,
    /// so API keys never reach KSP.log or the diagnostic console. Thread-safe.
    /// </summary>
    public static class Log
    {
        private static readonly object Gate = new object();
        private static readonly List<ILogSink> Sinks = new List<ILogSink>();
        private static readonly LinkedList<LogEntry> Ring = new LinkedList<LogEntry>();
        public static int RingCapacity = 500;
        public static LogLevel MinimumLevel = LogLevel.Info;

        /// <summary>Incremented on every write; UI can poll it cheaply to know when to refresh.</summary>
        public static int Version { get; private set; }

        public static void AddSink(ILogSink sink) { lock (Gate) { if (!Sinks.Contains(sink)) Sinks.Add(sink); } }
        public static void RemoveSink(ILogSink sink) { lock (Gate) { Sinks.Remove(sink); } }

        public static void Debug(string cat, string msg) { Write(LogLevel.Debug, cat, msg); }
        public static void Info(string cat, string msg) { Write(LogLevel.Info, cat, msg); }
        public static void Warn(string cat, string msg) { Write(LogLevel.Warning, cat, msg); }
        public static void Error(string cat, string msg) { Write(LogLevel.Error, cat, msg); }

        public static void Write(LogLevel level, string category, string message)
        {
            if (level < MinimumLevel) return;
            var e = new LogEntry
            {
                TimeUtc = DateTime.UtcNow,
                Level = level,
                Category = category ?? "General",
                Message = SecretRedactor.Redact(message ?? "")
            };
            ILogSink[] sinks;
            lock (Gate)
            {
                Ring.AddLast(e);
                while (Ring.Count > RingCapacity) Ring.RemoveFirst();
                Version++;
                sinks = Sinks.ToArray();
            }
            foreach (var s in sinks)
            {
                try { s.Write(e); } catch { /* a failing sink must never break the caller */ }
            }
        }

        public static List<LogEntry> Snapshot()
        {
            lock (Gate) { return new List<LogEntry>(Ring); }
        }

        public static void Clear() { lock (Gate) { Ring.Clear(); Version++; } }
    }

    /// <summary>Removes API keys from any text: registered secrets verbatim, plus well-known key shapes.</summary>
    public static class SecretRedactor
    {
        private static readonly object Gate = new object();
        private static readonly HashSet<string> Known = new HashSet<string>();

        private static readonly Regex Patterns = new Regex(
            @"(sk-or-v1-[A-Za-z0-9]{8,}|sk-ant-[A-Za-z0-9_\-]{8,}|sk-(proj-)?[A-Za-z0-9_\-]{16,}|AIza[0-9A-Za-z_\-]{20,}|(?i:bearer)\s+[A-Za-z0-9._\-]{12,})",
            RegexOptions.Compiled);

        public static void Register(string secret)
        {
            if (string.IsNullOrEmpty(secret) || secret.Length < 6) return;
            lock (Gate) Known.Add(secret);
        }

        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string[] known;
            lock (Gate) { known = new string[Known.Count]; Known.CopyTo(known); }
            foreach (var k in known)
                if (text.IndexOf(k, StringComparison.Ordinal) >= 0) text = text.Replace(k, Mask(k));
            return Patterns.Replace(text, m => Mask(m.Value));
        }

        public static string Mask(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return "";
            if (secret.Length <= 8) return "****";
            return secret.Substring(0, 4) + "…" + secret.Substring(secret.Length - 4) + " (redacted)";
        }
    }

    public interface IClock { double NowSeconds { get; } }

    public sealed class SystemClock : IClock
    {
        private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
        public double NowSeconds { get { return _sw.Elapsed.TotalSeconds; } }
    }
}

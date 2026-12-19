using System;
using System.Collections.Generic;
using System.Reflection;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Util;

namespace Kerbintelligence.Core.Tests
{
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestAttribute : Attribute { }

    public sealed class AssertException : Exception { public AssertException(string m) : base(m) { } }

    public static class Assert
    {
        public static void True(bool c, string msg = "expected true") { if (!c) throw new AssertException(msg); }
        public static void False(bool c, string msg = "expected false") { if (c) throw new AssertException(msg); }
        public static void Equal<T>(T expected, T actual, string msg = "")
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new AssertException("Expected <" + expected + "> but got <" + actual + "> " + msg);
        }
        public static void Contains(string needle, string hay, string msg = "")
        {
            if (hay == null || hay.IndexOf(needle, StringComparison.Ordinal) < 0)
                throw new AssertException("Expected to find '" + needle + "' in '" + Trunc(hay) + "' " + msg);
        }
        public static void NotContains(string needle, string hay, string msg = "")
        {
            if (hay != null && hay.IndexOf(needle, StringComparison.Ordinal) >= 0)
                throw new AssertException("Did not expect '" + needle + "' in '" + Trunc(hay) + "' " + msg);
        }
        private static string Trunc(string s) { return s == null ? "null" : (s.Length > 400 ? s.Substring(0, 400) + "…" : s); }
    }

    /// <summary>Scripted HTTP transport: returns queued responses and records requests.</summary>
    public sealed class FakeTransport : IHttpTransport
    {
        public readonly List<HttpRequestSpec> Requests = new List<HttpRequestSpec>();
        public readonly Queue<HttpResponseSpec> Responses = new Queue<HttpResponseSpec>();
        public bool Hang;
        private sealed class Op : IHttpOperation { public bool Aborted; public void Abort() { Aborted = true; } }

        public void Enqueue(long status, string body) { Responses.Enqueue(new HttpResponseSpec { StatusCode = status, Body = body }); }

        public IHttpOperation Send(HttpRequestSpec request, Action<HttpResponseSpec> onComplete)
        {
            Requests.Add(request);
            if (!Hang)
            {
                var r = Responses.Count > 0 ? Responses.Dequeue() : new HttpResponseSpec { TransportError = "no scripted response" };
                // complete on a different thread to prove marshalling works
                var t = new System.Threading.Thread(() => onComplete(r));
                t.Start();
                t.Join();
            }
            return new Op();
        }
    }

    public sealed class ManualClock : IClock
    {
        public double Now;
        public double NowSeconds { get { return Now; } }
    }

    public sealed class CaptureSink : ILogSink
    {
        public readonly List<string> Lines = new List<string>();
        public void Write(LogEntry e) { lock (Lines) Lines.Add(e.ToString()); }
    }

    public static class Program
    {
        public static int Main()
        {
            Log.MinimumLevel = LogLevel.Debug;
            int pass = 0, fail = 0;
            foreach (var type in typeof(Program).Assembly.GetTypes())
            {
                foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.GetCustomAttributes(typeof(TestAttribute), false).Length == 0) continue;
                    try
                    {
                        m.Invoke(null, null);
                        pass++;
                        Console.WriteLine("PASS " + type.Name + "." + m.Name);
                    }
                    catch (TargetInvocationException e)
                    {
                        fail++;
                        Console.WriteLine("FAIL " + type.Name + "." + m.Name + ": " + e.InnerException.Message + (e.InnerException is AssertException ? "" : "\n" + e.InnerException.StackTrace));
                        if (!(e.InnerException is AssertException)) Console.WriteLine(e.InnerException.StackTrace);
                    }
                }
            }
            Console.WriteLine();
            Console.WriteLine(pass + " passed, " + fail + " failed");
            return fail == 0 ? 0 : 1;
        }
    }
}

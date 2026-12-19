using System;
using System.Collections.Generic;
using System.Text;
using Kerbintelligence.Core.Llm;
using Kerbintelligence.Core.Util;
using UnityEngine.Networking;

namespace Kerbintelligence.Net
{
    /// <summary>
    /// IHttpTransport over UnityWebRequest. Requests are started and polled on the main thread (Unity requirement);
    /// the network I/O itself runs inside Unity's native layer, so frames never block.
    /// </summary>
    public sealed class UnityWebRequestTransport : IHttpTransport
    {
        private sealed class Op : IHttpOperation
        {
            public UnityWebRequest Request;
            public Action<HttpResponseSpec> Callback;
            public bool Aborted;
            public void Abort()
            {
                if (Aborted) return;
                Aborted = true;
                try { if (Request != null) Request.Abort(); } catch { }
            }
        }

        private readonly List<Op> _ops = new List<Op>();

        public IHttpOperation Send(HttpRequestSpec spec, Action<HttpResponseSpec> onComplete)
        {
            var req = new UnityWebRequest(spec.Url, spec.Method);
            req.downloadHandler = new DownloadHandlerBuffer();
            if (spec.Body != null)
            {
                var up = new UploadHandlerRaw(Encoding.UTF8.GetBytes(spec.Body));
                string ct;
                up.contentType = spec.Headers.TryGetValue("Content-Type", out ct) ? ct : "application/json";
                req.uploadHandler = up;
            }
            foreach (var h in spec.Headers)
            {
                if (h.Key == "Content-Type" && spec.Body != null) continue;
                req.SetRequestHeader(h.Key, h.Value);
            }
            req.timeout = Math.Max(1, spec.TimeoutSeconds);
            var op = new Op { Request = req, Callback = onComplete };
            _ops.Add(op);
            req.SendWebRequest();
            return op;
        }

        /// <summary>Call every frame from the main thread.</summary>
        public void Poll()
        {
            for (int i = _ops.Count - 1; i >= 0; i--)
            {
                var op = _ops[i];
                var req = op.Request;
                if (!req.isDone && !op.Aborted) continue;
                _ops.RemoveAt(i);

                var resp = new HttpResponseSpec();
                try
                {
                    resp.StatusCode = req.responseCode;
                    try { resp.Body = req.downloadHandler != null ? (req.downloadHandler.text ?? "") : ""; } catch { resp.Body = ""; }
                    var headers = req.GetResponseHeaders();
                    if (headers != null) foreach (var kv in headers) resp.Headers[kv.Key] = kv.Value;
                    if (op.Aborted)
                    {
                        resp.TransportError = "Aborted";
                        resp.StatusCode = 0;
                    }
                    else if (req.isNetworkError)
                    {
                        resp.TransportError = string.IsNullOrEmpty(req.error) ? "Network error" : req.error;
                        resp.TimedOut = resp.TransportError.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        resp.TransportError.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0;
                        resp.StatusCode = 0;
                    }
                }
                catch (Exception e)
                {
                    resp.TransportError = "Transport failure: " + e.Message;
                    resp.StatusCode = 0;
                }
                finally
                {
                    try { req.Dispose(); } catch { }
                }

                try { op.Callback(resp); }
                catch (Exception e) { Log.Error("HTTP", "Response callback threw: " + e); }
            }
        }

        public void AbortAll()
        {
            foreach (var op in _ops) op.Abort();
            Poll();
        }

        public int ActiveCount { get { return _ops.Count; } }
    }
}

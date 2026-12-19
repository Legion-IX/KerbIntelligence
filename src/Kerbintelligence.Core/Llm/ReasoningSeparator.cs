using System;
using System.Text;

namespace Kerbintelligence.Core.Llm
{
    /// <summary>
    /// Separates final answer text from inline reasoning that some models/servers put inside the content
    /// (e.g. DeepSeek-R1 / Qwen / gpt-oss through LM Studio or Ollama emit &lt;think&gt;…&lt;/think&gt;).
    /// </summary>
    public static class ReasoningSeparator
    {
        private static readonly string[] TagNames = { "think", "thinking", "reasoning", "thought" };

        public struct Split
        {
            public string Final;
            public string Reasoning;
        }

        public static Split SplitContent(string content)
        {
            var result = new Split { Final = "", Reasoning = "" };
            if (string.IsNullOrEmpty(content)) return result;

            var reasoning = new StringBuilder();
            string text = content;

            foreach (var tag in TagNames)
            {
                string open = "<" + tag + ">";
                string close = "</" + tag + ">";

                // Closing tag without an opening tag: some templates inject the opening tag into the prompt,
                // so the completion starts mid-thought. Everything before the close tag is reasoning.
                int firstClose = IndexOfCI(text, close, 0);
                int firstOpen = IndexOfCI(text, open, 0);
                if (firstClose >= 0 && (firstOpen < 0 || firstOpen > firstClose))
                {
                    reasoning.Append(text.Substring(0, firstClose)).Append('\n');
                    text = text.Substring(firstClose + close.Length);
                }

                while (true)
                {
                    int o = IndexOfCI(text, open, 0);
                    if (o < 0) break;
                    int c = IndexOfCI(text, close, o + open.Length);
                    if (c < 0)
                    {
                        // Unterminated: the model ran out of tokens while thinking. No final text after this point.
                        reasoning.Append(text.Substring(o + open.Length)).Append('\n');
                        text = text.Substring(0, o);
                        break;
                    }
                    reasoning.Append(text.Substring(o + open.Length, c - o - open.Length)).Append('\n');
                    text = text.Substring(0, o) + text.Substring(c + close.Length);
                }
            }

            result.Final = text.Trim();
            result.Reasoning = reasoning.ToString().Trim();
            return result;
        }

        private static int IndexOfCI(string s, string value, int start)
        {
            return s.IndexOf(value, start, StringComparison.OrdinalIgnoreCase);
        }
    }
}

using System.Text;
using System.Text.RegularExpressions;

namespace Kerbintelligence.Core.Util
{
    /// <summary>
    /// Converts the small Markdown subset models commonly emit into Unity IMGUI rich text:
    /// **bold**, *italic* / _italic_, `code`, # headings, - / * / 1. lists, and drops code fences.
    /// Literal angle brackets are neutralised first so model text can never inject rich-text tags.
    /// </summary>
    public static class Markdown
    {
        private static readonly Regex Bold = new Regex(@"\*\*(.+?)\*\*", RegexOptions.Compiled);
        private static readonly Regex Bold2 = new Regex(@"__(.+?)__", RegexOptions.Compiled);
        private static readonly Regex Italic = new Regex(@"(?<![\*\w])\*(?!\s)(.+?)(?<!\s)\*(?![\*\w])", RegexOptions.Compiled);
        private static readonly Regex Italic2 = new Regex(@"(?<![_\w])_(?!\s)(.+?)(?<!\s)_(?![_\w])", RegexOptions.Compiled);
        private static readonly Regex Code = new Regex(@"`([^`]+)`", RegexOptions.Compiled);
        private static readonly Regex Heading = new Regex(@"^\s{0,3}(#{1,6})\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex Bullet = new Regex(@"^(\s*)[-*+]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex Numbered = new Regex(@"^(\s*)(\d+)[.)]\s+(.*)$", RegexOptions.Compiled);

        public static string ToRichText(string md, int baseFontSize = 14)
        {
            if (string.IsNullOrEmpty(md)) return "";
            md = md.Replace("\r", "").Replace("<", "‹").Replace(">", "›");
            var sb = new StringBuilder(md.Length + 32);
            bool inFence = false;
            foreach (var raw in md.Split('\n'))
            {
                string line = raw;
                if (line.TrimStart().StartsWith("```")) { inFence = !inFence; continue; }
                if (inFence) { sb.Append(line).Append('\n'); continue; }
                var h = Heading.Match(line);
                if (h.Success)
                {
                    int size = baseFontSize + (h.Groups[1].Length <= 2 ? 3 : 1);
                    sb.Append("<size=").Append(size).Append("><b>").Append(Inline(h.Groups[2].Value)).Append("</b></size>\n");
                    continue;
                }
                var b = Bullet.Match(line);
                if (b.Success && !line.TrimStart().StartsWith("**"))
                {
                    sb.Append(b.Groups[1].Value).Append("  • ").Append(Inline(b.Groups[2].Value)).Append('\n');
                    continue;
                }
                var n = Numbered.Match(line);
                if (n.Success)
                {
                    sb.Append(n.Groups[1].Value).Append("  ").Append(n.Groups[2].Value).Append(". ").Append(Inline(n.Groups[3].Value)).Append('\n');
                    continue;
                }
                sb.Append(Inline(line)).Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        private static string Inline(string s)
        {
            s = Code.Replace(s, "<i>$1</i>");
            s = Bold.Replace(s, "<b>$1</b>");
            s = Bold2.Replace(s, "<b>$1</b>");
            s = Italic.Replace(s, "<i>$1</i>");
            s = Italic2.Replace(s, "<i>$1</i>");
            return s;
        }

        /// <summary>Plain text for clipboard copies: Markdown markers removed.</summary>
        public static string ToPlain(string md)
        {
            if (string.IsNullOrEmpty(md)) return "";
            string s = Bold.Replace(md, "$1");
            s = Bold2.Replace(s, "$1");
            s = Code.Replace(s, "$1");
            return s;
        }
    }
}

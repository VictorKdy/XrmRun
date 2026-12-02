using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace XrmRun.Core
{
    /// <summary>What a log link opens.</summary>
    public enum LogLinkKind
    {
        /// <summary>An http or https URL, such as a record link.</summary>
        Url,
        /// <summary>A path relative to the repo root, such as <c>out/accounts.csv</c>.</summary>
        RepoPath
    }

    /// <summary>A clickable part of a log line: where it starts, how long it is, and what it opens.</summary>
    public sealed class LogLink
    {
        public LogLink(int start, int length, LogLinkKind kind)
        {
            Start = start;
            Length = length;
            Kind = kind;
        }

        public int Start { get; }
        public int Length { get; }
        public LogLinkKind Kind { get; }
    }

    /// <summary>
    /// Finds the parts of a log line the log pane may make clickable (spec 10.8): http and https URLs, and what looks like a
    /// repo-relative path (folders optional, a file name with an extension, no space, no <c>..</c>). Full paths are not repo
    /// paths. Many candidates are ordinary words (<c>ctx.Log</c>): the caller links only the paths that exist.
    /// </summary>
    public static class LogLinks
    {
        static readonly Regex Url = new Regex(@"https?://[^\s<>""'()]+", RegexOptions.CultureInvariant);
        static readonly Regex RepoPath = new Regex(@"(?<![\w.:/\\@-])(?:[\w.-]+[/\\])*[\w.-]*\.[A-Za-z]\w{0,7}(?![\w/\\])", RegexOptions.CultureInvariant);
        static readonly char[] TrailingPunctuation = { '.', ',', ';', ':', '!', '?' };

        public static IReadOnlyList<LogLink> Find(string line)
        {
            var links = new List<LogLink>();
            if (string.IsNullOrEmpty(line)) return links;
            foreach (Match url in Url.Matches(line))
                links.Add(new LogLink(url.Index, url.Value.TrimEnd(TrailingPunctuation).Length, LogLinkKind.Url));
            foreach (Match path in RepoPath.Matches(line))
            {
                var segments = path.Value.Split('/', '\\');
                if (segments.Contains("..") || links.Any(l => path.Index < l.Start + l.Length && l.Start < path.Index + path.Length)) continue;
                links.Add(new LogLink(path.Index, path.Length, LogLinkKind.RepoPath));
            }
            return links.OrderBy(l => l.Start).ToList();
        }
    }
}

using System.Collections.Generic;
using System.IO;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>What a click on a log link opens.</summary>
    public enum LinkOpens
    {
        /// <summary>A folder, in Explorer.</summary>
        Folder,
        /// <summary>A file, selected in Explorer.</summary>
        File,
        /// <summary>An http or https URL (a record link), in the browser.</summary>
        Url
    }

    /// <summary>A clickable part of a log line (spec 10.8): where it is in the line and what it opens.</summary>
    public sealed class LogLinkTarget
    {
        public LogLinkTarget(int start, int length, LinkOpens opens, string target)
        {
            Start = start;
            Length = length;
            Opens = opens;
            Target = target;
        }

        public int Start { get; }
        public int Length { get; }
        public LinkOpens Opens { get; }
        /// <summary>The URL, or the full path of the file or folder.</summary>
        public string Target { get; }

        /// <summary>The URLs of <paramref name="line"/>, and its repo paths that exist under the repo root (junctions resolved).</summary>
        internal static IReadOnlyList<LogLinkTarget> Find(string repoRoot, string line)
        {
            var links = new List<LogLinkTarget>();
            foreach (var found in LogLinks.Find(line))
            {
                var part = line.Substring(found.Start, found.Length);
                if (found.Kind == LogLinkKind.Url)
                {
                    links.Add(new LogLinkTarget(found.Start, found.Length, LinkOpens.Url, part));
                    continue;
                }
                var target = RepoPaths.Existing(repoRoot, part);
                if (target != null) links.Add(new LogLinkTarget(found.Start, found.Length, Directory.Exists(target) ? LinkOpens.Folder : LinkOpens.File, target));
            }
            return links;
        }
    }
}

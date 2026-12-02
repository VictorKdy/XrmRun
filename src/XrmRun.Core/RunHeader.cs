namespace XrmRun.Core
{
    /// <summary>The first log line of every run: <c>Run &lt;runId&gt; → &lt;run folder&gt;</c> (spec 9).</summary>
    public static class RunHeader
    {
        const string Prefix = "Run ";
        const string Arrow = " → ";

        public static string Format(string runId, string runFolder) => Prefix + runId + Arrow + runFolder;

        /// <summary>The run folder a header line names, or null when the line is not a header.</summary>
        public static string FolderOf(string line)
        {
            if (line == null || !line.StartsWith(Prefix, System.StringComparison.Ordinal)) return null;
            var arrow = line.IndexOf(Arrow, Prefix.Length, System.StringComparison.Ordinal);
            if (arrow < 0) return null;
            var folder = line.Substring(arrow + Arrow.Length);
            return folder.Length == 0 ? null : folder;
        }
    }
}

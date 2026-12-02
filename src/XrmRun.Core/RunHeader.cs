namespace XrmRun.Core
{
    /// <summary>
    /// The first log line of every run: <c>Run &lt;runId&gt; → &lt;run folder&gt;</c>, or <c>Run &lt;runId&gt; · scenario &lt;name&gt; →
    /// &lt;run folder&gt;</c> for a run of a scenario (spec 4.6, 9).
    /// </summary>
    public static class RunHeader
    {
        const string Prefix = "Run ";
        const string Arrow = " → ";
        const string ScenarioPart = " · scenario ";

        /// <param name="scenario">The scenario the run takes; null for the file's own values.</param>
        public static string Format(string runId, string runFolder, string scenario = null) =>
            Prefix + runId + (scenario == null ? "" : ScenarioPart + scenario) + Arrow + runFolder;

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

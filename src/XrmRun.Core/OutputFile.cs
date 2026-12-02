namespace XrmRun.Core
{
    /// <summary>One output file (glossary) of a run, as run.json <c>files</c> lists it (spec 8.4).</summary>
    public sealed class OutputFile
    {
        public OutputFile(string path, char? separator)
        {
            Path = path;
            Separator = separator;
        }

        /// <summary>The file's path, repo-relative with forward slashes.</summary>
        public string Path { get; }

        /// <summary>The separator of a CSV written by ctx.Csv, so a reader splits it right; null for any other file.</summary>
        public char? Separator { get; }
    }
}

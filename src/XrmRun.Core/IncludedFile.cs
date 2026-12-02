namespace XrmRun.Core
{
    /// <summary>
    /// One included file of a run or a validate (spec 4.2, ADR-0007): its path as the script's <c>// @include</c> line names it,
    /// relative to the scripts folder with forward slashes, and the sha256 of the bytes compiled. Listed in run.json <c>includes</c>.
    /// </summary>
    public sealed class IncludedFile
    {
        public IncludedFile(string path, string sha256)
        {
            Path = path;
            Sha256 = sha256;
        }

        /// <summary><c>helpers/Finders.cs</c>; the run folder keeps its copy at <c>included/helpers/Finders.cs</c>.</summary>
        public string Path { get; }
        /// <summary>Lowercase hex.</summary>
        public string Sha256 { get; }
    }
}

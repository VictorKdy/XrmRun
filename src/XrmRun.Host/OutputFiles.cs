using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// Writes the files a script asks for (spec 5: ctx.Csv, Json, SaveFile, DownloadFileColumn) under the repo root, and keeps
    /// their list for run.json <c>files</c> (spec 8.4).
    /// </summary>
    sealed class OutputFiles
    {
        readonly string _repoRoot;
        readonly object _gate = new object();
        readonly List<OutputFile> _files = new List<OutputFile>();

        /// <param name="csvSeparator">The separator ctx.Csv writes, from the user's settings.</param>
        public OutputFiles(string repoRoot, char csvSeparator)
        {
            _repoRoot = repoRoot;
            CsvSeparator = csvSeparator;
        }

        public char CsvSeparator { get; }

        /// <summary>The files written so far, repo-relative with forward slashes, each once, in the order first written.</summary>
        public IReadOnlyList<OutputFile> Files
        {
            get { lock (_gate) return _files.ToList(); }
        }

        /// <summary>
        /// Writes the file at <paramref name="path"/> (relative to the repo root) with what <paramref name="write"/> puts in the
        /// stream. The content goes to a temporary file beside it first, so a failure part-way (an exception in
        /// <paramref name="write"/>, a full disk, a Force stop) leaves the file as it was and lists nothing.
        /// </summary>
        /// <param name="isCsv">True for ctx.Csv: run.json then lists the file with <see cref="CsvSeparator"/>.</param>
        /// <returns>The file's repo-relative path, as listed in run.json.</returns>
        /// <exception cref="ArgumentException">The path is outside the repo root or inside .xrmrun or .git (<see cref="RepoPaths.Resolve"/>).</exception>
        public string Write(string api, string path, Action<Stream> write, bool isCsv = false)
        {
            var full = RepoPaths.Resolve(_repoRoot, api, path, out var listed);
            var folder = Path.GetDirectoryName(full);
            Directory.CreateDirectory(folder);
            var temp = Path.Combine(folder, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) write(stream);
                // A Force stop never falls between the file taking its place and its line in run.json.
                Uninterruptible.Run(() =>
                {
                    if (File.Exists(full)) File.Replace(temp, full, null, ignoreMetadataErrors: true);
                    else File.Move(temp, full);
                    // Windows paths ignore case: Out/A.csv and out/a.csv are one file. The last write says what the file holds now.
                    lock (_gate)
                    {
                        var index = _files.FindIndex(f => string.Equals(f.Path, listed, StringComparison.OrdinalIgnoreCase));
                        var file = new OutputFile(index < 0 ? listed : _files[index].Path, isCsv ? CsvSeparator : (char?)null);
                        if (index < 0) _files.Add(file);
                        else _files[index] = file;
                    }
                });
                return listed;
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}

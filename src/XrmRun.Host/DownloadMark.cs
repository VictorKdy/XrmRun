using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace XrmRun.Host
{
    /// <summary>
    /// Spec 8.3: the download mark (the <c>Zone.Identifier</c> stream Windows adds to a file that came from the internet, such as one
    /// unzipped from a downloaded package). Under the RemoteSigned policy, which the agent snippet's command sets
    /// for its own process, PowerShell refuses a marked unsigned script, so XrmRun removes the mark from the files of its own cli folder. Only the stream
    /// is deleted, never the file, and only on files that carry it.
    /// </summary>
    static class DownloadMark
    {
        public const string Stream = "Zone.Identifier";

        /// <summary>
        /// Removes the mark from every file under <paramref name="folder"/> (sub-folders included). Returns the files it was removed
        /// from and, for each one it could not remove, the file and why. A missing folder gives two empty lists.
        /// </summary>
        public static DownloadMarkResult RemoveUnder(string folder)
        {
            var removed = new List<string>();
            var failed = new List<string>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return new DownloadMarkResult(removed, failed);
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                failed.Add(folder + ": " + e.Message);
                return new DownloadMarkResult(removed, failed);
            }
            try
            {
                foreach (var file in files)
                {
                    if (DeleteFile(file + ":" + Stream)) { removed.Add(file); continue; }
                    var error = Marshal.GetLastWin32Error();
                    if (error != ErrorFileNotFound && error != ErrorPathNotFound) failed.Add(file + ": " + new Win32Exception(error).Message);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { failed.Add(folder + ": " + e.Message); }
            return new DownloadMarkResult(removed, failed);
        }

        /// <summary>True when the file carries the mark.</summary>
        public static bool Has(string file) => GetFileAttributes(file + ":" + Stream) != InvalidFileAttributes;

        const int ErrorFileNotFound = 2, ErrorPathNotFound = 3;
        const uint InvalidFileAttributes = 0xFFFFFFFF;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "DeleteFileW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DeleteFile(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesW")]
        static extern uint GetFileAttributes(string path);
    }

    /// <summary>What <see cref="ScriptHost.RemoveDownloadMarks"/> did: the files it removed the mark from, and those it could not, with why.</summary>
    public sealed class DownloadMarkResult
    {
        internal DownloadMarkResult(IReadOnlyList<string> removed, IReadOnlyList<string> failed)
        {
            Removed = removed;
            Failed = failed;
        }

        public IReadOnlyList<string> Removed { get; }

        /// <summary>One line per file: its path, then why the mark stayed.</summary>
        public IReadOnlyList<string> Failed { get; }
    }
}

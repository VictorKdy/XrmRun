using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace XrmRun.Host
{
    /// <summary>
    /// Resolves a path a script gives (spec 5: relative to the repo root) to a file under the repo root, outside the folders
    /// XrmRun keeps for itself. Junctions and symbolic links are followed: what counts is where the file really lands.
    /// </summary>
    static class RepoPaths
    {
        /// <summary>The folders under the repo root no script writes to: the run root's folder, and git's.</summary>
        static readonly string[] Reserved = { ".xrmrun", ".git" };

        /// <summary>The full path of the file <paramref name="path"/> names, with every junction and link resolved.</summary>
        /// <exception cref="ArgumentException">The path is not valid, is outside the repo root or inside a reserved folder; the message says which, prefixed with <paramref name="api"/>.</exception>
        /// <param name="relative">The file's path relative to the repo root, with forward slashes, as run.json lists it.</param>
        /// <remarks>
        /// A junction created between this check and the write is not seen: scripts are full-trust code (spec 12), so the check
        /// stops mistakes and shortcuts, not a hostile script.
        /// </remarks>
        public static string Resolve(string repoRoot, string api, string path, out string relative)
        {
            Exception Refused(string reason) => new ArgumentException(api + ": \"" + path + "\" " + reason + ".");

            // CON, NUL, COM1.txt... name a device, not a file, in any folder (and Windows may turn the path into \\.\NUL).
            if (path != null && path.Split('/', '\\').Any(IsDeviceName)) throw Refused("names a Windows device, not a file");
            string full;
            try
            {
                if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("empty");
                full = Path.GetFullPath(Path.Combine(repoRoot, path));
            }
            catch (Exception invalid) when (invalid is ArgumentException || invalid is NotSupportedException || invalid is PathTooLongException)
            {
                throw Refused("is not a valid file path");
            }
            var root = Root(repoRoot);
            if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), root, StringComparison.OrdinalIgnoreCase)) throw Refused("is not a valid file path");
            if (!IsUnder(full, root)) throw Refused("is outside the repo root (" + root + ")");
            // As it really lands too: a junction in the repo can point anywhere.
            string realRoot, real;
            try
            {
                realRoot = RealPath(root);
                real = RealPath(full);
            }
            catch (IOException unreadable)
            {
                throw Refused("can't be checked: " + unreadable.Message);
            }
            if (!IsUnder(real, realRoot)) throw Refused("is outside the repo root (" + root + ")");
            relative = real.Substring(realRoot.Length + 1);
            var first = relative.Split(Path.DirectorySeparatorChar)[0];
            foreach (var reserved in Reserved)
                if (string.Equals(first, reserved, StringComparison.OrdinalIgnoreCase)) throw Refused("is inside " + reserved + ", which XrmRun keeps for itself");
            relative = relative.Replace('\\', '/');
            return real;
        }

        /// <summary>
        /// The full path of the run root (spec 9): <paramref name="runRoot"/>, Layer A's setting, or <c>&lt;repo root&gt;/.xrmrun/runs</c>
        /// when it is empty. A relative path stays inside the repo root (as it really lands, junctions followed); a full path may be
        /// anywhere the user chose. Either way never the repo root itself, nor inside .git.
        /// </summary>
        /// <exception cref="ArgumentException">The run root can't be used; the message says why and where to change it.</exception>
        public static string RunRoot(string repoRoot, string runRoot)
        {
            var root = Root(repoRoot);
            if (string.IsNullOrWhiteSpace(runRoot)) return Path.Combine(root, ".xrmrun", "runs");
            Exception Refused(string reason) => new ArgumentException("Run root \"" + runRoot + "\" " + reason + ". Change it in the Policy tab.");

            if (runRoot.Split('/', '\\').Any(IsDeviceName)) throw Refused("names a Windows device, not a folder");
            // C:runs and \runs depend on the current folder or drive: neither relative to the repo nor a full path.
            if (Path.IsPathRooted(runRoot) && !IsFullPath(runRoot)) throw Refused("is neither relative to the repo nor a full path (like D:\\runs)");
            string full, realRoot, real;
            try
            {
                full = Path.GetFullPath(Path.Combine(root, runRoot)).TrimEnd(Path.DirectorySeparatorChar);
                realRoot = RealPath(root);
                real = RealPath(full);
            }
            catch (Exception invalid) when (invalid is ArgumentException || invalid is NotSupportedException || invalid is PathTooLongException)
            {
                throw Refused("is not a valid folder path");
            }
            catch (IOException unreadable)
            {
                throw Refused("can't be checked: " + unreadable.Message);
            }
            if (string.Equals(real, realRoot, StringComparison.OrdinalIgnoreCase)) throw Refused("is the repo root itself");
            if (IsUnder(real, realRoot))
            {
                if (string.Equals(real.Substring(realRoot.Length + 1).Split(Path.DirectorySeparatorChar)[0], ".git", StringComparison.OrdinalIgnoreCase))
                    throw Refused("is inside .git");
            }
            else if (!Path.IsPathRooted(runRoot)) throw Refused("is outside the repo root (" + root + ")");
            return full;
        }

        /// <summary>
        /// The full path of the file or folder <paramref name="path"/> names under the repo root, or null when it is outside it
        /// (as written or through a junction), not valid or not there.
        /// </summary>
        public static string Existing(string repoRoot, string path)
        {
            if (string.IsNullOrEmpty(repoRoot) || string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var root = Root(repoRoot);
                var full = Path.GetFullPath(Path.Combine(root, path));
                if (!IsUnder(full, root) || !(File.Exists(full) || Directory.Exists(full))) return null;
                return IsUnder(RealPath(full), RealPath(root)) ? full : null;
            }
            catch (Exception invalid) when (invalid is ArgumentException || invalid is NotSupportedException || invalid is IOException)
            {
                return null;
            }
        }

        /// <summary>
        /// A path under the repo root as run.json writes it: repo-relative with forward slashes; any other path stays full. Null
        /// stays null.
        /// </summary>
        public static string ForRunJson(string repoRoot, string path)
        {
            if (path == null) return null;
            var full = Path.GetFullPath(path);
            if (string.IsNullOrEmpty(repoRoot)) return full;
            var root = Root(repoRoot) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full.Substring(root.Length).Replace('\\', '/') : full;
        }

        // D:\x, D:/x or \\server\share\x.
        static bool IsFullPath(string path) =>
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
            || (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'));

        static string Root(string repoRoot) => Path.GetFullPath(repoRoot).TrimEnd(Path.DirectorySeparatorChar);

        static readonly string[] Devices = { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" };

        internal static bool IsDeviceName(string segment)
        {
            var name = segment.Split('.')[0].TrimEnd(' ');
            if (Devices.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
            return name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                && name[3] >= '1' && name[3] <= '9';
        }

        internal static bool IsUnder(string path, string root) => path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        // The path with its deepest existing part replaced by what Windows really opens (junctions, links and 8.3 names resolved);
        // the parts that don't exist yet can't be links.
        internal static string RealPath(string full)
        {
            var existing = full;
            var rest = string.Empty;
            while (!File.Exists(existing) && !Directory.Exists(existing))
            {
                var parent = Path.GetDirectoryName(existing);
                if (parent == null) return full;
                rest = Path.Combine(Path.GetFileName(existing), rest);
                existing = parent;
            }
            var resolved = FinalPath(existing);
            return rest.Length == 0 ? resolved : Path.Combine(resolved, rest).TrimEnd(Path.DirectorySeparatorChar);
        }

        static string FinalPath(string path)
        {
            using (var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new IOException("XrmRun can't check where \"" + path + "\" leads: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
                var buffer = new System.Text.StringBuilder(1024);
                var length = GetFinalPathNameByHandle(handle, buffer, buffer.Capacity, 0);
                if (length > buffer.Capacity)
                {
                    buffer.Capacity = (int)length;
                    length = GetFinalPathNameByHandle(handle, buffer, buffer.Capacity, 0);
                }
                if (length == 0) throw new IOException("XrmRun can't check where \"" + path + "\" leads: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
                var final = buffer.ToString();
                if (final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + final.Substring(8);
                return final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final.Substring(4) : final;
            }
        }

        // Opens a folder too.
        const int BackupSemantics = 0x02000000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, int access, FileShare share, IntPtr security, FileMode mode, int flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, System.Text.StringBuilder path, int length, int flags);
    }
}

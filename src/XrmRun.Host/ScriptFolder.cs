using System;
using System.Collections.Generic;
using System.IO;
using XrmRun.Core;

namespace XrmRun.Host
{
    // Spec 10.3: the scripts under the scripts root, for the Explorer. Hidden folders are never entered (a repo's .git or a run root
    // with thousands of run folders stays unread), nor are junctions and links (no loop, no folder outside the repo), nor a folder
    // that can't be read.
    static class ScriptFolder
    {
        public static ScriptTree Read(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
            var files = new List<string>();
            Walk(new DirectoryInfo(folder), string.Empty, files);
            return ScriptTree.Build(files);
        }

        static void Walk(DirectoryInfo folder, string prefix, List<string> files)
        {
            FileSystemInfo[] entries;
            try { entries = folder.GetFileSystemInfos(); }
            catch (Exception unreadable) when (unreadable is IOException || unreadable is UnauthorizedAccessException) { return; }
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo sub)
                {
                    if (ScriptTree.IsHidden(sub.Name) || (sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    Walk(sub, prefix + sub.Name + "\\", files);
                }
                else if (entry.Name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) files.Add(prefix + entry.Name);
            }
        }
    }
}

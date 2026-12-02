using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>A folder or a script of the Explorer's tree (spec 10.3).</summary>
    public sealed class ScriptTreeNode
    {
        internal ScriptTreeNode(string name, string path, bool isFolder, IReadOnlyList<ScriptTreeNode> children)
        {
            Name = name;
            Path = path;
            IsFolder = isFolder;
            Children = children;
        }

        /// <summary>The folder's or the file's name.</summary>
        public string Name { get; }
        /// <summary>Its path from the scripts root, with backslashes (<c>migrations\MigrateAccounts.cs</c>).</summary>
        public string Path { get; }
        public bool IsFolder { get; }
        /// <summary>A folder's subfolders, then its scripts, each sorted by name; empty for a script.</summary>
        public IReadOnlyList<ScriptTreeNode> Children { get; }
    }

    /// <summary>
    /// The Explorer's tree of the scripts root (spec 10.3): the <c>.cs</c> files under it, by folder, folders first, then files, each
    /// sorted by name. Folders named <c>.git</c>, <c>.xrmrun</c>, <c>bin</c> or <c>obj</c> are hidden with all they hold, and a folder
    /// shows only when it holds a script. Search keeps the scripts whose file name contains the text.
    /// </summary>
    public sealed class ScriptTree
    {
        /// <summary>The folders the Explorer hides, whatever their case.</summary>
        public static readonly IReadOnlyList<string> HiddenFolders = new[] { ".git", ".xrmrun", "bin", "obj" };

        static readonly char[] Separators = { '\\', '/' };

        ScriptTree(IReadOnlyList<ScriptTreeNode> roots)
        {
            Roots = roots;
            FileCount = Count(roots);
        }

        /// <summary>The scripts root's subfolders, then its scripts.</summary>
        public IReadOnlyList<ScriptTreeNode> Roots { get; }

        /// <summary>How many scripts the tree holds.</summary>
        public int FileCount { get; }

        /// <summary>True for a folder name the Explorer hides.</summary>
        public static bool IsHidden(string folderName) => HiddenFolders.Contains(folderName, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// True when a file or folder added, removed or renamed at this path (from the scripts root) may change the tree: anything but
        /// what lies in a hidden folder, so the runs writing under <c>.xrmrun</c> never rebuild it.
        /// </summary>
        public static bool Concerns(string relativePath) => !(relativePath ?? string.Empty).Split(Separators, StringSplitOptions.RemoveEmptyEntries).Any(IsHidden);

        /// <summary>The tree of these files, given by their paths from the scripts root (either separator).</summary>
        public static ScriptTree Build(IEnumerable<string> relativeFiles)
        {
            var files = relativeFiles
                .Select(f => f.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
                .Where(parts => parts.Length > 0 && parts[parts.Length - 1].EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !parts.Take(parts.Length - 1).Any(IsHidden))
                .ToList();
            return new ScriptTree(Level(files, 0, string.Empty));
        }

        // The nodes at this depth of these files, which share their first `depth` parts.
        static IReadOnlyList<ScriptTreeNode> Level(IReadOnlyList<string[]> files, int depth, string prefix)
        {
            var folders = files.Where(f => f.Length > depth + 1)
                .GroupBy(f => f[depth], StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ScriptTreeNode(g.Key, prefix + g.Key, true, Level(g.ToList(), depth + 1, prefix + g.Key + "\\")));
            var scripts = files.Where(f => f.Length == depth + 1)
                .Select(f => f[depth])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(n => new ScriptTreeNode(n, prefix + n, false, new ScriptTreeNode[0]));
            return folders.Concat(scripts).ToList();
        }

        /// <summary>
        /// The scripts whose file name contains the text, ignoring case and the spaces around it, with the folders that hold them; the
        /// whole tree for an empty text. Folder names are not searched.
        /// </summary>
        public ScriptTree Filter(string query)
        {
            var text = query?.Trim();
            if (string.IsNullOrEmpty(text)) return this;
            return new ScriptTree(Keep(Roots, text));
        }

        static IReadOnlyList<ScriptTreeNode> Keep(IEnumerable<ScriptTreeNode> nodes, string text)
        {
            var kept = new List<ScriptTreeNode>();
            foreach (var node in nodes)
            {
                if (!node.IsFolder)
                {
                    if (node.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) kept.Add(node);
                    continue;
                }
                var children = Keep(node.Children, text);
                if (children.Count > 0) kept.Add(new ScriptTreeNode(node.Name, node.Path, true, children));
            }
            return kept;
        }

        /// <summary>
        /// Why the Explorer shows no script, or null when it shows some: no repo folder (<paramref name="folder"/> null), a scripts
        /// root that doesn't exist (<paramref name="read"/> null), a folder without scripts, or a search that matches none.
        /// </summary>
        public static string EmptyNote(string folder, ScriptTree read, string query)
        {
            if (folder == null) return "No repo folder yet. Pick one in Settings.";
            if (read == null) return "Folder not found: " + folder;
            if (read.FileCount == 0) return "No script in this folder yet.";
            if (read.Filter(query).FileCount == 0) return "No script matches \"" + query.Trim() + "\".";
            return null;
        }

        static int Count(IEnumerable<ScriptTreeNode> nodes) => nodes.Sum(n => n.IsFolder ? Count(n.Children) : 1);
    }

    /// <summary>
    /// The scripts root (spec 10.3, 11): the folder the Explorer shows, a folder inside the repo saved relative to the repo root, empty
    /// for the repo root itself (the default).
    /// </summary>
    public static class ScriptsRoot
    {
        /// <summary>The folder the setting names; null without a repo root.</summary>
        public static string Resolve(string repoRoot, string setting)
        {
            if (string.IsNullOrEmpty(repoRoot)) return null;
            var root = repoRoot.TrimEnd('\\', '/');
            var relative = (setting ?? string.Empty).Trim().Trim('\\', '/');
            return relative.Length == 0 ? root : System.IO.Path.Combine(root, relative);
        }

        /// <summary>
        /// The setting for a folder picked in the Settings window: its path from the repo root, empty for the repo root. Null, with
        /// why, for a folder outside the repo or inside a folder the Explorer hides.
        /// </summary>
        public static string ToSetting(string repoRoot, string picked, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(repoRoot))
            {
                error = "Pick the repo folder first.";
                return null;
            }
            var root = repoRoot.TrimEnd('\\', '/');
            var folder = (picked ?? string.Empty).TrimEnd('\\', '/');
            string relative;
            if (string.Equals(folder, root, StringComparison.OrdinalIgnoreCase)) relative = string.Empty;
            else if (folder.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) relative = folder.Substring(root.Length + 1);
            else
            {
                error = "Pick a folder inside the repo folder (" + repoRoot + ").";
                return null;
            }
            if (!ScriptTree.Concerns(relative))
            {
                error = "The Explorer hides " + string.Join(", ", ScriptTree.HiddenFolders.Take(ScriptTree.HiddenFolders.Count - 1)) + " and " + ScriptTree.HiddenFolders.Last() + ". Pick another folder.";
                return null;
            }
            return relative;
        }
    }
}

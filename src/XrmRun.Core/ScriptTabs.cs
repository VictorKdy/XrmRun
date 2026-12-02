using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>One script tab as <see cref="ScriptTabs"/> sees it.</summary>
    public sealed class TabEntry
    {
        /// <param name="path">The file the tab shows; null for a buffer never saved.</param>
        /// <param name="connection">The key of the tab's connection.</param>
        /// <param name="running">True while a run (or Reset state) holds the tab.</param>
        /// <param name="untouchedStarter">True for the starter tab as it was made: no file, no edit, never run.</param>
        public TabEntry(string path, string connection, bool running, bool untouchedStarter)
        {
            Path = path;
            Connection = connection;
            Running = running;
            UntouchedStarter = untouchedStarter;
        }

        public string Path { get; }
        public string Connection { get; }
        public bool Running { get; }
        public bool UntouchedStarter { get; }
    }

    public enum TabChoiceKind
    {
        /// <summary>A tab already shows the file.</summary>
        Existing,
        /// <summary>The untouched starter tab takes the file.</summary>
        Starter,
        /// <summary>A new tab opens on the file.</summary>
        New
    }

    /// <summary>Where a file goes: a tab (its index), or a new one; and whether that tab is brought to the front.</summary>
    public sealed class TabChoice
    {
        TabChoice(TabChoiceKind kind, int index, bool bringToFront)
        {
            Kind = kind;
            Index = index;
            BringToFront = bringToFront;
        }

        public TabChoiceKind Kind { get; }
        /// <summary>The tab's index; -1 for a new tab.</summary>
        public int Index { get; }
        public bool BringToFront { get; }

        internal static TabChoice For(IReadOnlyList<TabEntry> tabs, int found, Func<TabEntry, bool> starter, bool bringToFront)
        {
            if (found >= 0) return new TabChoice(TabChoiceKind.Existing, found, bringToFront);
            for (var i = 0; i < tabs.Count; i++)
            {
                if (starter(tabs[i])) return new TabChoice(TabChoiceKind.Starter, i, bringToFront);
            }
            return new TabChoice(TabChoiceKind.New, -1, bringToFront);
        }
    }

    /// <summary>
    /// Spec 8.5, 10.1, 10.4: the script tabs' rules that need no window. A file is open in one tab per connection: opening it again
    /// shows that tab; a bridge run goes to the tab showing its file on the bridge's connection, else to a new one.
    /// </summary>
    public static class ScriptTabs
    {
        /// <summary>True when both paths name the same file (full path, case and <c>..</c> ignored); false when either is null.</summary>
        public static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception failed) when (failed is ArgumentException || failed is NotSupportedException || failed is PathTooLongException) { return false; }
        }

        /// <summary>The first tab showing the file on that connection (any connection when null); -1 when none.</summary>
        public static int IndexOf(IReadOnlyList<TabEntry> tabs, string path, string connection)
        {
            for (var i = 0; i < tabs.Count; i++)
            {
                if ((connection == null || tabs[i].Connection == connection) && SamePath(tabs[i].Path, path)) return i;
            }
            return -1;
        }

        /// <summary>
        /// Spec 10.2, 10.4: a tab moved to <paramref name="connection"/> would show its file twice there. Returns the other tab showing
        /// the file of tab <paramref name="index"/> on that connection, which keeps it; -1 when there is none (or the tab has no file).
        /// </summary>
        public static int OpenElsewhere(IReadOnlyList<TabEntry> tabs, int index, string connection)
        {
            for (var i = 0; i < tabs.Count; i++)
            {
                if (i != index && tabs[i].Connection == connection && SamePath(tabs[i].Path, tabs[index].Path)) return i;
            }
            return -1;
        }

        /// <summary>
        /// Spec 10.4: why tab <paramref name="index"/> can't Save As to <paramref name="path"/> because another tab on its connection
        /// shows that file (the file would be open twice there); null when no other tab does.
        /// </summary>
        public static string RefuseSaveAs(IReadOnlyList<TabEntry> tabs, int index, string path)
        {
            for (var i = 0; i < tabs.Count; i++)
            {
                if (i != index && tabs[i].Connection == tabs[index].Connection && SamePath(tabs[i].Path, path))
                    return Path.GetFileName(path) + " is open in another tab. Close that tab first, or pick another name.";
            }
            return null;
        }

        /// <summary>
        /// The Open button (spec 10.4): the tab showing the file, the shown tab's connection first, else a tab on another connection
        /// (the file is not opened twice); else the untouched starter tab; else a new tab. The tab is brought to the front.
        /// </summary>
        /// <param name="selected">The index of the tab shown; -1 when none.</param>
        public static TabChoice ForOpen(IReadOnlyList<TabEntry> tabs, int selected, string path)
        {
            var connection = selected >= 0 && selected < tabs.Count ? tabs[selected].Connection : null;
            var found = IndexOf(tabs, path, connection);
            if (found < 0) found = IndexOf(tabs, path, null);
            return TabChoice.For(tabs, found, t => t.UntouchedStarter, true);
        }

        /// <summary>
        /// A bridge run (spec 8.5): the tab showing the file on the bridge's connection, even while it runs (the request then waits
        /// for it); else the untouched starter tab of that connection; else a new tab. The tab is brought to the front unless the tab
        /// shown is another one with a run of its own in progress.
        /// </summary>
        public static TabChoice ForBridgeRun(IReadOnlyList<TabEntry> tabs, int selected, string path, string connection)
        {
            var found = IndexOf(tabs, path, connection);
            var shownRunning = selected >= 0 && selected < tabs.Count && selected != found && tabs[selected].Running;
            return TabChoice.For(tabs, found, t => t.UntouchedStarter && t.Connection == connection, !shownRunning);
        }

        /// <summary>
        /// The question asked once when the tool closes with tabs holding unsaved edits (spec 10.4): each tab by its file name, Untitled
        /// for a buffer never saved (null), which Save all then asks a file for.
        /// </summary>
        public static string UnsavedOnClose(IReadOnlyList<string> files)
        {
            var names = files.Select(f => f == null ? "Untitled" : Path.GetFileName(f));
            return "These tabs have unsaved edits:\n\n" + string.Join("\n", names) + "\n\nSave them before XrmRun closes?"
                + (files.Any(f => f == null) ? " Save all asks where to save Untitled." : "");
        }

        /// <summary>
        /// The files a new session reopens (spec 10.4): those saved by the last one that still exist, once each, in their order; no
        /// buffer never saved, no relative path.
        /// </summary>
        public static IReadOnlyList<string> SessionToRestore(IEnumerable<string> saved, Func<string, bool> exists)
        {
            var files = new List<string>();
            foreach (var path in saved ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || files.Any(f => SamePath(f, path)) || !exists(path)) continue;
                files.Add(path);
            }
            return files;
        }
    }
}

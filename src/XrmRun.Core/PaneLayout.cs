using System;

namespace XrmRun.Core
{
    /// <summary>The panes around the editor that a splitter resizes and folds (spec 10.1).</summary>
    public enum ResizablePane { Explorer, SidePane, Log }

    /// <summary>
    /// Spec 10.1: the size and fold state of the Explorer, the side pane and the log, one for every script tab, kept with the user's
    /// settings (spec 11). Sizes are in pixels at 100 % scaling (96 DPI); the tool scales them to the screen. A splitter dragged past
    /// half a pane's minimum folds the pane, and dragged back out unfolds it; a folded pane keeps its open size, so unfolding brings it
    /// back. The editor keeps at least <see cref="EditorMinWidth"/> x <see cref="EditorMinHeight"/>: the room a pane may take,
    /// <c>max</c> below, is what the window leaves it beside that. A size that no longer fits is shown smaller, never refused, and
    /// comes back when the window grows. Plain public properties, so XmlSerializer saves it with <see cref="XrmRunSettings"/>.
    /// </summary>
    public sealed class PaneLayout
    {
        public const int EditorMinWidth = 300, EditorMinHeight = 120;

        /// <summary>The arrow keys move a splitter by this much; with Shift by <see cref="BigStep"/>.</summary>
        public const int Step = 20, BigStep = 80;

        // A size above this one in a hand-edited file is taken as a mistake: the default is used.
        const int Largest = 10000;

        public int ExplorerWidth { get; set; } = DefaultOf(ResizablePane.Explorer);
        public int SidePaneWidth { get; set; } = DefaultOf(ResizablePane.SidePane);
        public int LogHeight { get; set; } = DefaultOf(ResizablePane.Log);
        public bool ExplorerFolded { get; set; }
        public bool SidePaneFolded { get; set; }
        public bool LogFolded { get; set; }

        /// <summary>The size a pane opens at the first time, and again on a double-click on its splitter.</summary>
        public static int DefaultOf(ResizablePane pane) => pane == ResizablePane.Explorer ? 230 : pane == ResizablePane.SidePane ? 290 : 150;

        /// <summary>The smallest size an open pane takes.</summary>
        public static int MinOf(ResizablePane pane) => pane == ResizablePane.Explorer ? 160 : pane == ResizablePane.SidePane ? 240 : 80;

        public bool IsFolded(ResizablePane pane) => pane == ResizablePane.Explorer ? ExplorerFolded : pane == ResizablePane.SidePane ? SidePaneFolded : LogFolded;

        /// <summary>The size the pane has when open, as saved; the default when the saved one is out of range (a hand-edited file).</summary>
        public int OpenSize(ResizablePane pane)
        {
            var size = pane == ResizablePane.Explorer ? ExplorerWidth : pane == ResizablePane.SidePane ? SidePaneWidth : LogHeight;
            return size >= MinOf(pane) && size <= Largest ? size : DefaultOf(pane);
        }

        /// <summary>The size the pane shows with <paramref name="max"/> of room: 0 when folded, else its open size, kept between its minimum and the room.</summary>
        public int Shown(ResizablePane pane, int max) => IsFolded(pane) ? 0 : Fit(pane, OpenSize(pane), max);

        /// <summary>The size a splitter dragged to <paramref name="size"/> would give the pane: 0 when it folds it (<see cref="Drag"/> without the change).</summary>
        public static int DragResult(ResizablePane pane, int size, int max) => size < MinOf(pane) / 2 ? 0 : Fit(pane, size, max);

        /// <summary>The splitter dropped at <paramref name="size"/>: past half the minimum the pane folds (its open size kept), else it opens at that size, fitted.</summary>
        public void Drag(ResizablePane pane, int size, int max)
        {
            var result = DragResult(pane, size, max);
            if (result == 0)
            {
                SetFolded(pane, true);
                return;
            }
            SetFolded(pane, false);
            SetOpenSize(pane, result);
        }

        /// <summary>The chevron, Enter or Space: folds an open pane, unfolds a folded one at the size it had.</summary>
        public void Toggle(ResizablePane pane) => SetFolded(pane, !IsFolded(pane));

        /// <summary>Unfolds the pane at the size it had (a part of the tool that needs it shown).</summary>
        public void Unfold(ResizablePane pane) => SetFolded(pane, false);

        /// <summary>A double-click on the splitter: the default size, unfolded.</summary>
        public void Reset(ResizablePane pane)
        {
            SetFolded(pane, false);
            SetOpenSize(pane, DefaultOf(pane));
        }

        /// <summary>
        /// An arrow key on the splitter: <see cref="Step"/> bigger or smaller (<see cref="BigStep"/> with Shift). Growing a folded pane
        /// opens it at its minimum; shrinking one at its minimum folds it.
        /// </summary>
        public void Move(ResizablePane pane, bool grow, bool big, int max)
        {
            var shown = Shown(pane, max);
            var step = big ? BigStep : Step;
            if (grow) Drag(pane, IsFolded(pane) ? Math.Max(step, MinOf(pane)) : shown + step, max);
            else if (!IsFolded(pane)) Drag(pane, shown <= MinOf(pane) ? 0 : shown - step, max);
        }

        /// <summary>A copy, so a saved layout and the one in use don't share changes.</summary>
        public PaneLayout Copy() => (PaneLayout)MemberwiseClone();

        static int Fit(ResizablePane pane, int size, int max) => Math.Max(MinOf(pane), Math.Min(size, max));

        void SetFolded(ResizablePane pane, bool folded)
        {
            if (pane == ResizablePane.Explorer) ExplorerFolded = folded;
            else if (pane == ResizablePane.SidePane) SidePaneFolded = folded;
            else LogFolded = folded;
        }

        void SetOpenSize(ResizablePane pane, int size)
        {
            if (pane == ResizablePane.Explorer) ExplorerWidth = size;
            else if (pane == ResizablePane.SidePane) SidePaneWidth = size;
            else LogHeight = size;
        }
    }
}

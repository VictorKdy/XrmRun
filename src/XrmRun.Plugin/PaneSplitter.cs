using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    /// <summary>What a user did on a pane's splitter.</summary>
    enum SplitterAction { Drag, Toggle, Reset, Grow, Shrink, GrowBig, ShrinkBig }

    /// <summary>
    /// Spec 10.1: the strip between the editor and the Explorer, the side pane or the log. Dragging it resizes the pane, past half the
    /// pane's minimum folds it; its chevron (or Enter, Space) folds or unfolds it; a double-click resets its default size; the arrow
    /// keys move it (Shift for bigger steps). A folded pane leaves this strip alone. While it is dragged only a line shows where it
    /// will land: the pane, the editor (WPF in an ElementHost) and the log are resized once, when it is dropped. What an action does
    /// is the owner's (<see cref="Acted"/>), from <see cref="PaneLayout"/>.
    /// </summary>
    sealed class PaneSplitter : Control
    {
        /// <summary>The strip's thickness at 100 % scaling.</summary>
        public const int Thickness = 10;
        const int ChevronLength = 34, ChevronDepth = 8, DragThreshold = 3;

        static readonly Color Strip = SystemColors.Control, Hot = Color.FromArgb(0xdd, 0xe6, 0xf7), Line = Color.FromArgb(0xc8, 0xcb, 0xd3), Glyph = Color.FromArgb(0x5a, 0x5f, 0x6b);
        static readonly Color PreviewColor = Color.FromArgb(0x5a, 0x5f, 0x6b);

        readonly string _name;
        Control _preview;
        bool _folded, _hot, _pressed, _onChevron, _dragging;
        int _start, _startShown, _dropAt;

        /// <param name="name">The pane as the tooltip names it: Explorer, side pane, log.</param>
        public PaneSplitter(ResizablePane pane, DockStyle dock, string name, ToolTip tips)
        {
            Pane = pane;
            _name = name;
            Dock = dock;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            var thickness = Scaled(Thickness);
            if (Vertical) Width = thickness; else Height = thickness;
            Cursor = Vertical ? Cursors.VSplit : Cursors.HSplit;
            AccessibleRole = AccessibleRole.Separator;
            AccessibleName = "Resize the " + name;
            tips?.SetToolTip(this, "Drag to resize the " + name + ". Enter folds it. Double-click resets.");
        }

        public ResizablePane Pane { get; }

        /// <summary>The pane's size on screen now, in pixels (0 folded).</summary>
        public Func<int> ShownSize;

        /// <summary>The size the pane would take if the splitter were dropped at this size (0: it folds), in pixels.</summary>
        public Func<int, int> DropSize;

        /// <summary>A user action: a drag (with the size the pane was dropped at, in pixels), a fold or unfold, a reset or an arrow key.</summary>
        public event Action<SplitterAction, int> Acted;

        bool Vertical => Dock == DockStyle.Left || Dock == DockStyle.Right;

        // Which way growing the pane moves the splitter: right for the Explorer, left for the side pane, up for the log.
        int Sign => Dock == DockStyle.Left ? 1 : -1;

        /// <summary>The pane is folded: the chevron points the way it unfolds.</summary>
        public bool Folded
        {
            get => _folded;
            set
            {
                if (_folded == value) return;
                _folded = value;
                AccessibleDescription = value ? "Folded" : null;
                Invalidate();
            }
        }

        /// <summary>The chevron's text as the user reads it: ◀ ▶ ▼ ▲ (self-test).</summary>
        public string Chevron => Vertical ? ((Dock == DockStyle.Left) != _folded ? "◀" : "▶") : _folded ? "▲" : "▼";

        int Scaled(int pixels) => (int)Math.Round(pixels * DeviceDpi / 96.0);

        Rectangle ChevronBounds
        {
            get
            {
                var length = Scaled(ChevronLength);
                var depth = Math.Min(Scaled(ChevronDepth + 4), Vertical ? Width : Height);
                return Vertical
                    ? new Rectangle((Width - depth) / 2, (Height - length) / 2, depth, length)
                    : new Rectangle((Width - length) / 2, (Height - depth) / 2, length, depth);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_hot || _dragging || Focused ? Hot : Strip);
            using (var line = new Pen(Line))
            {
                // A line on the side the editor is.
                if (Dock == DockStyle.Left) g.DrawLine(line, Width - 1, 0, Width - 1, Height);
                else if (Dock == DockStyle.Right) g.DrawLine(line, 0, 0, 0, Height);
                else g.DrawLine(line, 0, 0, Width, 0);
                var box = ChevronBounds;
                using (var fill = new SolidBrush(SystemColors.Window)) g.FillRectangle(fill, box);
                if (_onChevron) line.Color = Glyph;
                g.DrawRectangle(line, box.X, box.Y, box.Width - 1, box.Height - 1);
            }
            DrawGlyph(g, ChevronBounds);
        }

        // A small filled triangle pointing the way the click moves the pane's edge.
        void DrawGlyph(Graphics g, Rectangle box)
        {
            var half = Math.Max(2, Scaled(3));
            var cx = box.X + box.Width / 2f;
            var cy = box.Y + box.Height / 2f;
            PointF[] points;
            switch (Chevron)
            {
                case "◀": points = new[] { new PointF(cx - half / 2f - 0.5f, cy), new PointF(cx + half / 2f + 0.5f, cy - half), new PointF(cx + half / 2f + 0.5f, cy + half) }; break;
                case "▶": points = new[] { new PointF(cx + half / 2f + 0.5f, cy), new PointF(cx - half / 2f - 0.5f, cy - half), new PointF(cx - half / 2f - 0.5f, cy + half) }; break;
                case "▲": points = new[] { new PointF(cx, cy - half / 2f - 0.5f), new PointF(cx - half, cy + half / 2f + 0.5f), new PointF(cx + half, cy + half / 2f + 0.5f) }; break;
                default: points = new[] { new PointF(cx, cy + half / 2f + 0.5f), new PointF(cx - half, cy - half / 2f - 0.5f), new PointF(cx + half, cy - half / 2f - 0.5f) }; break;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(Glyph)) g.FillPolygon(brush, points);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hot = _onChevron = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _onChevron = ChevronBounds.Contains(e.Location);
            // The second press of a double-click (its first did nothing off the chevron): the default size.
            if (e.Clicks > 1)
            {
                if (!_onChevron) Acted?.Invoke(SplitterAction.Reset, 0);
                return;
            }
            _pressed = true;
            _start = Vertical ? e.X : e.Y;
            _startShown = ShownSize?.Invoke() ?? 0;
            _dropAt = _startShown;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_pressed)
            {
                var onChevron = ChevronBounds.Contains(e.Location);
                if (!_hot || onChevron != _onChevron)
                {
                    _hot = true;
                    _onChevron = onChevron;
                    Cursor = onChevron ? Cursors.Hand : Vertical ? Cursors.VSplit : Cursors.HSplit;
                    Invalidate();
                }
                return;
            }
            var moved = (Vertical ? e.X : e.Y) - _start;
            if (!_dragging && Math.Abs(moved) < Scaled(DragThreshold)) return;
            if (!_dragging)
            {
                _dragging = true;
                Invalidate();
            }
            _dropAt = _startShown + Sign * moved;
            ShowPreview(DropSize?.Invoke(_dropAt) ?? _dropAt);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !_pressed) return;
            var dragged = _dragging;
            var onChevron = _onChevron && ChevronBounds.Contains(e.Location);
            EndDrag();
            if (dragged) Acted?.Invoke(SplitterAction.Drag, _dropAt);
            else if (onChevron) Acted?.Invoke(SplitterAction.Toggle, 0);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_pressed && !Capture) EndDrag(); // the capture went elsewhere (another window, Alt+Tab): the drag is dropped
        }

        void EndDrag()
        {
            _pressed = _dragging = false;
            if (_preview != null) _preview.Visible = false;
            Invalidate();
        }

        // The line where the splitter lands, laid over the editor; the panes keep their size until the drop.
        void ShowPreview(int shown)
        {
            var parent = Parent;
            if (parent == null) return;
            if (_preview == null)
            {
                _preview = new Control { BackColor = PreviewColor, Visible = false };
                parent.Controls.Add(_preview);
                _preview.BringToFront();
            }
            // The pane's outer edge stays where it is; the splitter lands at that edge plus the pane's new size.
            var start = ShownSize?.Invoke() ?? 0;
            Rectangle bounds;
            if (Dock == DockStyle.Left) bounds = new Rectangle(Left - start + shown, Top, Width, Height);
            else if (Dock == DockStyle.Right) bounds = new Rectangle(Left + start - shown, Top, Width, Height);
            else bounds = new Rectangle(Left, Top + start - shown, Width, Height);
            var line = Scaled(3);
            bounds = Vertical
                ? new Rectangle(bounds.X + (bounds.Width - line) / 2, bounds.Y, line, bounds.Height)
                : new Rectangle(bounds.X, bounds.Y + (bounds.Height - line) / 2, bounds.Width, line);
            if (_preview.Bounds != bounds) _preview.Bounds = bounds;
            if (!_preview.Visible) _preview.Visible = true;
            _preview.Update();
        }

        /// <summary>Where the drag line is now, in the parent's coordinates; empty when none shows (self-test).</summary>
        public Rectangle PreviewBounds => _preview != null && _preview.Visible ? _preview.Bounds : Rectangle.Empty;

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & ~Keys.Shift)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Enter: case Keys.Space: return true;
                default: return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var action = KeyAction(e.KeyCode, e.Shift);
            if (action == null) return;
            e.Handled = e.SuppressKeyPress = true;
            Acted?.Invoke(action.Value, 0);
        }

        // Enter or Space folds or unfolds; the arrow along the splitter's axis that moves it away from the pane's outer edge grows it.
        SplitterAction? KeyAction(Keys key, bool shift)
        {
            if (key == Keys.Enter || key == Keys.Space) return SplitterAction.Toggle;
            var grow = Dock == DockStyle.Left ? Keys.Right : Dock == DockStyle.Right ? Keys.Left : Keys.Up;
            var shrink = Dock == DockStyle.Left ? Keys.Left : Dock == DockStyle.Right ? Keys.Right : Keys.Down;
            if (key == grow) return shift ? SplitterAction.GrowBig : SplitterAction.Grow;
            if (key == shrink) return shift ? SplitterAction.ShrinkBig : SplitterAction.Shrink;
            return null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _preview?.Dispose();
            base.Dispose(disposing);
        }
    }
}

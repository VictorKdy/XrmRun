using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 10.1: the toolbar's bridge dot, one small bitmap per look, drawn once and kept for the tool's life (a handful at most:
    // off, listening, stopped, and one per tag colour). The toolbar shows a cached bitmap, so no owner-draw runs on its paints, and the
    // image changes only when the bridge state does.
    static class BridgeDots
    {
        static readonly Color OffColor = Color.FromArgb(0x8a, 0x8d, 0x99);
        static readonly Color ListeningColor = Color.FromArgb(0xb8, 0xbb, 0xc6);
        static readonly Color StoppedColor = Color.FromArgb(0xd9, 0x77, 0x06);
        static readonly Dictionary<(BridgeIndicator, int, int), Bitmap> Cache = new Dictionary<(BridgeIndicator, int, int), Bitmap>();

        /// <param name="color">The tag colour, for <see cref="BridgeIndicator.AgentRunning"/> only.</param>
        /// <param name="dpi">The toolbar's DPI: the dot is 10 px at 96 DPI.</param>
        public static Bitmap Of(BridgeIndicator indicator, Color color, int dpi)
        {
            var key = (indicator, indicator == BridgeIndicator.AgentRunning ? color.ToArgb() : 0, dpi);
            if (Cache.TryGetValue(key, out var cached)) return cached;
            var size = System.Math.Max(8, 10 * dpi / 96);
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (indicator == BridgeIndicator.AgentRunStopped)
                {
                    // The ⚠ before "Agent run stopped": an amber triangle with a white exclamation mark.
                    using (var brush = new SolidBrush(StoppedColor))
                        g.FillPolygon(brush, new[] { new PointF(size / 2f, 0), new PointF(size - 0.5f, size - 0.5f), new PointF(0, size - 0.5f) });
                    var bar = System.Math.Max(1f, size / 8f);
                    using (var white = new SolidBrush(Color.White))
                    {
                        g.FillRectangle(white, (size - bar) / 2, size * 0.35f, bar, size * 0.3f);
                        g.FillRectangle(white, (size - bar) / 2, size * 0.75f, bar, bar);
                    }
                }
                else if (indicator == BridgeIndicator.Listening)
                {
                    var width = System.Math.Max(1.5f, size / 6f);
                    using (var pen = new Pen(ListeningColor, width)) g.DrawEllipse(pen, width / 2, width / 2, size - width - 0.5f, size - width - 0.5f);
                }
                else
                {
                    using (var brush = new SolidBrush(indicator == BridgeIndicator.AgentRunning ? color : OffColor)) g.FillEllipse(brush, 0, 0, size - 1, size - 1);
                }
            }
            Cache[key] = bitmap;
            return bitmap;
        }
    }
}

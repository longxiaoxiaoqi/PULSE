using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Noun
{
    // UI-thread only. Never infer exhaustion from a rounded label or an estimate.
    internal sealed class ExhaustionCue
    {
        readonly HashSet<(State account, bool weekly, string plan, long end)> spent =
            new HashSet<(State, bool, string, long)>();
        (State account, bool weekly, string plan, long end) previous;
        bool hadBalance;
        long started;
        long openingAt = -1, closingAt = -1;
        bool firstFrame;
        float extent, closingFrom;
        internal const int ExpandMs = 240, ShrinkMs = 210;
        CueLayer layer;
        internal bool Active { get; private set; }
        internal CueKind Kind { get; private set; }
        internal float Progress { get; private set; }
        readonly CuePicker picker = new CuePicker();
        readonly CuePicker previews = new CuePicker();
        internal bool Previewing { get; private set; }

        void Start(CueKind kind, long ms, bool preview)
        {
            Cancel();
            Kind = kind;
            started = ms;
            firstFrame = true;
            openingAt = closingAt = -1;
            Progress = 0;
            Previewing = preview;
            Active = true;
        }

        internal void Preview(CueKind? kind, long ms) =>
            Start(previews.Pick(kind?.ToString()), ms, true);

        internal void Observe(PointData row, State data, bool live, long now, long ms, string mode)
        {
            var w = data.MainWindow();
            if (w != row.Short && w != row.Long) return; // rejected or alternate source
            var key = (data, data.WeeklyOnly, data.Plan, w.End);
            // Filling a missing plan label is not a subscription change. Carry both the
            // nonzero observation and the once-per-window guard across that enrichment.
            if (!string.IsNullOrEmpty(data.Plan) && previous.plan != data.Plan)
            {
                var unlabeled = (data, data.WeeklyOnly, "", w.End);
                if (previous.Equals(unlabeled)) previous = key;
                if (spent.Remove(unlabeled)) spent.Add(key);
            }
            bool same = key.Equals(previous);
            if (!Previewing && (!same || !w.Valid(now) || w.Left > 0)) Cancel();
            if (!same) spent.RemoveWhere(k => k.end <= now);

            bool fresh = live && row.At >= now - 12 && row.At <= now + 1;
            // Even an initial or historical zero consumes the event for this window.
            if (w.Valid(now) && w.Left == 0 && spent.Add(key) && same && hadBalance && fresh)
            {
                if (mode != CuePicker.Off) Start(picker.Pick(mode), ms, false);
            }
            previous = key;
            hadBalance = w.Valid(now) && w.Left > 0;
        }

        internal void Reset()
        {
            previous = default;
            hadBalance = false;
            Cancel();
        }

        internal void Cancel()
        {
            Active = false;
            Previewing = false;
            layer?.Dispose();
            layer = null;
        }

        // Only the strip borrows a compact frame. Its movement never consumes playback time.
        internal float Layout(bool strip, bool instant, long now, long ms)
        {
            if (Active && !Previewing && now >= previous.end) Cancel();
            if (Active && firstFrame)
            {
                firstFrame = false;
                if (strip && !instant) openingAt = ms;
            }
            if (Active && openingAt >= 0)
            {
                if (strip && !instant && ms-openingAt < ExpandMs)
                    return extent = Painter.Ease((ms-openingAt)/(float)ExpandMs);
                started = ms;
                openingAt = -1;
            }
            if (Advance(now,ms))
                return extent = 1;
            if (!strip || instant || extent <= 0)
            {
                closingAt = -1;
                return extent = 0;
            }
            if (closingAt < 0)
            {
                closingFrom = extent;
                closingAt = ms;
            }
            return extent = closingFrom * (1-Painter.Ease(Draw.Clamp((ms-closingAt)/(double)ShrinkMs)));
        }

        internal bool Advance(long now, long ms)
        {
            if (Active && ((!Previewing && now >= previous.end) || ms - started >= CueArt.Duration(Kind))) Cancel();
            return Active;
        }

        internal bool Render(Form owner, Rectangle widget, float scale, long now, long ms)
        {
            if (!Advance(now, ms)) return false;
            Progress = (ms - started) / (float)CueArt.Duration(Kind);
            if (!owner.Visible)
            {
                Cancel();
                return false;
            }
            try
            {
                if (!CueArt.Extends(Kind)) return true;
                if (layer == null) layer = new CueLayer();
                if (layer.PaintFrame(owner, widget, scale, Kind, Progress)) return true;
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (System.Runtime.InteropServices.ExternalException) { }
            // The widget must keep working even if Windows rejects an overlay.
            Cancel();
            return false;
        }
    }

    internal class OverlayWindow : Form
    {
        protected Bitmap surface;
        protected override void Dispose(bool disposing)
        {
            if (disposing) surface?.Dispose();
            base.Dispose(disposing);
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE
                cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8000000;
                return cp;
            }
        }

        internal OverlayWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
        }

        internal bool PresentOverlay(Form owner, Bitmap image, Point origin, bool topmost = true)
        {
            if (!Visible) Bounds = new Rectangle(origin, image.Size);
            if (!Win.Present(Handle, image, origin)) return false;
            if (!Visible)
            {
                Show(owner);
                if (topmost) Win.RaiseWidget(Handle);
            }
            return true;
        }
    }

    internal sealed class CueLayer : OverlayWindow
    {
        internal bool PaintFrame(Form owner, Rectangle widget, float scale, CueKind kind, float progress)
        {
            int width = (int)Math.Ceiling(136 * scale), height = (int)Math.Ceiling(82 * scale);
            var origin = new Point(widget.Left + (widget.Width - width) / 2, widget.Bottom);
            var image = Win.Surface(ref surface, new Size(width, height));
            using (var g = Graphics.FromImage(image))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(68, 0);
                CueArt.Outside(g, kind, progress);
            }
            return PresentOverlay(owner, image, origin);
        }

    }
}

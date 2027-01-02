using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Noun
{
    internal static class DisplayLayout
    {
        internal static float Fit(Size logical, Size available, float dpi, int padding = 0)
        {
            float width = Math.Max(1, available.Width - padding * 2);
            float height = Math.Max(1, available.Height - padding * 2);
            return Math.Min(dpi, Math.Min(width / logical.Width, height / logical.Height));
        }

        internal static Rectangle Within(Rectangle area, Size size, Point origin)
        {
            return new Rectangle(Math.Max(area.Left, Math.Min(area.Right - size.Width, origin.X)),
                Math.Max(area.Top, Math.Min(area.Bottom - size.Height, origin.Y)), size.Width, size.Height);
        }

        internal static Rectangle Dialog(Size logical, Rectangle area, float dpi, Point? origin = null)
        {
            float scale = Fit(logical, area.Size, dpi, 16);
            var size = new Size((int)Math.Round(logical.Width * scale), (int)Math.Round(logical.Height * scale));
            var center = new Point(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2);
            return Within(area, size, origin ?? center);
        }

        // Old preferences contain only the first two entries (center X and top).
        internal static Point Restore(int[] xy, Rectangle area, Size size)
        {
            double x = xy[0], y = xy[1];
            if (xy.Length >= 4 && xy[2] > 0 && xy[3] > 0)
            {
                x *= (double)area.Width / xy[2];
                y *= (double)area.Height / xy[3];
            }
            return new Point(area.Left + (int)Math.Round(x) - size.Width / 2, area.Top + (int)Math.Round(y));
        }
    }

    // Both borderless windows use one logical layout, including hit testing.
    internal abstract class DisplayForm : Form
    {
        Size logicalSize;
        bool applying, initialized, pending;

        OverlayWindow edge;
        Bitmap corners;

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            SyncCorners();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            SyncCorners();
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (edge != null && edge.Visible && WindowState == FormWindowState.Normal)
                edge.Location = Location;
        }

        void SyncCorners()
        {
            if (Disposing || IsDisposed || logicalSize.IsEmpty || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            if (WindowState == FormWindowState.Minimized)
            {
                edge?.Hide();
                return;
            }
            bool resize = corners == null || corners.Size != ClientSize;
            if (resize)
                Region = FineArt.Corners(Win.Surface(ref corners, ClientSize), 20f * ClientSize.Width / logicalSize.Width);
            if (!Visible)
            {
                edge?.Hide();
                return;
            }
            if (edge == null) edge = new OverlayWindow();
            if (resize || !edge.Visible)
                edge.PresentOverlay(this, corners, Location, false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                edge?.Dispose();
                edge = null;
                corners?.Dispose();
                corners = null;
            }
            base.Dispose(disposing);
        }

        protected DisplayForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
        }

        protected void PrepareDisplay(Size logical)
        {
            logicalSize = logical;
            var screen = Screen.FromPoint(Cursor.Position);
            ApplyDisplay(screen.WorkingArea, Win.Scale(screen));
            SyncCorners();
            initialized = true;
            Load += (sender, args) => FitCurrentScreen();
        }

        protected virtual void LayoutContent(float scale) { }

        internal void ApplyDisplay(Rectangle area, float dpi, Point? anchor = null)
        {
            if (applying || logicalSize.IsEmpty || area.Width < 64 || area.Height < 64 || dpi <= 0) return;
            var target = DisplayLayout.Dialog(logicalSize, area, dpi, anchor);
            applying = true;
            SuspendLayout();
            try
            {
                bool resize = !initialized || Size != target.Size;
                Bounds = target;
                // WinForms can cap just one dimension at the old desktop tracking limit.
                if (Size != target.Size && IsHandleCreated)
                    Win.SetDisplayBounds(Handle, target);
                if (Size != target.Size && IsHandleCreated)
                {
                    // If the platform still constrains a dimension, shrink both axes together.
                    float fit = DisplayLayout.Fit(logicalSize, ClientSize, dpi);
                    Bounds = DisplayLayout.Dialog(logicalSize, area, fit, target.Location);
                }
                if (resize)
                {
                    LayoutContent(ClientSize.Width / (float)logicalSize.Width);
                    Invalidate(true);
                }
            }
            finally
            {
                applying = false;
                ResumeLayout(true);
            }
        }

        internal void FitCurrentScreen()
        {
            if (!initialized || applying || WindowState != FormWindowState.Normal) return;
            var screen = Screen.FromRectangle(Bounds);
            ApplyDisplay(screen.WorkingArea, Win.Scale(screen), Location);
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            FitCurrentScreen();
        }

        protected override void WndProc(ref Message m)
        {
            if (initialized && !applying && m.Msg == 0x02E0 && m.LParam != IntPtr.Zero &&
                WindowState == FormWindowState.Normal) // WM_DPICHANGED
            {
                var r = Marshal.PtrToStructure<Win.RECT>(m.LParam);
                var screen = Screen.FromRectangle(Rectangle.FromLTRB(r.l, r.t, r.r, r.b));
                ApplyDisplay(screen.WorkingArea, (m.WParam.ToInt64() & 0xffff) / 96f, new Point(r.l, r.t));
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            // Wait for the desktop work area to settle after display/taskbar changes or restore.
            if (initialized && !applying && !pending && IsHandleCreated && !Disposing &&
                (m.Msg == 0x007e || m.Msg == 0x001a || (m.Msg == 5 && m.WParam == IntPtr.Zero)))
            {
                pending = true;
                BeginInvoke((Action)(() =>
                {
                    pending = false;
                    if (!IsDisposed && Visible) FitCurrentScreen();
                }));
            }
        }
    }
}

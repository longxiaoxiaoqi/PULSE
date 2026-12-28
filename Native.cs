using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Noun
{
    internal static class Win
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int l, t, r, b;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Info
        {
            public int attr;
            public IntPtr data;
            public int size;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Accent
        {
            public int state, flags;
            public uint color;
            public int anim;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct Blend
        {
            public byte op, flags, alpha, format;
        }

        [DllImport("user32.dll")]
        internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")]
        static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")]
        static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder b, int n);
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint key);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")]
        static extern bool SetWindowCompositionAttribute(IntPtr h, ref Info info);
        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")]
        static extern uint GetPixel(IntPtr dc, int x, int y);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll")]
        static extern bool UpdateLayeredWindow(IntPtr h, IntPtr target, ref Point p, ref Size size, IntPtr source, ref Point origin, int key, ref Blend blend, int flags);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, int flags);
        public static float Scale(Screen s)
        {
            Point p = new Point(s.Bounds.Left + 1, s.Bounds.Top + 1);
            return GetDpiForMonitor(MonitorFromPoint(p, 2), 0, out var dpi, out _) == 0 ? dpi / 96f : 1f;
        }

        public static bool SystemDark(bool fallback)
        {
            try
            {
                return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int value && value == 0;
            }
            catch (UnauthorizedAccessException) { return fallback; }
            catch (System.Security.SecurityException) { return fallback; }
            catch (System.IO.IOException) { return fallback; }
        }

        internal static bool SelectDark(int mode, bool current, bool systemDark, int brightness)
        {
            if (mode == 0) return systemDark;
            if (mode != 4) return mode == 3;
            return brightness < 0 ? current : brightness < (current ? 155 : 94);
        }

        public static int Brightness(Rectangle zone)
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            try
            {
                int[] samples = new int[5];
                int count = 0;
                for (int i = 1; i <= 5; i++)
                {
                    uint a = GetPixel(dc, zone.Left + zone.Width * i / 6, zone.Bottom + 3);
                    if (a != 0xffffffff)
                        samples[count++] = (int)((a & 255) * .25 + ((a >> 8) & 255) * .65 + ((a >> 16) & 255) * .1);
                }
                Array.Sort(samples, 0, count);
                return count < 3 ? -1 : samples[count / 2];
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, dc);
            }
        }

        public static int Occupancy(Screen s, IntPtr self)
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero || h == self || h == GetShellWindow() || !GetWindowRect(h, out var r) || Screen.FromHandle(h).DeviceName != s.DeviceName)
                return 0;
            var sb = new System.Text.StringBuilder(100);
            GetClassName(h, sb, 100);
            if (sb.ToString() == "WorkerW" || sb.ToString() == "Progman" || sb.ToString().StartsWith("Shell_"))
                return 0;
            var b = s.Bounds;
            if (r.l <= b.Left && r.t <= b.Top && r.r >= b.Right && r.b >= b.Bottom && (!IsZoomed(h) || r.b == b.Bottom))
                return 2;
            return IsZoomed(h) ? 1 : 0;
        }

        public static bool Frost(IntPtr handle, bool dark, int mode)
        {
            // Windows composition is optional. Fall back to tinted per-pixel alpha if unavailable.
            IntPtr ptr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Accent)));
            try
            {
                var a = new Accent
                {
                    state = mode == 1 ? 0 : mode == 2 ? 3 : 4,
                    // Include the window region in the backdrop clip, even on layered windows.
                    flags = 0x02 | 0x10,
                    color = dark ? 0x88302114u : 0x75FFF4E8u
                };
                Marshal.StructureToPtr(a, ptr, false);
                var i = new Info
                {
                    attr = 19,
                    data = ptr,
                    size = Marshal.SizeOf(a)
                };
                return SetWindowCompositionAttribute(handle, ref i);
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        public static bool Present(IntPtr h, Bitmap bmp, Point p)
        {
            var dc = GetDC(IntPtr.Zero);
            var mem = CreateCompatibleDC(dc);
            var img = bmp.GetHbitmap(Color.FromArgb(0));
            var prev = SelectObject(mem, img);
            try
            {
                var b = new Blend
                {
                    alpha = 255,
                    format = 1
                };
                var size = bmp.Size;
                var start = new Point();
                return UpdateLayeredWindow(h, dc, ref p, ref size, mem, ref start, 0, ref b, 2);
            }
            finally
            {
                SelectObject(mem, prev);
                DeleteObject(img);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, dc);
            }
        }
    }

    internal static class Draw
    {
        public static Color C(int rgb, int a = 255) => Color.FromArgb(Math.Min(255, Math.Max(0, a)), Color.FromArgb(rgb));
        public static void Setup(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        public static GraphicsPath Shape(float x, float y, float w, float h, float r, bool notch = false)
        {
            var p = new GraphicsPath();
            r = Math.Max(.25f, Math.Min(r, Math.Min(w, h) * .49f));
            float d = r * 2;
            if (notch)
            {
                float s = Math.Min(h * .23f, 9);
                p.AddBezier(x, y, x + s * .7f, y, x + s, y + s * .4f, x + s, y + s);
                p.AddArc(x + s, y + h - d, d, d, 180, -90);
                p.AddArc(x + w - s - d, y + h - d, d, d, 90, -90);
                p.AddBezier(x + w - s, y + s, x + w - s, y + s * .4f, x + w - s * .7f, y, x + w, y);
            }
            else
            {
                p.AddArc(x, y, d, d, 180, 90);
                p.AddArc(x + w - d, y, d, d, 270, 90);
                p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                p.AddArc(x, y + h - d, d, d, 90, 90);
            }

            p.CloseFigure();
            return p;
        }

        public static void Box(Graphics g, Color c, float x, float y, float w, float h, float r = 5)
        {
            if (w <= 0 || h <= 0)
                return;
            using (var b = new SolidBrush(c))
            using (var p = Shape(x, y, w, h, r))
                g.FillPath(b, p);
        }

        public static void Text(Graphics g, string value, float x, float y, float w, float h, float size, Color color, bool bold = false, int align = 0)
        {
            if (string.IsNullOrEmpty(value) || w <= 0 || h <= 0)
                return;
            using (var f = new Font(value.AnyHan() ? "Microsoft YaHei UI" : "Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            using (var b = new SolidBrush(color))
            using (var fmt = new StringFormat
            {
                Alignment = (StringAlignment)align,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            })
            {
                g.DrawString(value, f, b, new RectangleF(x, y, w, h), fmt);
            }
        }

        static bool AnyHan(this string v)
        {
            foreach (var c in v)
                if (c >= 0x3400 && c <= 0x9fff)
                    return true;
            return false;
        }

        public static float Clamp(double x) => (float)Math.Max(0, Math.Min(1, x));
        public static string Unit(double v) => v >= 1e6 ? (v / 1e6).ToString("0.##") + "M" : v >= 1000 ? (v / 1e3).ToString("0.#") + "k" : v.ToString("0");
        public static string Countdown(Window w, long n, bool precise = false)
        {
            if (!w.Valid(n))
                return "--:--";
            var v = TimeSpan.FromSeconds(w.End - n);
            if (v.TotalDays >= 1)
                return v.Days + "d " + v.Hours + "h";
            return v.ToString(precise ? @"hh\:mm\:ss" : @"hh\:mm");
        }

        public static string Percent(Window w, long now) => w.Valid(now) ? w.Left.ToString("0.#") + "%" : "—";
        public static string Money(double? v) => v.HasValue ? "≈¥" + v.Value.ToString("0.00") : "≈¥ —";
        // Roslyn embeds /win32icon as group 32512. Load the matching DPI frame.
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadImage(IntPtr module, IntPtr name, uint type, int cx, int cy, uint flags);

        public static Icon Icon(int size = 0)
        {
            if (size == 0) size = SystemInformation.SmallIconSize.Width;
            var module = Marshal.GetHINSTANCE(typeof(Draw).Module);
            IntPtr raw = LoadImage(module, (IntPtr)32512, 1, size, size, 0);
            if (raw == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                using (var icon = System.Drawing.Icon.FromHandle(raw))
                    return (Icon)icon.Clone();
            }
            finally { DestroyIcon(raw); }
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);
    }
}

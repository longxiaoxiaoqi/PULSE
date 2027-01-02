using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Linq;
using static Noun.Draw;

namespace Noun
{
    internal class Painter : IDisposable
    {
        readonly Engine e;
        readonly Preferences p;
        public bool Hover, Mini;
        internal bool CueDocked;
        internal float CompactOpacity = 1;
        internal bool GaugeLayout => (p.Style == 2 || p.Style == 6 || p.Style == 7) && !CueDocked;
        internal Size GaugeSize => p.Style == 6 ? new Size(174, e.Data.WeeklyOnly ? 34 : 54) :
            p.Style == 7 ? new Size(e.Data.WeeklyOnly ? 70 : 134, 64) : new Size(58, 58);
        internal CueKind? Cue;
        internal float CueProgress;
        public float Width, Height, Pop, Debit, Amount = 1, Roll = 1, Glint = 1, Pointer = .5f;
        public double? OldValue;
        public double Level = -1, WeekLevel = -1;
        float Fill(Window q)
        {
            double displayed = q == e.Data.MainWindow() ? Level : WeekLevel;
            return Clamp(displayed < 0 ? q.Left / 100 : displayed);
        }
        public const int DetailHeight = 151, StripWidth = 210, StripHeight = 7;
        public float Reveal = -1, BaseHeight = 24, BaseWidth = 292, DetailWidth = 368;
        Bitmap compactLayer, detailLayer;
        float layerScale;

        public void Dispose() => ClearLayers();

        void ClearLayers()
        {
            compactLayer?.Dispose();
            detailLayer?.Dispose();
            compactLayer = detailLayer = null;
        }
        public static float Ease(float x) => x * x * (3 - 2 * x);
        float Open => Reveal < 0 ? (Hover ? 1 : 0) : Reveal;
        public long Now => Json.Now;

        Color Ink => C(0x113342);

        Color Muted => Color.FromArgb(186, Ink);
        Color FiveColor => C(0x00786f);
        Color WeekColor => C(0x476998);

        public Painter(Engine model)
        {
            e = model;
            p = e.P;
        }

        public string T(string z, string a) => p.T(z, a);
        static readonly int[] fieldWidths =
        {
            73,
            41,
            52,
            52,
            66,
            77,
            80,
            75,
            123,
            69,
            92
        };
        public int FieldWidth(int i) => fieldWidths[i];
        public int Desired() => p.Fields == "0,1,2,3" ? 292 :
            Math.Max(120, p.Keys().Sum(FieldWidth) + 36 + (p.Layout == 1 ? 36 : 0));
        string Field(int k)
        {
            var w = e.Data.MainWindow();
            var b = e.Data.Week;
            var n = Now;
            switch (k)
            {
                case 0:
                    return Money(p, e.PrimaryValue(n));
                case 1:
                    return Countdown(w, n);
                case 2:
                    return (e.Data.WeeklyOnly ? "7D " : "5H ") + Percent(w, n);
                case 3:
                    return "7D " + Percent(b, n);
                case 4:
                    return Countdown(b, n);
                case 5:
                    return T("今日 ", "Day ") + Unit(e.Day(DateTime.Today));
                case 6:
                    return T("任务 ", "Task ") + Unit(e.TaskSize);
                case 7:
                    return Unit(e.Speed(n)) + " tok/s";
                case 8:
                    return string.IsNullOrEmpty(e.Model) ? "—" : e.Model;
                case 9:
                    return e.Active ? T("工作中", "Working") : T("空闲", "Idle");
                case 10:
                    var used = w.Used;
                    double minutes = (n - (w.End - e.Data.PeriodHours() * 3600)) / 60d;
                    return !w.Valid(n) || minutes <= 0 || used <= 0 ? "ETA —" : minutes * w.Left / used > w.End / 60d - n / 60d ? T("周期内充足", "ETA > reset") : "ETA " + Math.Ceiling(minutes * w.Left / used) + "m";
                default:
                    return "";
            }
        }

        public string Source(bool weekly = false)
        {
            weekly |= e.Data.WeeklyOnly;
            var w = weekly ? e.Data.Week : e.Data.MainWindow();
            string label = weekly ? "7D " : "5H ";
            if (!e.Ready && !e.Previewing && e.LastSync == 0)
                return label + T("读取中", "Loading");
            if (w.Seen <= 0)
                return label + T("暂无数据", "No data");
            if (!w.Valid(Now))
                return label + T("已到期 · 待同步", "Pending sync");
            return label + (e.Previewing ? T("缓存", "Cached") : w.Official ? T("账户", "Account") : T("本机", "Local")) + " " + Json.Local(w.Seen).ToString("HH:mm") + (Now - w.Seen > 300 ? "*" : "");
        }

        internal float CueInset => Cue == CueKind.Squeeze ? Width * .18f * CueArt.Pressure(CueProgress) : 0;
        GraphicsPath Outline()
        {
            float radius = Math.Min(18, Height * .5f);
            if (GaugeLayout && p.Style == 2 && BaseHeight > 12)
                radius += (Math.Min(58, Width) * .5f - radius) * (1 - Open);
            return Shape(.35f + CueInset, .25f, Width - .7f - 2*CueInset, Height - .75f, radius, p.Style == 0 || CueDocked || Mini || BaseHeight == StripHeight);
        }

        public Region WindowRegion(float scale, Bitmap fringe = null)
        {
            // The backdrop has a binary clip. Reserve only fully covered pixels for it,
            // and put fractional coverage on the unblurred, click-through edge layer.
            const int samples = 4;
            int width = (int)Math.Round(Width * scale), height = (int)Math.Round(Height * scale);
            var left = new int[height * samples];
            using (var path = Outline())
            using (var transform = new Matrix(width * samples / Width, 0, 0,
                height * samples / (Height - .75f), 0, -.25f * height * samples / (Height - .75f)))
            {
                path.Transform(transform);
                using (var mask = new Region(path))
                using (var identity = new Matrix())
                foreach (var scan in mask.GetRegionScans(identity))
                    for (int y = Math.Max(0,(int)scan.Top); y < Math.Min(left.Length,(int)scan.Bottom); y++)
                        left[y] = (int)scan.Left;
            }
            // All widget outlines are horizontally symmetric and have one span per row.
            // Downsample just the two boundaries, not the text or the interior.
            if (fringe != null)
                using (var g = Graphics.FromImage(fringe)) g.Clear(Color.Transparent);
            using (var spans = new GraphicsPath())
            {
                int previous = -1, start = 0;
                for (int y = 0; y <= height; y++)
                {
                    int inset = -1;
                    if (y < height)
                    {
                        int min = width * samples, max = 0;
                        for (int i = 0; i < samples; i++)
                        {
                            int x = left[y * samples + i];
                            min = Math.Min(min,x);
                            max = Math.Max(max,x);
                        }
                        inset = (max + samples - 1) / samples;
                        if (fringe != null)
                        for (int x = min / samples; x < inset; x++)
                        {
                            int coverage = 0;
                            for (int i = 0; i < samples; i++)
                                coverage += Math.Max(0, Math.Min(samples, (x+1)*samples - left[y*samples+i]));
                            var rim = C(0xe5f5f7, coverage * 212 / (samples*samples));
                            fringe.SetPixel(x,y,rim);
                            fringe.SetPixel(width-1-x,y,rim);
                        }
                    }
                    if (inset == previous) continue;
                    if (y > start && width > 2*previous)
                        spans.AddRectangle(new Rectangle(previous,start,width-2*previous,y-start));
                    start = y;
                    previous = inset;
                }
                return new Region(spans);
            }
        }

        public Bitmap Frame(float scale, Bitmap buffer = null)
        {
            if ((Open <= 0 && CompactOpacity == 1) || Open >= 1 || layerScale != scale)
                ClearLayers();
            layerScale = scale;
            var b = buffer ?? new Bitmap(Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)), PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                if (buffer != null) g.Clear(Color.Transparent);
                Setup(g);
                g.ScaleTransform(scale, scale);
                float w = Width, h = Height;
                using (var shp = Outline())
                {
                    g.SetClip(shp);
                    // Glass study E: compact alpha 62–80, expanded 81–99.
                    int a = 62 + (int)(19 * Open);
                    if (GaugeLayout && BaseHeight > 12)
                        a += (int)(98 * (1 - Open));
                    using (var brush = new LinearGradientBrush(new RectangleF(0, 0, w, h), C(0xffffff, a + 18), C(0xf0f7fa, a), 72 - 47 * Open))
                        g.FillPath(brush, shp);
                    if (Mini || (CueDocked && h <= 12) || (BaseHeight == StripHeight && Open < .18f))
                    {
                        Strip(g, w, h);
                        if (Level >= 0) Marker(g, TimeLeft(Now), 4, w - 8, h / 2, 1 - Ease(Clamp(Open / .18f)));
                    }
                    else if (!GaugeLayout || Hover || BaseHeight == StripHeight)
                    {
                        Liquid(g, w, h);
                        if (Level >= 0) Marker(g, TimeLeft(Now), 13, w - 26, h - 2.75f, 1 - Open);
                    }
                    if (p.Beam && Pop > 0)
                        using (var pen = new Pen(C(0xc5faff, (int)(200 * Pop)), 1.5f)
                        {
                            DashPattern = new float[]
                            {
                                28,
                                110
                            },
                            DashOffset = -120 * Pop
                        })
                            g.DrawPath(pen, shp);
                    if (!p.NoGlint && Glint < 1)
                        using (var light = new LinearGradientBrush(new RectangleF(-65 + (w + 70) * Glint, 0, 64, h), C(0xffffff, 0), C(0xffffff, 0), 0f))
                        {
                            light.InterpolationColors = new ColorBlend
                            {
                                Positions = new[]
                                {
                                    0f,
                                    .55f,
                                    1f
                                },
                                Colors = new[]
                                {
                                    C(0xffffff, 0),
                                    C(0xffffff, 181),
                                    C(0xffffff, 0)
                                }
                            };
                            g.FillRectangle(light, -65 + (w + 70) * Glint, 0, 64, h);
                        }

                    if (!Mini && h > 12)
                    {
                        if (CompactOpacity < 1 || (Open > 0 && Open < 1))
                            Transition(g, scale, w);
                        else if (GaugeLayout && !Hover)
                            Gauges(g, w, h);
                        else if (Hover && h > 77)
                            Expanded(g, w, h);
                        else
                            Compact(g, w, h);
                    }

                    if (Cue.HasValue)
                        CueArt.Inside(g, Cue.Value, CueProgress, w, h, Countdown(e.Data.MainWindow(), Now, true));
                    g.ResetClip();
                    using (var edge = new Pen(C(0xffffff, 105), .7f))
                        g.DrawPath(edge, shp);
                    if (Open > .5f && !p.NoGlint)
                        using (var high = new Pen(C(0xffffff, (int)(140 * Ease(2 * Open - 1))), 1.2f))
                            g.DrawLine(high, w * Pointer - 12, h - .9f, w * Pointer + 12, h - .9f);
                }
            }

            return b;
        }

        void Transition(Graphics g, float scale, float w)
        {
            // Keep text, rails and values at their final size while the glass opens around them.
            float small = CompactOpacity * (1 - Ease(Clamp(Open / .38)));
            float alpha = Ease(Clamp((Open - .21) / .68));
            void Blend(ref Bitmap layer, bool detail, float opacity)
            {
                if (opacity <= 0) return;
                float width = detail ? DetailWidth : BaseWidth;
                float height = detail ? DetailHeight : BaseHeight;
                int px = (int)Math.Round(width * scale), py = (int)Math.Round(height * scale);
                if (layer == null || layer.Width != px || layer.Height != py)
                {
                    layer?.Dispose();
                    layer = new Bitmap(px, py, PixelFormat.Format32bppPArgb);
                    using (var fg = Graphics.FromImage(layer))
                    {
                        Setup(fg);
                        fg.ScaleTransform(scale, scale);
                        if (detail) Expanded(fg, width, height);
                        else if (GaugeLayout) Gauges(fg, width, height);
                        else Compact(fg, width, height);
                    }
                }
                var state = g.Save();
                g.ResetTransform();
                int x = ((int)Math.Round(w * scale) - px) / 2;
                int y = detail ? (int)Math.Round(-4 * scale * (1 - opacity)) : 0;
                using (var attrs = new ImageAttributes())
                {
                    attrs.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
                    g.DrawImage(layer, new Rectangle(x, y, px, py), 0, 0, px, py, GraphicsUnit.Pixel, attrs);
                }
                g.Restore(state);
            }
            if (BaseHeight > 12) Blend(ref compactLayer, false, small);
            Blend(ref detailLayer, true, alpha);
        }

        // Both rails use the same origin and range as the quota fill.
        internal double TimeLeft(long now)
        {
            var q = e.Data.MainWindow();
            double seconds = q.End - (double)now;
            double duration = e.Data.PeriodHours() * 3600;
            return q.Valid(now) && seconds <= duration ? seconds / duration : -1;
        }

        internal static Color PaceColor(double gap)
        {
            // Interpolate through a blue neutral zone during the existing level animation.
            float u = Ease(Clamp((Math.Abs(gap) - .03) / .12));
            Color neutral = C(0x4579ac), end = C(gap < 0 ? 0xc06924 : 0x008879);
            int Mix(int a, int b) => (int)Math.Round(a + u * (b - a));
            return Color.FromArgb(Mix(neutral.R, end.R), Mix(neutral.G, end.G), Mix(neutral.B, end.B));
        }

        void Marker(Graphics g, double time, float start, float length, float y, float opacity)
        {
            if (p.HideTimeMarker || time < 0 || opacity <= 0) return;
            float x = start + length * (float)time;
            FineArt.Paint(g, new RectangleF(x-3,y-3,6,6), new { opacity }, layer =>
            {
                using (var rim = new SolidBrush(C(0xffffff, (int)(250 * opacity))))
                using (var dot = new SolidBrush(C(0x163645, (int)(255 * opacity))))
                {
                    layer.FillEllipse(rim, x - 2.55f, y - 2.55f, 5.1f, 5.1f);
                    layer.FillEllipse(dot, x - 1.65f, y - 1.65f, 3.3f, 3.3f);
                }
            });
        }

        void Strip(Graphics g, float w, float h)
        {
            bool known = e.Data.MainWindow().Valid(Now) && Level >= 0;
            float opacity = 1 - Ease(Clamp(Open / .18f));
            float length = w - 8, mid = h / 2;
            float remaining = known ? length * Clamp(Level) : 0;
            bool debit = known && Debit > 0;
            float phase = 1 - (debit ? Debit : Pop);
            float Beat(float start, float duration)
            {
                float u = Clamp((phase - start) / duration);
                return (float)Math.Pow(Math.Sin(Math.PI * u), 2);
            }
            float beat = debit && !p.NoPulse ? Beat(0, .36f) + .83f * Beat(.39f, .48f) : 0;
            float thickness = 3.6f + 1.9f * beat;
            Box(g, C(0xc4d8e5, (int)(198 * opacity)), 4, mid - 1.8f, length, 3.6f);
            if (known)
            {
                double time = TimeLeft(Now);
                Color bar = time >= 0 && e.Alert(Now) == 0
                    ? Color.FromArgb(240, PaceColor(Level - time)) : Warning(true);
                Box(g, Color.FromArgb((int)(bar.A * opacity), bar), 4, mid - thickness / 2, remaining, thickness);
            }
            else
                Box(g, Color.FromArgb((int)(160 * opacity), Ink), w / 2 - 9, mid - 1, 18, 2);

            if (p.NoPulse || (!debit && Pop <= 0)) return;
            // Keep the moving light separate from the measured progress, even at 0%.
            float fade = opacity * Clamp(phase * 10) * Clamp((1 - phase) * 5);
            float x = 4 + length * Ease(phase);
            float radius = debit ? 25 + 35 * beat : 36;
            int rgb = debit ? 0x00d6b2 : 0x457ee9;
            var area = new RectangleF(x - radius, mid - 3, 2 * radius, 6);
            using (var glow = new LinearGradientBrush(area, Color.Transparent, Color.Transparent, 0f))
            {
                glow.InterpolationColors = new ColorBlend
                {
                    Positions = new[] { 0f, .32f, .52f, .64f, 1f },
                    Colors = new[] { C(rgb, 0), C(rgb, (int)(150 * fade)), C(rgb, (int)(250 * fade)),
                        C(rgb, (int)(208 * fade)), C(rgb, 0) }
                };
                g.FillRectangle(glow, area);
            }
            float core = 9 + beat * 16;
            Box(g, C(0xffffff, (int)(235 * fade)), x - core / 2, mid - 1.1f, core, 2.2f);
        }

        void Liquid(Graphics g, float w, float h)
        {
            var q = e.Data.MainWindow();
            var week = e.Data.Week;
            float progress = Level < 0 ? 0 : (float)Level;
            if (!q.Valid(Now))
            {
                Box(g, Muted, w / 2 - 9, h - 2, 18, 1);
                return;
            }

            float inset = 13, x = inset + (w - 2 * inset) * progress;
            float k = p.Power == 0 ? .55f : p.Power == 2 ? 1.32f : 1;
            double time = TimeLeft(Now);
            double gap = time < 0 ? 0 : progress - time;
            Color pace = time < 0 ? C(0x088d85) : PaceColor(gap);
            if (time >= 0)
                k *= .65f + (gap < 0 ? .60f : .24f) * Ease(Clamp((Math.Abs(gap) - .03) / .12));
            double t = (1 - Pop) * 1.35;
            // Damped gravity wave plus a smaller, phase-shifted surface ripple and wetting at both edges.
            double kick = p.NoWater || Pop <= 0 ? 0 : k * Math.Exp(-2.5 * t) * Math.Min(1, t * 14) * Math.Min(1, Pop * 7);
            Func<float, float, float> surface = (z, phase) =>
            {
                double sag = Math.Exp(-z * 15) + Math.Exp(-(1 - z) * 15);
                double wave = 6.4 * Math.Sin(11 * t + phase) * Math.Cos(Math.PI * z) + 2.4 * Math.Sin(19 * t + .8 + phase) * Math.Cos(2 * Math.PI * z);
                return x + (float)(1.7 * sag - .6 + kick * wave);
            };
            var a = new PointF[33];
            for (int i = 0; i < a.Length; i++)
                a[i] = new PointF(surface(i / 32f, 0), i * h / 32);
            if (progress > .001)
            {
                using (var path = new GraphicsPath())
                {
                    path.AddLines(a);
                    path.AddLine(a[32], new PointF(0, h));
                    path.AddLine(0, h, 0, 0);
                    path.CloseFigure();
                    using (var tint = new LinearGradientBrush(new RectangleF(0, 0, w, h), C(0x63cfc0, (int)(54 - 50 * Open)), C(0xa5c5e8, (int)(18 - 14 * Open)), 68))
                    {
                        if (progress >= .999)
                            g.FillRectangle(tint, 0, 0, w, h);
                        else
                            g.FillPath(tint, path);
                    }

                    if (progress < .999)
                    {
                        using (var pen = new Pen(C(0xffffff, (int)(65 - 55 * Open)), 1.1f))
                            g.DrawLines(pen, a);
                        for (int i = 0; i < a.Length; i++)
                            a[i].X = surface(i / 32f, .54f) - 1.7f;
                        using (var pen = new Pen(Color.FromArgb((int)(119 - 114 * Open), pace), .7f))
                            g.DrawLines(pen, a);
                    }
                }
            }

            float y = h - 1.75f;
            float railOpacity = 1 - Open;
            Box(g, Color.FromArgb((int)(50 * railOpacity), Ink), inset, y - .4f, w - inset * 2, .85f);
            var bar = Color.FromArgb((int)(230 * railOpacity), pace);
            Box(g, bar, inset, y - .7f, x - inset, 1.25f);
            if (p.Layout == 2 && !e.Data.WeeklyOnly && week.Valid(Now))
                Box(g, Muted, inset, .5f, (w - inset * 2) * Fill(week), 1);
            if (Pop <= 0 || progress < .002)
                return;
            if (!p.NoPulse)
            {
                float pos = inset + (x - inset) * Clamp(1 - Math.Pow(1 - Math.Min(t / .65, 1), 2));
                using (var pen = new Pen(C(0xffffff, (int)(230 * Pop)), 1.5f))
                    g.DrawLine(pen, Math.Max(inset, pos - 17), y, pos, y);
                Box(g, C(0xffffff, 200), pos - 1.7f, y - 1.7f, 3.2f, 3.2f);
            }

            if (p.ECG)
            {
                float m = x * .53f;
                using (var pen = new Pen(C(0xe4ffff, (int)(Pop * 228)), 1.1f))
                    g.DrawLines(pen, new PointF[] { new PointF(m - 8, y), new PointF(m - 3, y - 1), new PointF(m - 1, y - 6 * Pop), new PointF(m + 1, y), new PointF(m + 4, y - 2), new PointF(m + 8, y) });
            }

            if (p.NoParticles)
                return;
            for (int i = 0; i < (int)(16 * k); i++)
            {
                float life = Clamp((t - .025 * (i % 11) - .03) / (.58 + .042 * (i % 9)));
                if (life <= 0 || life >= 1)
                    continue;
                float v = (i * 43 % 19) / 19f;
                float py = (i % 4 == 0 ? .08f : .88f) * h + (v - .48f) * (float)Math.Sin(life * 3) * Math.Min(16, h * .55f) + life * life * 4 - 3 * life;
                float px = surface(Clamp(py / h), 0) + life * (13 + i * 17 % 32) * k;
                float r = (1.25f + i % 4 * .32f) * (.93f - life * .27f) * k;
                int alpha = (int)(235 * Math.Sin(Math.PI * life));
                if (py > .24 * h && py < .72 * h)
                    alpha /= 3;
                using (var pen = new Pen(C(0x295c7c, alpha * 2 / 3), .65f))
                    g.DrawEllipse(pen, px - r, py - r, r * 2, r * 2);
                using (var fill = new SolidBrush(C(0xfaffff, alpha)))
                    g.FillEllipse(fill, px - r, py - r, r * 2, r * 2);
                Box(g, C(0xffffff, alpha), px - .5f * r, py - .7f * r, r * .94f, r * .85f);
            }
        }

        Color Warning(bool strip = false)
        {
            var tier = e.Alert(Now);
            if (tier == 0) return strip ? C(0x07877e, 240) : Ink;
            int a = 255;
            if (tier >= 2 && !p.NoBreath)
            {
                double wave = Math.Cos(System.Diagnostics.Stopwatch.GetTimestamp() *
                    (3.2 / System.Diagnostics.Stopwatch.Frequency));
                a = (int)(strip ? 192 + 62 * wave : 218 + 36 * wave);
            }
            if (strip)
            {
                if (tier == 3) return C(0xd32626, a);
                if (tier == 2) return C(0xeb680c, a);
                double fade = Clamp((3600 - (e.Data.MainWindow().End - Now)) / 1800d);
                return C(0xff941f, (int)(155 + 90 * fade));
            }
            if (tier == 3) return C(0xc12324, a);
            if (tier == 2) return C(0xb34908, a);
            var amber = C(0xad5311);
            float t = .6f + .4f * Clamp((3600 - (e.Data.MainWindow().End - Now)) / 1800d);
            int Mix(int from, int to) => (int)(from + t * (to - from));
            return Color.FromArgb(Mix(Ink.R, amber.R), Mix(Ink.G, amber.G), Mix(Ink.B, amber.B));
        }

        void Price(Graphics g, float x, float y, float w, float h, float size, int align = 1)
        {
            var value = e.PrimaryValue(Now);
            var c = Warning();
            string s = p.TokenPrimary && e.Unpriced(DateTime.Today) ? T("未计价", "Unpriced") : Money(p, value);
            if (!p.TokenPrimary && !value.HasValue)
                s = EstimateStatus();
            string old = Money(p, OldValue);
            if (s.Length >= 8) size = Math.Min(size, w / (.68f * s.Length));
            if (p.NoRoll || Roll >= 1 || !value.HasValue || !OldValue.HasValue || old.Length != s.Length || old == s)
            {
                Text(g, s, x, y, w, h, size, c, true, align);
                return;
            }

            var state = g.Save();
            g.SetClip(new RectangleF(x, y, w, h), CombineMode.Intersect);
            float z = Roll * Roll * (3 - 2 * Roll), dy = OldValue > value ? h : -h;
            Text(g, old, x, y + z * dy, w, h, size, c, true, align);
            Text(g, s, x, y + (z - 1) * dy, w, h, size, c, true, align);
            g.Restore(state);
        }

        internal string TaskReceipt(long now)
        {
            if (p.NoToast || e.LastFinish <= 0 || now < e.LastFinish || now - e.LastFinish >= 4) return null;
            string cost = e.LastTask >= 0 ? T("本次估算  ", "Task  ") + Money(p, e.LastTask, "−") : null;
            var cache = e.LastTaskCache;
            if (cache.Partial || cache.Input == 0) return cost;
            string hit = T("命中 ", "Cache hit ") + cache.Rate;
            return cost == null ? T("本次任务  ", "Task  ") + hit : cost + "   ·   " + hit;
        }

        void Compact(Graphics g, float w, float h)
        {
            string receipt = TaskReceipt(Now);
            if (receipt != null || !p.NoLoss && e.LastReset > 0 && Now - e.LastReset < 4)
            {
                string reset = e.Data.WeeklyOnly ? T("周额度已重置", "Weekly reset") : T("5 小时额度已重置", "5h reset");
                Text(g, receipt ?? reset, 6, 0, w - 12, h - 2, 12, Ink, true, 1);
                return;
            }

            if (p.Layout == 0 && p.Fields == "0,1,2,3" && w >= 292)
            {
                float left = (w - 292) / 2;
                Price(g, left + 11, 0, 77, h - 2, 14);
                Text(g, Field(1), left + 87, 0, 57, h - 2, 11, Muted, false, 1);
                Box(g, Color.FromArgb(42, Ink), left + 149, h / 2 - 6, .9f, 10);
                if (e.Data.WeeklyOnly)
                {
                    Text(g, T("周剩余", "Weekly"), left + 158, 0, 53, h - 2, 11, WeekColor, true, 1);
                    Text(g, Percent(e.Data.Week, Now), left + 211, 0, 60, h - 2, 12, Ink, true, 1);
                }
                else for (int i = 0; i < 2; i++)
                {
                    float start = left + 157 + i * 61;
                    Text(g, i == 0 ? "5H" : "7D", start, 0, 20, h - 2, 9.5f, i == 0 ? FiveColor : WeekColor, true, 1);
                    Text(g, Percent(i == 0 ? e.Data.MainWindow() : e.Data.Week, Now), start + 19, 0, 39, h - 2, 12, Ink, true, 1);
                }
                if (!e.Ready || !e.Data.MainWindow().Valid(Now) || Now - e.Data.MainWindow().Seen > 300)
                    Box(g, Muted, left + 277, h / 2 - 3, 3, 3);
                return;
            }
            int[] keys = p.Layout == 3 && e.Alert(Now) > 0 ? new[] { 0, 1, 2 } : p.Keys();
            if (e.Data.WeeklyOnly)
                keys = keys.Select(k => k == 3 ? 2 : k == 4 ? 1 : k).Distinct().ToArray();
            int wanted = keys.Sum(FieldWidth) + (p.Layout == 1 ? 36 : 0);
            float x = (w - wanted) / 2;
            foreach (var i in keys)
            {
                float fw = FieldWidth(i);
                if (i == 0)
                    Price(g, x, 0, fw, h - 2, 14);
                else
                {
                    if (p.Layout == 1 && (i == 2 || i == 3))
                    {
                        Ring(g, x + 2, h / 2 - 8, 14, i == 2 ? e.Data.MainWindow() : e.Data.Week, 1.75f);
                        x += 18;
                    }

                    Text(g, Field(i), x, 0, fw, h - 2, i == 2 || i == 3 ? 12 : 11.2f, i == 2 || i == 3 ? Ink : Muted, i == 2 || i == 3, 1);
                }

                x += fw;
            }

            if (!e.Ready || !e.Data.MainWindow().Valid(Now) || Now - e.Data.MainWindow().Seen > 300)
                Box(g, Muted, w - 17, h / 2 - 2, 4, 4);
        }

        void Ring(Graphics g, float x, float y, float d, Window s, float r)
        {
            float amount = s.Valid(Now) ? Fill(s) : 0;
            FineArt.Paint(g, new RectangleF(x-r,y-r,d+2*r,d+2*r), new { Ink, r, amount }, layer =>
            {
                using (var back = new Pen(Color.FromArgb(43, Ink), r))
                    layer.DrawEllipse(back, x, y, d, d);
                if (amount > 0)
                    using (var pen = new Pen(Ink, r)
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round
                    })
                        layer.DrawArc(pen, x, y, d, d, -90, amount * 360);
            });
        }

        void Gauges(Graphics g, float w, float h)
        {
            var main = e.Data.MainWindow();
            int count = e.Data.WeeklyOnly ? 1 : 2;
            long now = Now;
            for (int i = 0; i < count; i++)
            {
                var q = i == 0 ? main : e.Data.Week;
                bool weekly = i == 1 || count == 1;
                string label = weekly ? "7D" : "5H";
                Color tone = weekly ? WeekColor : FiveColor;
                Color light = weekly ? C(0x85b2e2) : C(0x4aceb5);
                float left = !q.Valid(now) ? 0 : Fill(q);
                string value = Percent(q, now);
                if (p.Style == 6)
                {
                    float y = h / 2 + (count == 1 ? 0 : i == 0 ? -10 : 10);
                    float length = w - 86;
                    Text(g, label, 7, y - 9, 25, 18, 10, tone, true, 1);
                    Text(g, value, w - 52, y - 10, 43, 20, 11.5f, Ink, true, 2);
                    FineArt.Paint(g, new RectangleF(35,y-3,length,6), new { tone, light, left }, layer =>
                    {
                        FillBox(layer, Color.FromArgb(35, tone), 35, y - 3, length, 6, 3);
                        if (left > 0)
                        {
                            float fill = length * left;
                            using (var path = Shape(35, y - 3, fill, 6, Math.Min(3, fill / 2)))
                            using (var brush = new LinearGradientBrush(new PointF(35, y), new PointF(35 + fill, y), tone, light))
                                layer.FillPath(brush, path);
                        }
                    });
                    if (i == 0) Marker(g, TimeLeft(now), 35, length, y, 1);
                    continue;
                }

                bool dial = p.Style == 7;
                float x = dial ? w / 2 + (count == 1 ? 0 : i == 0 ? -31 : 31) : w / 2;
                float cy = dial ? 33 : h / 2;
                float radius = dial ? 25 : i == 0 ? 24 : 18.5f;
                float stroke = dial ? 4 : i == 0 ? 3.6f : 2.5f;
                float start = dial ? 135 : -90, sweep = dial ? 270 : 360;
                var bounds = new RectangleF(x - radius, cy - radius, 2 * radius, 2 * radius);
                FineArt.Paint(g, RectangleF.Inflate(bounds,stroke,stroke), new { tone, light, left, stroke, start, valid = q.Valid(now) }, layer =>
                {
                    using (var brush = new LinearGradientBrush(bounds, light, tone, 55f))
                    using (var pen = new Pen(Color.FromArgb(35, tone), stroke)
                        { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        if (!q.Valid(now)) pen.DashStyle = DashStyle.Dot;
                        layer.DrawArc(pen, bounds, start, sweep);
                        if (left > 0)
                        {
                            pen.Brush = brush;
                            layer.DrawArc(pen, bounds, start, sweep * left);
                        }
                    }
                });
                if (dial)
                {
                    Text(g, value, x - 23, cy - 11, 46, 21, 12, Ink, true, 1);
                    Text(g, label, x - 16, cy + 10, 32, 17, 10, tone, true, 1);
                }
                else if (i == 0)
                    Text(g, value, x - 18, cy - 10, 36, 20, value.Length > 4 ? 9.5f : 11, Ink, true, 1);
            }
        }

        internal string EstimateStatus() => e.WaitingForAccount ? T("同步中", "Syncing") :
            e.Data.MainWindow().Valid(Now) ? T("校准中", "Learning") : "—";

        void Expanded(Graphics g, float w, float h)
        {
            string quota = e.Data.WeeklyOnly ? T("周额度剩余估值", "Weekly remaining") : T("5 小时剩余估值", "5h remaining");
            string tokens = T("今日 Token 等值", "Local tokens today");
            Text(g, p.TokenPrimary ? tokens : quota, 15, 9, 163, 16, 10.5f, Muted);
            Text(g, p.TokenPrimary ? quota : tokens, w - 178, 9, 163, 16, 10.5f, Muted, false, 2);
            Price(g, 13, 22, 165, 29, 22, 0);
            double? other = p.TokenPrimary ? e.Money(Now) : e.TokenValue(DateTime.Today);
            string secondary = other.HasValue ? Money(p, other) : "—";
            if (!other.HasValue && p.TokenPrimary)
                secondary = EstimateStatus();
            if (!p.TokenPrimary && e.Unpriced(DateTime.Today))
                secondary = T("未计价", "Unpriced");
            Text(g, secondary, w - 178, 23, 164, 28, secondary.Length > 10 ? 14 : 18, Ink, true, 2);

            const float inset = 17, start = 43;
            float rail = w - start - 139;
            for (int i = e.Data.WeeklyOnly ? 1 : 0; i < 2; i++)
            {
                var q = i == 0 ? e.Data.MainWindow() : e.Data.Week;
                var accent = i == 0 ? C(0x09857e) : C(0x5076b7);
                float y = 50 + 21 * (e.Data.WeeklyOnly ? 0 : i);
                double time = q == e.Data.MainWindow() ? TimeLeft(Now) : -1;
                if (time >= 0) accent = PaceColor(Fill(q) - time);
                Text(g, i == 0 ? "5H" : "7D", 15, y, 27, 19, 12, accent, true);
                Box(g, C(0xdce8ed), start, y + 7, rail, 5);
                if (q.Valid(Now))
                    Box(g, accent, start, y + 7, rail * Fill(q), 5);
                Marker(g, time, start, rail, y + 9.5f, 1);
                if (e.Data.WeeklyOnly && time >= 0)
                {
                    double gap = q.Left / 100 - time;
                    string hint = gap > .03 ? T("用量宽裕", "Comfortable") :
                        gap < -.03 ? T("消耗偏快", "Ahead of pace") : T("消耗均衡", "On pace");
                    if (q.Left <= 0) hint = T("周额度已用完", "Weekly quota used up");
                    else if (gap < -.03 && time <= .95 && q.Used >= 3)
                    {
                        int hours = (int)Math.Round(-gap * 16800 / q.Used);
                        if (hours > 0) hint += T(" · 按本周均速预计提前 " + hours + " 小时用完",
                            " · At this rate, runs out " + hours + "h early");
                    }
                    Text(g, hint, 15, 72, w - 30, 18, 11, Ink);
                }
                Text(g, Percent(q, Now), w - 138, y, 51, 19, 12, Ink, true, 2);
                Text(g, Countdown(q, Now, true), w - 86, y, 71, 19, 11, Muted, false, 2);
            }

            Text(g, Field(5), 15, 93, 99, 20, 12, Ink, true);
            Text(g, T("最近命中 ", "Last hit ") + e.LastCache.Rate, 115, 93, 106, 20, 11, FiveColor, true, 1);
            bool active = e.Active;
            string status = active ? Field(7) : Field(9);
            if (active)
            {
                using (var font = new Font(p.English ? "Segoe UI" : "Microsoft YaHei UI", 11, GraphicsUnit.Pixel))
                {
                    float x = w - 15 - Math.Min(116, g.MeasureString(status, font).Width) - 8;
                    Box(g, C(0x19a98c, 22), x - 3, 97, 12, 12, 6);
                    Box(g, C(0x19a98c), x, 100, 6, 6);
                }
            }
            Text(g, status, w - 131, 93, 116, 20, 11, Ink, false, 2);
            Box(g, C(0xdce7eb), inset, 116, w - 2 * inset, 1);
            bool missing = e.Ready && !e.Data.MainWindow().Valid(Now);
            float column = p.English ? 100 : 87;
            Text(g, Source(), 15, 121, column, 18, 10, Muted);
            if (!e.Data.WeeklyOnly) Text(g, Source(true), 15 + column, 121, column, 18, 10, Muted);
            Text(g, missing ? T("设置 › 数据源", "Settings › Sources") : Field(8),
                15 + 2 * column, 121, w - 30 - 2 * column, 18, 10, Muted, false, 2);
        }
    }
}

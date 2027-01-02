using System;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static Noun.Draw;

namespace Noun
{
    internal sealed class Dashboard : DisplayForm
    {
        readonly Bitmap logo;
        readonly Engine e;
        int period, pick = -1, cell = -1;
        internal int SelectedPeriod => period;
        internal event Action PeriodChanged;
        internal const int LogicalHeight = 622;
        const int Tabs = 432, TabWidth = 62, PlotLeft = 290, PlotRight = 674, HeatTop = 453;
        float scale => ClientSize.Width / 732f;
        int hot = -1;
        Color ink, muted, accent, rule;
        string T(string z, string a) => e.P.T(z, a);
        public Dashboard(Engine engine)
        {
            e = engine;
            int saved = e.P.DashboardPeriod;
            period = saved >= 0 && saved <= 2 ? saved : 1;
            Text = T("PULSE   用量概览", "PULSE   Usage");
            Icon = Draw.Icon();
            using (var large = Draw.Icon(96))
                logo = large.ToBitmap();
            Disposed += (s, a) => logo.Dispose();
            DoubleBuffered = true;
            MaximizeBox = false;
            KeyPreview = true;
            ink = C(0x123342);
            muted = C(0x54687b);
            accent = C(0x087970);
            rule = Color.FromArgb(31, ink);
            PrepareDisplay(new Size(732, LogicalHeight));
            KeyDown += (o, a) =>
            {
                if (a.KeyCode == Keys.Escape)
                    Close();
                else if (a.KeyCode == Keys.Left || a.KeyCode == Keys.Right)
                {
                    pick = Math.Min(Filled - 1, Math.Max(0, (pick < 0 ? peakIndex : pick) + (a.KeyCode == Keys.Left ? -1 : 1)));
                    Invalidate();
                }
            };
            MouseMove += (o, m) =>
            {
                float x = m.X / scale, y = m.Y / scale;
                int col = (int)Math.Floor((x - 28) / 13), row = (int)Math.Floor((y - HeatTop) / 13);
                int c = col >= 0 && col < 52 && row >= 0 && row < 7 ? col * 7 + row : -1;
                int j = BarAt(x, y);
                int button = HeaderAt(x, y);
                if (j != pick || cell != c || hot != button)
                {
                    pick = j;
                    cell = c;
                    hot = button;
                    Invalidate();
                }
                Cursor = hot >= 0 ? Cursors.Hand : j >= 0 || c >= 0 ? Cursors.Cross : Cursors.Default;
            };
            MouseLeave += (o, a) => { hot = cell = pick = -1; Invalidate(); };
            MouseClick += (o, m) =>
            {
                if (m.Button != MouseButtons.Left) return;
                int button = HeaderAt(m.X / scale, m.Y / scale);
                if (button == 4) Close();
                else if (button == 3) WindowState = FormWindowState.Minimized;
                else if (button >= 0) SelectPeriod(button);
            };
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x84 || m.Result != (IntPtr)1 || scale <= 0) return; // WM_NCHITTEST, HTCLIENT
            var pt = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
            if (pt.Y < 70 * scale && HeaderAt(pt.X / scale, pt.Y / scale) < 0)
                m.Result = (IntPtr)2; // HTCAPTION
        }

        internal static int HeaderAt(float x, float y)
        {
            if (y < 20 || y >= 54) return -1;
            if (x >= Tabs && x < Tabs + TabWidth * 3) return (int)((x - Tabs) / TabWidth);
            if (x >= 638 && x < 674) return 3;
            if (x >= 682 && x < 718) return 4;
            return -1;
        }

        int peakIndex;
        int Filled => period == 0 ? DateTime.Now.Hour + 1 : period == 1 ? ((int)DateTime.Today.DayOfWeek + 6) % 7 + 1 : DateTime.Today.Day;
        internal int BarAt(float x, float y)
        {
            if (x < PlotLeft || x >= PlotRight || y < 141 || y >= 359) return -1;
            int index = (int)((x - PlotLeft) * Count / (PlotRight - PlotLeft));
            return index < Filled ? index : -1;
        }

        internal void SelectPeriod(int value)
        {
            if (value < 0 || value > 2) return;
            bool changed = period != value;
            period = value;
            pick = cell = -1;
            Invalidate();
            if (changed)
            {
                e.P.DashboardPeriod = value;
                PeriodChanged?.Invoke();
            }
        }

        int Count => period == 0 ? 24 : period == 1 ? 7 : DateTime.DaysInMonth(DateTime.Today.Year, DateTime.Today.Month);

        internal static Dictionary<DateTime, long> DailyTotals(Engine engine, DateTime today,
            out bool accountDays, out bool localToday)
        {
            accountDays = engine.P.AccountDays && engine.CloudDays.Count > 0;
            localToday = !accountDays;
            if (!accountDays)
                return engine.Hours.GroupBy(x => x.Key.Date).ToDictionary(x => x.Key, x => x.Sum(a => a.Value));

            // Account totals can lag. Replace only today's bucket in the display copy.
            var totals = new Dictionary<DateTime, long>(engine.CloudDays);
            long local = engine.Day(today);
            localToday = !totals.TryGetValue(today, out long account) || local > account;
            if (localToday) totals[today] = local;
            return totals;
        }

        static long Unix(DateTime d) => new DateTimeOffset(d).ToUnixTimeSeconds();

        internal static DateTime PeriodStart(DateTime today, int tab) =>
            tab == 0 ? today.Date : tab == 1 ? today.Date.AddDays(-(((int)today.DayOfWeek + 6) % 7))
            : today.Date.AddDays(1 - today.Day);

        internal static (double average, double unused, int count, double current) Usage(Engine engine, int tab, long now)
        {
            var start = PeriodStart(Json.Local(now), tab);
            var average = engine.UsedIn(Unix(start), now + 1, out double unused, out int count);
            var live = engine.Data.MainWindow();
            return (average, unused, count, live.Valid(now) ? live.Used : -1);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            var g = args.Graphics;
            Setup(g);
            if (scale <= 0) return;
            g.ScaleTransform(scale, scale);
            using (var b = new LinearGradientBrush(new Rectangle(0, 0, 732, LogicalHeight), C(0xfbffff), C(0xebf3f9), 40f))
                g.FillRectangle(b, 0, 0, 733, LogicalHeight + 2);
            void Txt(string s, float x, float y, float w, float h, float size, Color c, bool bold = false, int a = 0) => Draw.Text(g, s, x, y, w, h, size, c, bold, a);
            void Panel(float x, float y, float width, float height, bool tinted)
            {
                using (var path = Shape(x, y, width, height, 15))
                using (var fill = new LinearGradientBrush(new RectangleF(x, y, width, height),
                    tinted ? C(0xd9f5ef) : C(0xffffff, 222), tinted ? C(0xebf9f6) : C(0xffffff, 175), 35f))
                using (var border = new Pen(C(0xffffff, 220), 1))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(border, path);
                }
            }
            g.DrawImage(logo, new Rectangle(28, 22, 30, 30));
            Txt("P U L S E", 67, 17, 104, 38, 18, ink, true);
            Box(g, rule, 168, 27, 1, 20);
            Txt(T("用量概览", "Usage"), 181, 17, 165, 39, 14, ink, true);
            Box(g, C(0xe7eff3), Tabs - 3, 20, 3 * TabWidth + 6, 34, 11);
            for (int i = 0; i < 3; i++)
            {
                int left = Tabs + i * TabWidth;
                if (i == period || hot == i)
                    Box(g, Color.FromArgb(i == period ? 255 : 115, Color.White), left, 23, TabWidth, 28, 8);
                Txt(T("今日 本周 本月", "Today Week Month").Split(' ')[i], left, 20, TabWidth, 34, 12, i == period ? accent : muted, i == period, 1);
            }
            if (hot == 3 || hot == 4)
                Box(g, hot == 4 ? C(0xd93d48) : rule, hot == 4 ? 682 : 638, 20, 36, 34, 9);
            FineArt.Paint(g, new RectangleF(647,30,61,15), new { muted, close = hot == 4 }, layer =>
            {
                using (var pen = new Pen(muted, 1.45f))
                {
                    layer.DrawLine(pen, 650, 37, 662, 37);
                    if (hot == 4) pen.Color = Color.White;
                    layer.DrawLine(pen, 695, 32, 705, 42);
                    layer.DrawLine(pen, 695, 42, 705, 32);
                }
            });
            long now = Json.Now;
            DateTime today = Json.Local(now).Date;
            var start = PeriodStart(today, period);
            int length = Count;
            var data = new long[length];
            // Only the hourly chart requires local data. All tabs share the same daily series.
            var byDay = DailyTotals(e, today, out bool accountDays, out bool localToday);
            string accountSource = T("账户日汇总", "Account daily totals");
            string localSource = T("本机记录", "On this device");
            string dailySource = !accountDays ? localSource : localToday
                ? T("历史用账户 · 今日用本机", "Account · Today local") : accountSource;
            long Day(DateTime d) => byDay.TryGetValue(d, out var val) ? val : 0;
            for (int i = 0; i < length; i++)
            {
                if (period == 0)
                    e.Hours.TryGetValue(start.AddHours(i), out data[i]);
                else
                    data[i] = Day(start.AddDays(i));
            }

            var (util, loss, records, current) = Usage(e, period, now);
            string[] labels =
            {
                T("Token 用量", "Tokens"),
                period == 0 ? T("今日平均利用率", "Avg. utilization · Today") :
                    period == 1 ? T("本周平均利用率", "Avg. utilization · Week") :
                    T("本月平均利用率", "Avg. utilization · Month"),
                T("未用额度估值", "Unused estimate")
            };
            string[] values =
            {
                e.Ready ? Unit(data.Sum()) : "…",
                util < 0 ? "—" : util.ToString("0.#") + "%",
                loss < 0 || e.P.HideCost ? "—" : Money(e.P, loss)
            };
            for (int i = 0; i < 3; i++)
            {
                int y = 75 + i * 104;
                Panel(28, y, 194, 94, i == 0);
                Txt(labels[i], 44, y + 11, 165, 20, 12, muted);
                Txt(values[i], 41, y + 28, 175, 37, Math.Min(27, 250f / values[i].Length), i == 0 ? accent : ink, true);
            }

            bool mixed = period != 0 && accountDays;
            string tokenSource = mixed
                ? (localToday ? T("账户 + 本机", "Account + local") : T("账户日汇总", "Account daily"))
                : T("本机", "Local") + " · " + e.FileCount;
            Txt(tokenSource, 116, 86, 91, 20, 10, muted, false, 2);
            var cache = e.CacheBetween(start, today);
            string hitLabel = mixed ? T("本机缓存命中率", "Local cache hit") : T("缓存命中率", "Cache hit rate");
            if (cache.Partial && cache.Input > 0)
                hitLabel = T("本机命中率 · 部分", "Local hit · partial");
            Txt(hitLabel, 44, 139, 112, 18, 11, muted);
            Txt(cache.Rate, 156, 139, 51, 18, 11, accent, true, 2);
            string window = e.Data.WeeklyOnly ? "7D" : "5H";
            string liveLabel = e.Previewing ? T("缓存 ", "Cached ") + window :
                T("当前 " + window + " 已用", window + " used");
            Txt(liveLabel, 44, 243, 81, 18, 11, muted);
            Box(g, C(0xdfebee), 125, 250, 36, 5);
            if (current > 0) Box(g, accent, 125, 250, 36 * Clamp(current / 100), 5);
            Txt(current < 0 ? "—" : current.ToString("0.#") + "%", 161, 243, 46, 18, 11, accent, true, 2);
            Txt(records == 0 ? T("暂无已结算周期", "No closed windows") :
                T("已结算周期", "Closed windows") + " · " + records, 44, 347, 171, 18, 11, muted);

            Panel(237, 75, 467, 302, false);
            int filled = Math.Min(Filled, length);
            peakIndex = Math.Min(filled - 1, Array.IndexOf(data, data.Max()));
            int selected = pick < 0 ? peakIndex : Math.Min(filled - 1, pick);
            string Label(int i) => period == 0 ? i.ToString("D2") + ":00" : period == 1 ? T("周一 周二 周三 周四 周五 周六 周日", "Mon Tue Wed Thu Fri Sat Sun").Split(' ')[i] : (i + 1).ToString();
            Txt(T("Token 趋势", "Token activity"), 253, 92, 175, 26, 15, ink, true);
            string badge = period == 2 ? start.AddDays(selected).ToString("MM/dd") : Label(selected);
            Box(g, C(0xe1f4ef), 456, 92, 230, 26, 8);
            Txt(badge + "  ·  " + data[selected].ToString("N0") + " tokens", 456, 92, 230, 26, 11.5f, accent, true, 1);
            double max = Math.Max(3, data.Max());
            double step = Math.Pow(10, Math.Floor(Math.Log10(max)) - 1);
            max = Math.Ceiling(max / (3 * step)) * 3 * step;
            const int bottom = 329, height = 180;
            using (var grid = new Pen(C(0xd6e5eb), 1) { DashStyle = DashStyle.Dash })
            {
                for (int i = 0; i <= 3; i++)
                {
                    int y = bottom - i * height / 3;
                    Txt(Unit(max * i / 3), 239, y - 9, 46, 18, 10, muted, false, 2);
                    float center = ((float)Math.Floor(y * scale) + .5f) / scale;
                    g.DrawLine(grid, PlotLeft, center, PlotRight, center);
                }
            }

            float slot = (PlotRight - PlotLeft) / (float)length;
            float width = Math.Min(28, slot * .66f);
            for (int i = 0; i < length; i++)
            {
                float x = PlotLeft + (i + .5f) * slot;
                bool focus = i == selected;
                if (period == 1 || i == 0 || i == length - 1 || period == 0 && i % 6 == 0 || period == 2 && (i + 1) % 5 == 0 && length - i > 2)
                    Txt(Label(i), x - 24, 333, 48, 23, 10.5f, focus ? accent : muted, focus, 1);
                if (i >= filled) continue;
                float h = data[i] == 0 ? 0 : Math.Max(2, (float)(height * (data[i] / max)));
                float y = bottom - h;
                if (h > 0)
                {
                    FineArt.Paint(g, new RectangleF(x-width/2,y,width,h), new { focus }, layer =>
                    {
                        using (var path = Shape(x - width / 2, y, width, h, 6))
                        using (var fill = new LinearGradientBrush(new RectangleF(x - width / 2, y, width, h),
                            focus ? C(0x0a9589) : C(0x5b87c2), focus ? C(0x0a9589) : C(0xaccbe9), 90f))
                            layer.FillPath(fill, path);
                    });
                }
                else if (focus)
                    Box(g, accent, x - width / 2, bottom - 2, width, 2);
                if (period == 1)
                    Txt(Unit(data[i]), x - slot / 2, y - 20, slot, 18, 10, focus ? accent : muted, true, 1);
            }

            Txt(T("年度活跃度", "Annual activity"), 28, 404, 200, 25, 15, ink, true);
            var first = today.AddDays(6 - ((int)today.DayOfWeek + 6) % 7 - 363);
            int active = 0, prev = -5;
            long peak = Math.Max(1, byDay.Where(x => x.Key >= first && x.Key <= today).Select(x => x.Value).DefaultIfEmpty().Max());
            int[] shades = { 0xe2ecf0, 0xceebe7, 0x9bdbd1, 0x58beaf, 0x1e9f94, 0x08786f };
            Color Shade(int k) => C(shades[k]);
            for (int i = 0; i < 364; i++)
            {
                var date = first.AddDays(i);
                int x = 28 + i / 7 * 13, y = HeatTop + i % 7 * 13;
                if ((i == 0 || date.Day == 1) && i / 7 - prev >= 3 && i / 7 < 50)
                {
                    Txt(date.ToString(e.P.English ? "MMM" : "M月", System.Globalization.CultureInfo.InvariantCulture), x - 1, 430, 46, 19, 10, muted);
                    prev = i / 7;
                }

                if (date > today)
                    continue;
                long amount = Day(date);
                if (amount > 0)
                    active++;
                int rank = (int)Math.Ceiling(Math.Sqrt((double)amount / peak) * 5);
                Box(g, Shade(rank), x, y, 10.6f, 10.6f, 2);
                if (cell == i)
                    using (var pen = new Pen(ink, 1))
                        g.DrawRectangle(pen, x - 1, y - 1, 12, 12);
            }

            Txt(T("活跃 " + active + " 天", active + " active days"), 510, 406, 190, 22, 12, muted, false, 2);
            DateTime hovered = first.AddDays(cell);
            bool showCell = cell >= 0 && hovered <= today;
            string sourceLabel = !showCell ? dailySource :
                !accountDays || (hovered == today && localToday) ? localSource : accountSource;
            string detail = showCell
                ? hovered.ToString("yyyy/MM/dd") + "   ·   " + Day(hovered).ToString("N0") + " tokens"
                : T("近 52 周 · 每格代表一天", "52 weeks · One cell per day");
            Txt(detail + "   ·   " + sourceLabel, 28, 548, 480, 22, 11, muted);
            Txt(T("少", "Less"), 539, 549, 42, 20, 11, muted, false, 2);
            for (int i = 0; i < 6; i++)
                Box(g, Shade(i), 589 + i * 12, 554, 9, 9, 2);
            Txt(T("多", "More"), 666, 548, 43, 22, 11, muted);
            Box(g, rule, 28, 576, 676, 1);
            using (var sources = new Painter(e))
            {
                for (int i = 0; i < 2; i++)
                {
                    int x = 28 + i * 130;
                    string source = sources.Source(i == 1);
                    Txt(source.Substring(0, 2), x - 2, 583, 25, 28, 11, i == 0 ? accent : C(0x5076b7), true);
                    Txt(source.Substring(3), x + 20, 583, 106, 28, 11, muted);
                }
            }
            string status = e.RpcStatus;
            string samples = T("估值样本 ", "Samples ") + e.Data.Samples.Count;
            if (status.Length > 0)
            {
                bool synced = status == T("官方接口已同步", "Account synced");
                Box(g, synced ? C(0x15a78e) : muted, 397, 594, 6, 6);
                Txt(status, 410, 583, 181, 28, 11, muted);
            }
            Txt(samples, 592, 583, 112, 28, 11, muted, false, 2);
        }
    }
}

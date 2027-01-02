using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows.Forms;
using System.Reflection;
using System.Threading;
using static Noun.Draw;

[assembly: AssemblyTitle("PULSE")]
[assembly: AssemblyProduct("PULSE")]
[assembly: AssemblyDescription("PULSE Desktop for Windows 11")]
[assembly: AssemblyVersion("1.5.0.0")]
namespace Noun
{
    static class App
    {
        [STAThread]
        public static void Main()
        {
            using (var mutex = new Mutex(true, @"Local\NOUN-1356520a", out bool first))
            {
                if (!first)
                {
                    if (Environment.GetCommandLineArgs().Contains("--startup")) return;
                    MessageBox.Show("PULSE 已在运行。请查看系统托盘。\nPULSE is already running. Check the tray.", "PULSE");
                    return;
                }

                Win.SetProcessDpiAwarenessContext(new IntPtr(-4));
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var prefs = Json.Load<Preferences>(Preferences.FileName);
                // The desktop app always uses random cues. Only the preview tool selects individual effects.
                prefs.CueMode = CuePicker.RandomMode;
                bool introduce = !Welcome.Completed;
                while (true)
                {
                    using (var host = new Host(prefs, introduce: introduce))
                    {
                        Application.Run(host);
                        introduce = false;
                        if (!host.Restart)
                            break;
                    }
                }
            }
        }
    }

    // Only the UI thread consumes requests, after the previous query has finished.
    internal sealed class QuotaSchedule
    {
        long lastMs, lastTime;
        bool immediate = true, finished;
        long retryFive, retryWeek;
        long retryAt;
        int backoff;

        public void Failed(long ms)
        {
            backoff = backoff == 0 ? 5000 : Math.Min(backoff * 2, 60000);
            retryAt = ms + backoff;
        }

        public void Succeeded() { retryAt = 0; backoff = 0; }

        public void Refresh() => immediate = true;
        public void Observe(PointData row, long now)
        {
            if (row.Finish && row.At >= now - 15)
                finished = true;
        }

        public bool Start(long ms, long now, bool active, State data)
        {
            long elapsed = ms - lastMs;
            bool five = data.Five.End > lastTime && data.Five.End <= now;
            bool week = data.Week.End > lastTime && data.Week.End <= now;
            bool pending = (retryFive > 0 && data.Five.End == retryFive)
                        || (retryWeek > 0 && data.Week.End == retryWeek);
            if (!immediate && !five && !week && retryAt > ms) return false;
            if (!immediate && !five && !week && retryAt == 0 && !(finished && elapsed >= 10000)
                && !(pending && elapsed >= 15000)
                && elapsed < (active ? 30000 : 300000))
                return false;

            // Give the server one extra chance if its first response still has the old window.
            retryFive = five ? data.Five.End : 0;
            retryWeek = week ? data.Week.End : 0;
            immediate = finished = false;
            retryAt = 0;
            lastMs = ms;
            lastTime = now;
            return true;
        }
    }

    // Only accepted quota observations can produce a debit signal. A correction
    // followed by a return to the previous high is not a second debit.
    internal sealed class StripActivity
    {
        long end, lastDebit = -2000;
        double peak;
        public long LastTokenMs { get; private set; } = -2000;

        public void Observe(PointData row, Window accepted, bool live, long now, long ms)
        {
            bool fresh = live && row.At <= now + 1 && row.At >= now - 12;
            if (fresh && row.Tokens > 0) LastTokenMs = ms;
            if (accepted == null || (row.Short != accepted && row.Long != accepted)) return;
            if (end != accepted.End || !accepted.Valid(now))
            {
                end = accepted.End;
                peak = accepted.Used;
                lastDebit = -2000;
                return;
            }
            if (fresh && accepted.Used > peak) lastDebit = ms;
            peak = Math.Max(peak, accepted.Used);
        }

        public float Debit(long ms) => 1 - Clamp((ms - lastDebit) / 1350d);
    }

    // One outstanding compositor wait per window. A stalled desktop can still use its UI timer.
    internal sealed class FrameClock
    {
        bool pending;
        long requested;
        public bool TimerDue => !pending || Stopwatch.GetTimestamp() - requested >= Stopwatch.Frequency / 25;

        public async void Request(Action render)
        {
            if (pending) return;
            pending = true;
            requested = Stopwatch.GetTimestamp();
            int result = await Task.Run(() => Win.DwmFlush());
            if (result != 0 || Stopwatch.GetTimestamp() - requested < Stopwatch.Frequency / 500)
                await Task.Delay(12);
            pending = false;
            render();
        }
    }

    internal sealed class HoverMotion
    {
        float from, goal;
        double start, duration;

        internal float Step(float current, float next, double now, bool instant)
        {
            if (instant || current == next)
            {
                goal = next;
                duration = 0;
                return next;
            }
            if (goal != next || duration == 0)
            {
                from = current;
                goal = next;
                start = now;
                // Ease back from the visible size when the pointer reverses mid-transition.
                duration = (next > current ? 300 : 245) * Math.Sqrt(Math.Abs(next - current));
            }
            float t = Clamp((now - start) / duration);
            return t >= 1 ? goal : from + (goal - from) * Painter.Ease(t);
        }
    }

    // Retarget from the value on screen. Missing data never interpolates through zero.
    internal sealed class QuotaMotion
    {
        double start = -1, target = -1;
        double since;
        internal double Value { get; private set; } = -1;
        internal bool Step(double next, double now)
        {
            bool changed = target != next;
            if (changed)
            {
                start = Value < 0 || next < 0 ? next : Value;
                target = next;
                since = now;
            }
            float t = Clamp((now - since) / 770);
            Value = t >= 1 ? target : start + (target - start) * Painter.Ease(t);
            return changed || (start != target && t < 1);
        }
    }

    internal sealed partial class Host : Form
    {
        internal bool Presented, Restart;
        readonly Preferences p;
        readonly Engine e;
        readonly Painter art;
        Bitmap surface;
        readonly LogReader reader;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly Icon logo = Draw.Icon();
        readonly System.Windows.Forms.Timer frame = new System.Windows.Forms.Timer
        {
            Interval = 200
        };
        readonly Stopwatch watch = Stopwatch.StartNew();
        Screen screen;
        float scale = 1, monitorScale = 1, zoom;
        (float width, float height, float dpi, int style, bool mini, bool docked, float inset, float reveal) clipKey;
        readonly OverlayWindow rim = new OverlayWindow();
        Bitmap rimImage;
        readonly QuotaSchedule quota = new QuotaSchedule();
        StripActivity activity = new StripActivity();
        readonly ExhaustionCue cue = new ExhaustionCue();
        long lastCheck = -3000, lastPaint = -3000, lastScan = -3000, rollTime = -2000, resetTime = -2000;
        bool collapsed, wasAnimating;
        readonly FrameClock frames = new FrameClock();
        readonly HoverMotion hoverMotion = new HoverMotion();
        readonly QuotaMotion primary = new QuotaMotion(), weekly = new QuotaMotion();
        float pointerTarget = .5f;
        IntPtr foreground;
        double lastStepTime;
        bool hidden, drag, hold, inside, query, closing, hotkey, forcePaint = true;
        long entered;
        Point start, orig;
        Point? stripPointer;
        double? lastValue;
        Dashboard dash;
        ContextMenuStrip menu;
        string cli;
        string T(string cn, string en) => p.T(cn, en);
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x80 | 0x8000000;
                return cp;
            }
        }

        readonly bool registerHotkey;
        Welcome welcome;
        readonly bool introduce;
        public Host(Preferences prefs, bool registerHotkey = true, bool introduce = false)
        {
            this.introduce = introduce;
            this.registerHotkey = registerHotkey;
            p = prefs;
            e = new Engine(p, trackAccounts: true);
            if (!p.DisableRpc) loginStamp = LoginStamp();
            reader = new LogReader(p.Root);
            art = new Painter(e);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            Text = "PULSE";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(1, 1);
            Icon = logo;
            tray.Icon = logo;
            tray.Text = "PULSE";
            tray.MouseClick += (s, m) =>
            {
                if (m.Button == MouseButtons.Left)
                    Toggle();
            };
            frame.Tick += (s, a) =>
            {
                // Don't interleave a timer tick with a pending compositor frame.
                if (frames.TimerDue)
                    Tick();
            };
            MouseEnter += (s, a) => frame.Interval = 15;
            MouseLeave += (s, a) => frame.Interval = 15;
            MouseMove += (s, m) =>
            {
                if (hold && (Math.Abs(Cursor.Position.X - start.X) > 4 || Math.Abs(Cursor.Position.Y - start.Y) > 4) && p.Style != 0 && p.Style != 3 && p.Style != 4)
                {
                    drag = true;
                    cue.Cancel();
                    var pt = Cursor.Position;
                    Location = new Point(orig.X + pt.X - start.X, orig.Y + pt.Y - start.Y);
                    if (rim.Visible) rim.Location = Location;
                }

                if (art.Hover && !p.NoGlint)
                {
                    pointerTarget = Clamp(m.X / (double)Math.Max(1, Width));
                    if (!drag && !closing) frames.Request(NextFrame);
                }
            };
            MouseDown += (s, m) =>
            {
                if (m.Button == MouseButtons.Left)
                {
                    start = Cursor.Position;
                    orig = Location;
                    hold = true;
                    Capture = true;
                }
            };
            MouseUp += (s, m) =>
            {
                if (m.Button == MouseButtons.Right)
                {
                    menu.Show(Cursor.Position);
                    return;
                }

                hold = false;
                Capture = false;
                if (drag)
                {
                    drag = false;
                    var dest = Screen.FromPoint(Cursor.Position);
                    p.Monitor = dest.DeviceName;
                    p.Places[p.Monitor] = new[]
                    {
                        Left - dest.WorkingArea.Left + Width / 2,
                        Top - dest.WorkingArea.Top,
                        dest.WorkingArea.Width, dest.WorkingArea.Height
                    };
                    Save();
                    Reload();
                }
                else if (m.Button == MouseButtons.Left)
                    Details();
            };
        }

        protected override void OnShown(EventArgs a)
        {
            base.OnShown(a);
            hotkey = registerHotkey && Win.RegisterHotKey(Handle, 201, 0x4003, (uint)Keys.N);
            Win.Frost(Handle);
            tray.Visible = true;
            Reload();
            if (introduce)
            {
                welcome = new Welcome(p);
                welcome.FormClosed += (sender, args) =>
                {
                    welcome = null;
                    forcePaint = true;
                    lastCheck = -5000;
                    if (!closing) Tick();
                };
            }
            Tick();
            welcome?.Show();
            frame.Start();
        }

        protected override void WndProc(ref Message m)
        {
            // WM_POWERBROADCAST / PBT_APMRESUMEAUTOMATIC, including unattended wakes.
            if (m.Msg == 0x218 && m.WParam.ToInt32() == 0x12)
            {
                lastScan = -3000;
                quota.Refresh();
            }

            if (m.Msg == 0x312 && m.WParam.ToInt32() == 201)
            {
                Toggle();
                return;
            }

            if (m.Msg == 0x7e || m.Msg == 0x2e0 || m.Msg == 0x1a)
            {
                lastCheck = -3000;
                forcePaint = true;
            }

            if (m.Msg == 0x21)
            {
                m.Result = (IntPtr)3;
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnFormClosed(FormClosedEventArgs a)
        {
            closing = true;
            welcome?.Close();
            cue.Cancel();
            frame.Stop();
            frame.Dispose();
            tray.Visible = false;
            tray.Dispose();
            menu?.Dispose();
            art.Dispose();
            rim.Dispose();
            rimImage?.Dispose();
            surface?.Dispose();
            logo.Dispose();
            if (hotkey)
                Win.UnregisterHotKey(Handle, 201);
            dash?.Close();
            base.OnFormClosed(a);
        }

        public void Save()
        {
            try
            {
                Json.Save(Preferences.FileName, p);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "PULSE");
            }
        }

        void Toggle()
        {
            hidden = !hidden;
            forcePaint = true;
            Tick();
        }

        internal void Details()
        {
            if (dash == null || dash.IsDisposed)
            {
                dash = new Dashboard(e);
                dash.PeriodChanged += Save;
                dash.Show();
            }
            else if (dash.WindowState == FormWindowState.Minimized)
                dash.WindowState = FormWindowState.Normal;

            dash.FitCurrentScreen();
            dash.BringToFront();
            dash.Activate();
            // The widget does not take focus. If Windows declines activation,
            // raise the dashboard once and immediately return it to the normal band.
            if (Win.GetForegroundWindow() != dash.Handle)
            {
                dash.TopMost = true;
                dash.TopMost = false;
            }
        }

        int sourceRevision;
        void Options()
        {
            bool disabled = p.DisableRpc, days = p.AccountDays, english = p.English;
            string exe = p.Exe;
            cue.Cancel();
            using (var dlg = new Settings(e, hotkey))
            {
                dlg.Changed += () =>
                {
                    if (closing || p.Root != dlg.Before) return;
                    if (disabled != p.DisableRpc || days != p.AccountDays || exe != p.Exe)
                    {
                        sourceRevision++;
                        syncId++;
                        query = false;
                        if (!disabled && (exe != p.Exe || e.Previewing)) SwitchAccount("");
                        if (disabled != p.DisableRpc)
                        {
                            cue.Reset();
                            e.SetAccountMode(!p.DisableRpc);
                            loginStamp = p.DisableRpc ? 0 : LoginStamp();
                        }
                        disabled = p.DisableRpc;
                        days = p.AccountDays;
                        exe = p.Exe;
                        e.CloudDays.Clear();
                        cli = null;
                        quota.Refresh();
                    }
                    if (english != p.English)
                    {
                        english = p.English;
                        BuildMenu();
                        if (dash != null && !dash.IsDisposed)
                            dash.Text = T("PULSE   用量概览", "PULSE   Usage");
                    }
                    lastCheck = -5000;
                    forcePaint = true;
                    Tick();
                };
                dlg.ShowDialog(dash != null && dash.Visible && dash.WindowState != FormWindowState.Minimized ? dash : null);
                if (dlg.Before != p.Root)
                {
                    Restart = true;
                    Close();
                }
            }
        }

        // Implemented only by the standalone preview tool.
        partial void AddPreviewCommands();

        void Reload()
        {
            lastCheck = -5000;
            quota.Refresh();
            inside = false;
            zoom = 0;
            forcePaint = true;
            cli = null;
            BuildMenu();
        }

        void BuildMenu()
        {
            var old = menu;
            menu = new ContextMenuStrip
            {
                ShowImageMargin = false
            };
            void Item(string title, Action fn)
            {
                menu.Items.Add(title, null, (o, a) => fn());
            }

            Item(T("用量仪表盘", "Dashboard"), Details);
            Item(T("设置", "Settings"), Options);
            Item(T("立即刷新", "Refresh now"), () =>
            {
                quota.Refresh();
                lastScan = -3000;
                forcePaint = true;
            });
            Item(T("显示或隐藏", "Show / hide") + (hotkey ? "    Ctrl+Alt+N" : ""), Toggle);
            Item(T("重置位置", "Reset position"), () =>
            {
                p.Places.Clear();
                p.Monitor = "";
                p.Align = 1;
                hidden = false;
                Save();
                Reload();
            });
            Item(T("去看看作者", "Visit author on GitHub"), () =>
            {
                const string url = "https://github.com/longxiaoxiaoqi/PULSE";
                try
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    MessageBox.Show(T("无法打开浏览器，请手动访问", "Could not open the browser. Visit") +
                        Environment.NewLine + url, "PULSE");
                }
            });
            menu.Items.Add(new ToolStripSeparator());
            AddPreviewCommands();
            Item(T("退出 PULSE", "Quit PULSE"), Close);
            tray.ContextMenuStrip = menu;
            old?.Dispose();
            frame.Interval = 30;
        }

        internal void AcceptObservation(PointData row, bool live, long now)
        {
            e.Accept(row, live);
            long ms = watch.ElapsedMilliseconds;
            activity.Observe(row, e.Data.MainWindow(), live, now, ms);
            cue.Observe(row, e.Data, live, now, ms, p.AnimationMode());
            if (hidden || drag || closing) cue.Cancel();
            // Start the ripple on the next composition pass instead of losing up to 160 ms to idle polling.
            else if (live && welcome == null && IsHandleCreated) frames.Request(NextFrame);
        }

        async void Scan()
        {
            if (e.BusyRead)
                return;
            e.BusyRead = true;
            try
            {
                var batch = await Task.Run(() => reader.Poll());
                if (closing)
                    return;
                bool loaded = e.Ready;
                long reset = e.LastReset;
                long now = Json.Now;
                foreach (var row in batch)
                {
                    AcceptObservation(row, loaded, now);
                    if (loaded)
                        quota.Observe(row, now);
                }
                e.FileCount = reader.Files;
                e.Errors = reader.Errors;
                e.Ready = true;
                if (batch.Count > 0)
                {
                    if (e.LastReset > reset)
                        resetTime = watch.ElapsedMilliseconds;
                    if (p.DisableRpc) e.Persist();
                    forcePaint = true;
                    if (!loaded && batch.Count > 500)
                    {
                        batch.Clear();
                        await Task.Run(() => GC.Collect(2, GCCollectionMode.Forced, true, true));
                    }
                }

                if (!loaded)
                    forcePaint = true;
            }
            catch
            {
                e.Errors++;
            }
            finally
            {
                e.BusyRead = false;
            }
        }

        // Metadata only. The account identity itself comes from the CLI.
        long loginStamp;
        long LoginStamp()
        {
            try { return File.GetLastWriteTimeUtc(Path.Combine(p.Root, "auth.json")).Ticks; }
            catch { return 0; }
        }

        void SwitchAccount(string key)
        {
            if (!e.SelectAccount(key)) return;
            ResetAccountView();
        }

        void ResetAccountView()
        {
            cue.Reset();
            activity = new StripActivity();
            primary.Step(-1, 0);
            weekly.Step(-1, 0);
            art.Level = art.WeekLevel = -1;
            lastValue = null;
            resetTime = -2000;
            dash?.Invalidate();
            forcePaint = true;
        }

        int syncId;
        async void RefreshQuota()
        {
            int revision = sourceRevision, id = ++syncId;
            long stamp = loginStamp;
            bool published = false;
            bool Current() => !closing && !p.DisableRpc && id == syncId && revision == sourceRevision
                && stamp == loginStamp && stamp == LoginStamp();
            void Failed(string status)
            {
                SwitchAccount("");
                e.CloudDays.Clear();
                e.RpcStatus = status;
                quota.Failed(watch.ElapsedMilliseconds);
            }
            void Publish(PointData data)
            {
                SwitchAccount(data.AccountKey);
                long old = e.LastReset;
                AcceptObservation(data, true, Json.Now);
                if (old != e.LastReset) resetTime = watch.ElapsedMilliseconds;
                e.LastSync = Json.Now;
                e.RpcStatus = data.AccountKey.Length > 0 ? T("官方接口已同步 · 账号独立校准", "Account synced · separate calibration")
                    : T("无法识别账号 · 等待重试", "Unknown account · retrying");
                e.Persist();
                if (e.Stored.Length > 0) e.RpcStatus = e.Stored;
                if (data.AccountKey.Length > 0) quota.Succeeded();
                else quota.Failed(watch.ElapsedMilliseconds);
                published = true;
                query = false;
                forcePaint = true;
            }
            query = true;
            try
            {
                if (p.DisableRpc)
                {
                    quota.Succeeded();
                    e.RpcStatus = T("仅日志", "Logs only");
                    return;
                }

                string found = cli ?? await Task.Run(() => Rpc.Find(p));
                if (!Current()) return;
                cli = found;
                if (cli == null)
                {
                    Failed(T("未找到 codex.exe · 本地日志", "No codex.exe · local logs"));
                    return;
                }

                string current = cli;
                string home = p.Root;
                bool days = p.AccountDays;
                var identity = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var verified = new TaskCompletionSource<PointData>(TaskCreationOptions.RunContinuationsAsynchronously);
                var worker = Task.Run(() => Rpc.Query(current, home, days, 20000,
                    key => identity.TrySetResult(key), row => verified.TrySetResult(row)));
                // Keep all state transitions on the UI thread, including early cache display.
                if (await Task.WhenAny(identity.Task, worker) == identity.Task && Current())
                {
                    string key = await identity.Task;
                    if (!e.MatchesAccount(key))
                    {
                        SwitchAccount("");
                        if (e.PreviewAccount(key, Json.Now))
                        {
                            ResetAccountView();
                            e.RpcStatus = T("已加载账号缓存 · 同步中", "Account cache · syncing");
                            frames.Request(NextFrame);
                        }
                    }
                }
                if (await Task.WhenAny(verified.Task, worker) == verified.Task && Current())
                    Publish(await verified.Task);
                var data = await worker;
                if (!Current()) return;
                if (data == null)
                {
                    Failed(T("账户查询无数据 · 等待重试", "Account unavailable · retrying"));
                    return;
                }
                if (!published) Publish(data);
                if (days && data.Days != null && e.MatchesAccount(data.AccountKey))
                {
                    e.CloudDays = data.Days;
                    e.Revision++;
                    dash?.Invalidate();
                }
            }
            catch
            {
                if (!Current() || published) return;
                cli = null;
                Failed(T("查询失败 · 等待重试", "Account unavailable · retrying"));
            }
            finally
            {
                if (id == syncId) query = false;
                forcePaint = true;
            }
        }

        Rectangle Place(int w, int h)
        {
            var b = screen.Bounds;
            var a = screen.WorkingArea;
            int margin = (int)(10 * scale);
            int x = p.Align == 0 ? a.Left + margin : p.Align == 2 ? a.Right - w - margin : a.Left + (a.Width - w) / 2, y = b.Top;
            if (!collapsed && !art.Mini)
            {
                switch (p.Style)
                {
                    case 1:
                    case 2:
                    case 6:
                    case 7:
                    case 5:
                        if (p.Places.TryGetValue(screen.DeviceName, out var xy) && xy.Length >= 2)
                        {
                            var restored = DisplayLayout.Restore(xy, a, new Size(w, h));
                            x = restored.X;
                            y = restored.Y;
                        }
                        else
                            y = a.Top + margin * 5;
                        if (p.Style == 5)
                            y = a.Bottom - h - margin;
                        y = Math.Max(a.Top, Math.Min(a.Bottom - h, y));
                        break;
                    case 3:
                        y = a.Top;
                        break;
                    case 4:
                        y = b.Bottom - a.Bottom > 0 ? b.Bottom - h - (b.Bottom - a.Bottom - h) / 2 : a.Bottom - h;
                        y = Math.Min(y, b.Bottom - h);
                        break;
                }
            }

            bool floating = !collapsed && (p.Style == 1 || art.GaugeLayout || p.Style == 5);
            return DisplayLayout.Within(floating ? a : b, new Size(w, h), new Point(x, y));
        }

        void NextFrame()
        {
            if (!closing && !hidden && !drag && !IsDisposed) Tick();
        }

        void Tick()
        {
            if (closing || drag)
                return;
            long ms = watch.ElapsedMilliseconds, n = Json.Now;
            if (ms - lastScan >= (e.Active ? 900 : 2600))
            {
                lastScan = ms;
                if (!p.DisableRpc)
                {
                    long stamp = LoginStamp();
                    if (stamp != loginStamp)
                    {
                        loginStamp = stamp;
                        syncId++;
                        query = false;
                        SwitchAccount("");
                        quota.Refresh();
                    }
                }
                Scan();
            }

            if (!query && quota.Start(ms, n, e.Active, e.Data))
                RefreshQuota();
            if (ms - lastCheck >= 630 || screen == null)
            {
                screen = Screen.AllScreens.FirstOrDefault(a => a.DeviceName == p.Monitor) ?? Screen.PrimaryScreen;
                if (screen == null || screen.WorkingArea.Width < 64 || screen.WorkingArea.Height < 64) return;
                float nextScale = Win.Scale(screen);
                if (nextScale != monitorScale) forcePaint = true;
                monitorScale = nextScale;
                lastCheck = ms;
                var active = Win.GetForegroundWindow();
                bool collapse = !p.NoShrink && Win.CoversScreen(screen, Handle, active);
                if (!hidden && (active != foreground || collapse != collapsed || !Win.IsTopmost(Handle)))
                    Win.RaiseWidget(Handle);
                foreground = active;
                if (collapse != collapsed)
                    forcePaint = true;
                collapsed = collapse;
            }

            if (hidden)
            {
                cue.Cancel();
                cue.Layout(false, true, n, ms);
                stripPointer = null;
                if (rim.Visible) rim.Hide();
                if (Visible)
                    Hide();
                frame.Interval = 320;
                return;
            }

            if (!Visible && welcome == null)
            {
                Show();
                Win.RaiseWidget(Handle);
                forcePaint = true;
            }

            bool strip = collapsed || p.Style == 3;
            // Growing underneath a stationary pointer is not a request for details.
            var pointer = Cursor.Position;
            if (!strip || (!cue.Active && !art.CueDocked) || stripPointer != pointer) stripPointer = null;
            bool hit = welcome == null && Bounds.Contains(pointer) && !menu.Visible && !cue.Previewing && !stripPointer.HasValue;
            if (strip && cue.Active && !hit) stripPointer = pointer;
            if (hit != inside)
            {
                inside = hit;
                entered = ms;
                if (hit) Win.RaiseWidget(Handle);
            }

            float goal = inside && ms - entered >= 105 && !hold ? 1 : 0;
            if (hold)
                goal = zoom;
            double now = watch.Elapsed.TotalMilliseconds;
            double dt = Math.Min(34, now - lastStepTime);
            lastStepTime = now;
            bool grow = zoom != goal;
            zoom = hoverMotion.Step(zoom, goal, now, p.NoGrow);
            if (inside || hold || zoom > 0 || menu.Visible || (!strip && p.Style != 0))
                cue.Cancel();
            float extent = cue.Layout(strip, p.NoGrow || inside || zoom > 0 || hold, n, ms);
            bool moving = strip && extent > 0 && extent < 1;
            bool mini = strip && extent == 0 && zoom == 0;
            float u = zoom;
            art.CueDocked = strip && extent > 0;
            art.CompactOpacity = moving ? Painter.Ease(Clamp((extent - .55f)/.45f)) : 1;
            int baseW = art.GaugeLayout ? art.GaugeSize.Width : Math.Max(p.Layout == 3 ? 202 : 160, art.Desired());
            int baseH = art.CueDocked ? p.Height : art.GaugeLayout ? art.GaugeSize.Height : p.Style == 5 ? Math.Max(p.Height, 36) : p.Height;
            if (strip && extent == 0)
            {
                baseW = Painter.StripWidth;
                baseH = Painter.StripHeight;
            }

            art.Mini = mini;
            art.Hover = u > .5f;
            bool tracking = art.Hover && !p.NoGlint && art.Pointer != pointerTarget;
            if (tracking)
            {
                art.Pointer += (pointerTarget - art.Pointer) * (float)(1 - Math.Exp(-dt / 32));
                if (Math.Abs(art.Pointer - pointerTarget) < .001f) art.Pointer = pointerTarget;
            }
            art.Reveal = u;
            art.BaseHeight = baseH;
            art.BaseWidth = baseW;
            art.DetailWidth = Math.Max(368, baseW);
            scale = DisplayLayout.Fit(new Size((int)art.DetailWidth, Math.Max(Painter.DetailHeight, baseH)),
                screen.WorkingArea.Size, monitorScale);
            art.Width = baseW + (art.DetailWidth - baseW) * u;
            art.Height = baseH + (Painter.DetailHeight - baseH) * u;
            if (moving)
            {
                art.Width = Painter.StripWidth + (baseW - Painter.StripWidth) * extent;
                art.Height = Painter.StripHeight + (baseH - Painter.StripHeight) * extent;
            }
            var pos = Place((int)Math.Round(art.Width * scale), (int)Math.Round(art.Height * scale));
            if (welcome != null)
            {
                welcome.Destination = pos;
                frame.Interval = 160;
                return;
            }
            bool changed = Bounds != pos;
            double? val = e.PrimaryValue(n);
            double level = e.Data.MainWindow().Valid(n) ? e.Data.MainWindow().Left / 100 : -1;
            if (val != lastValue)
            {
                art.OldValue = lastValue;
                lastValue = val;
                rollTime = ms;
                forcePaint = true;
            }

            art.Roll = Clamp((ms - rollTime) / 440d);
            art.Pop = 1 - Clamp((now - activity.LastTokenMs) / 1350d);
            art.Debit = mini && !p.NoPulse ? activity.Debit(ms) : 0;
            art.Glint = Clamp((now - resetTime) / 1020d);
            bool levelMoving = primary.Step(level, now);
            bool weekMoving = weekly.Step(e.Data.Week.Valid(n) ? e.Data.Week.Left / 100 : -1, now);
            art.Level = primary.Value;
            art.WeekLevel = weekly.Value;
            bool overlay = extent == 1 && cue.Render(this, pos, scale, n, ms);
            if (!overlay && art.Cue.HasValue) forcePaint = true;
            art.Cue = overlay ? (CueKind?)cue.Kind : null;
            art.CueProgress = cue.Progress;
            bool animate = grow || tracking || (strip && (cue.Active || extent > 0)) || overlay ||
                levelMoving || weekMoving || art.Roll < 1 || art.Pop > 0 || art.Debit > 0 || art.Glint < 1;
            bool breathing = !p.NoBreath && (mini || (!art.GaugeLayout && !art.Hover)) && e.Alert(n) > 1;
            frame.Interval = animate ? 40 : inside && zoom == 0 ? 15 : breathing ? 30 : inside ? 60 : 160;
            if (animate) frames.Request(NextFrame);
            // Always submit the exact resting frame, even when geometry rounded to its final size earlier.
            if (!animate && !wasAnimating && !forcePaint && !changed && ms - lastPaint < (breathing ? 20 : 940))
                return;
            wasAnimating = animate;
            // Resize before applying the clip so the hit region can grow with the window.
            if (changed)
                Bounds = pos;
            UpdateGlassRegion();
            var image = art.Frame(scale, Win.Surface(ref surface, pos.Size));
            Presented = Win.Present(Handle, image, pos.Location);
            if (forcePaint || ms - lastPaint > 800)
            {
                tray.Text = e.Data.WeeklyOnly ? "PULSE  7D " + Percent(e.Data.Week, n) + "  " + Countdown(e.Data.Week, n) + "\n" + art.Source(true)
                    : "PULSE  5H " + Percent(e.Data.MainWindow(), n) + "  7D " + Percent(e.Data.Week, n) + "\n" + art.Source() + "  " + art.Source(true);
                if (dash != null && !dash.IsDisposed)
                    dash.Invalidate();
            }

            lastPaint = ms;
            forcePaint = false;
        }

        void UpdateGlassRegion()
        {
            // Windows applies the backdrop to the whole HWND, including transparent pixels.
            var key = (art.Width, art.Height, scale, p.Style, art.Mini, art.CueDocked, art.CueInset, art.Reveal);
            if (clipKey.Equals(key))
            {
                if (!rim.Visible) rim.PresentOverlay(this, rimImage, Location);
                else if (rim.Location != Location) rim.Location = Location;
                return;
            }
            Region = art.WindowRegion(scale, Win.Surface(ref rimImage, Size));
            rim.PresentOverlay(this, rimImage, Location);
            clipKey = key;
        }
    }
}

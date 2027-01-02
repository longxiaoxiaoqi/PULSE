using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Windows.Forms;

namespace Noun
{
    internal sealed partial class Host
    {
        internal static void CheckCorners(Form dialog)
        {
            var edge = dialog.OwnedForms.OfType<OverlayWindow>().Single();
            if (!edge.Visible || edge.Bounds != dialog.Bounds || Win.IsTopmost(edge.Handle) ||
                (GetWindowLong(edge.Handle, -20) & 0x08000020) != 0x08000020)
                throw new InvalidDataException("Dialog corners must follow the owner without input or topmost status");
        }

        internal void CheckLiveSettings()
        {
            using (var check = new Timer { Interval = 100 })
            {
                bool done = false;
                check.Tick += (sender,args) =>
                {
                    check.Stop();
                    var dialog = Application.OpenForms.OfType<Settings>().Single();
                    if ((GetWindowLong(dialog.Handle, -20) & 0x02000000) == 0)
                        throw new InvalidDataException("Settings must composite child controls on first paint");
                    CheckCorners(dialog);
                    var page = dialog.Controls.OfType<Panel>().Single(x => x.Visible);
                    var groups = page.Controls.OfType<Panel>().OrderBy(g => g.Top).ToArray();
                    var cards = groups[0].Controls.OfType<RadioButton>().ToArray();
                    var languages = groups[1].Controls.OfType<RadioButton>().ToArray();
                    cards[2].PerformClick();
                    if (!dialog.Visible || !Presented || Width != Height || p.Style != 2 ||
                        Json.Load<Preferences>(Preferences.FileName).Style != 2)
                        throw new InvalidDataException($"Ring switch failed: visible={dialog.Visible}, presented={Presented}, size={Size}, style={p.Style}, hover={inside}");
                    foreach (int index in new[] { 3, 4 })
                    {
                        cards[index].PerformClick();
                        if (!Presented || p.Style != index + 3 || Width <= Height ||
                            Json.Load<Preferences>(Preferences.FileName).Style != p.Style)
                            throw new InvalidDataException("Live gauge selection failed");
                    }
                    languages[1].PerformClick();
                    if (!dialog.Text.Contains("Settings") || cards[0].Text != "Top" || !p.English)
                        throw new InvalidDataException("Settings language did not change in place");
                    languages[0].PerformClick();
                    cards[0].PerformClick();
                    done = Width > Height && p.Style == 0 && dialog.Visible && !p.English;
                    dialog.Close();
                };
                check.Start();
                Options();
                if (!done) throw new InvalidDataException("Live widget restoration failed");
                if (!rim.Visible || rim.Owner != this || rim.Bounds != Bounds ||
                    (GetWindowLong(rim.Handle, -20) & 0x08000020) != 0x08000020)
                    throw new InvalidDataException("Glass rim must follow the widget without activation or input");
                Toggle();
                if (rim.Visible) throw new InvalidDataException("Hidden widget left a visible rim");
                Toggle();
                if (!rim.Visible || rim.Bounds != Bounds) throw new InvalidDataException("Glass rim restoration failed");
                Console.WriteLine("Settings: live rings, flow, arc, language and dock verified");
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr window, int index);

        internal void CheckWidgetMenu()
        {
            var reset = menu.Items.Cast<ToolStripItem>().FirstOrDefault(item => item.Text == T("重置位置", "Reset position"));
            if (reset == null || !(menu.Items[menu.Items.IndexOf(reset) + 1] is ToolStripMenuItem author) ||
                author.Text != T("去看看作者", "Visit author on GitHub") || !author.Enabled)
                throw new InvalidDataException("Missing GitHub link after Reset position");
            if (tray.ContextMenuStrip != menu || menu.Items.ContainsKey("Cues") ||
                menu.Items.OfType<ToolStripSeparator>().Count() != 1 ||
                !menu.Items.OfType<ToolStripMenuItem>().Any(item => item.Text == T("设置", "Settings")))
                throw new InvalidDataException("Unexpected widget or tray menu");
        }
    }

    static class Smoke
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr handle, uint command);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(System.Drawing.Point point);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr window, out System.Drawing.Rectangle bounds);

        static void WelcomeCycle(Preferences p)
        {
            using (var host = new Host(p,false,!Welcome.Completed))
            using (var timer = new Timer { Interval=70 })
            {
                var watch = Stopwatch.StartNew();
                int firstWidth=0, moving=0;
                bool clicked=false;
                timer.Tick += (s,a) =>
                {
                    var w=Application.OpenForms.OfType<Welcome>().SingleOrDefault();
                    if (watch.ElapsedMilliseconds > 6000) throw new InvalidDataException("Welcome timeout");
                    if (w == null)
                    {
                        if (!clicked || !Welcome.Completed || moving < 2 || !host.Presented)
                            throw new InvalidDataException($"Welcome failed: clicked={clicked}, saved={Welcome.Completed}, moving={moving}, presented={host.Presented}, t={watch.ElapsedMilliseconds}");
                        timer.Stop();
                        Console.WriteLine("Welcome: clicked, transition frames={0}, widget visible",moving);
                        host.Close();
                        return;
                    }
                    if (!clicked && watch.ElapsedMilliseconds>650)
                    {
                        firstWidth=w.Width;
                        var point=(IntPtr)((w.Height*711/832 << 16) | (w.Width*185/1366));
                        SendMessage(w.Handle,0x201,(IntPtr)1,point);
                        SendMessage(w.Handle,0x202,IntPtr.Zero,point);
                        clicked=true;
                    }
                    // UpdateLayeredWindow resizes the native surface independently of Form.Width.
                    if (clicked && GetClientRect(w.Handle,out var area) && area.Width<firstWidth) moving++;
                };
                timer.Start();
                Application.Run(host);
            }
        }

        static bool Above(Form front, Form back)
        {
            for (var h = GetWindow(back.Handle, 3); h != IntPtr.Zero; h = GetWindow(h, 3)) // GW_HWNDPREV
                if (h == front.Handle)
                    return true;
            return false;
        }

        static void StripCycle(bool fullscreen)
        {
            var screen = Screen.PrimaryScreen;
            float scale = Win.Scale(screen);
            int small = (int)Math.Round(7*scale), large = (int)Math.Round(24*scale);
            var p = new Preferences { Home=Preferences.Dir, DisableRpc=true, CueMode="Drop", Align=0 };
            using (var background = new Form { StartPosition=FormStartPosition.Manual, Bounds=screen.Bounds,
                BackColor=System.Drawing.Color.FromArgb(48,77,98), Text="PULSE · 细条自动展开测试" })
            using (var widget = new Host(p,false))
            using (var timer = new Timer { Interval=15 })
            {
                if (fullscreen) background.FormBorderStyle=FormBorderStyle.None;
                else background.WindowState=FormWindowState.Maximized;
                background.Show();
                background.Activate();
                var clock = Stopwatch.StartNew();
                long sent=-1, opened=-1, ended=-1;
                bool expanding=false, shrinking=false, pass=false, activated=false;
                System.Drawing.Rectangle original=default;
                timer.Tick += (s,a) =>
                {
                    long ms=clock.ElapsedMilliseconds;
                    if (ms>6500) {
                        Console.WriteLine("Timeout: {0}, foreground={1}, target={2}, state={3}, sent={4}",widget.Bounds,Win.GetForegroundWindow(),background.Handle,background.WindowState,sent);
                        widget.Close(); return;
                    }
                    if (sent<0)
                    {
                        if (!activated && ms>400)
                        {
                            activated=true;
                            background.BringToFront();
                            background.Activate();
                        }
                        if (ms<550 || widget.Height!=small || Win.GetForegroundWindow()!=background.Handle) return;
                        original=widget.Bounds;
                        sent=ms;
                        long now=Json.Now;
                        foreach (double used in new[]{97d,100d})
                            widget.AcceptObservation(new PointData { At=now,
                                Short=new Window { Used=used, End=now+3100, Seen=now, Official=true } },true,now);
                        return;
                    }
                    if (Win.GetForegroundWindow()!=background.Handle || widget.Height>large || widget.Top!=original.Top)
                    {
                        Console.WriteLine("foreground={0} background={1} widget={2} layer={3}",Win.GetForegroundWindow(),background.Handle,widget.Handle,Application.OpenForms.OfType<CueLayer>().FirstOrDefault()?.Handle);
                        throw new InvalidDataException("Unexpected focus or geometry change " + widget.Bounds + " after "+ (ms-sent));
                    }
                    var layer=Application.OpenForms.OfType<CueLayer>().SingleOrDefault();
                    if (layer!=null)
                    {
                        if (opened<0) opened=ms;
                        if (!layer.Visible || !Above(layer,widget) || widget.Height!=large ||
                            widget.Width!=(int)Math.Round(292*scale) || layer.Top!=widget.Bottom ||
                            WindowFromPoint(new System.Drawing.Point(layer.Left+layer.Width/2,layer.Top+5))==layer.Handle)
                            throw new InvalidDataException("Layer visible=" + layer.Visible + " above=" + Above(layer,widget)
                                + " widget=" + widget.Bounds + " layer=" + layer.Bounds);
                    }
                    else if (opened>=0 && ended<0) ended=ms;
                    if (widget.Height>small && widget.Height<large)
                    {
                        if (opened<0) expanding=true;
                        if (ended>=0) shrinking=true;
                    }
                    if (ended>=0 && ms-ended>360 && widget.Bounds==original)
                    {
                        pass=expanding && shrinking && ended-opened>=2400 && widget.Presented;
                        widget.Close();
                    }
                };
                timer.Start();
                Application.Run(widget);
                timer.Stop();
                Console.WriteLine("Fullscreen={0} strip={1} compact={2} visible={3}ms expand={4} shrink={5} restored={6}",
                    fullscreen,original.Size,large,ended-opened,expanding,shrinking,pass);
                if (!pass) throw new InvalidDataException("Strip playback cycle failed");
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Preferences.Dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "NOUN-smoke-" + Guid.NewGuid().ToString("N"))).FullName;
            if (args.Length==1 && args[0]=="--strip")
            {
                try { StripCycle(false); StripCycle(true); }
                catch(Exception ex) { Console.WriteLine(ex.GetType().Name + " " + ex.Message); return 1; }
                return 0;
            }
            var p = new Preferences
            {
                DisableRpc = true,
                CueMode = "Drop",
                Home = args.Length > 0 ? args[0] : Preferences.Dir,
                NoShrink = true
            };
            if (args.Length == 0)
            {
                // Keep the synthetic widget clear of the pointer during geometry assertions.
                var bounds = Screen.PrimaryScreen.Bounds;
                p.Align = Cursor.Position.X < bounds.Left + bounds.Width / 2 ? 2 : 0;
                try { WelcomeCycle(p); } catch(Exception ex) { Console.WriteLine(ex.Message); return 1; }
                var weekly = new Engine(p, true);
                weekly.Data.WeeklyOnly = true;
                weekly.Data.Week = new Window { Seen = Json.Now, End = Json.Now + 300000, Used = 25 };
                weekly.Data.Samples.Add(30);
                weekly.Persist();
            }
            using (var form = new Host(p,true,args.Length == 0 && !Welcome.Completed))
            using (var proc = Process.GetCurrentProcess())
            using (var timer = new Timer
            {
                Interval = 1000
            })
            {
                if (form.Text != "PULSE" || form.Icon == null || form.Icon.Width != SystemInformation.SmallIconSize.Width)
                    throw new InvalidDataException("PULSE window branding or icon size mismatch");
                TimeSpan cpu = TimeSpan.Zero;
                int i = 0;
                bool validSize = false;
                IntPtr focus = IntPtr.Zero;
                System.Drawing.Rectangle anchor = default;
                timer.Tick += (s, a) =>
                {
                    ++i;
                    proc.Refresh();
                    if (i == 1)
                    {
                        if (Application.OpenForms.OfType<Welcome>().Any())
                            throw new InvalidDataException("Welcome returned after restart");
                        if (args.Length == 0) form.CheckLiveSettings();
                        form.CheckWidgetMenu();
                        form.Details();
                    }
                    if (i == 2)
                    {
                        var dashboard = Application.OpenForms.OfType<Dashboard>().Single();
                        if (!dashboard.Visible || Win.IsTopmost(dashboard.Handle))
                            throw new InvalidDataException("Dashboard should open as a normal window");
                        using (var other = new Form { ShowInTaskbar = false })
                        {
                            other.Show();
                            other.BringToFront();
                            other.Activate();
                            if (!Above(other, dashboard))
                                throw new InvalidDataException("Other window cannot cover dashboard");
                            form.Details();
                            if (!Above(dashboard, other) || Win.IsTopmost(dashboard.Handle))
                                throw new InvalidDataException("Dashboard should return to the front once");
                        }
                        Host.CheckCorners(dashboard);
                        dashboard.Left += 3;
                        Host.CheckCorners(dashboard);
                        dashboard.WindowState = FormWindowState.Minimized;
                        form.Details();
                        if (dashboard.WindowState != FormWindowState.Normal || Win.IsTopmost(dashboard.Handle))
                            throw new InvalidDataException("Dashboard should restore as a normal window");
                        Host.CheckCorners(dashboard);
                    }
                    if (i == 3)
                    {
                        Application.OpenForms.OfType<Dashboard>().Single().Close();
                        foreach (int period in new[] { 0, 2, 1 })
                        {
                            form.Details();
                            var current = Application.OpenForms.OfType<Dashboard>().Single();
                            current.SelectPeriod(period);
                            current.Close();
                            form.Details();
                            var reopened = Application.OpenForms.OfType<Dashboard>().Single();
                            var savedPrefs = Json.Load<Preferences>(Preferences.FileName);
                            using (var restored = new Dashboard(new Engine(savedPrefs, true)))
                                if (reopened.SelectedPeriod != period || restored.SelectedPeriod != period)
                                    throw new InvalidDataException("Dashboard period not restored");
                            reopened.Close();
                        }
                        if (args.Length == 0)
                        {
                            anchor = form.Bounds;
                            focus = Win.GetForegroundWindow();
                            long now = Json.Now;
                            foreach (double used in new[] { 98d, 100d })
                                form.AcceptObservation(new PointData {
                                    At = now, SingleWeek = true,
                                    Long = new Window { Seen = now, End = now + 3600, Used = used, Official = true }
                                }, true, now);
                            timer.Interval = 540;
                        }
                    }
                    if (i == 4)
                    {
                        if (args.Length == 0)
                        {
                            var layer = Application.OpenForms.OfType<CueLayer>().SingleOrDefault();
                            if (layer == null || !layer.Visible || layer.Owner != form || layer.ShowInTaskbar ||
                                layer.Top != anchor.Bottom || form.Bounds != anchor || !Above(layer, form) ||
                                Win.GetForegroundWindow() != focus)
                                throw new InvalidDataException("Cue layer visibility, placement or activation mismatch");
                            for (int y = layer.Top; y < layer.Bottom; y++)
                                if (WindowFromPoint(new System.Drawing.Point(layer.Left + layer.Width / 2, y)) == layer.Handle)
                                    throw new InvalidDataException("Cue intercepts pointer input");
                            timer.Interval = 1000;
                        }
                    }
                    if (i == 6)
                    {
                        cpu = proc.TotalProcessorTime;
                    }
                    if (i == 7 && Application.OpenForms.OfType<CueLayer>().Any())
                        throw new InvalidDataException("Cue layer still open after playback");
                    if (i != 11)
                        return;
                    Console.WriteLine("Native surface={0} size={1}x{2}  Working set={3:F1} MiB  Private={4:F1} MiB  CPU (5 s)={5:F0} ms", form.Presented, form.Width, form.Height, proc.WorkingSet64 / 1048576d, proc.PrivateMemorySize64 / 1048576d, (proc.TotalProcessorTime - cpu).TotalMilliseconds);
                    validSize = form.Width >= 292 && form.Height >= 24;
                    timer.Stop();
                    form.Close();
                };
                timer.Start();
                try { Application.Run(form); }
                catch (Exception ex) { Console.WriteLine(ex.GetType().Name + " " + ex.Message); return 1; }
                return form.Presented && validSize ? 0 : 1;
            }
        }
    }
}

using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Noun
{
    // Compiled only into the standalone preview. Uses the real Host and context menu.
    internal sealed partial class Host
    {
        partial void AddPreviewCommands()
        {
            menu.Items.Add(CueMenu.Create(p, mode =>
            {
                p.CueMode = mode;
                cue.Cancel();
                forcePaint = true;
                Save();
            }, kind => BeginInvoke((Action)(() =>
            {
                if (closing || hidden || p.Style != 0) return;
                inside = false;
                zoom = 0;
                cue.Preview(kind, watch.ElapsedMilliseconds);
                forcePaint = true;
                Tick();
            })), () => !hidden));
            menu.Items.Add(new ToolStripSeparator());
        }

        long exampleEnd;
        void Example(double used)
        {
            long n = Json.Now;
            AcceptObservation(new PointData {
                At = n,
                Short = new Window { Seen=n, End=exampleEnd, Used=used, Official=true },
                Long = new Window { Seen=n, End=n+350000, Used=32, Official=true }
            }, true, n);
            forcePaint = true;
        }

        void Simulate()
        {
            if (closing) return;
            zoom=0;
            inside=false;
            exampleEnd++;
            Example(96);
            Example(100);
            Tick();
        }

        void SetupExample(bool showMenu)
        {
            Text = "PULSE · 彩蛋测试";
            tray.Text = Text;
            exampleEnd=Json.Now+9375;
            e.Data.Samples.Add(30);
            Example(100);
            e.Ready=true;
            foreach (ToolStripItem item in menu.Items)
            {
                if (item.Name=="Cues") break;
                item.Available=false;
            }
            // Keep the simulate command outside the compact hover target.
            menu.Opened += (s,a) =>
            {
                if (menu.Top < Top + Height && menu.Bottom > Top)
                    menu.Top = Top + Height + 4;
            };
            var simulate = new ToolStripMenuItem("模拟额度耗尽",null,(s,a) => BeginInvoke((Action)Simulate));
            menu.Items.Insert(0,simulate);
            menu.Items[menu.Items.Count-1].Text="退出测试刘海";
            Tick();
            if (showMenu)
            {
                menu.Show(new Point(Left+20,Bottom+4));
                ((ToolStripMenuItem)menu.Items["Cues"]).ShowDropDown();
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Win.SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Preferences.Dir=Path.Combine(Path.GetTempPath(),"PULSE-menu-"+Guid.NewGuid().ToString("N"));
            var p=new Preferences { DisableRpc=true, Home=Preferences.Dir, NoShrink=true, Align=0 };
            bool check = args.Length>0 && args[0]=="--check";
            using (var host=new Host(p,false))
            using (var timer=new Timer { Interval=440 })
            {
                host.Shown += (s,e) => host.BeginInvoke((Action)(() => host.SetupExample(true)));
                int step=0;
                bool passed=false;
                if (check)
                {
                    timer.Tick += (s,e) =>
                    {
                        var items=((ToolStripMenuItem)host.menu.Items["Cues"]).DropDownItems;
                        var fixedItems=((ToolStripMenuItem)items["Fixed"]).DropDownItems;
                        var previews=((ToolStripMenuItem)items["Preview"]).DropDownItems;
                        switch(step++)
                        {
                            case 0:
                                fixedItems["Fish"].PerformClick();
                                host.menu.Close();
                                host.Simulate();
                                break;
                            case 1:
                                if (host.art.Cue!=CueKind.Fish || host.cue.Previewing ||
                                    Json.Load<Preferences>(Preferences.FileName).CueMode!="Fish") {host.Close(); return;}
                                items["Off"].PerformClick();
                                host.Simulate();
                                break;
                            case 2:
                                if(host.art.Cue.HasValue) {host.Close(); return;}
                                previews["Ghost"].PerformClick();
                                break;
                            case 3:
                                if(!host.cue.Previewing || host.art.Cue!=CueKind.Ghost || p.CueMode!="Off") {host.Close(); return;}
                                items["Random"].PerformClick();
                                host.Simulate();
                                break;
                            case 4:
                                passed=host.art.Cue.HasValue && !host.cue.Previewing && p.CueMode=="Random";
                                timer.Stop();
                                host.Close();
                                break;
                        }
                    };
                    timer.Start();
                }
                Application.Run(host);
                return !check || passed ? 0 : 1;
            }
        }
    }
}

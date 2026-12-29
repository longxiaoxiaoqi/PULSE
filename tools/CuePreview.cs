using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static Noun.Draw;

namespace Noun
{
    // Standalone, synthetic preview. No Host, CLI, session reader or preference writes.
    internal sealed class CuePreview : Form
    {
        readonly Stopwatch watch = Stopwatch.StartNew();
        readonly Timer timer = new Timer { Interval = 15 };
        readonly Painter art;
        readonly float scale;
        readonly CueKind[] order = CuePicker.Order;
        readonly int[] skies = { 0xa4d9e5, 0xf3ccba, 0x84d4cd, 0x536697, 0x72819e, 0xab9ad1, 0xeac58c, 0x90bed5, 0x85bfae, 0x8db8c2 };
        double elapsed, previous;
        bool slow, paused, seeking;

        [STAThread]
        public static void Main()
        {
            Win.SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            using (var window = new CuePreview()) Application.Run(window);
        }

        CuePreview()
        {
            Text = "PULSE  ·  彩蛋预览";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            var screen = Screen.PrimaryScreen;
            scale = Math.Min(Win.Scale(screen), Math.Min((screen.WorkingArea.Height-70)/780f, screen.WorkingArea.Width/900f));
            ClientSize = new Size((int)(880*scale), (int)(780*scale));
            BackColor = C(0xf5f8fa);
            var model = new Engine(new Preferences { DisableRpc = true }, true) { Ready = true };
            long n = Json.Now;
            model.Data.Samples.Add(30);
            model.Data.Five = new Window { Used=100, Seen=n, End=n+9375 };
            model.Data.Week = new Window { Used=32, Seen=n, End=n+350000 };
            art = new Painter(model) { Width=292, Height=24, Level=0 };
            timer.Tick += (s,e) =>
            {
                double now = watch.Elapsed.TotalMilliseconds;
                if (!paused && WindowState != FormWindowState.Minimized)
                {
                    elapsed = (elapsed + (now-previous)*(slow ? .5 : 1)) % 4250;
                    Invalidate();
                }
                previous = now;
            };
            timer.Start();
            KeyPreview = true;
            KeyDown += (s,e) =>
            {
                if (e.KeyCode == Keys.Escape) Close();
                if (e.KeyCode == Keys.Space) { paused = !paused; Invalidate(); }
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); art?.Dispose(); }
            base.Dispose(disposing);
        }

        void Seek(float x)
        {
            paused = true;
            elapsed = 3500 * Clamp((x-24)/832);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            float x=e.X/scale, y=e.Y/scale;
            if (y >= 737 && y < 775) { seeking = true; Seek(x); }
            if (y < 10 || y > 46) return;
            x -= 400;
            if (x >= 24 && x <= 154) { elapsed = 0; paused = false; }
            if (x >= 175 && x <= 305) paused = !paused;
            if (x >= 326 && x <= 456) slow = !slow;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (seeking && e.Button == MouseButtons.Left) Seek(e.X/scale);
            else seeking = false;
            Cursor = e.Y/scale >= 737 || (e.Y/scale <= 46 && e.X/scale >= 424) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Setup(g);
            g.ScaleTransform(scale,scale);
            Color ink = C(0x19394a), teal = C(0x116966);
            Draw.Text(g,"PULSE   /   彩蛋预览",24,8,270,38,19,ink,true);
            Draw.Text(g,"模拟耗尽   ·   10 款循环播放",207,9,188,38,12,C(0x526878),false,2);
            for (int i=0; i<order.Length; i++)
            {
                int y=52+138*(i/2), left=24+424*(i%2);
                var kind=order[i];
                float t=Clamp(elapsed/CueArt.Duration(kind));
                Draw.Text(g,CueMenu.Label(i,false),left,y,230,24,14,ink,true);
                Draw.Text(g,(CueArt.Duration(kind)/1000f).ToString("0.0")+" s",left+322,y,86,24,12,teal,false,2);
                y+=24;
                using (var path=Shape(left,y,408,108,12))
                using (var brush=new LinearGradientBrush(new Rectangle(left,y,408,108),C(skies[i]),C(0xe9f0f4),90f))
                    g.FillPath(brush,path);
                art.Cue=t<1 ? (CueKind?)kind : null;
                art.CueProgress=t;
                using (var image=art.Frame(scale))
                {
                    var saved=g.Save();
                    g.ResetTransform();
                    int x=(int)Math.Round((left+58)*scale), top=(int)Math.Round(y*scale);
                    g.DrawImageUnscaled(image,x,top);
                    g.TranslateTransform(x+image.Width/2f,top+image.Height);
                    g.ScaleTransform(scale,scale);
                    if (t<1) CueArt.Outside(g,kind,t);
                    g.Restore(saved);
                }
            }
            float pos=832*Clamp(elapsed/3500);
            Box(g,C(0xd6e2e9),24,755,832,4);
            Box(g,teal,24,755,pos,4);
            Box(g,teal,18+pos,751,12,12,6);
            string[] buttons={"同步重播",paused ? "继续" : "暂停",slow ? "恢复原速" : "半速播放"};
            for(int i=0;i<3;i++)
            {
                int x=424+i*151;
                Box(g,i==0 ? teal : C(0xe1ecee),x,10,130,36,9);
                Draw.Text(g,buttons[i],x,10,130,36,14,i==0 ? Color.White : ink,true,1);
            }
        }
    }
}

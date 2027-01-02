using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static Noun.Draw;

namespace Noun
{
    // The onboarding flag is per Windows user, independent of quota accounts or settings.
    internal sealed class Welcome : Form
    {
        static string StateFile => Path.Combine(Preferences.Dir, "welcome.json");
        internal static bool Completed => Json.Load<bool>(StateFile);
        internal static void Complete() => Json.Save(StateFile, true);

        readonly Preferences prefs;
        readonly Stopwatch clock = new Stopwatch();
        readonly Timer timer = new Timer { Interval = 40 };
        readonly FrameClock frames = new FrameClock();
        readonly Bitmap stage;
        Bitmap scaledStage;
        readonly Icon logo;
        readonly Rectangle start = new Rectangle(64, 676, 242, 70);
        readonly Rectangle dismiss = new Rectangle(1274, 26, 64, 64);
        Rectangle card;
        internal Rectangle Destination { get; set; }
        double departure = -1;
        bool hover, pressed, overClose;
        const int W = 1366, H = 832;
        const float Radius = 310;
        internal Welcome(Preferences p)
        {
            prefs = p;
            Text = p.T("欢迎使用 PULSE", "Welcome to PULSE");
            Icon = logo = Draw.Icon(32);
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Arrange();
            Bounds = card;
            stage = MakeStage();
            timer.Tick += (s,e) => { if (frames.TimerDue) Render(); };
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80000; return cp; }
        }

        void Arrange()
        {
            var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == prefs.Monitor) ?? Screen.PrimaryScreen;
            card = DisplayLayout.Dialog(new Size(748,456), screen.WorkingArea, Win.Scale(screen));
            Destination = new Rectangle(screen.Bounds.Left + (screen.Bounds.Width-292)/2,screen.Bounds.Top,292,24);
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            clock.Start();
            timer.Start();
            Render();
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if ((m.Msg == 0x7e || m.Msg == 0x2e0) && departure < 0 && clock.IsRunning) Arrange();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { clock.Stop(); timer.Dispose(); scaledStage?.Dispose(); stage?.Dispose(); logo?.Dispose(); }
            base.Dispose(disposing);
        }

        Point Logical(Point pt) => new Point(pt.X * W / card.Width, pt.Y * H / card.Height);
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var pt = Logical(e.Location);
            hover = start.Contains(pt);
            overClose = dismiss.Contains(pt);
            Cursor = (hover || overClose) && departure < 0 ? Cursors.Hand : Cursors.Default;
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = overClose = false;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            pressed = e.Button == MouseButtons.Left && start.Contains(Logical(e.Location));
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool clicked = pressed;
            pressed = false;
            if (departure >= 0 || e.Button != MouseButtons.Left) return;
            var pt = Logical(e.Location);
            if (clicked && start.Contains(pt)) BeginUse();
            else if (dismiss.Contains(pt)) Close();
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter || keyData == Keys.Space) { BeginUse(); return true; }
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg,keyData);
        }
        internal void BeginUse()
        {
            if (departure >= 0) return;
            try { Complete(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, prefs.T("无法保存首次启动状态，下次仍会显示引导。","Could not save your choice. This guide will appear again next time."), "PULSE");
            }
            Cursor = Cursors.Default;
            departure = clock.Elapsed.TotalSeconds;
        }
        static float Ease(double t) { float u = Clamp(t); return u*u*(3-2*u); }
        static int Lerp(int a,int b,float f) => (int)Math.Round(a+(b-a)*f);
        static Rectangle Tween(Rectangle a,Rectangle b,float f) =>
            new Rectangle(Lerp(a.X,b.X,f),Lerp(a.Y,b.Y,f),Lerp(a.Width,b.Width,f),Lerp(a.Height,b.Height,f));

        internal Bitmap Frame(double t, double elapsed, out Point origin)
        {
            float shrink = Ease(elapsed/.85), fly = Ease((elapsed-.09)/1.12);
            Rectangle bar = new Rectangle(card.X + card.Width*624/W,card.Y + card.Height*351/H,
                card.Width*623/W,card.Height*62/H);
            bar = Tween(bar,Destination,fly);
            var panel = Tween(card,new Rectangle(Destination.X+Destination.Width/2-card.Width/6,Destination.Y,
                card.Width/3,card.Height/3),shrink);
            float opacity = 1-Ease(shrink/.94);
            var region = opacity > 0 ? Rectangle.Union(panel,bar) : bar;
            origin = region.Location;
            var bmp = new Bitmap(region.Width,region.Height,PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                Setup(g);
                g.TranslateTransform(-origin.X,-origin.Y);
                if (opacity > 0)
                {
                    if (opacity == 1)
                    {
                        if (scaledStage == null || scaledStage.Size != panel.Size)
                        {
                            scaledStage?.Dispose();
                            scaledStage = new Bitmap(panel.Width, panel.Height,PixelFormat.Format32bppPArgb);
                            using (var bg = Graphics.FromImage(scaledStage))
                            {
                                Setup(bg);
                                bg.DrawImage(stage,0,0,panel.Width,panel.Height);
                            }
                        }
                        g.DrawImageUnscaled(scaledStage,panel.Location);
                        var state = g.Save();
                        g.TranslateTransform(panel.X,panel.Y);
                        g.ScaleTransform(panel.Width/(float)W,panel.Height/(float)H);
                        Liquid(g,t);
                        ControlsArt(g);
                        g.Restore(state);
                    }
                    else using (var scene = new Bitmap(panel.Width,panel.Height,PixelFormat.Format32bppPArgb))
                    using (var a = Graphics.FromImage(scene))
                    using (var attr = new ImageAttributes())
                    {
                        Setup(a);
                        a.ScaleTransform(panel.Width/(float)W,panel.Height/(float)H);
                        a.DrawImage(stage,0,0,W,H);
                        Liquid(a,t);
                        ControlsArt(a);
                        attr.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
                        g.DrawImage(scene,panel,0,0,scene.Width,scene.Height,GraphicsUnit.Pixel,attr);
                    }
                }
                var saved = g.Save();
                g.TranslateTransform(bar.X,bar.Y);
                g.ScaleTransform(bar.Width/623f,bar.Height/62f);
                QuotaBar(g);
                g.Restore(saved);
            }
            return bmp;
        }
        void Render()
        {
            if (!clock.IsRunning || !Visible || IsDisposed) return;
            double now = clock.Elapsed.TotalSeconds, elapsed = departure < 0 ? -1 : now-departure;
            if (elapsed >= 1.21) { timer.Stop(); Close(); return; }
            frames.Request(Render);
            using (var frame = Frame(now,elapsed,out Point pt))
                if (!Win.Present(Handle,frame,pt)) Close();
        }

        Bitmap MakeStage()
        {
            var result = new Bitmap(W,H,PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(result))
            using (var stream = typeof(Welcome).Assembly.GetManifestResourceStream("Pulse.Welcome"))
            using (var art = new Bitmap(stream))
            using (var outline = Shape(1,1,W-2,H-2,38))
            {
                Setup(g);
                g.SetClip(outline);
                g.DrawImageUnscaled(art,-84,-94);
                // Keep the crystal shell and floor. All text, controls and moving parts are native.
                using (var wash = new LinearGradientBrush(new Point(470,0),new Point(599,0),C(0xfcfaf9),C(0xfcfaf9,0)))
                {
                    using (var white = new SolidBrush(C(0xfcfaf9))) g.FillRectangle(white,0,0,471,H);
                    g.FillRectangle(wash,470,0,129,H);
                }
                // Extend the glass behind the native close button.
                using (var header = new Bitmap(175,42))
                {
                    for (int x=0;x<header.Width;x++)
                    {
                        Color top=art.GetPixel(1264+x,101), bottom=art.GetPixel(1264+x,144);
                        for (int y=0;y<header.Height;y++)
                        {
                            float f=(y+1)/43f;
                            header.SetPixel(x,y,Color.FromArgb(Lerp(top.R,bottom.R,f),Lerp(top.G,bottom.G,f),Lerp(top.B,bottom.B,f)));
                        }
                    }
                    g.DrawImageUnscaled(header,1180,8);
                }
                using (var glass = new LinearGradientBrush(new Point(621,375),new Point(1249,375),C(0xb7d3d2),C(0xcce2de)))
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(619,85,632,632);
                    using (var b = new PathGradientBrush(path))
                    {
                        b.CenterColor = C(0xc2dbd8);
                        b.SurroundColors = new[] { C(0xc2dbd8,0) };
                        g.FillPath(b,path);
                    }
                    g.FillRectangle(glass,623,351,625,66);
                }
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(621,87,628,628);
                    g.SetClip(path,CombineMode.Intersect);
                    using (var water = new LinearGradientBrush(new Point(620,400),new Point(1250,400),C(0x4eafb3),C(0xc9e9e0)))
                    {
                        water.InterpolationColors = new ColorBlend {
                            Colors = new[]{C(0x479c9e),C(0x59bbc0),C(0x9bdad2),C(0xcdece3),C(0x9bd5cd)},
                            Positions = new[]{0f,.22f,.68f,.88f,1f} };
                        g.FillRectangle(water,620,450,632,166);
                        for (int row=616;row<680;row++)
                        {
                            using(var soft = new SolidBrush(C(0x94d4cf,(int)(255*(1-Ease((row-616)/64d))))))
                                g.FillRectangle(soft,620,row,632,1);
                        }
                    }
                    using (var blend = new LinearGradientBrush(new Point(0,500),new Point(0,616),C(0x94d4cf,0),C(0x94d4cf)))
                        g.FillRectangle(blend,620,500,632,116);
                }
                g.ResetClip();
                using (var border = new Pen(C(0xffffff,205),2)) g.DrawPath(border,outline);
                using (var pulse = new Pen(C(0x139c99),4) { LineJoin = LineJoin.Round })
                    g.DrawLines(pulse,new[]{new Point(65,66),new Point(79,66),new Point(87,45),new Point(95,83),new Point(103,60),new Point(124,60)});
                Draw.Text(g,"P  U  L  S  E",143,34,260,58,29,C(0x133943));
                Draw.Text(g,TextOf("欢迎使用 PULSE","Welcome to PULSE"),64,170,518,80,prefs.English?48:52,C(0x233f47));
                Draw.Text(g,TextOf("随时查看 Codex 剩余额度","Check your Codex quota at a glance"),65,250,535,56,27,C(0x52696e));
                Draw.Text(g,TextOf("额度示例","Example"),810,299,250,42,21,C(0x45656d),false,1);
                string[] actions = {TextOf("悬停查看详情","Hover for details"),TextOf("单击查看用量","Click to view usage"),TextOf("右键打开菜单","Right-click for the menu")};
                using (var pen = new Pen(C(0x608286),3.5f) { LineJoin=LineJoin.Round })
                {
                    g.DrawPolygon(pen,new[]{new Point(82,375),new Point(82,405),new Point(90,398),new Point(98,411),new Point(104,408),new Point(97,395),new Point(107,395)});
                    for (int i=0;i<3;i++)
                    {
                        int y=390+i*82;
                        if (i>0)
                        {
                            using (var mouse=Shape(78,y-19,30,40,15)) g.DrawPath(pen,mouse);
                            g.DrawLine(pen,93,y-18,93,y-4);
                            g.DrawLine(pen,93,y-4,i==1?79:107,y-4);
                            Box(g,C(0x51b1ae,160),i==1?81:95,y-15,10,10,4);
                        }
                        Draw.Text(g,actions[i],140,y-30,420,60,29,C(0x425b63));
                    }
                }
            }
            return result;
        }
        string TextOf(string zh,string en) => prefs.T(zh,en);
        void ControlsArt(Graphics g)
        {
            if (overClose) Box(g,C(0xffffff,140),1274,26,64,64,32);
            using (var pen = new Pen(C(0x547279),3))
            {
                g.DrawLine(pen,1296,48,1316,68);
                g.DrawLine(pen,1316,48,1296,68);
            }
            var b=start;
            if (pressed && hover) b.Inflate(-6,-2);
            Box(g,C(hover?0x105864:0x0b3440),b.X,b.Y,b.Width,b.Height,36);
            Draw.Text(g,TextOf("开始使用","Get started"),b.X+12,b.Y,b.Width-66,b.Height,28,Color.White,false,1);
            using (var pen = new Pen(Color.White,3))
            {
                int x=b.Right-38;
                g.DrawLine(pen,x-13,711,x+10,711);
                g.DrawLines(pen,new[]{new Point(x,701),new Point(x+10,711),new Point(x,721)});
            }
        }

        void QuotaBar(Graphics g)
        {
            FineArt.Paint(g, new RectangleF(0,0,623,62), "welcome bar", layer =>
            {
                using (var shape=Shape(1,1,621,60,20,true))
                using (var brush=new LinearGradientBrush(new Point(0,0),new Point(620,0),C(0xc3eae8),C(0xe4eff2)))
                using (var pen=new Pen(Color.White,2))
                {
                    layer.FillPath(brush,shape);
                    layer.DrawPath(pen,shape);
                }
            });
            Draw.Text(g,TextOf("≈¥140.00","≈$20.00"),16,0,180,57,30,C(0x12333f),true,1);
            Draw.Text(g,"3d 12h",190,0,140,57,28,C(0x38545f),false,1);
            Box(g,C(0x94b3bb),340,14,2,30);
            Draw.Text(g,TextOf("周剩余","Weekly"),350,0,140,57,27,C(0x41678c),true,1);
            Draw.Text(g,"70%",490,0,110,57,30,C(0x12333f),true,1);
            Box(g,C(0x0b968e),29,55,394,4,2);
            g.FillEllipse(Brushes.White,305,49,14,14);
            Box(g,C(0x12333f),307,51,10,10);
        }

        static float Wave(double x,double z,double t) => (float)(474+16*Math.Sin(x*.0106+1.85*t+z*.39)
            +6*Math.Sin(x*.019-1.46*t+z*.88)+z*18+2*Math.Sin(5*z+2*t));
        static void Liquid(Graphics g,double t)
        {
            const int steps=120;
            var back=new PointF[steps+1];
            var front=new PointF[steps+1];
            for(int i=0;i<=steps;i++)
            {
                double u=2.0*i/steps-1, z=Math.Sqrt(1-u*u), x=Radius*u;
                back[i]=new PointF(935+(float)x,Wave(x,-z,t));
                front[i]=new PointF(935+(float)x,Wave(x,z,t));
            }
            using (var disk=new GraphicsPath())
            using (var glass=new GraphicsPath())
            using (var shine=new Pen(C(0xf8ffff,230),2.7f))
            using (var edge=new Pen(C(0x287b80,205),5))
            {
                disk.AddLines(back);
                Array.Reverse(front);
                disk.AddLines(front);
                disk.CloseFigure();
                glass.AddEllipse(621,87,628,628);
                var state=g.Save();
                g.SetClip(glass);
                using (var upper=new GraphicsPath())
                {
                    upper.AddLines(back);
                    upper.AddLine(1245,415,625,415);
                    upper.CloseFigure();
                    using (var air=new LinearGradientBrush(new Point(621,375),new Point(1249,375),C(0xb7d3d2),C(0xcce2de)))
                        g.FillPath(air,upper);
                }
                using (var water=new LinearGradientBrush(new Point(0,427),new Point(0,527),C(0xbce9e3),C(0x42a4a9)))
                {
                    water.InterpolationColors=new ColorBlend {
                        Colors=new[]{C(0xc7efea),C(0x77c1be),C(0xc1eae3),C(0x64b4b9),C(0x9cd8d6)},
                        Positions=new[]{0f,.28f,.45f+.09f*(float)Math.Sin(t*2),.76f,1f} };
                    g.FillPath(water,disk);
                }
                g.DrawPath(edge,disk);
                g.DrawPath(shine,disk);
                g.Restore(state);
            }
            // Soft moving refracted light inside the lower half of the sphere.
            using (var lens = new GraphicsPath())
            {
                lens.AddEllipse(621,87,628,628);
                var saved=g.Save();
                g.SetClip(lens);
                for(int side=-1;side<=1;side+=2)
                {
                    float x=935+side*245+32*(float)Math.Sin(t*1.6+side);
                    using (var patch=new GraphicsPath())
                    {
                        patch.AddEllipse(x-120,518,240,164);
                        using(var light=new PathGradientBrush(patch))
                        {
                            light.CenterColor=C(0xf4ffff,side>0?144:59);
                            light.SurroundColors=new[]{C(0xe3fffc,0)};
                            g.FillPath(light,patch);
                        }
                    }
                }
                g.Restore(saved);
            }
            for(int i=0;i<Bubbles.GetLength(0);i++)
            {
                double f=(t/Bubbles[i,2]+Bubbles[i,3])%1;
                float x=(float)(Bubbles[i,0]+9*Math.Sin(5*f+i*2)+6*Math.Sin(t*1.6+i));
                float r=(float)Bubbles[i,1]*(float)Math.Sqrt(Ease(f*7)*Ease((1-f)*9));
                if (r<1) continue;
                float y=676+(Wave(x,.85,t)+r-676)*(float)Math.Pow(f,1.24);
                x+=935;
                using (var rim=new LinearGradientBrush(new PointF(x-r,y-r),new PointF(x+r,y+r),C(0x226772),Color.White))
                using (var pen=new Pen(rim,Math.Max(1,r*.16f)))
                {
                    g.DrawEllipse(pen,x-r,y-r,2*r,2*r);
                    g.FillEllipse(Brushes.White,x-r*.55f,y-r*.79f,r*.54f,r*.38f);
                    g.DrawArc(Pens.White,x-r*.83f,y-r*.83f,1.66f*r,1.66f*r,32,62);
                }
            }
        }
        static readonly double[,] Bubbles = {
            {96,16,3.3,.49},{66,10,3.9,.34},{108,6,3.2,.24},{-104,7,4.8,.12},
            {-116,4,4,.31},{33,4,3.6,.86},{143,4,4.8,.7}
        };
    }
}

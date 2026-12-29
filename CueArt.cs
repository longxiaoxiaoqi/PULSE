using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using static Noun.Draw;

namespace Noun
{
    internal enum CueKind { Drop, Tired, Heartbeat, Fish, Sleep, Overload, Ghost, Hourglass, Hammer, Squeeze }

    internal static partial class CueArt
    {
        internal static readonly CueKind[] Sequence = (CueKind[])Enum.GetValues(typeof(CueKind));
        internal static int Duration(CueKind kind)
        {
            switch (kind)
            {
                case CueKind.Drop: return 2500;
                case CueKind.Fish: return 3500;
                case CueKind.Overload: return 1600;
                case CueKind.Ghost: return 3200;
                case CueKind.Hourglass: return 2800;
                case CueKind.Squeeze: return 2600;
                default: return 3000;
            }
        }
        internal static bool Extends(CueKind kind) => kind != CueKind.Heartbeat && kind != CueKind.Overload;
        static float S(float t, float a, float b) => Painter.Ease(Clamp((t - a) / (b - a)));
        static float Fade(float t) => S(t, 0, .14f) * (1 - S(t, .81f, 1));
        static float Sin(double x) => (float)Math.Sin(x);
        static float Sag(float t) => Fade(t) * (11 + 3 * Sin(19 * t) * (1 - t));
        static void Oval(Graphics g, Color color, float x, float y, float rx, float ry)
        {
            if (rx <= 0 || ry <= 0) return;
            using (var brush = new SolidBrush(color))
                g.FillEllipse(brush, x - rx, y - ry, 2 * rx, 2 * ry);
        }

        internal static void Inside(Graphics g, CueKind kind, float t, float w, float h, string clock)
        {
            float a = Fade(t), mid = w / 2;
            if (a <= 0) return;
            if (kind == CueKind.Drop)
            {
                float q = S(t, 0, .44f), r = (w * .41f - 8) * (1 - q);
                for (int n = -1; n <= 1; n += 2)
                    Oval(g, C(0x26afbd, (int)(210 * a * (1 - S(t, .46f, .57f)))), mid + n * r, h - 1, 8 + r / 5, 1 + q * 2);
                return;
            }
            if (kind != CueKind.Tired && kind != CueKind.Heartbeat)
            {
                Scene(g, kind, t, w, h, clock);
                return;
            }
            using (var wash = new SolidBrush(C(kind == CueKind.Tired ? 0xf1f8fb : 0x123545, (int)(255 * a))))
                g.FillRectangle(wash, 0, 0, w, h);
            if (kind == CueKind.Heartbeat)
            {
                Trace(g, t, w, h, a);
                return;
            }
            int alpha = (int)(255 * a);
            float y = h * .38f + Sag(t) * .54f, blink = S(t, .13f, .32f);
            using (var pen = new Pen(C(0x183e50, alpha), 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                foreach (int sign in new[] { -1, 1 })
                {
                    float x = mid + 13 * sign;
                    Oval(g, pen.Color, x, y, 1.7f, 3 * (1 - blink));
                    float r = 3.6f * blink;
                    if (r > .1f) g.DrawBezier(pen, x-r, y, x-r/2, y+2*blink, x+r/2, y+2*blink, x+r, y);
                    Oval(g, C(0xf39c9f, alpha * 2 / 3), x+sign*2, y+4, 3.6f, 1.35f);
                }
                float sigh = Sin(Math.PI * S(t, .35f, .7f));
                if (sigh > .15f) Oval(g, pen.Color, mid, y+4, 2, 1+1.8f*sigh);
                else g.DrawBezier(pen, mid-3, y+5, mid-1, y+2, mid+1, y+2, mid+3, y+5);
            }
            if (w >= 200) Text(g, clock, w-90, 0, 76, h-2, 11, C(0x3c6576, alpha), false, 1);
        }

        static void Trace(Graphics g, float t, float w, float h, float a)
        {
            float mid = h/2, length = w-32, cursor = length * Clamp((t-.07f)/.7f);
            float Wave(float x)
            {
                float beat = 0;
                for (int i = 0; i < 4; i++)
                {
                    float u = (x - length * (.09f + .12f*i + .025f*i*i)) / 3;
                    if (Math.Abs(u) > 5) continue;
                    float Peak(float v) => (float)Math.Exp(-v*v);
                    beat += (1-.27f*i) * (.42f*Peak(u+1.3f) - Peak(u) + .58f*Peak(u-1.2f) - .22f*Peak((u-3)*.8f));
                }
                return mid + beat * h * .43f;
            }
            using (var path = new GraphicsPath())
            using (var halo = new Pen(C(0x51ffe1, (int)(48*a)), 4))
            using (var pen = new Pen(C(0x81ffe2, (int)(255*a)), 1.45f))
            {
                float x = length * S(t, .56f, .86f);
                for (; x < cursor; x += 1)
                {
                    float next = Math.Min(cursor, x+1);
                    path.AddLine(16+x, Wave(x), 16+next, Wave(next));
                }
                if (path.PointCount > 0) { g.DrawPath(halo, path); g.DrawPath(pen, path); }
                float dot = 16+cursor, y = Wave(cursor);
                Oval(g, halo.Color, dot, y, 5, 5);
                Oval(g, C(0xf1fff8, (int)(255*a)), dot, y, 2.2f, 2.2f);
            }
        }

        // Origin is the midpoint of the widget's bottom edge.
        internal static void Outside(Graphics g, CueKind kind, float t)
        {
            if (t <= 0 || t >= 1) return;
            if (kind != CueKind.Drop && kind != CueKind.Tired)
            {
                if (Extends(kind))
                {
                    var saved = g.Save();
                    g.SetClip(new RectangleF(-68,0,136,82), CombineMode.Intersect);
                    Actor(g, kind, t);
                    g.Restore(saved);
                }
                return;
            }
            if (kind == CueKind.Drop) Drop(g, t);
            if (kind != CueKind.Tired) return;
            float sag = Sag(t);
            using (var glass = new SolidBrush(C(0xf1f8fb, (int)(255 * Fade(t)))))
            using (var path = new GraphicsPath())
            {
                path.AddBezier(-66,-1, -42,0, -29,sag, 0,sag);
                path.AddBezier(0,sag, 29,sag, 42,0, 66,-1);
                path.CloseFigure();
                g.FillPath(glass, path);
            }
            float u = S(t, .39f, .82f), x = u*47, y = 1+25*u;
            Color puff = C(0x85b5c7, (int)(230*Sin(Math.PI*u)));
            Oval(g,puff,x,y,9*u,7*u);
            Oval(g,puff,x+7*u,y-4*u,6*u,6*u);
            Oval(g,puff,x-8*u,y-3*u,5*u,4*u);
        }

        static void Drop(Graphics g, float t)
        {
            float growth = S(t,.06f,.46f), fall = Clamp((t-.48f)/.25f);
            if (growth <= 0) return;
            if (fall < 1)
            {
                float x = 4*Sin(20*t)*growth*(1-fall), y = 17*growth + 51*fall*fall;
                float r = 7.4f*growth, neck = 22*(1-S(t,.29f,.49f));
                using (var shape = new GraphicsPath())
                using (var fill = new LinearGradientBrush(new PointF(-9,0), new PointF(9,9), C(0x91f4ef), C(0x1289af)))
                using (var edge = new Pen(C(0x187e97,190), .8f))
                {
                    float top = -1 + (y-r*(1.7f-.65f*fall)+1)*S(t,.48f,.53f);
                    shape.AddBezier(-neck+x,top, x-2,top+2, x-r,y-r*.8f, x-r,y);
                    shape.AddBezier(x-r,y, x-r,y+r*1.35f, x+r,y+r*1.35f, x+r,y);
                    shape.AddBezier(x+r,y, x+r,y-r*.8f, x+2,top+2, neck+x,top);
                    g.FillPath(fill,shape);
                    g.DrawPath(edge,shape);
                    Oval(g,C(0xffffff,230),x-r*.4f,y-r*.16f,r*.2f,r*.36f);
                }
                return;
            }
            float q = Clamp((t-.73f)/.27f), radius = 5+45*q;
            using (var pen = new Pen(C(0x128ea5,(int)(215*(1-q))),1.3f))
                g.DrawEllipse(pen,-radius,68-radius*.15f,2*radius,radius*.3f);
            for (int i=0; i<10; i++)
            {
                float x = (i%2==0 ? -1 : 1)*(11+4*i)*q;
                float y = 68-(46+i%4*21)*q*(1-q);
                float r = (1-q)*(1.6f+i%3*.55f);
                Oval(g,C(0x1aa6bb,(int)(255*(1-q))),x,y,r,r);
            }
        }
    }
}

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using static Noun.Draw;

namespace Noun
{
    internal static partial class CueArt
    {
        internal static float Pressure(float t) =>
            S(t,.12f,.49f)*(1-S(t,.65f,.81f)) + .09f*Sin(Math.PI*S(t,.81f,.94f));

        static float Impact(float t)
        {
            float Hit(float at) => 1-S(Math.Abs(t-at),0,.08f);
            return Hit(.23f)+Hit(.45f)+Hit(.61f);
        }

        static void Scene(Graphics g, CueKind kind, float t, float w, float h, string clock)
        {
            int a = (int)(255*Fade(t));
            bool dark = kind == CueKind.Sleep || kind == CueKind.Overload;
            using (var wash = new SolidBrush(C(dark ? 0x203756 : 0xf2f9fc,a)))
                g.FillRectangle(wash,0,0,w,h);
            if (kind == CueKind.Overload) { Glitch(g,t,w,h,a); return; }
            Color ink = C(dark ? 0xd5eafa : 0x305267,a);
            float mid = w/2;
            if (kind == CueKind.Squeeze)
            {
                float q = Pressure(t);
                Text(g,"0%",mid-21,0,42,h,13,ink,true,1);
                using (var p = new Pen(C(0x139699,a),1.8f))
                    foreach (int sign in new[] {-1,1})
                        for (int j=0;j<3;j++)
                        {
                            float x=mid+sign*(w*(.25f-.13f*q)+8*j);
                            g.DrawLines(p,new[]{new PointF(x,h/2-4),new PointF(x-sign*4,h/2),new PointF(x,h/2+4)});
                        }
            }
            else
            {
                if (w>=205) Text(g,clock,w-86,0,70,h,11,ink,false,1);
                if (kind == CueKind.Hammer)
                {
                    float k = Impact(t);
                    Text(g,"0%",mid-24+2*k*Sin(190*t),-4*k,48,h,14+3*k,C(0x15646c,a),true,1);
                }
                else if (kind == CueKind.Sleep)
                {
                    float y = h*.45f + 1.4f*Sin(t*15);
                    using (var pen = new Pen(ink,1.6f))
                        foreach (int sign in new[]{-1,1})
                        {
                            float x = mid+sign*12;
                            g.DrawArc(pen,x-4,y-4,8,6,15,150);
                            Oval(g,C(0xf1aca8,a*2/3),x+3*sign,y+4,3,1.2f);
                        }
                    Oval(g,ink,mid,y+2,1.8f,2+Sin(t*15));
                    for(int i=0;i<8;i++) Oval(g,C(0xffedb9,(int)(a*(.6+.38*Sin(15*t+i)))),mid-33-i*6,5+i*9%14,.85f,.85f);
                }
                else if (w>=205) Text(g,"0%",16,0,55,h,12,ink,true,1);
            }
            var saved = g.Save();
            g.TranslateTransform(mid,h);
            Actor(g,kind,t);
            g.Restore(saved);
        }

        // Both surfaces sample the same motion, relative to the lower edge.
        static void Actor(Graphics g, CueKind kind, float t)
        {
            float a = Fade(t);
            if (a<=0) return;
            switch (kind)
            {
                case CueKind.Fish: Fish(g,t,a); break;
                case CueKind.Sleep:
                    for(int i=0;i<3;i++)
                    {
                        float u=(t*1.25f+i/3f)%1;
                        float x=20+35*u+4*Sin(7*u), y=-13+68*u;
                        int alpha=(int)(255*a*Sin(Math.PI*u));
                        Text(g,"Z",x-13,y-14,26,28,10+12*u,C(0x44658f,alpha),true,1);
                        Text(g,"Z",x-14,y-15,26,28,10+12*u,C(0xf4fcff,alpha),true,1);
                    }
                    break;
                case CueKind.Ghost: Ghost(g,t,a); break;
                case CueKind.Hourglass: Sand(g,t,a); break;
                case CueKind.Hammer: Hammer(g,t,a); break;
                case CueKind.Squeeze:
                    float q=Pressure(t), u2=Clamp((t-.65f)/.26f);
                    if(t<.65f)
                    {
                        float x=q*Sin(85*t)*1.5f;
                        Oval(g,C(0x36aabb),x,8*q,5*q,7*q);
                        Oval(g,Color.White,x-1,7*q,q,2*q);
                    }
                    else Sparks(g,u2,8,0x1099b6);
                    break;
            }
        }

        static void Fish(Graphics g,float t,float a)
        {
            float u=Clamp((t-.27f)/.36f);
            float x=-39+56*S(t,.05f,.67f);
            float y=-11+63*S(t,.11f,.27f)-Math.Abs(Sin(2*Math.PI*u))*34*(1-.55f*u);
            int alpha=(int)(255*a);
            var state=g.Save();
            g.TranslateTransform(x,y);
            g.RotateTransform(19*Sin(t*47)*(1-S(t,.55f,.7f))+180*S(t,.6f,.74f));
            float size=.68f+.46f*S(t,.1f,.26f);
            g.ScaleTransform(size,size);
            using(var fin=new SolidBrush(C(0xdf6238,alpha)))
            using(var outline=new Pen(C(0xfff2d6,alpha),1.1f))
            {
                float flap=4*Sin(t*53)*(1-S(t,.52f,.72f));
                var tail=new[]{new PointF(-9,0),new PointF(-20,-7+flap),new PointF(-18,flap),new PointF(-20,7+flap)};
                g.FillPolygon(fin,tail);
                g.DrawPolygon(outline,tail);
                g.FillPolygon(fin,new[]{new PointF(-6,-5),new PointF(-4,-11),new PointF(5,-5)});
                Oval(g,C(0xff9848,alpha),0,0,12,7.5f);
                g.DrawEllipse(outline,-12,-7.5f,24,15);
                outline.Width=2.5f;
                g.DrawBezier(outline,-3,-6,0,-3,0,3,-3,6);
                Oval(g,C(0xffffff,alpha),6,-2,2.8f,2.8f);
                Oval(g,C(0x162f45,alpha),7,-2,1.6f,1.6f);
            }
            g.Restore(state);
            for(int i=0;i<3;i++)
            {
                float b=Clamp((t-.69f-.05f*i)/.2f), r=1+3*b;
                using(var p=new Pen(C(0x269aa9,(int)(245*Sin(Math.PI*b))),1.2f))
                    g.DrawEllipse(p,x-14-8*b+3*Sin(6*b),y-5-36*b,2*r,2*r);
            }
        }

        static void Glitch(Graphics g,float t,float w,float h,int a)
        {
            float q=S(t,.36f,.55f)*(1-S(t,.65f,.88f));
            int frame=(int)(t*28);
            if(t<.5f)
            {
                for(int i=0;i<10;i++)
                {
                    float x=(w-39)*(.5f+.5f*Sin(frame*17+i*13));
                    using(var b=new SolidBrush(C(i%2==0?0xf885ab:0x7feeee,a/2)))
                        g.FillRectangle(b,x,(i*7+frame)%22,22+i,1+i%2);
                }
                Text(g,"0%",w/2-30+3*Sin(frame*13),0,60,h,15,C(0xffffff,a),true,1);
            }
            using(var p=new Pen(C(0x9dffe9,a),1.45f))
            {
                PointF prev=new PointF(12,h/2);
                for(int i=1;i<=48;i++)
                {
                    float dy=Sin(frame*19+13*i)*(i%3==0?8:3)*(1-q);
                    var pt=new PointF(12+(w-24)*i/48,h/2+dy);
                    if(t<.67f) g.DrawLine(p,prev,pt);
                    prev=pt;
                }
            }
            float r=(w/2-10)*(1-S(t,.56f,.75f));
            Oval(g,C(0xcafff8,(int)(a*q)),w/2,h/2,r+2,1.3f);
            Oval(g,C(0xffffff,(int)(a*q)),w/2,h/2,3,3);
        }

        static void Ghost(Graphics g,float t,float a)
        {
            float x=4*Sin(14*t)+42*S(t,.67f,1);
            float y=-10+52*S(t,.05f,.37f)+4*Sin(16*t)-54*S(t,.72f,1);
            int alpha=(int)(255*a);
            g.TranslateTransform(x,y);
            g.RotateTransform(9*Sin(t*13));
            float size=.57f+.61f*S(t,.12f,.35f);
            g.ScaleTransform(size,size);
            using(var body=new GraphicsPath())
            using(var b=new SolidBrush(C(0xfaf9ff,alpha)))
            using(var p=new Pen(C(0x8179a7,alpha),1.15f))
            {
                body.AddArc(-13,-15,26,26,180,180);
                body.AddLine(13,-2,13,11);
                for(int i=0;i<3;i++)
                {
                    float start=13-26*i/3f;
                    body.AddBezier(start,11,start-3,4+Sin(27*t+i),start-5,17,start-26/3f,11);
                }
                body.CloseFigure();
                g.FillPath(b,body);
                g.DrawPath(p,body);
                float glance=-3*Sin(Math.PI*S(t,.29f,.64f));
                foreach(int sign in new[]{-1,1})
                {
                    Oval(g,C(0x403c64,alpha),sign*5+glance,-4,1.6f,2.7f);
                    Oval(g,C(0xf4b4c5,alpha),sign*8,0,2,1.3f);
                }
                Oval(g,C(0x403c64,alpha),glance,1,1.35f,1.8f);
                g.TranslateTransform(12,3);
                g.RotateTransform(47+33*Sin(45*t));
                g.FillEllipse(b,-3,-11,6,12);
                g.DrawArc(p,-3,-11,6,12,130,280);
            }
        }

        static void Sand(Graphics g,float t,float a)
        {
            float entry=S(t,.04f,.28f), dock=S(t,.7f,.91f);
            float x=-43*dock, y=-12+49*entry*(1-dock);
            int alpha=(int)(a*255);
            for(int i=0;i<24;i++)
            {
                float r=1-entry;
                Oval(g,C(0xc28b34,alpha),x+r*54*Sin(23*i+t*15),y+r*9*Sin(i*5),r*1.65f,r*1.65f);
            }
            float size=(.44f+entry*.93f-.73f*dock)*entry;
            if(size<.01f)return;
            g.TranslateTransform(x,y);
            g.RotateTransform(180*(S(t,.23f,.47f)-1));
            g.ScaleTransform(size,size);
            using(var glass=new GraphicsPath())
            using(var fill=new SolidBrush(C(0x354d63,alpha)))
            using(var edge=new Pen(C(0xfdf9ed,alpha),1))
            using(var gold=new SolidBrush(C(0xffc75f,alpha)))
            {
                glass.AddBezier(-8,-11,-8,-3,-3,-2,0,0);
                glass.AddBezier(0,0,-3,2,-8,3,-8,11);
                glass.AddLine(-8,11,8,11);
                glass.AddBezier(8,11,8,3,3,2,0,0);
                glass.AddBezier(0,0,8,-3,8,-3,8,-11);
                glass.CloseFigure();
                g.FillPath(fill,glass);
                g.DrawPath(edge,glass);
                float q=S(t,.45f,.84f), r=6*(1-q);
                if(r>0) g.FillPolygon(gold,new[]{new PointF(-r,-1.3f*r),new PointF(r,-1.3f*r),PointF.Empty});
                g.FillPolygon(gold,new[]{new PointF(-6,10),new PointF(0,10-7*q),new PointF(6,10)});
                if(q>0 && q<1) Oval(g,gold.Color,0,(t*116)%8,.8f,1.35f);
                foreach(int sign in new[]{-1,1}) Box(g,C(0x9c632f,alpha),-10,sign*11-1.3f,20,2.6f,1);
            }
        }

        static void Sparks(Graphics g,float q,float y,int rgb)
        {
            if(q<=0 || q>=1)return;
            for(int i=0;i<10;i++)
            {
                float angle=i*.62832f, r=(18+7*(i%3))*q;
                Oval(g,C(rgb,(int)(255*(1-q))),r*Sin(angle),y+r*Sin(angle+1.57)+21*q*q,2*(1-q),2*(1-q));
            }
        }

        static void Hammer(Graphics g,float t,float a)
        {
            foreach(float at in new[]{.23f,.45f,.61f}) Sparks(g,(t-at)/.15f,0,0xe79429);
            float k=Impact(t), fall=S(t,.68f,.97f);
            int alpha=(int)(255*a);
            g.TranslateTransform(-12+12*k+18*fall,25-22*k+44*fall);
            g.RotateTransform(-37*(1-k)+185*fall);
            Box(g,C(0x8d4a27,alpha),-3,1,6,29,2);
            Box(g,C(0xf2b465,alpha),-2,4,2,23,1);
            Box(g,C(0x233c54,alpha),-12,-6,24,12,2);
            Box(g,C(0x607994,alpha),-11,-5,22,7,1);
            Box(g,C(0xcfe6f1,alpha),-11,-5,22,2,1);
            Box(g,C(0xe69b43,alpha),-3,-6,6,12,1);
        }
    }
}

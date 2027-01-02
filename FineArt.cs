using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Noun
{
    // Cache only final device pixels, never the 4x scratch surface or paint delegates.
    internal static class FineArt
    {
        sealed class Tiles
        {
            readonly Dictionary<object, Bitmap> images = new Dictionary<object, Bitmap>();
            readonly Queue<object> order = new Queue<object>();
            int pixels;

            static Bitmap Reduce(Bitmap source)
            {
                var result = new Bitmap(source.Width/2, source.Height/2, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(result))
                {
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.DrawImage(source, new Rectangle(Point.Empty, result.Size), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
                }
                return result;
            }

            public Bitmap Get(object key, Size size, Action<Graphics> paint)
            {
                if (images.TryGetValue(key, out var image)) return image;
                while (order.Count >= 512 || pixels + size.Width * size.Height > 1024 * 1024)
                {
                    var first = order.Dequeue();
                    var old = images[first];
                    pixels -= old.Width * old.Height;
                    images.Remove(first);
                    old.Dispose();
                }
                using (var high = new Bitmap(size.Width * 4, size.Height * 4, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(high))
                    {
                        Draw.Setup(g);
                        paint(g);
                    }
                    // Two half-size bilinear passes sample each 2x2 block at its
                    // center. This averages 16 samples without blurring adjacent pixels.
                    using (var half = Reduce(high)) image = Reduce(half);
                }
                images.Add(key, image);
                order.Enqueue(key);
                pixels += size.Width * size.Height;
                return image;
            }
        }

        [ThreadStatic] static Tiles tiles;

        // The caller draws in the original logical coordinates. Keep fractional offsets
        // in the cache key so moving an arc by half a pixel changes its coverage.
        internal static void Paint(Graphics target, RectangleF bounds, object style, Action<Graphics> paint, bool local = false)
        {
            float[] m;
            using (var transform = target.Transform) m = transform.Elements;
            var rect = Rectangle.FromLTRB((int)Math.Floor(bounds.Left*m[0]+m[4])-1,
                (int)Math.Floor(bounds.Top*m[3]+m[5])-1, (int)Math.Ceiling(bounds.Right*m[0]+m[4])+1,
                (int)Math.Ceiling(bounds.Bottom*m[3]+m[5])+1);
            if (m[1] != 0 || m[2] != 0 || m[0] <= 0 || m[3] <= 0 ||
                rect.Width > 2048 || rect.Height > 2048 || rect.Width * rect.Height > 100000)
            {
                var saved = target.Save();
                if (local) target.TranslateTransform(bounds.X, bounds.Y);
                paint(target);
                target.Restore(saved);
                return;
            }
            float sx = m[0], sy = m[3], dx = m[4]-rect.X, dy = m[5]-rect.Y;
            if (local)
            {
                dx = bounds.X*sx + m[4] - rect.X;
                dy = bounds.Y*sy + m[5] - rect.Y;
                bounds.Location = PointF.Empty;
            }
            var key = new { size = rect.Size, bounds, style, sx, sy, dx, dy };
            if (tiles == null) tiles = new Tiles();
            var tile = tiles.Get(key, rect.Size, g =>
            {
                using (var matrix = new Matrix(4*sx, 0, 0, 4*sy, 4*dx, 4*dy)) g.Transform = matrix;
                paint(g);
            });
            var state = target.Save();
            try
            {
                target.ResetTransform();
                target.DrawImageUnscaled(tile, rect.Location);
            }
            finally { target.Restore(state); }
        }

        // Full pixels belong to the input window. Only fractional pixels go to
        // the transparent owned window, which follows the same z-order as the dialog.
        internal static Region Corners(Bitmap edge, float radius)
        {
            int w = edge.Width, h = edge.Height;
            double r = Math.Min(radius, Math.Min(w,h) / 2.0);
            var region = new Region(new Rectangle(0, 0, w, h));
            for (int y = 0; y < r; y++)
            {
                int cut = 0;
                for (int x = 0; x < r; x++)
                {
                    int hits = 0;
                    for (int j = 0; j < 4; j++)
                    for (int i = 0; i < 4; i++)
                    {
                        double dx = r - x - (i+.5)/4, dy = r - y - (j+.5)/4;
                        if (dx*dx + dy*dy <= r*r) hits++;
                    }
                    if (hits == 16) break;
                    cut++;
                    if (hits == 0) continue;
                    int a = (hits*255+8)/16;
                    edge.SetPixel(x,y,Draw.C(0xfbffff,a));
                    edge.SetPixel(w-1-x,y,Draw.C(0xf2f9fc,a));
                    edge.SetPixel(x,h-1-y,Draw.C(0xf4fafd,a));
                    edge.SetPixel(w-1-x,h-1-y,Draw.C(0xebf3f9,a));
                }
                if (cut == 0) break;
                foreach (int row in new[] { y, h-1-y })
                {
                    region.Exclude(new Rectangle(0,row,cut,1));
                    region.Exclude(new Rectangle(w-cut,row,cut,1));
                }
            }
            return region;
        }
    }
}

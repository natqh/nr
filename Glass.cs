using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace nr
{
    /// <summary>
    /// A pane of clear glass, after the React Bits "Fluid Glass": a rounded slab that floats over the background and
    /// bends it at its edges, with the colours pulled slightly apart. Light is traced through the slab the way
    /// the original's shader does it. As the slab never moves, that is done once for each pixel of the edge;
    /// each frame then only looks up the background where the light came from. The flat middle bends nothing.
    /// The rim is smoky instead of the original's white. See REACTBITS.LICENSE.txt.
    /// </summary>
    public sealed class Glass : Border
    {
        private const double Ior = 1.5, Dispersion = 0.35, Reflection = 1; // the original's own settings
        private const double Lift = 14;      // room between the slab and the background
        private const double Clear = 0.62;   // how much of the background's light gets through
        private const double RimTone = 16;   // brightness of the rim

        private static readonly Brush Shade = Still(new SolidColorBrush(Color.FromArgb((byte)(255 * (1 - Clear)), 0, 0, 0)));

        public static readonly DependencyProperty BevelProperty = DependencyProperty.Register(nameof(Bevel), typeof(double), typeof(Glass), new PropertyMetadata(18.0));

        /// <summary>Width of the edge that bends the light; also half the slab's thickness.</summary>
        public double Bevel { get => (double)GetValue(BevelProperty); set => SetValue(BevelProperty, value); }

        /// <summary>One pixel of the edge: where its three colours come from, and how they are mixed.</summary>
        private struct Ray
        {
            public int At;
            public int RedX, RedY, GreenX, GreenY, BlueX, BlueY; // in the panel
            public float Through, Tone, Own;
        }

        private readonly List<Ray> rays = new List<Ray>();
        private WriteableBitmap picture;
        private int[] pixels;
        private Rect traced; // the place the rays were worked out for
        private int width, height;
        private double halfWidth, halfHeight, round, bevel;

        public Glass()
        {
            Loaded += (s, e) => { Mosaic.Drawn -= Paint; Mosaic.Drawn += Paint; };
            Unloaded += (s, e) => Mosaic.Drawn -= Paint;
            LayoutUpdated += (s, e) => Place();
        }

        private static Brush Still(Brush brush) { brush.Freeze(); return brush; }

        // ------------------------------------------------------------ tracing, once

        private void Place()
        {
            if (!IsVisible || ActualWidth < 2 || !(Window.GetWindow(this)?.FindName("Panel") is FrameworkElement panel) || panel.ActualWidth < 1) return;
            var here = new Rect(TranslatePoint(new Point(), panel), new Size(ActualWidth, ActualHeight));
            if (here == traced) return;
            traced = here;
            Trace(here);
            Paint();
            InvalidateVisual();
        }

        private void Trace(Rect here)
        {
            width = (int)Math.Ceiling(here.Width);
            height = (int)Math.Ceiling(here.Height);
            halfWidth = here.Width / 2;
            halfHeight = here.Height / 2;
            double shorter = Math.Min(halfWidth, halfHeight);
            round = Math.Min(CornerRadius.TopLeft, shorter);
            bevel = Math.Min(Bevel, shorter);
            pixels = new int[width * height];
            picture = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            rays.Clear();

            double middle = bevel + Lift; // height of the slab's middle over the background
            for (int row = 0; row < height; row++)
                for (int column = 0; column < width; column++)
                {
                    double x = column + 0.5 - halfWidth, y = row + 0.5 - halfHeight, outline = Outline(x, y);
                    if (outline < -bevel) continue; // flat: straight through
                    // A pixel cut by the outline is traced just inside; the clip then cuts it cleanly.
                    if (outline > -0.3)
                    {
                        if (outline > 1.5) continue;
                        double gx = Outline(x + 0.1, y) - Outline(x - 0.1, y), gy = Outline(x, y + 0.1) - Outline(x, y - 0.1);
                        double length = Math.Max(1e-6, Math.Sqrt(gx * gx + gy * gy)), back = outline + 0.3;
                        x -= gx / length * back;
                        y -= gy / length * back;
                    }
                    rays.Add(Follow(row * width + column, x, y, middle, here));
                }
        }

        private double Outline(double x, double y)
        {
            double qx = Math.Abs(x) - halfWidth + round, qy = Math.Abs(y) - halfHeight + round;
            double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
            return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - round;
        }

        /// <summary>Distance to the slab: the original's "pill", with this pane's outline.</summary>
        private double Map(Vec p)
        {
            double a = Outline(p.X, p.Y) + bevel, b = Math.Abs(p.Z);
            double ox = Math.Max(a, 0);
            return Math.Sqrt(ox * ox + b * b) - bevel;
        }

        private Vec NormalAt(Vec p)
        {
            const double e = 0.35;
            double a = Map(p + new Vec(e, -e, -e)), b = Map(p + new Vec(-e, -e, e)), c = Map(p + new Vec(-e, e, -e)), d = Map(p + new Vec(e, e, e));
            return new Vec(a - b - c + d, -a - b + c + d, -a + b - c + d).Unit();
        }

        private Ray Follow(int at, double x, double y, double middle, Rect here)
        {
            const double eps = 0.1;
            var look = new Vec(0, 0, -1);

            var p = new Vec(x, y, bevel + 1);
            for (int i = 0; i < 96; i++)
            {
                double d = Map(p);
                if (d < eps || p.Z < 0) break;
                p += look * (d * 0.9);
            }
            Vec n = NormalAt(p), inside = Refract(look, n, 1 / Ior), q = p + inside * (eps * 4), exit = inside, side = n;
            bool escaped = false;
            for (int bounce = 0; bounce < 3 && !escaped; bounce++)
            {
                for (int i = 0; i < 64; i++)
                {
                    double d = Map(q);
                    if (d > -eps) break;
                    q += inside * Math.Max(-d * 0.9, eps);
                }
                side = NormalAt(q);
                if (Refracts(inside, side * -1, Ior, out Vec free)) { exit = free; escaped = true; }
                else
                {
                    inside = Mirror(inside, side * -1);
                    exit = inside;
                    q += inside * (eps * 4);
                }
            }
            exit = Down(exit);
            Vec red = exit, blue = exit;
            if (escaped)
            {
                double spread = Dispersion * 0.06;
                if (Refracts(inside, side * -1, Ior - spread, out Vec r) && r.Z < -0.2) red = r;
                if (Refracts(inside, side * -1, Ior + spread, out Vec b) && b.Z < -0.2) blue = b;
            }

            double facing = Math.Max(0, Math.Min(1, -look.Dot(n)));
            // Without the few percent that even flat glass mirrors, so the edge meets the untraced middle without a seam.
            double fresnel = Math.Pow(1 - facing, 5);
            double band = Step(0.42, 0.12, facing), edge = 1 - Step(0.04, 0.3, facing);
            double flat = Math.Max(1e-5, Math.Sqrt(n.X * n.X + n.Y * n.Y)), lit = Math.Abs((n.X * -0.42 - n.Y * 0.55) / flat / 0.692);
            double rim = Math.Pow(1 - facing, 3) * (0.25 + 0.75 * lit) * 0.55 * Reflection * Step(0, 0.08, facing);
            double mirrored = Mirror(look, n).Z < 0 ? fresnel * Reflection : 0;

            double through = (1 - fresnel) * (1 - band), tone = (1 - fresnel) * band + mirrored;
            through *= 1 - edge;
            tone = tone * (1 - edge) + Reflection * edge;

            var ray = new Ray { At = at, Through = (float)(through * (1 - rim) * Clear), Tone = (float)(tone * (1 - rim) * Clear), Own = (float)(rim * RimTone) };
            Land(q, red, out ray.RedX, out ray.RedY);
            Land(q, exit, out ray.GreenX, out ray.GreenY);
            Land(q, blue, out ray.BlueX, out ray.BlueY);
            return ray;

            void Land(Vec from, Vec way, out int toX, out int toY)
            {
                double far = (from.Z + middle) / -way.Z;
                toX = (int)Math.Floor(here.X + halfWidth + from.X + way.X * far);
                toY = (int)Math.Floor(here.Y + halfHeight + from.Y + way.Y * far);
            }
        }

        private static Vec Down(Vec way) => way.Z > -0.2 ? new Vec(way.X, way.Y, -0.2 - Math.Abs(way.Z)).Unit() : way;

        private static Vec Mirror(Vec way, Vec n) => way - n * (2 * way.Dot(n));

        private static bool Refracts(Vec way, Vec n, double eta, out Vec bent)
        {
            double cos = n.Dot(way), k = 1 - eta * eta * (1 - cos * cos);
            bent = k < 0 ? new Vec() : way * eta - n * (eta * cos + Math.Sqrt(k));
            return k >= 0;
        }

        private static Vec Refract(Vec way, Vec n, double eta) => Refracts(way, n, eta, out Vec bent) ? bent : way;

        private static double Step(double from, double to, double x)
        {
            double t = Math.Max(0, Math.Min(1, (x - from) / (to - from)));
            return t * t * (3 - 2 * t);
        }

        // ------------------------------------------------------------ drawing, each frame

        private void Paint()
        {
            if (picture == null || !IsVisible) return;
            float tone = Mosaic.Average;
            foreach (Ray ray in rays)
            {
                float own = ray.Tone * tone + ray.Own;
                int r = Level(ray.Through * (Mosaic.At(ray.RedX, ray.RedY) >> 16 & 255) + own);
                int g = Level(ray.Through * (Mosaic.At(ray.GreenX, ray.GreenY) >> 8 & 255) + own);
                int b = Level(ray.Through * (Mosaic.At(ray.BlueX, ray.BlueY) & 255) + own);
                pixels[ray.At] = 255 << 24 | r << 16 | g << 8 | b;
            }
            picture.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        }

        private static int Level(float value) => value <= 0 ? 0 : value >= 255 ? 255 : (int)value;

        protected override void OnRender(DrawingContext dc)
        {
            var all = new Rect(RenderSize);
            double corner = Math.Min(CornerRadius.TopLeft, Math.Min(all.Width, all.Height) / 2);
            var shape = new RectangleGeometry(all, corner, corner);
            var around = new Rect(-12, -12, all.Width + 24, all.Height + 24);
            dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(around), shape));
            for (int i = 6; i >= 1; i--) // its soft shadow, only around it: the glass itself is clear
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(13, 0, 0, 0)), null, new Rect(-i, 3 - i, all.Width + 2 * i, all.Height + 2 * i), corner + i, corner + i);
            dc.Pop();
            dc.DrawGeometry(Shade, null, shape);
            if (picture == null) return;
            dc.PushClip(shape);
            dc.DrawImage(picture, new Rect(0, 0, width, height));
            dc.Pop();
        }

        private struct Vec
        {
            public readonly double X, Y, Z;
            public Vec(double x, double y, double z) { X = x; Y = y; Z = z; }
            public static Vec operator +(Vec a, Vec b) => new Vec(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static Vec operator -(Vec a, Vec b) => new Vec(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static Vec operator *(Vec a, double k) => new Vec(a.X * k, a.Y * k, a.Z * k);
            public double Dot(Vec b) => X * b.X + Y * b.Y + Z * b.Z;
            public Vec Unit() { double l = Math.Sqrt(Dot(this)); return l < 1e-9 ? new Vec(0, 0, 1) : this * (1 / l); }
        }
    }
}

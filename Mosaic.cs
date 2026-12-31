using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace nr
{
    /// <summary>
    /// The settings window's background: dark silver that hangs from the top edge like a sheet of satin
    /// and fades into black. Its outline bends and flows, and a soft shine slides over its folds. Cut
    /// into small tiles, with fine grain over it. Drawn by the processor, some times a second.
    /// </summary>
    internal sealed class Mosaic
    {
        private const int Tile = 4;       // side of one tile, in window units
        private const int Reach = 360;    // below this everything is black
        private const double Hang = 3.6;  // how far down the sheet hangs; at 1 it ends in the upper half
        private const double Grain = 0.045;
        private const double Pace = 0.65;      // how fast the sheet flows
        private const double Frame = 1.0 / 20; // seconds between redraws

        // Brightness from 0 up, and its colour. Above 1 is the shine.
        private static readonly double[] Stops = { 0, 0.22, 0.45, 0.68, 0.88, 1, 1.4 };
        private static readonly double[,] Inks = { { 0, 0, 0 }, { 12, 12, 13 }, { 30, 30, 32 }, { 54, 54, 57 }, { 74, 74, 78 }, { 96, 96, 101 }, { 138, 138, 144 } };

        private readonly int width, height, columns;
        private readonly int[] pixels;
        private readonly float[] grain;
        private readonly double[] own; // a fixed random number for each tile
        private readonly WriteableBitmap picture;
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly DispatcherTimer timer;
        private static Mosaic current; // the one the glass looks through

        /// <summary>Tells the glass that the picture has changed.</summary>
        internal static event Action Drawn;

        /// <summary>Middle brightness of the picture.</summary>
        internal static float Average { get; private set; }

        /// <summary>The colour at a place of the panel, as 0xRRGGBB. Black outside.</summary>
        internal static int At(int x, int y) =>
            current == null || x < 0 || y < 0 || x >= current.width || y >= Reach ? 0 : current.pixels[y * current.width + x];

        /// <summary>Fills panels of a window with the glow. Each comes with its distance from the window's top.</summary>
        public static void Attach(Window window, params (Border Panel, double Top)[] panels)
        {
            var mosaic = new Mosaic((int)window.Width, (int)window.Height);
            foreach (var (panel, top) in panels)
            {
                var part = new Rect(0, top, mosaic.width, mosaic.height - top);
                panel.Background = new ImageBrush(mosaic.picture)
                {
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = part,
                    ViewportUnits = BrushMappingMode.Absolute,
                    Viewport = new Rect(part.Size),
                    Stretch = Stretch.Fill
                };
                RenderOptions.SetBitmapScalingMode(panel, BitmapScalingMode.NearestNeighbor);
            }
            window.IsVisibleChanged += (s, e) => mosaic.timer.IsEnabled = window.IsVisible;
            window.Closed += (s, e) => mosaic.timer.Stop();
        }

        private Mosaic(int width, int height)
        {
            this.width = width;
            this.height = height;
            columns = (width + Tile - 1) / Tile;
            pixels = new int[width * Reach];
            own = new double[columns * (Reach / Tile)];
            grain = new float[width * Reach];

            var random = new Random(4);
            for (int i = 0; i < own.Length; i++) own[i] = random.NextDouble();
            // Three added together: mostly small specks, seldom a strong one.
            for (int i = 0; i < grain.Length; i++)
                grain[i] = (float)((random.NextDouble() + random.NextDouble() + random.NextDouble() - 1.5) * 2 * Grain * 255);

            picture = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Frame) };
            current = this;
            timer.Tick += (s, e) => Draw(watch.Elapsed.TotalSeconds * Pace);
            Draw(0); // the first frame is there before the window shows
        }

        private void Draw(double time)
        {
            for (int column = 0; column < columns; column++)
            {
                double x = (column + 0.5) * Tile, edge = Edge(x, time);
                for (int row = 0; row < Reach / Tile; row++)
                {
                    double y = (row + 0.5) * Tile, body = Math.Pow(Math.Max(0, 1 - y / edge), 1.15);
                    double fold = Fold(x, y, time), chance = own[row * columns + column];

                    // Folds turn away from the light and get darker; where one faces it, it shines.
                    double light = body * (0.6 + 0.32 * fold) + 0.34 * Math.Pow(fold, 6) * Math.Pow(body, 0.9);
                    light += (chance - 0.5) * 0.06 * Math.Min(1, light * 4); // tiles differ a little
                    if (chance < 0.45 * (1 - light * 3.2)) light *= 0.45;     // and some give way where it fades

                    Fill(column, row, light);
                }
            }
            picture.WritePixels(new Int32Rect(0, 0, width, Reach), pixels, width * 4, 0);

            long sum = 0;
            for (int i = 0; i < pixels.Length; i += 37) sum += pixels[i] & 255;
            Average = sum / (float)(pixels.Length / 37 + 1);
            Drawn?.Invoke();
        }

        private void Fill(int column, int row, double light)
        {
            light = Math.Max(0, Math.Min(Stops[Stops.Length - 1], light));
            int stop = 1;
            while (stop < Stops.Length - 1 && light > Stops[stop]) stop++;
            double part = (light - Stops[stop - 1]) / (Stops[stop] - Stops[stop - 1]);
            float r = (float)(Inks[stop - 1, 0] + (Inks[stop, 0] - Inks[stop - 1, 0]) * part);
            float g = (float)(Inks[stop - 1, 1] + (Inks[stop, 1] - Inks[stop - 1, 1]) * part);
            float b = (float)(Inks[stop - 1, 2] + (Inks[stop, 2] - Inks[stop - 1, 2]) * part);
            float strength = (float)Math.Pow(b / 255, 0.6); // no grain on plain black

            int right = Math.Min(width, (column + 1) * Tile);
            for (int y = row * Tile; y < (row + 1) * Tile; y++)
                for (int x = column * Tile; x < right; x++)
                {
                    int at = y * width + x;
                    float speck = grain[at] * strength;
                    pixels[at] = Channel(r + speck) << 16 | Channel(g + speck) << 8 | Channel(b + speck);
                }
        }

        private static int Channel(float value) => value <= 0 ? 0 : value >= 255 ? 255 : (int)value;

        /// <summary>How deep the sheet hangs at a place: swings of unlike length and pace, so its shape never repeats.</summary>
        private static double Edge(double x, double time) =>
            Hang * (160 + 46 * Math.Sin(x / 112 + time * 0.62) + 28 * Math.Sin(x / 58 - time * 0.85 + 1.3) + 18 * Math.Sin(x / 205 - time * 0.4 + 4));

        /// <summary>The folds, slanted and bent: 1 where one faces the light, 0 where it is turned away.</summary>
        private static double Fold(double x, double y, double time)
        {
            double at = x / 74 + y / 62 + 1.2 * Math.Sin(y / 84 + x / 230 + time * 0.45) + 1.1 * Math.Sin(x / 128 - time * 0.55);
            return 0.5 + 0.5 * Math.Sin(at - time * 0.4);
        }
    }
}

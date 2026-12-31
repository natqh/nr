using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace nr
{
    public partial class MainWindow : Window
    {
        // a line of the on-device log: "12-31 06:53:44.262 26250 26322 I gtagarms: text"
        private static readonly Regex DeviceLine = new Regex(@"^\d\d-\d\d \d\d:\d\d:\d\d\.\d+\s+\d+\s+\d+\s+\w\s+gtagarms:\s*(.*)$");
        // a line the watcher wrote: "03:49:40  text"; an indented one is a copy of what the loader printed
        private static readonly Regex WatcherLine = new Regex(@"^\d\d:\d\d:\d\d\s{2}(\s*)(.*)$");
        private const int LogLines = 300;

        private readonly Settings settings = Settings.Load();
        private readonly Engine engine = new Engine();
        private readonly DispatcherTimer pushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        private readonly Queue<string> log = new Queue<string>();
        private bool ready;

        public MainWindow()
        {
            InitializeComponent();
            Mosaic.Attach(this, (Panel, 0));

            ArmSlider.Value = settings.Arm;
            PredSlider.Value = settings.Pred;
            PsaSlider.Value = settings.Psa;
            LiftSlider.Value = settings.Lift;
            AddressBox.Text = settings.Address;
            ShowValues();

            pushTimer.Tick += (s, e) =>
            {
                pushTimer.Stop();
                settings.Save();
                engine.Push(settings);
            };
            engine.Line += raw => Dispatcher.BeginInvoke(new Action(() => OnLine(raw)));
            engine.Exited += () => Dispatcher.BeginInvoke(new Action(OnExited));

            Updater.Ready += version => Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateText.Text = "Build " + version + " is ready.";
                UpdateCard.Visibility = Visibility.Visible;
            }));
            Updater.Start();

            Loaded += (s, e) =>
            {
                ready = true;
                string[] args = Environment.GetCommandLineArgs();
                int shot = Array.IndexOf(args, "--shot");
                if (shot >= 0 && shot + 1 < args.Length)
                {
                    Screenshots(args[shot + 1]); // looks only: no watcher, nothing sent to the headset
                    return;
                }
                if (Array.IndexOf(args, "--no-watch") < 0) StartWatcher();
            };
            Closing += (s, e) =>
            {
                settings.Save();
                engine.Stop();
            };
        }

        // ---------------------------------------------------------------- settings

        private void Setting_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!ready) return; // still building the window
            settings.Arm = Math.Round(ArmSlider.Value * 20) / 20;      // steps of 0.05
            settings.Pred = Math.Round(PredSlider.Value / 5) * 5;      // steps of 5 ms
            settings.Psa = Math.Round(PsaSlider.Value * 2) / 2;        // steps of 0.5 m/s
            settings.Lift = Math.Round(LiftSlider.Value * 2) / 2;
            ShowValues();
            pushTimer.Stop();
            pushTimer.Start(); // sent when the slider rests, not at every pixel
        }

        private void ShowValues()
        {
            ArmValue.Text = settings.Arm <= 1.001 ? "Off" : settings.Arm.ToString("0.00", CultureInfo.InvariantCulture) + "x";
            PredValue.Text = settings.Pred.ToString("0", CultureInfo.InvariantCulture) + " ms";
            PsaValue.Text = settings.Psa <= 0 ? "Off" : settings.Psa.ToString("0.0", CultureInfo.InvariantCulture) + " m/s";
            LiftValue.Text = settings.Lift <= 0 ? "Off" : settings.Lift.ToString("0.0", CultureInfo.InvariantCulture) + " m/s";
        }

        // ---------------------------------------------------------------- watcher

        private void StartWatcher()
        {
            log.Clear();
            LogBox.Text = "";
            engine.ClearLogcat(settings.Address);
            string problem = engine.Start(settings.Address);
            if (problem != null)
            {
                Say(HeadsetDot, HeadsetText, "Cannot start");
                AddLog(problem + ". Python has to be installed and on PATH.");
                return;
            }
            RunBtn.Content = "Stop";
            Say(HeadsetDot, HeadsetText, "Searching...");
            Say(RootDot, RootText, "-");
            Say(GameDot, GameText, "-");
            Say(ModsDot, ModsText, "-");
        }

        private void Run_Click(object sender, RoutedEventArgs e)
        {
            if (engine.Running)
            {
                engine.Stop();
                return;
            }
            StartWatcher();
        }

        private void OnExited()
        {
            RunBtn.Content = "Start";
            Say(HeadsetDot, HeadsetText, "Stopped");
            Say(RootDot, RootText, "-");
            Say(GameDot, GameText, "-");
            Say(ModsDot, ModsText, "-");
        }

        private void Address_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Keyboard.ClearFocus(); // leaving the box applies it
        }

        private void Address_LostFocus(object sender, RoutedEventArgs e)
        {
            string text = AddressBox.Text.Trim();
            if (text.Length == 0) text = settings.Address;
            if (text.IndexOf(':') < 0) text += ":5555";
            AddressBox.Text = text;
            if (text == settings.Address) return;
            settings.Address = text;
            settings.Save();
            if (engine.Running)
            {
                engine.Stop();
                StartWatcher();
            }
        }

        // ---------------------------------------------------------------- what the watcher says

        private void OnLine(string raw)
        {
            string text = raw.Trim();
            bool show = true;

            Match device = DeviceLine.Match(raw);
            if (device.Success)
            {
                text = device.Groups[1].Value.Trim();
            }
            else
            {
                Match watcher = WatcherLine.Match(raw);
                if (watcher.Success)
                {
                    text = watcher.Groups[2].Value.Trim();
                    show = watcher.Groups[1].Value.Length < 2; // indented: the same line also comes from the device log
                }
            }
            if (text.Length == 0) return;

            Track(text);
            // the numbers that come every few seconds would bury everything else
            if (text.StartsWith("{") || text.StartsWith("psa {")) show = false;
            if (show) AddLog(text);
        }

        /// <summary>Turns a line of the watcher into the status shown on the left.</summary>
        private void Track(string t)
        {
            if (t.StartsWith("autoload watching") || t.StartsWith("waiting for headset"))
            {
                Say(HeadsetDot, HeadsetText, "Searching...");
                Say(RootDot, RootText, "-"); Say(GameDot, GameText, "-"); Say(ModsDot, ModsText, "-");
            }
            else if (t.StartsWith("headset connected")) Say(HeadsetDot, HeadsetText, "Connected");
            else if (t.StartsWith("headset ip changed")) Say(HeadsetDot, HeadsetText, "Connected (new address)");
            else if (t.StartsWith("no frida-server") || t.StartsWith("running kernel exploit")) Say(RootDot, RootText, "Rooting...");
            else if (t.StartsWith("frida-server already running") || t.StartsWith("frida-server is up")) Say(RootDot, RootText, "Ready");
            else if (t.StartsWith("root shell never came up") || t.StartsWith("frida-server did not start")) Say(RootDot, RootText, "Failed, trying again");
            else if (t.StartsWith("ready. open Gorilla Tag")) Say(GameDot, GameText, "Waiting for you to open it");
            else if (t.StartsWith("Gorilla Tag open")) { Say(GameDot, GameText, "Open"); Say(ModsDot, ModsText, "Loading..."); }
            else if (t.StartsWith("Gorilla Tag closed")) { Say(GameDot, GameText, "Closed"); Say(ModsDot, ModsText, "-"); }
            else if (t.Contains("needs a game restart")) Say(ModsDot, ModsText, "Close and reopen the game");
            else if (t == "Loaded.")
            {
                Say(ModsDot, ModsText, "Active");
                engine.Push(settings); // the game just started, so it has none of the settings yet
            }
        }

        private static readonly System.Windows.Media.Brush Good = (System.Windows.Media.Brush)Application.Current.FindResource("Accent");
        private static readonly System.Windows.Media.Brush Bad = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE0, 0x6C, 0x6C));

        private static readonly string[] GoodWords = { "Connected", "Ready", "Open", "Active" };

        private static void Say(Ellipse dot, TextBlock block, string text)
        {
            if (block.Text != text) Motion.SwapText(block, text);
            dot.Fill = text.StartsWith("Failed") || text.StartsWith("Cannot") ? Bad
                      : Array.Exists(GoodWords, w => text.StartsWith(w)) ? Good
                      : (System.Windows.Media.Brush)Application.Current.FindResource("Idle");
        }

        private void AddLog(string text)
        {
            log.Enqueue(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text);
            while (log.Count > LogLines) log.Dequeue();
            LogBox.Text = string.Join("\n", log);
            if (LogPage.Visibility == Visibility.Visible) LogBox.ScrollToEnd();
        }

        // ---------------------------------------------------------------- pictures of the window

        /// <summary>Saves a picture of each tab into a folder, with example status text, then quits.</summary>
        private async void Screenshots(string folder)
        {
            System.IO.Directory.CreateDirectory(folder);
            Say(HeadsetDot, HeadsetText, "Connected");
            Say(RootDot, RootText, "Ready");
            Say(GameDot, GameText, "Open");
            Say(ModsDot, ModsText, "Active");
            foreach (string line in new[] { "headset connected", "frida-server already running", "ready. open Gorilla Tag",
                                            "Gorilla Tag open (pid 26250); loading mod", "Loaded.", "psa ready, hold a joystick forward" })
                AddLog(line);
            var tabs = new[] { TabControls, TabLog };
            string[] names = { "controls", "log" };
            for (int i = 0; i < tabs.Length; i++)
            {
                tabs[i].IsChecked = true;
                await System.Threading.Tasks.Task.Delay(1400); // the page fades in
                var root = (FrameworkElement)Content;
                int w = (int)root.ActualWidth, h = (int)root.ActualHeight;
                var picture = new System.Windows.Media.DrawingVisual();
                using (var dc = picture.RenderOpen())
                {
                    dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x30, 0x30, 0x30)), null, new Rect(0, 0, w, h));
                    dc.DrawRectangle(new System.Windows.Media.VisualBrush(root), null, new Rect(0, 0, w, h));
                }
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(picture);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = System.IO.File.Create(System.IO.Path.Combine(folder, names[i] + ".png"))) png.Save(file);
            }
            Application.Current.Shutdown();
        }

        private async void Update_Click(object sender, RoutedEventArgs e)
        {
            try { await Updater.Install(); }
            catch (Exception ex) { UpdateText.Text = "Could not update: " + ex.Message; }
        }

        // ---------------------------------------------------------------- window

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return; // still building the window
            var tab = (RadioButton)sender;
            SetShown(ControlsPage, tab == TabControls);
            SetShown(LogPage, tab == TabLog);
            if (tab == TabLog) LogBox.ScrollToEnd();
        }

        private static void SetShown(UIElement page, bool on)
        {
            page.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) Motion.FadeIn(page, 0.3);
        }

        /// <summary>No title bar: any empty part of it moves the window.</summary>
        private void Drag(object sender, MouseButtonEventArgs e) => DragMove();

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}

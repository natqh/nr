using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace nr
{
    /// <summary>A strip of two to four choices, all in sight. One is always chosen.</summary>
    public sealed class Choice : ListBox
    {
        protected override void OnSelectionChanged(SelectionChangedEventArgs e)
        {
            // A Ctrl+click on the chosen one would leave nothing chosen: put it back and tell nobody.
            if (SelectedIndex < 0 && e.RemovedItems.Count == 1 && Items.Contains(e.RemovedItems[0]))
            {
                e.Handled = true;
                SelectedItem = e.RemovedItems[0];
                return;
            }
            base.OnSelectionChanged(e);
        }
    }

    /// <summary>
    /// The line of a slider, moving like the React Bits "Elastic Slider": thin at rest, thicker under the
    /// pointer, stretched like rubber when pulled past an end, and springing back when let go.
    /// Filled from zero, so a setting that goes both ways shows which way it is off.
    /// </summary>
    public sealed class SliderBar : FrameworkElement
    {
        private const double Tau = Math.PI * 2;
        private const double Thin = 5, Thick = 9;   // height of the line at rest and under the pointer
        private const double RestOpacity = 0.7;
        private const double MaxStretch = 10;       // the most it stretches past an end
        private const double Bounce = 0.5;

        public static readonly DependencyProperty ValueProperty = Make(nameof(Value));
        public static readonly DependencyProperty MinimumProperty = Make(nameof(Minimum));
        public static readonly DependencyProperty MaximumProperty = Make(nameof(Maximum));
        public static readonly DependencyProperty RailProperty = DependencyProperty.Register(nameof(Rail), typeof(Brush), typeof(SliderBar));
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(SliderBar));

        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
        public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
        public Brush Rail { get => (Brush)GetValue(RailProperty); set => SetValue(RailProperty, value); }
        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

        private readonly Stopwatch watch = Stopwatch.StartNew();
        private double last;
        private double shown, shownSpeed;       // where the fill is drawn, 0 to 1
        private double stretch, stretchSpeed;   // how far past the end
        private double active, activeSpeed;     // 0 at rest, 1 in use
        private bool pastEnd = true;            // which end the stretch belongs to
        private bool running, held, used;

        public SliderBar()
        {
            Unloaded += (s, e) => { Halt(); Rest(); };
        }

        private static DependencyProperty Make(string name) => DependencyProperty.Register(name, typeof(double), typeof(SliderBar),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, (o, e) => ((SliderBar)o).Wake()));

        private double Part(double value) =>
            Maximum <= Minimum ? 0 : Math.Max(0, Math.Min(1, (value - Minimum) / (Maximum - Minimum)));

        /// <summary>The value under a point of the line.</summary>
        internal double ValueAt(double x) =>
            Minimum + (Maximum - Minimum) * Math.Max(0, Math.Min(1, x / Math.Max(1, ActualWidth)));

        /// <summary>Whether the slider is in use: under the pointer, dragged, or reached with the keyboard.</summary>
        internal void Use(bool now)
        {
            used = now;
            Wake();
        }

        /// <summary>The pointer holds the line at a point, which may lie past an end.</summary>
        internal void Hold(double x)
        {
            held = true;
            double past = x < 0 ? -x : Math.Max(0, x - ActualWidth);
            if (past > 0) pastEnd = x > 0;
            // Each further pixel gives a little less, up to the limit.
            stretch = 2 * (1 / (1 + Math.Exp(-past / MaxStretch)) - 0.5) * MaxStretch;
            stretchSpeed = 0;
            Wake();
        }

        internal void LetGo()
        {
            held = false;
            Wake();
        }

        // ------------------------------------------------------------ springs

        private void Wake()
        {
            // Not on screen yet, or animations are turned off in Windows: simply be there.
            if (!IsLoaded || !SystemParameters.ClientAreaAnimation)
            {
                Rest();
                InvalidateVisual();
                return;
            }
            if (running) return;
            running = true;
            last = watch.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += Frame;
        }

        private void Halt()
        {
            if (!running) return;
            running = false;
            CompositionTarget.Rendering -= Frame;
        }

        private void Rest()
        {
            shown = Part(Value);
            active = used ? 1 : 0;
            stretch = shownSpeed = stretchSpeed = activeSpeed = 0;
        }

        private void Frame(object sender, EventArgs e)
        {
            double now = watch.Elapsed.TotalSeconds;
            double elapsed = Math.Min(0.05, now - last);
            if (elapsed <= 0) return; // this event can come more than once per frame
            last = now;
            if (Advance(elapsed)) Halt();
            InvalidateVisual();
        }

        /// <summary>Moves the springs on. True once everything has come to rest.</summary>
        internal bool Advance(double elapsed)
        {
            double target = Part(Value), goal = used || held ? 1 : 0;
            int steps = Math.Max(1, (int)Math.Ceiling(elapsed * 240));
            double dt = elapsed / steps;
            for (int i = 0; i < steps; i++)
            {
                Spring(ref shown, ref shownSpeed, target, held ? 0.09 : 0.3, held ? 1 : 0.86, dt);
                if (!held) Spring(ref stretch, ref stretchSpeed, 0, 0.42, 1 - 0.9 * Bounce, dt);
                Spring(ref active, ref activeSpeed, goal, 0.32, 1, dt);
            }

            // While held it only waits for the next move of the pointer, which wakes it again.
            bool still = Near(shown - target, shownSpeed, 0.0002) && (held || Near(stretch, stretchSpeed, 0.02)) &&
                         Near(active - goal, activeSpeed, 0.002);
            if (!still) return false;
            double kept = held ? stretch : 0;
            shown = target; active = goal; stretch = kept;
            shownSpeed = stretchSpeed = activeSpeed = 0;
            return true;
        }

        private static bool Near(double off, double speed, double limit) =>
            Math.Abs(off) < limit && Math.Abs(speed) < limit * 20;

        private static void Spring(ref double at, ref double speed, double goal, double period, double damping, double dt)
        {
            double omega = Tau / period;
            speed += (-omega * omega * (at - goal) - 2 * damping * omega * speed) * dt;
            at += speed * dt;
        }

        // ------------------------------------------------------------ drawing

        protected override void OnRender(DrawingContext dc)
        {
            double grown = Math.Max(0, Math.Min(1.1, active));
            double pull = Math.Max(-1, Math.Min(1, stretch / MaxStretch));
            double height = (Thin + (Thick - Thin) * grown) * (1 - 0.22 * pull); // a pulled band gets thinner
            double width = Math.Max(0, ActualWidth + stretch), round = height / 2;
            double left = pastEnd ? 0 : -stretch;
            var line = new Rect(left, (ActualHeight - height) / 2, width, height);

            dc.DrawRoundedRectangle(Rail, null, line, round, round);
            if (Maximum <= Minimum) return;

            bool bothWays = Minimum < 0 && Maximum > 0;
            double from = left + width * (bothWays ? Part(0) : 0), to = left + width * Math.Max(0, Math.Min(1, shown));
            dc.PushOpacity(RestOpacity + (1 - RestOpacity) * Math.Min(1, grown));
            dc.PushClip(new RectangleGeometry(line, round, round));
            double fill = Math.Abs(to - from);
            if (fill > 0.5) dc.DrawRoundedRectangle(Fill, null, new Rect(Math.Min(from, to), line.Y, fill, height), Math.Min(round, fill / 2), round);
            dc.Pop();
            // The middle of a setting that goes both ways; at zero this is all there is to see.
            if (bothWays) dc.DrawRoundedRectangle(Fill, null, new Rect(from - 1.5, line.Y - 2, 3, height + 4), 1.5, 1.5);
            dc.Pop();
        }
    }

    /// <summary>A slider that can be grabbed anywhere on its line.</summary>
    public sealed class BarSlider : Slider
    {
        private SliderBar bar;
        private bool byKeys; // reached with the keyboard, so it has to show that it is the one

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            bar = GetTemplateChild("Bar") as SliderBar;
        }

        private void Show() => bar?.Use(IsMouseOver || IsMouseCaptured || (byKeys && IsKeyboardFocused));

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); Show(); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); Show(); }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            byKeys = Mouse.LeftButton != MouseButtonState.Pressed;
            Show();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            Show();
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            byKeys = false;
            if (CaptureMouse()) Drag(e.GetPosition(bar).X);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (IsMouseCaptured) Drag(e.GetPosition(bar).X);
            base.OnMouseMove(e);
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) return;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            bar?.LetGo();
            Show();
        }

        private void Drag(double x)
        {
            Take(x);
            bar?.Hold(x);
        }

        /// <summary>Goes to a point of the line. Zero holds a little, so that the middle is easy to hit.</summary>
        internal void Take(double x)
        {
            if (bar == null) return;
            double value = bar.ValueAt(x);
            if (Minimum < 0 && Maximum > 0 && Math.Abs(value) < (Maximum - Minimum) * 0.012) value = 0;
            SetCurrentValue(ValueProperty, value);
        }
    }

    /// <summary>
    /// Takes the height of what is in it, but glides there when that changes: another tab, a row
    /// that comes or goes, or the whole part opening and closing. What is in it always has its full
    /// size; this only shows more or less of it, so nothing inside is laid out again on the way.
    /// </summary>
    public sealed class GlideBox : Decorator
    {
        private const double Seconds = 0.4;
        private static readonly IEasingFunction Ease = Frozen(new QuarticEase { EasingMode = EasingMode.EaseOut });

        private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(GlideBox),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        private static IEasingFunction Frozen(EasingFunctionBase ease)
        {
            ease.Freeze();
            return ease;
        }

        private double goal;
        private bool open;

        public GlideBox() { ClipToBounds = true; }

        /// <summary>Closed, it glides shut even while something is still in it.</summary>
        internal bool Open
        {
            get => open;
            set { open = value; InvalidateMeasure(); }
        }

        protected override Size MeasureOverride(Size room)
        {
            Child?.Measure(room);
            Size full = Child?.DesiredSize ?? new Size();
            double height = open ? full.Height : 0;
            if (Math.Abs(height - goal) > 0.5)
            {
                goal = height;
                // The first size is simply there; so is every size where Windows has animations turned off.
                if (IsLoaded && SystemParameters.ClientAreaAnimation)
                {
                    BeginAnimation(ShownProperty, new DoubleAnimation(goal, TimeSpan.FromSeconds(Seconds)) { EasingFunction = Ease });
                }
                else
                {
                    BeginAnimation(ShownProperty, null);
                    SetValue(ShownProperty, goal);
                }
            }
            return new Size(full.Width, Math.Min(room.Height, (double)GetValue(ShownProperty)));
        }

        protected override Size ArrangeOverride(Size size)
        {
            Child?.Arrange(new Rect(0, 0, size.Width, Math.Max(size.Height, Child.DesiredSize.Height)));
            return size;
        }
    }
}

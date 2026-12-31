using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace nr
{
    /// <summary>Code-side animations. One slow ease-out everywhere so the whole app moves the same way.</summary>
    internal static class Motion
    {
        private static readonly IEasingFunction Ease = Frozen(new QuinticEase { EasingMode = EasingMode.EaseOut });
        private static readonly IEasingFunction Breathe = Frozen(new SineEase { EasingMode = EasingMode.EaseInOut });

        private static IEasingFunction Frozen(EasingFunctionBase ease)
        {
            ease.Freeze();
            return ease;
        }

        private static DoubleAnimation To(double to, double seconds, double delay = 0)
        {
            return new DoubleAnimation(to, TimeSpan.FromSeconds(seconds))
            {
                EasingFunction = Ease,
                BeginTime = TimeSpan.FromSeconds(delay)
            };
        }

        /// <summary>Fades and lifts an element into place.</summary>
        public static void Rise(FrameworkElement element, double delay = 0, double distance = 18)
        {
            var shift = new TranslateTransform(0, distance);
            element.RenderTransform = shift;
            element.Opacity = 0;
            element.BeginAnimation(UIElement.OpacityProperty, To(1, 0.9, delay));
            shift.BeginAnimation(TranslateTransform.YProperty, To(0, 1.1, delay));
        }

        /// <summary>Rises each child of a panel in turn, top to bottom.</summary>
        public static void Cascade(Panel panel, double step = 0.09, double delay = 0)
        {
            for (int i = 0; i < panel.Children.Count; i++)
                if (panel.Children[i] is FrameworkElement child) Rise(child, delay + i * step);
        }

        /// <summary>Eases an element's opacity to a new value from wherever it is now.</summary>
        public static void Fade(UIElement element, double to, double seconds = 0.6)
        {
            element.BeginAnimation(UIElement.OpacityProperty, To(to, seconds));
        }

        public static void FadeIn(UIElement element, double seconds = 0.9)
        {
            element.Opacity = 0;
            element.BeginAnimation(UIElement.OpacityProperty, To(1, seconds));
        }

        /// <summary>Swaps a line of text by dipping it out and back in.</summary>
        public static void SwapText(TextBlock block, string text)
        {
            if (block.Text == text) return;
            var dip = new DoubleAnimation(0, TimeSpan.FromSeconds(0.25)) { EasingFunction = Ease };
            dip.Completed += (s, e) =>
            {
                block.Text = text;
                block.BeginAnimation(UIElement.OpacityProperty, To(1, 0.7));
            };
            block.BeginAnimation(UIElement.OpacityProperty, dip);
        }

        /// <summary>Slow endless pulse, for "waiting" indicators. Pass false to settle at full strength.</summary>
        public static void Pulse(UIElement element, bool on)
        {
            if (!on)
            {
                element.BeginAnimation(UIElement.OpacityProperty, To(1, 0.6));
                return;
            }
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(1.6))
            {
                EasingFunction = Breathe,
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });
        }
    }
}

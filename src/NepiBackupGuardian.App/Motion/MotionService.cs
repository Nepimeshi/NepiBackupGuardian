using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NepiBackupGuardian.App.Motion;

/// <summary>
/// Centralized lightweight animation helper respecting Windows reduced-motion preferences.
/// </summary>
public static class MotionService
{
    public static readonly IEasingFunction StandardEaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };
    public static readonly IEasingFunction GentleEaseInOut = new QuadraticEase { EasingMode = EasingMode.EaseInOut };

    public static Func<bool>? AnimationsEnabledOverride { get; set; }

    public static bool AnimationsEnabled => AnimationsEnabledOverride?.Invoke() ?? SystemParameters.ClientAreaAnimation;

    public static void AnimateOpacityAndSlide(
        FrameworkElement element,
        double fromY = 10,
        int durationMs = 220)
    {
        if (element is null)
        {
            return;
        }

        if (!AnimationsEnabled)
        {
            element.Opacity = 1;
            if (element.RenderTransform is TranslateTransform existing)
            {
                existing.Y = 0;
            }
            return;
        }

        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = transform;

        var duration = TimeSpan.FromMilliseconds(durationMs);

        var fade = new DoubleAnimation(0, 1, duration)
        {
            EasingFunction = StandardEaseOut
        };
        var slide = new DoubleAnimation(fromY, 0, duration)
        {
            EasingFunction = StandardEaseOut
        };

        var storyboard = new Storyboard();
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, new PropertyPath(UIElement.OpacityProperty));
        Storyboard.SetTarget(slide, element);
        Storyboard.SetTargetProperty(slide, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));

        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        storyboard.Begin();
    }

    public static void AnimatePopIn(FrameworkElement element, int durationMs = 280)
    {
        if (element is null)
        {
            return;
        }

        element.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = element.RenderTransform as ScaleTransform ?? new ScaleTransform(1, 1);
        element.RenderTransform = scale;

        if (!AnimationsEnabled)
        {
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            element.Opacity = 1;
            return;
        }

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var sx = new DoubleAnimation(0.72, 1.0, duration) { EasingFunction = ease };
        var sy = new DoubleAnimation(0.72, 1.0, duration) { EasingFunction = ease };
        var op = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(durationMs * 0.7)) { EasingFunction = StandardEaseOut };

        var storyboard = new Storyboard();
        Storyboard.SetTarget(sx, element);
        Storyboard.SetTargetProperty(sx, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.X)"));
        Storyboard.SetTarget(sy, element);
        Storyboard.SetTargetProperty(sy, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.Y)"));
        Storyboard.SetTarget(op, element);
        Storyboard.SetTargetProperty(op, new PropertyPath(UIElement.OpacityProperty));

        storyboard.Children.Add(sx);
        storyboard.Children.Add(sy);
        storyboard.Children.Add(op);
        storyboard.Begin();
    }

    public static void AnimateGentleShake(FrameworkElement element)
    {
        if (element is null || !AnimationsEnabled)
        {
            return;
        }

        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = transform;

        var shake = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(320)
        };
        shake.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0.0)));
        shake.KeyFrames.Add(new LinearDoubleKeyFrame(-5, KeyTime.FromPercent(0.2)));
        shake.KeyFrames.Add(new LinearDoubleKeyFrame(5, KeyTime.FromPercent(0.45)));
        shake.KeyFrames.Add(new LinearDoubleKeyFrame(-3, KeyTime.FromPercent(0.7)));
        shake.KeyFrames.Add(new LinearDoubleKeyFrame(2, KeyTime.FromPercent(0.88)));
        shake.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1.0)));

        var storyboard = new Storyboard();
        Storyboard.SetTarget(shake, element);
        Storyboard.SetTargetProperty(shake, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
        storyboard.Children.Add(shake);
        storyboard.Begin();
    }

    /// <summary>
    /// Attached property: when set to True or changed while Visible, triggers a gentle fade + slide-in.
    /// </summary>
    public static readonly DependencyProperty RevealOnVisibleProperty =
        DependencyProperty.RegisterAttached(
            "RevealOnVisible",
            typeof(bool),
            typeof(MotionService),
            new PropertyMetadata(false, OnRevealOnVisibleChanged));

    public static bool GetRevealOnVisible(DependencyObject obj) => (bool)obj.GetValue(RevealOnVisibleProperty);
    public static void SetRevealOnVisible(DependencyObject obj, bool value) => obj.SetValue(RevealOnVisibleProperty, value);

    private static void OnRevealOnVisibleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement el)
        {
            el.IsVisibleChanged -= Element_IsVisibleChanged;
            if ((bool)e.NewValue)
            {
                el.IsVisibleChanged += Element_IsVisibleChanged;
                if (el.IsVisible)
                {
                    AnimateOpacityAndSlide(el, fromY: 8, durationMs: 210);
                }
            }
        }
    }

    private static void Element_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement el && e.NewValue is true)
        {
            AnimateOpacityAndSlide(el, fromY: 8, durationMs: 210);
        }
    }

    /// <summary>
    /// Attached property: pops in a status icon or badge when it becomes visible.
    /// </summary>
    public static readonly DependencyProperty StatusIconCueProperty =
        DependencyProperty.RegisterAttached(
            "StatusIconCue",
            typeof(string),
            typeof(MotionService),
            new PropertyMetadata(null, OnStatusIconCueChanged));

    public static string? GetStatusIconCue(DependencyObject obj) => (string?)obj.GetValue(StatusIconCueProperty);
    public static void SetStatusIconCue(DependencyObject obj, string? value) => obj.SetValue(StatusIconCueProperty, value);

    private static void OnStatusIconCueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement el && el.IsVisible && e.NewValue is string kind)
        {
            if (string.Equals(kind, "Success", StringComparison.OrdinalIgnoreCase))
            {
                AnimatePopIn(el);
            }
            else if (string.Equals(kind, "Danger", StringComparison.OrdinalIgnoreCase))
            {
                AnimateGentleShake(el);
            }
            else if (string.Equals(kind, "Warning", StringComparison.OrdinalIgnoreCase))
            {
                AnimatePopIn(el, durationMs: 240);
            }
        }
    }
}

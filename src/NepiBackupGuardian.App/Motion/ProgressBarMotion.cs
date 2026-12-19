using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using NepiBackupGuardian.App.Motion;

namespace NepiBackupGuardian.App.Motion;

/// <summary>
/// Smoothly animates a ProgressBar toward the exact value reported by the engine.
/// Never fabricates or advances past the real reported value.
/// </summary>
public static class ProgressBarMotion
{
    public static readonly DependencyProperty SmoothValueProperty =
        DependencyProperty.RegisterAttached(
            "SmoothValue",
            typeof(double),
            typeof(ProgressBarMotion),
            new PropertyMetadata(0.0, OnSmoothValueChanged));

    public static double GetSmoothValue(DependencyObject obj) => (double)obj.GetValue(SmoothValueProperty);
    public static void SetSmoothValue(DependencyObject obj, double value) => obj.SetValue(SmoothValueProperty, value);

    private static void OnSmoothValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ProgressBar bar)
        {
            return;
        }

        var target = Math.Clamp((double)e.NewValue, bar.Minimum, bar.Maximum);

        if (!MotionService.AnimationsEnabled || target < bar.Value)
        {
            bar.BeginAnimation(RangeBase.ValueProperty, null);
            bar.Value = target;
            return;
        }

        var anim = new DoubleAnimation(bar.Value, target, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = MotionService.StandardEaseOut
        };
        bar.BeginAnimation(RangeBase.ValueProperty, anim);
    }
}

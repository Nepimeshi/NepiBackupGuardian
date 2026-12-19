using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NepiBackupGuardian.App.Motion;

namespace NepiBackupGuardian.App.Controls;

public partial class ActivitySpinner : UserControl
{
    private Storyboard? _spinStoryboard;

    public ActivitySpinner()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => UpdateAnimationState();
        Loaded += (_, _) => UpdateAnimationState();
        Unloaded += (_, _) => StopAnimation();
    }

    private void UpdateAnimationState()
    {
        if (IsVisible && IsLoaded && MotionService.AnimationsEnabled)
        {
            StartAnimation();
        }
        else
        {
            StopAnimation();
        }
    }

    private void StartAnimation()
    {
        if (_spinStoryboard is not null)
        {
            return;
        }

        var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };

        _spinStoryboard = new Storyboard();
        Storyboard.SetTarget(anim, SpinTransform);
        Storyboard.SetTargetProperty(anim, new PropertyPath(RotateTransform.AngleProperty));
        _spinStoryboard.Children.Add(anim);
        _spinStoryboard.Begin();
    }

    private void StopAnimation()
    {
        if (_spinStoryboard is not null)
        {
            _spinStoryboard.Stop();
            _spinStoryboard = null;
        }
    }
}

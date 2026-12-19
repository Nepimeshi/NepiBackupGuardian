using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NepiBackupGuardian.App.Motion;

namespace NepiBackupGuardian.App.Controls;

public partial class CircularProgressRing : UserControl
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(CircularProgressRing),
            new PropertyMetadata(0.0, OnValueChanged));

    public static readonly DependencyProperty AnimatedValueProperty =
        DependencyProperty.Register(nameof(AnimatedValue), typeof(double), typeof(CircularProgressRing),
            new PropertyMetadata(0.0, OnAnimatedValueChanged));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(CircularProgressRing),
            new PropertyMetadata(12.0, OnGeometryPropertyChanged));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(nameof(TrackBrush), typeof(Brush), typeof(CircularProgressRing),
            new PropertyMetadata(new SolidColorBrush(Color.FromRgb(0xDC, 0xEB, 0xFF))));

    public static readonly DependencyProperty ArcBrushProperty =
        DependencyProperty.Register(nameof(ArcBrush), typeof(Brush), typeof(CircularProgressRing),
            new PropertyMetadata(CreateDefaultArcBrush()));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(CircularProgressRing),
            new PropertyMetadata(null));

    public CircularProgressRing()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateArcGeometry(AnimatedValue);
        Loaded += (_, _) => UpdateArcGeometry(AnimatedValue);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double AnimatedValue
    {
        get => (double)GetValue(AnimatedValueProperty);
        set => SetValue(AnimatedValueProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush ArcBrush
    {
        get => (Brush)GetValue(ArcBrushProperty);
        set => SetValue(ArcBrushProperty, value);
    }

    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    private static Brush CreateDefaultArcBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x14, 0x5B, 0xFF), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x2D, 0x9C, 0xFF), 1));
        brush.Freeze();
        return brush;
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ring = (CircularProgressRing)d;
        var target = Math.Clamp((double)e.NewValue, 0, 100);

        // Always update percentage text directly from real engine value (never fabricated)
        ring.PercentText.Text = $"{target:0}%";

        if (!MotionService.AnimationsEnabled)
        {
            ring.BeginAnimation(AnimatedValueProperty, null);
            ring.AnimatedValue = target;
            return;
        }

        var anim = new DoubleAnimation(ring.AnimatedValue, target, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = MotionService.StandardEaseOut
        };
        ring.BeginAnimation(AnimatedValueProperty, anim);
    }

    private static void OnAnimatedValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CircularProgressRing)d).UpdateArcGeometry((double)e.NewValue);

    private static void OnGeometryPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CircularProgressRing)d).UpdateArcGeometry(((CircularProgressRing)d).AnimatedValue);

    private void UpdateArcGeometry(double percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        if (ActualWidth <= 0 || ActualHeight <= 0 || clamped <= 0.1)
        {
            ProgressArc.Data = Geometry.Empty;
            return;
        }

        // Prevent degenerate 360-degree start==end point collapse
        var angle = clamped >= 99.99 ? 359.95 : clamped * 3.6;
        var size = Math.Min(ActualWidth, ActualHeight);
        var radius = Math.Max(1, (size - StrokeThickness) / 2.0);
        var centerX = ActualWidth / 2.0;
        var centerY = ActualHeight / 2.0;

        var startPoint = new Point(centerX, centerY - radius);
        var radians = (angle - 90.0) * Math.PI / 180.0;
        var endPoint = new Point(
            centerX + radius * Math.Cos(radians),
            centerY + radius * Math.Sin(radians));

        var arc = new ArcSegment
        {
            Point = endPoint,
            Size = new Size(radius, radius),
            IsLargeArc = angle > 180.0,
            SweepDirection = SweepDirection.Clockwise,
            IsStroked = true
        };

        var figure = new PathFigure
        {
            StartPoint = startPoint,
            IsClosed = false,
            IsFilled = false,
            Segments = [arc]
        };

        var geometry = new PathGeometry([figure]);
        ProgressArc.Data = geometry;
    }
}

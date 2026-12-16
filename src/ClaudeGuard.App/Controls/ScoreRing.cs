// src/ClaudeGuard.App/Controls/ScoreRing.cs
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ClaudeGuard.App.Controls;

/// <summary>零每帧分配的苹果风平滑评分环（Ellipse + StrokeDashOffset DoubleAnimation）。</summary>
public sealed class ScoreRing : Grid
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ScoreRing),
        new PropertyMetadata(0.0, OnVisualChanged));

    public static readonly DependencyProperty RingBrushProperty = DependencyProperty.Register(
        nameof(RingBrush), typeof(Brush), typeof(ScoreRing),
        new PropertyMetadata(new SolidColorBrush(Color.FromRgb(52, 199, 89)), OnBrushChanged));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(ScoreRing),
        new PropertyMetadata("检测中", OnLabelChanged));

    private readonly Ellipse progressArc;
    private readonly TextBlock txtNum;
    private readonly TextBlock txtLabel;
    private const double CircumferenceUnits = Math.PI * (84.0 - 6.5) / 6.5; // 精确中线周长 / 线宽
    private const double FullDashUnits = CircumferenceUnits + 1.0;        // 100 分时完全闭合无缺口

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush RingBrush { get => (Brush)GetValue(RingBrushProperty); set => SetValue(RingBrushProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public ScoreRing()
    {
        Width = 92;
        Height = 92;

        var track = new Ellipse
        {
            Width = 84,
            Height = 84,
            Stroke = new SolidColorBrush(Color.FromRgb(0xE8, 0xEB, 0xF0)),
            StrokeThickness = 6.5
        };

        progressArc = new Ellipse
        {
            Width = 84,
            Height = 84,
            Stroke = RingBrush,
            StrokeThickness = 6.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeDashArray = new DoubleCollection { FullDashUnits, FullDashUnits },
            StrokeDashOffset = FullDashUnits,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(-90)
        };

        txtNum = new TextBlock
        {
            Text = "--",
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        txtLabel = new TextBlock
        {
            Text = Label,
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93)),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        center.Children.Add(txtNum);
        center.Children.Add(txtLabel);

        Children.Add(track);
        Children.Add(progressArc);
        Children.Add(center);
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ring = (ScoreRing)d;
        double v = Math.Clamp((double)e.NewValue, 0, 100);
        ring.txtNum.Text = v <= 0 ? "--" : ((int)Math.Round(v)).ToString();
        double targetOffset = v >= 99.9 ? 0.0 : FullDashUnits - (CircumferenceUnits * (v / 100.0));
        var anim = new DoubleAnimation(targetOffset, TimeSpan.FromMilliseconds(420))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        ring.progressArc.BeginAnimation(Shape.StrokeDashOffsetProperty, anim);
    }

    private static void OnBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ring = (ScoreRing)d;
        ring.progressArc.Stroke = (Brush)e.NewValue;
    }

    private static void OnLabelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ring = (ScoreRing)d;
        ring.txtLabel.Text = (string?)e.NewValue ?? "";
    }
}

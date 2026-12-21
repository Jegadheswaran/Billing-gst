using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Billing.App;

public partial class BrandPanel : UserControl
{
    private static bool cut; // once in each run of the program, not on every sign-out

    public BrandPanel()
    {
        InitializeComponent();
        Logo.Source = Brand.Picture("logo.png");
        LayoutUpdated += (_, _) =>
        {
            var centre = Logo.TranslatePoint(new Point(191, 216), this);
            if (centre != Glow.Center) Glow.Center = Glow.GradientOrigin = centre;
        };
        SizeChanged += (_, e) => Beam.Points = [new(e.NewSize.Width * 0.84, 0), new(e.NewSize.Width, e.NewSize.Height / 2), new(e.NewSize.Width * 0.86, e.NewSize.Height)];
        Loaded += (_, _) => Cut();
    }

    private void Cut()
    {
        if (cut || !Motion.Enabled || Beam.Points.Count < 3) return;
        cut = true;
        var length = (Beam.Points[1] - Beam.Points[0]).Length + (Beam.Points[2] - Beam.Points[1]).Length;
        var time = TimeSpan.FromMilliseconds(900);
        Beam.StrokeDashArray = [length / 2, length / 2];
        var draw = new DoubleAnimation(length / 2, 0, time);
        draw.Completed += (_, _) => Beam.StrokeDashArray = null;
        Beam.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);
        var path = new PathGeometry([new PathFigure(Beam.Points[0], [new PolyLineSegment(Beam.Points.Skip(1), true)], false)]);
        Spark.RenderTransform = new TranslateTransform(-4.5, -4.5);
        Spark.BeginAnimation(Canvas.LeftProperty, new DoubleAnimationUsingPath { PathGeometry = path, Source = PathAnimationSource.X, Duration = time });
        Spark.BeginAnimation(Canvas.TopProperty, new DoubleAnimationUsingPath { PathGeometry = path, Source = PathAnimationSource.Y, Duration = time });
        Spark.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames { KeyFrames = { new DiscreteDoubleKeyFrame(1, TimeSpan.Zero), new DiscreteDoubleKeyFrame(1, time * 0.9), new LinearDoubleKeyFrame(0, time) } });
    }
}

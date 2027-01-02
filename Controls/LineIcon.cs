using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 선으로 그린 아이콘. 24 눈금에 그린 그림(<see cref="Data"/>)을 어느 배율에서나 또렷하게 그린다: 선 두께를 진짜 픽셀의 정수로 맞추고, 정수 눈금에 둔 점을
/// 픽셀 경계에 올려놓는다. 글꼴의 그림은 눈금이 글꼴마다 달라 픽셀 사이에 걸치면 가장자리가 뿌옇게 번지고, 같은 글자 크기라도 그림의 크기가 제각각이다.
/// </summary>
public sealed class LineIcon : FrameworkElement
{
    private const double Grid = 24, Weight = 1.5;

    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(LineIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(LineIcon),
        new FrameworkPropertyMetadata(Grid, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(LineIcon),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public LineIcon() => (UseLayoutRounding, IsHitTestVisible) = (true, false);

    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }

    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        if (Data is not { } data) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double width = Math.Max(1, Math.Round(Weight * Size / Grid * dpi, MidpointRounding.AwayFromZero)); // 선 두께(픽셀)
        Pen pen = new(Foreground, width / dpi) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, Snap(data, Size / Grid * dpi, width % 2 / 2, dpi));
    }

    /// <summary>그림의 점을 픽셀에 맞춘다. 홀수 두께의 선은 픽셀 가운데(<paramref name="half"/> = 0.5)를, 짝수는 경계를 지나야 번지지 않는다.</summary>
    public static Geometry Snap(Geometry data, double scale, double half, double dpi)
    {
        var path = PathGeometry.CreateFromGeometry(data).Clone();
        foreach (var figure in path.Figures)
        {
            figure.StartPoint = At(figure.StartPoint);
            foreach (var segment in figure.Segments)
            {
                switch (segment)
                {
                    case LineSegment s: s.Point = At(s.Point); break;
                    case PolyLineSegment s: s.Points = [.. s.Points.Select(At)]; break;
                    case ArcSegment s: (s.Point, s.Size) = (At(s.Point), new(s.Size.Width * scale / dpi, s.Size.Height * scale / dpi)); break;
                    case BezierSegment s: (s.Point1, s.Point2, s.Point3) = (Near(s.Point1), Near(s.Point2), At(s.Point3)); break;
                    case PolyBezierSegment s: s.Points = [.. s.Points.Select((p, i) => i % 3 == 2 ? At(p) : Near(p))]; break;
                }
            }
        }
        path.Freeze();
        return path;

        Point At(Point p) => new(Fit(p.X), Fit(p.Y));
        double Fit(double v) => (v == Math.Round(v) ? Math.Round(v * scale - half) + half : v * scale) / dpi; // 비스듬한 선의 점(정수가 아닌 좌표)은 그대로 둔다
        Point Near(Point p) => new(p.X * scale / dpi, p.Y * scale / dpi);
    }
}

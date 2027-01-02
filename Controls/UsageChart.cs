using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.ViewModels;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 남은 한도(0~100%)의 시간 그래프: 선 하나 + 옅은 채움, 가로 눈금 0/50/100%, 날짜 눈금, 마지막 값 표시. 마우스를 올리면 그 자리의
/// 시각과 값을 보여 준다. 앱이 꺼져 있던 사이는 선을 잇지 않는다(<see cref="UsageHistory.Lines"/>).
/// </summary>
public sealed class UsageChart : FrameworkElement
{
    private const double Left = 44, Right = 52, Top = 10, Bottom = 24;

    // 어두운 바탕(#212121)에서 대비·밝기를 검사한 파랑.
    private static readonly Color LineColor = Color.FromRgb(0x39, 0x87, 0xE5);
    private static readonly Pen LinePen = Frozen(new Pen(Frozen(new SolidColorBrush(LineColor)), 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Brush AreaBrush = Frozen(new SolidColorBrush(LineColor) { Opacity = 0.1 });

    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(UsageChartModel), typeof(UsageChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnModelChanged));

    // 글자·눈금의 색은 그릴 때 테마에서 읽는다 — 테마가 바뀌면 다시 그린다.
    public UsageChart()
    {
        Loaded += (_, _) => Theming.ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => Theming.ThemeManager.Changed -= InvalidateVisual;
    }

    private List<List<(DateTimeOffset At, double Percent)>> _lines = [];
    private double? _hoverX;

    public UsageChartModel? Model
    {
        get => (UsageChartModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    private static void OnModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (UsageChart)d;
        chart._lines = e.NewValue is UsageChartModel m ? UsageHistory.Lines(m.Samples, m.IsWeekly) : [];
        chart._hoverX = null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _hoverX = e.GetPosition(this).X;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hoverX = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // 빈 곳에서도 마우스를 받게
        double width = ActualWidth - Left - Right, height = ActualHeight - Top - Bottom;
        if (Model is not { } model || width <= 40 || height <= 20) return;

        Brush muted = Theme("SageMistBrush"), text = Theme("WhiteBrush"), surface = Theme("ControlBackgroundBrush");
        Pen grid = new(Theme("CharcoalAshBrush"), 1);
        double span = (model.To - model.From).TotalSeconds;
        double X(DateTimeOffset at) => Left + Math.Clamp((at - model.From).TotalSeconds / span, 0, 1) * width;
        double Y(double percent) => Top + (1 - percent / 100) * height;

        foreach (int tick in (int[])[0, 50, 100])
        {
            double y = Math.Round(Y(tick)) + 0.5;
            dc.DrawLine(grid, new Point(Left, y), new Point(Left + width, y));
            var label = Text($"{tick}%", 11, muted);
            dc.DrawText(label, new Point(Left - 8 - label.Width, y - label.Height / 2));
        }

        // 날짜 눈금: 자정마다(한 달이면 닷새마다). 글자가 겹치지 않을 만큼만.
        int days = (int)Math.Round((model.To - model.From).TotalDays), step = days > 10 ? 5 : 1;
        var culture = CultureInfo.GetCultureInfo(LocalizationManager.Instance.Culture);
        string shortDate = culture.DateTimeFormat.ShortDatePattern, monthDay = shortDate.IndexOf('d') < shortDate.IndexOf('M') ? "d/M" : "M/d"; // 1월 2일을 2월 1일로 읽지 않게
        for (var day = model.To.LocalDateTime.Date; day > model.From.LocalDateTime; day = day.AddDays(-step))
        {
            double x = X(new DateTimeOffset(day));
            var label = Text(day.ToString(days > 10 ? monthDay : monthDay + " ddd", culture), 11, muted);
            dc.DrawLine(grid, new Point(Math.Round(x) + 0.5, Top + height), new Point(Math.Round(x) + 0.5, Top + height + 4));
            if (x - label.Width / 2 >= Left - 10 && x + label.Width / 2 <= ActualWidth) dc.DrawText(label, new Point(x - label.Width / 2, Top + height + 6));
        }

        foreach (var line in _lines)
        {
            StreamGeometry stroke = new(), area = new();
            using (var s = stroke.Open())
            using (var a = area.Open())
            {
                Point first = new(X(line[0].At), Y(line[0].Percent));
                s.BeginFigure(first, false, false);
                a.BeginFigure(new Point(first.X, Y(0)), true, true);
                a.LineTo(first, false, false);
                foreach (var (at, percent) in line.Skip(1))
                {
                    Point p = new(X(at), Y(percent));
                    s.LineTo(p, true, true);
                    a.LineTo(p, false, false);
                }
                a.LineTo(new Point(X(line[^1].At), Y(0)), false, false);
            }
            dc.DrawGeometry(AreaBrush, null, area);
            dc.DrawGeometry(null, LinePen, stroke);
        }

        if (_lines.Count == 0) return;
        if (Nearest(_hoverX, X) is { } hover)
        {
            Point p = new(X(hover.At), Y(hover.Percent));
            dc.DrawLine(new Pen(muted, 1), new Point(Math.Round(p.X) + 0.5, Top), new Point(Math.Round(p.X) + 0.5, Top + height));
            Dot(p);
            var value = Text($"{hover.Percent:0}%", 13, text, FontWeights.SemiBold);
            var when = Text($"{hover.At.LocalDateTime.ToString(monthDay + " ddd", culture)} {hover.At.LocalDateTime.ToString("t", culture)}", 11, muted);
            double w = Math.Max(value.Width, when.Width) + 20, h = value.Height + when.Height + 12;
            double x = p.X + 12 + w > ActualWidth ? p.X - 12 - w : p.X + 12;
            double y = Math.Clamp(p.Y - h / 2, 0, ActualHeight - h);
            dc.DrawRoundedRectangle(Theme("ControlBackgroundBrush"), new Pen(Theme("DimGrayBrush"), 1), new Rect(x, y, w, h), 6, 6);
            dc.DrawText(value, new Point(x + 10, y + 5));
            dc.DrawText(when, new Point(x + 10, y + 6 + value.Height));
        }
        else
        {
            var (at, percent) = _lines[^1][^1];
            Point p = new(X(at), Y(percent));
            Dot(p);
            var label = Text($"{percent:0}%", 12, text, FontWeights.SemiBold);
            dc.DrawText(label, new Point(p.X + 9, Math.Clamp(p.Y - label.Height / 2, 0, ActualHeight - label.Height)));
        }

        void Dot(Point at) => dc.DrawEllipse(LinePen.Brush, new Pen(surface, 2), at, 5, 5);
    }

    private (DateTimeOffset At, double Percent)? Nearest(double? x, Func<DateTimeOffset, double> toX) =>
        x is not { } at || at < Left - 8 || at > ActualWidth - Right + 8 ? null : _lines.SelectMany(l => l).MinBy(p => Math.Abs(toX(p.At) - at));

    private Brush Theme(string key) => (Brush)FindResource(key);

    private FormattedText Text(string text, double size, Brush brush, FontWeight? weight = null) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}

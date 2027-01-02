using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClaudeAccountSwitcher.Behaviors;

namespace ClaudeAccountSwitcher.Views;

/// <summary>
/// 대화 창 오른쪽 끝의 도구 줄. 펴 둔 쪽의 표시는 버튼마다 따로 켜고 끄지 않고 하나가 미끄러져 옮겨 간다 — 어디서 어디로 바뀌었는지 보이게.
/// 창이 낮아 다 들어가지 않으면 이름을 빼고 그림만 보인다(이름은 풍선 도움말에 있다).
/// </summary>
public partial class ToolRail : UserControl
{
    /// <summary>펴 둔 쪽의 차례(작업 0 · 변경 1), 닫혀 있으면 -1.</summary>
    public static readonly DependencyProperty OpenPageProperty = DependencyProperty.Register(nameof(OpenPage), typeof(int), typeof(ToolRail),
        new PropertyMetadata(-1, (d, e) => ((ToolRail)d).PlaceMark(before: (int)e.OldValue)));

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(ToolRail), new PropertyMetadata(false));

    private readonly TranslateTransform _mark = new();
    private double _fullHeight;

    public ToolRail()
    {
        InitializeComponent();
        Mark.RenderTransform = _mark;
        Pages.SizeChanged += (_, _) => PlaceMark(before: OpenPage);
        SizeChanged += (_, _) => Fit();
        TopTools.SizeChanged += (_, _) => Fit();
    }

    public int OpenPage { get => (int)GetValue(OpenPageProperty); set => SetValue(OpenPageProperty, value); }

    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }

    private void Fit()
    {
        if (!IsCompact) _fullHeight = TopTools.ActualHeight + BottomTools.ActualHeight + 8;
        IsCompact = ActualHeight > 0 && ActualHeight < _fullHeight;
    }

    private void PlaceMark(int before)
    {
        if (OpenPage < 0 || OpenPage >= Pages.Children.Count)
        {
            Mark.Opacity = 0;
            return;
        }
        var button = (FrameworkElement)Pages.Children[OpenPage];
        double from = _mark.Y, to = button.TranslatePoint(default, Pages).Y;
        (Mark.Height, Mark.Opacity, _mark.Y) = (button.ActualHeight, 1, to);
        if (before == OpenPage || !MotionBehavior.IsOn) return;
        if (before >= 0) _mark.BeginAnimation(TranslateTransform.YProperty, MotionBehavior.From(from, to, 200));
        else Mark.BeginAnimation(OpacityProperty, MotionBehavior.From(0, 1, 150));
    }
}

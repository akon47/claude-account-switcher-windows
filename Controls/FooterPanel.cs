using System.Windows;
using System.Windows.Controls;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 상태 막대의 오른쪽: 가로로 늘어놓고, 자리가 모자라면 덜 중요한 것(<see cref="DropOrderProperty"/> 가 큰 것)부터 감춘다 — 좁은 창에서
/// 모델 이름·한도 막대에 밀려 누를 버튼이 창 밖으로 나가지 않게. 감출 수 있는 것을 다 감춰도 모자라면 넓은 것부터 줄인다.
/// </summary>
public sealed class FooterPanel : Panel
{
    /// <summary>몇 번째로 감출지. 0 이면 감추지 않는다(버튼). 클수록 먼저 감춘다.</summary>
    public static readonly DependencyProperty DropOrderProperty = DependencyProperty.RegisterAttached(
        "DropOrder", typeof(int), typeof(FooterPanel), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static int GetDropOrder(DependencyObject o) => (int)o.GetValue(DropOrderProperty);

    public static void SetDropOrder(DependencyObject o, int value) => o.SetValue(DropOrderProperty, value);

    private readonly HashSet<UIElement> _dropped = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        _dropped.Clear();
        var children = InternalChildren.OfType<UIElement>().ToList();
        foreach (var child in children) child.Measure(new Size(double.PositiveInfinity, availableSize.Height));

        foreach (var child in children.Where(c => GetDropOrder(c) > 0).OrderByDescending(GetDropOrder))
        {
            if (Total() <= availableSize.Width) break;
            _dropped.Add(child);
        }
        if (Total() > availableSize.Width)
        {
            double cap = Cap([.. Shown().Select(c => c.DesiredSize.Width)], availableSize.Width);
            foreach (var child in Shown().Where(c => c.DesiredSize.Width > cap).ToList()) child.Measure(new Size(cap, availableSize.Height));
        }
        return new Size(Math.Min(Total(), availableSize.Width), children.Count == 0 ? 0 : children.Max(c => c.DesiredSize.Height));

        IEnumerable<UIElement> Shown() => children.Where(c => !_dropped.Contains(c));
        double Total() => Shown().Sum(c => c.DesiredSize.Width);
    }

    // 이보다 넓은 것을 이 폭으로 줄이면 모두 합쳐 available 에 맞는다.
    private static double Cap(double[] widths, double available)
    {
        Array.Sort(widths);
        double left = available;
        for (int i = 0; i < widths.Length; i++)
        {
            double share = left / (widths.Length - i);
            if (widths[i] > share) return Math.Max(0, share);
            left -= widths[i];
        }
        return double.PositiveInfinity;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (UIElement child in InternalChildren)
        {
            double width = _dropped.Contains(child) ? 0 : child.DesiredSize.Width;
            child.Arrange(new Rect(x, 0, width, width == 0 ? 0 : finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}

using System.Windows;
using System.Windows.Controls;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>한 줄에 안 들어가면 다음 줄로 넘기고, 줄마다 가운데로 모으는 배치(WrapPanel 은 넘어간 줄을 왼쪽에 붙인다).</summary>
public sealed class CenteredWrapPanel : WrapPanel
{
    protected override Size ArrangeOverride(Size finalSize)
    {
        double top = 0;
        List<UIElement> line = [];
        foreach (UIElement child in InternalChildren)
        {
            // 0.01: 잰 폭과 받은 폭이 반올림으로 어긋나 넘어가지 않게
            if (line.Count > 0 && line.Sum(c => c.DesiredSize.Width) + child.DesiredSize.Width > finalSize.Width + 0.01) Place();
            line.Add(child);
        }
        Place();
        return finalSize;

        void Place()
        {
            double height = line.Count == 0 ? 0 : line.Max(c => c.DesiredSize.Height), left = (finalSize.Width - line.Sum(c => c.DesiredSize.Width)) / 2;
            foreach (var c in line)
            {
                c.Arrange(new Rect(left, top, c.DesiredSize.Width, height));
                left += c.DesiredSize.Width;
            }
            top += height;
            line.Clear();
        }
    }
}

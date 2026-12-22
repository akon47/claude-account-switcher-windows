using System.Windows;
using System.Windows.Controls;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 탭 줄의 탭들을 가로로 놓는다. 자리가 모자라면 넓은 탭부터 줄여 모두 보이게 한다(탭 안의 글자는 말줄임으로 줄어든다) —
/// 칸을 나누면 탭 줄이 좁아지는데, 그때 탭이 잘려 안 보이면 고를 수가 없다. 그래도 모자라면(탭이 아주 많으면) 가장 작은 폭으로
/// 놓고, 보이는 탭(<see cref="SelectedItem"/>)이 잘리지 않게 줄을 왼쪽으로 민다. 넘친 탭은 탭 목록 버튼(<see cref="TabStripPanel"/>)이나
/// Ctrl+Tab 으로 고른다.
/// </summary>
public sealed class ShrinkingTabPanel : Panel
{
    /// <summary>탭 하나가 줄어들 수 있는 가장 작은 폭(DIP): 상태 점 + 글자 조금 + 닫기 버튼.</summary>
    internal const double MinTabWidth = 84;

    /// <summary>보이는 탭(칸의 <c>Selected</c>). 탭이 넘칠 때 이 탭이 탭 줄 안에 들어오게 놓는다.</summary>
    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(
        nameof(SelectedItem), typeof(object), typeof(ShrinkingTabPanel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsArrange));

    public object? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    private double[] _widths = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        _widths = new double[count];
        double height = 0;
        for (int i = 0; i < count; i++)
        {
            InternalChildren[i].Measure(new Size(double.PositiveInfinity, availableSize.Height));
            _widths[i] = InternalChildren[i].DesiredSize.Width;
        }

        double total = _widths.Sum();
        if (!double.IsInfinity(availableSize.Width) && total > availableSize.Width)
        {
            // 넓은 탭부터 깎는다: 폭의 상한을 낮춰 가며 합이 맞는 값을 찾는다(모든 탭이 상한 이하가 된다).
            double low = MinTabWidth, high = _widths.Max();
            for (int step = 0; step < 24; step++)
            {
                double cap = (low + high) / 2;
                if (_widths.Sum(w => Math.Min(w, cap)) > availableSize.Width) high = cap;
                else low = cap;
            }
            for (int i = 0; i < count; i++) _widths[i] = Math.Floor(Math.Min(_widths[i], low));
            total = _widths.Sum();
        }

        for (int i = 0; i < count; i++)
        {
            InternalChildren[i].Measure(new Size(_widths[i], availableSize.Height));
            height = Math.Max(height, InternalChildren[i].DesiredSize.Height);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? total : Math.Min(total, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double Width(int i) => i < _widths.Length ? _widths[i] : InternalChildren[i].DesiredSize.Width;

        // 넘칠 때: 보이는 탭의 오른쪽 끝이 탭 줄 밖이면 그만큼 왼쪽으로 민다(그 탭이 오른쪽 끝에 딱 맞게 온다).
        double offset = 0, x = 0;
        if (SelectedItem is { } selected)
        {
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                if (InternalChildren[i] is FrameworkElement element && ReferenceEquals(element.DataContext, selected))
                {
                    offset = Math.Max(0, x + Width(i) - finalSize.Width);
                    break;
                }
                x += Width(i);
            }
        }

        x = -offset;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Arrange(new Rect(x, 0, Width(i), finalSize.Height));
            x += Width(i);
        }
        return finalSize;
    }
}

/// <summary>
/// 탭 줄 전체: 첫째 자식(탭들)에 남는 자리를 주되, 둘째 자식([+] 버튼)의 자리를 먼저 떼어 두고 그 버튼을 탭들 바로 뒤에 놓는다.
/// 탭이 적으면 [+] 가 마지막 탭 옆에 붙고, 탭이 많아 줄어들어도 [+] 는 밀려 사라지지 않는다.
/// <see cref="OverflowOnlyProperty"/> 를 단 자식(탭 목록 버튼)은 탭이 가장 작은 폭으로도 다 들어가지 않을 때만 자리를 차지한다.
/// </summary>
public sealed class TabStripPanel : Panel
{
    /// <summary>탭이 넘칠 때만 보일 자식에 단다.</summary>
    public static readonly DependencyProperty OverflowOnlyProperty = DependencyProperty.RegisterAttached(
        "OverflowOnly", typeof(bool), typeof(TabStripPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static bool GetOverflowOnly(UIElement element) => (bool)element.GetValue(OverflowOnlyProperty);

    public static void SetOverflowOnly(UIElement element, bool value) => element.SetValue(OverflowOnlyProperty, value);

    private bool _overflowing;

    private bool Takes(UIElement child) => _overflowing || !GetOverflowOnly(child);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (InternalChildren.Count == 0) return default;
        UIElement tabs = InternalChildren[0];
        double trailing = 0, height = 0, always = 0;
        for (int i = 1; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Measure(availableSize);
            if (!GetOverflowOnly(InternalChildren[i])) always += InternalChildren[i].DesiredSize.Width;
        }

        // 넘치는지: 늘 있는 버튼의 자리를 뗀 나머지에 탭들이 가장 작은 폭으로도 다 들어가지 않는다.
        int count = tabs is ItemsControl items ? items.Items.Count : 0;
        _overflowing = !double.IsInfinity(availableSize.Width) && count * ShrinkingTabPanel.MinTabWidth > availableSize.Width - always;
        for (int i = 1; i < InternalChildren.Count; i++)
        {
            if (!Takes(InternalChildren[i])) continue;
            trailing += InternalChildren[i].DesiredSize.Width;
            height = Math.Max(height, InternalChildren[i].DesiredSize.Height);
        }

        double room = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width - trailing);
        tabs.Measure(new Size(room, availableSize.Height));
        return new Size(tabs.DesiredSize.Width + trailing, Math.Max(height, tabs.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count == 0) return finalSize;
        UIElement tabs = InternalChildren[0];
        double x = Math.Min(tabs.DesiredSize.Width, finalSize.Width);
        tabs.Arrange(new Rect(0, 0, x, finalSize.Height));
        for (int i = 1; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            if (!Takes(child))
            {
                child.Arrange(default); // 자리를 차지하지 않는다(보이지도, 눌리지도 않는다)
                continue;
            }
            // 세로로는 가운데(버튼은 탭보다 낮다)
            double y = Math.Max(0, (finalSize.Height - child.DesiredSize.Height) / 2);
            child.Arrange(new Rect(x, y, child.DesiredSize.Width, child.DesiredSize.Height));
            x += child.DesiredSize.Width;
        }
        return finalSize;
    }
}

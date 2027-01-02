using System.Windows;
using System.Windows.Controls;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>고른 줄이 바뀌면 그 줄이 보이게 목록을 굴리는 첨부 동작(목록 밖의 키로 줄을 옮길 때).</summary>
public static class ScrollToSelectedBehavior
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ScrollToSelectedBehavior), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject o) => (bool)o.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject o, bool value) => o.SetValue(IsEnabledProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox list) return;

        list.SelectionChanged -= OnSelectionChanged;
        if ((bool)e.NewValue) list.SelectionChanged += OnSelectionChanged;
    }

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } item } list) list.ScrollIntoView(item);
    }
}

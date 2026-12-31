using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClaudeAccountSwitcher.Controls;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>
/// F2 를 누르면 선택된 행의 <see cref="EditableTextBlock"/>(이름 칸)을 편집 모드로 바꾸는 첨부 동작. 화면 밖의 행은 먼저 굴려 온다
/// (목록은 보이는 행만 만들어 둔다). VM 이 고치자고 한 행(<see cref="TargetProperty"/>)도 굴려 온다 — 그 행의 편집은 이름 칸이 스스로 시작한다.
/// </summary>
public static class ListViewRenameOnF2Behavior
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ListViewRenameOnF2Behavior), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject o) => (bool)o.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject o, bool value) => o.SetValue(IsEnabledProperty, value);

    public static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached(
        "Target", typeof(object), typeof(ListViewRenameOnF2Behavior),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTargetChanged));

    public static object? GetTarget(DependencyObject o) => o.GetValue(TargetProperty);

    public static void SetTarget(DependencyObject o, object? value) => o.SetValue(TargetProperty, value);

    private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListView list || e.NewValue is not { } item) return;
        list.ScrollIntoView(item);
        list.Dispatcher.BeginInvoke(() => list.SetCurrentValue(TargetProperty, null)); // 같은 행을 다시 고칠 때도 바뀐 것으로 오게
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListView list) return;
        list.PreviewKeyDown -= OnPreviewKeyDown;
        if (e.NewValue is true) list.PreviewKeyDown += OnPreviewKeyDown;
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F2 || sender is not ListView { SelectedItem: { } selected } list) return;
        if (list.ItemContainerGenerator.ContainerFromItem(selected) is null)
        {
            list.ScrollIntoView(selected);
            list.UpdateLayout();
        }
        if (list.ItemContainerGenerator.ContainerFromItem(selected) is not DependencyObject container) return;
        if (FindDescendant<EditableTextBlock>(container) is not { } editable) return;

        editable.BeginEdit();
        e.Handled = true;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) return hit;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }
}

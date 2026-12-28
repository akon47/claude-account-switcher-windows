using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>
/// 닫혀 있는 펼침 목록의 값이 마우스 휠에 바뀌지 않게 하는 첨부 동작. WPF 는 목록에 포커스가 남아 있으면 휠로 값을 바꾼다 —
/// 값을 고른 뒤 화면을 굴리기만 해도 다른 값이 골라져 저장된다. 휠은 부모에게 넘겨 화면이 그대로 굴러가게 한다.
/// </summary>
public static class ComboBoxWheelBehavior
{
    public static readonly DependencyProperty IsIgnoredWhenClosedProperty = DependencyProperty.RegisterAttached(
        "IsIgnoredWhenClosed", typeof(bool), typeof(ComboBoxWheelBehavior), new PropertyMetadata(false, OnChanged));

    public static bool GetIsIgnoredWhenClosed(DependencyObject o) => (bool)o.GetValue(IsIgnoredWhenClosedProperty);

    public static void SetIsIgnoredWhenClosed(DependencyObject o, bool value) => o.SetValue(IsIgnoredWhenClosedProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ComboBox box) return;

        // ComboBox 는 자기 클래스 처리기에서 값을 바꾸므로 그 앞 단계(Preview)에서만 막을 수 있다.
        box.PreviewMouseWheel -= OnPreviewMouseWheel;
        if ((bool)e.NewValue) box.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var box = (ComboBox)sender;
        if (e.Handled || box.IsDropDownOpen || !box.IsKeyboardFocusWithin) return;

        e.Handled = true;
        (VisualTreeHelper.GetParent(box) as UIElement)?.RaiseEvent(
            new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = box });
    }
}

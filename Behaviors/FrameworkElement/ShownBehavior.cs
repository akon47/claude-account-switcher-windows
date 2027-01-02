using System.Windows;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>
/// 요소가 실제로 화면에 보이는지(창이 숨거나 최소화되면 아니다)를 VM 으로 내보내는 첨부 동작. 보일 때만 하는 일(주기적으로 새로 읽기)에 쓴다.
/// </summary>
public static class ShownBehavior
{
    public static readonly DependencyProperty IsTrackedProperty = DependencyProperty.RegisterAttached(
        "IsTracked", typeof(bool), typeof(ShownBehavior), new PropertyMetadata(false, OnIsTrackedChanged));

    public static bool GetIsTracked(DependencyObject o) => (bool)o.GetValue(IsTrackedProperty);

    public static void SetIsTracked(DependencyObject o, bool value) => o.SetValue(IsTrackedProperty, value);

    public static readonly DependencyProperty IsShownProperty = DependencyProperty.RegisterAttached(
        "IsShown", typeof(bool), typeof(ShownBehavior), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static bool GetIsShown(DependencyObject o) => (bool)o.GetValue(IsShownProperty);

    public static void SetIsShown(DependencyObject o, bool value) => o.SetValue(IsShownProperty, value);

    private static void OnIsTrackedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not true) return;
        Window? window = null;
        EventHandler changed = (_, _) => Update();
        element.Loaded += (_, _) =>
        {
            if (window is not null) window.StateChanged -= changed;
            window = Window.GetWindow(element);
            if (window is not null) window.StateChanged += changed;
            Update();
        };
        element.IsVisibleChanged += (_, _) => Update();

        void Update() => element.SetCurrentValue(IsShownProperty, element.IsVisible && window is not { WindowState: WindowState.Minimized });
    }
}

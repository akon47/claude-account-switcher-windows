using System.Windows;
using System.Windows.Input;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>
/// 마우스가 요소 위에 있는지를 VM 으로 내보내는 첨부 동작(IsMouseOver 는 읽기 전용이라 바인딩으로 내보낼 수 없다).
/// 예: 토스트 위에 마우스가 있는 동안 사라지지 않게. <c>b:HoverBehavior.IsHovered="{Binding IsToastHovered}"</c>
/// (기본 양방향) 만 붙이면 된다.
/// </summary>
public static class HoverBehavior
{
    public static readonly DependencyProperty IsHoveredProperty = DependencyProperty.RegisterAttached(
        "IsHovered", typeof(bool), typeof(HoverBehavior),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    // 바인딩이 붙는 순간 IsHovered 값은 바뀌지 않을 수 있어 변경 콜백으로 이벤트를 걸 수 없다 → 클래스 처리기로 받고,
    // 이 속성을 쓰는(바인딩·로컬 값이 있는) 요소에서만 반영한다.
    static HoverBehavior()
    {
        EventManager.RegisterClassHandler(typeof(FrameworkElement), Mouse.MouseEnterEvent, new MouseEventHandler(OnMouseEnter), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(FrameworkElement), Mouse.MouseLeaveEvent, new MouseEventHandler(OnMouseLeave), handledEventsToo: true);
    }

    public static bool GetIsHovered(DependencyObject o) => (bool)o.GetValue(IsHoveredProperty);

    public static void SetIsHovered(DependencyObject o, bool value) => o.SetValue(IsHoveredProperty, value);

    private static void OnMouseEnter(object sender, MouseEventArgs e) => Update(sender, e, true);

    private static void OnMouseLeave(object sender, MouseEventArgs e) => Update(sender, e, false);

    private static void Update(object sender, MouseEventArgs e, bool hovered)
    {
        // MouseEnter/Leave 는 직접 이벤트라 sender 가 곧 상태가 바뀐 요소다. 이 동작이 붙은(바인딩된) 요소에서만 반영한다.
        if (sender is not FrameworkElement fe) return;
        if (fe.ReadLocalValue(IsHoveredProperty) == DependencyProperty.UnsetValue) return;
        fe.SetCurrentValue(IsHoveredProperty, hovered);
    }
}

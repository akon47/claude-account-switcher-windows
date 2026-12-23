using System.Windows;
using System.Windows.Interop;
using ClaudeAccountSwitcher.Controls;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>
/// 창을 작업 영역의 오른쪽 아래 구석에 붙여 두고(내용이 늘면 위로 자란다), 눌러도 쓰던 창의 포커스를 가져가지 않게 한다 —
/// 다른 앱에서 타자를 치는 중에 떠도 글자가 이 창으로 들어오지 않는다.
/// </summary>
public static class CornerPopupBehavior
{
    private const double Gap = 12;

    /// <summary>
    /// 그 구석에 이미 떠 있는 다른 창의 자리(DIP). 있으면 그 창을 가리지 않게 바로 위에 놓는다. 없으면 null 을 돌려준다.
    /// </summary>
    public static Func<Rect?>? Occupied { get; set; }

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(CornerPopupBehavior), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject o) => (bool)o.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject o, bool value) => o.SetValue(IsEnabledProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window || e.NewValue is not true) return;
        window.SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(window).Handle;
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle,
                NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle) | NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow);
        };
        window.SizeChanged += (_, _) => Place(window);
        window.Loaded += (_, _) => Place(window);
    }

    private static void Place(Window window)
    {
        Rect area = SystemParameters.WorkArea;
        window.Left = area.Right - window.ActualWidth - Gap;
        window.Top = area.Bottom - window.ActualHeight - Gap;
        if (Occupied?.Invoke() is { } taken && taken.IntersectsWith(new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)))
            window.Top = taken.Top - window.ActualHeight - 8;
    }
}

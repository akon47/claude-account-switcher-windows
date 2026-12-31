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

    /// <summary>다른 창과의 사이.</summary>
    private const double Beside = 8;

    /// <summary>자리가 아무리 좁아도 이만큼은 쓴다(버튼 한 줄은 보이게).</summary>
    private const double MinRoom = 160;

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

    // 이 창이 쓸 수 있는 높이. 같은 쪽 구석에 다른 창이 있으면 그 위(위쪽 구석에 있으면 그 아래)만.
    private static double Room(Window window, Rect area)
    {
        double top = area.Top + Gap, bottom = area.Bottom - Gap;
        if (Occupied?.Invoke() is not { } taken || taken.Right <= window.Left || taken.Left >= window.Left + window.ActualWidth) return bottom - top;
        return taken.Top + taken.Height / 2 > area.Top + area.Height / 2 ? taken.Top - Beside - top : bottom - taken.Bottom - Beside;
    }

    private static void Place(Window window)
    {
        Rect area = SystemParameters.WorkArea;
        window.Left = area.Right - window.ActualWidth - Gap;
        window.MaxHeight = Math.Max(MinRoom, Room(window, area)); // 내용이 넘치면 창 안에서 굴린다 — 화면 위로 나간 것은 볼 수도 누를 수도 없다
        window.Top = area.Bottom - window.ActualHeight - Gap;
        if (Occupied?.Invoke() is { } taken && taken.IntersectsWith(new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)))
            window.Top = taken.Top - window.ActualHeight - Beside;
    }
}

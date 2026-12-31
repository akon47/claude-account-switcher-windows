using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 화면 위에 작게 떠 있는 창의 베이스.
/// <list type="bullet">
/// <item>늘 위에 있지만 눌러도 쓰던 창의 포커스를 가져가지 않고, 작업 표시줄·Alt+Tab 에 나오지 않는다.</item>
/// <item>Windows 11(22H2 이상)에서는 뒤가 흐리게 비치는 유리 배경(DWM 아크릴)·둥근 모서리·그림자를 시스템이 그린다.
///       그 밖의 Windows 에서는 불투명한 테마 배경으로 그린다(<see cref="HasGlass"/>).</item>
/// <item>자리는 "모니터의 구석 + 거리"(<see cref="FloatingPlacement"/>)다. 내용이 늘거나 줄어도 붙은 구석이 제자리에 있도록
///       크기가 바뀌는 바로 그 순간에 위치를 함께 고친다(크기와 위치를 따로 바꾸면 한 프레임 튄다).</item>
/// <item>어디를 잡고 끌어도 옮겨진다. 조금이라도 끌었으면 누르기로 치지 않는다(안의 버튼이 눌리지 않는다).
///       놓으면 가장 가까운 구석에 붙은 것으로 기억한다.</item>
/// </list>
/// </summary>
public class FloatingWindow : Window
{
    private const double EdgeGap = 8;       // 작업 영역 가장자리에서 적어도 이만큼(DIP)
    private const int DragThreshold = 5;    // 이만큼(px) 움직여야 끌기로 친다
    private const int SpiSetWorkArea = 0x002F;

    private static readonly DependencyPropertyKey HasGlassKey = DependencyProperty.RegisterReadOnly(
        nameof(HasGlass), typeof(bool), typeof(FloatingWindow), new PropertyMetadata(false));

    public static readonly DependencyProperty HasGlassProperty = HasGlassKey.DependencyProperty;

    private static readonly DependencyPropertyKey OpensUpwardKey = DependencyProperty.RegisterReadOnly(
        nameof(OpensUpward), typeof(bool), typeof(FloatingWindow), new PropertyMetadata(true));

    public static readonly DependencyProperty OpensUpwardProperty = OpensUpwardKey.DependencyProperty;

    // 읽기 전용이 아니다: 화면이 이 값을 VM 으로 내보낸다(읽기 전용 속성에는 바인딩을 걸 수 없다). 값은 이 창만 바꾼다.
    public static readonly DependencyProperty IsDraggingProperty = DependencyProperty.Register(
        nameof(IsDragging), typeof(bool), typeof(FloatingWindow), new PropertyMetadata(false));

    public static readonly DependencyProperty FrameColorProperty = DependencyProperty.Register(
        nameof(FrameColor), typeof(Color), typeof(FloatingWindow),
        new PropertyMetadata(Color.FromRgb(0x44, 0x44, 0x44), (d, _) => ((FloatingWindow)d).ApplyFrameColor()));

    private nint _hwnd;
    private bool _anchorRight = true, _anchorBottom = true;
    private NativeMethods.NativePoint _anchor;          // 붙은 구석의 화면 좌표(px)
    private bool _pressed;
    private NativeMethods.NativePoint _pressedAt, _anchorAtPress;

    public FloatingWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
    }

    /// <summary>시스템이 유리 배경을 그리고 있는지. 아니면 내용이 불투명한 배경을 스스로 깔아야 한다.</summary>
    public bool HasGlass => (bool)GetValue(HasGlassProperty);

    /// <summary>화면의 아래쪽에 붙어 있는지 — 그러면 늘어나는 내용은 위로 자란다.</summary>
    public bool OpensUpward => (bool)GetValue(OpensUpwardProperty);

    /// <summary>지금 끌고 있는지.</summary>
    public bool IsDragging
    {
        get => (bool)GetValue(IsDraggingProperty);
        set => SetValue(IsDraggingProperty, value);
    }

    /// <summary>창을 두른 1px 선의 색(Windows 11 에서 시스템이 그린다). 상태에 따라 바꿔 눈에 띄게 할 수 있다.</summary>
    public Color FrameColor
    {
        get => (Color)GetValue(FrameColorProperty);
        set => SetValue(FrameColorProperty, value);
    }

    /// <summary>창의 자리. 띄우기 전에 정해 두면 그 자리에 뜨고, 사용자가 끌어 옮기면 바뀐다.</summary>
    public FloatingPlacement Placement { get; set; } = new();

    /// <summary>사용자가 창을 끌어 옮겼다.</summary>
    public event Action<FloatingPlacement>? PlacementChanged;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        TextClarity.Apply(this, newDpi);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TextClarity.Apply(this, VisualTreeHelper.GetDpi(this));
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GwlExStyle,
            NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GwlExStyle) | NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow);
        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);
        ApplyGlass(source);
        ApplyFrameColor();
        Theming.ThemeManager.Changed += ApplyDarkMode;
        Reanchor();
    }

    protected override void OnClosed(EventArgs e)
    {
        Theming.ThemeManager.Changed -= ApplyDarkMode;
        base.OnClosed(e);
    }

    // 시스템이 그리는 유리·테두리의 밝기: 어두운 테마면 어두운 유리, 밝은 테마면 밝은 유리.
    private void ApplyDarkMode()
    {
        if (_hwnd == 0) return;
        try
        {
            int dark = Theming.ThemeManager.IsLight ? 0 : 1;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { /* 지원하지 않는 Windows */ }
    }

    // 유리 배경: 창 전체를 "프레임"으로 넓히고 그 자리에 시스템 아크릴을 깔게 한다. WPF 는 그 위에 투명 바탕으로 그린다.
    // 비치는 창(AllowsTransparency)으로는 안 된다 — 그런 창에는 시스템 배경이 깔리지 않는다.
    private void ApplyGlass(HwndSource? source)
    {
        try
        {
            ApplyDarkMode();
            int round = NativeMethods.DwmwcpRound;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DwmwaWindowCornerPreference, ref round, sizeof(int));
            if (source?.CompositionTarget is null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return;

            int backdrop = NativeMethods.DwmsbtTransientWindow;
            if (NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DwmwaSystemBackdropType, ref backdrop, sizeof(int)) != 0) return;
            NativeMethods.Margins whole = new() { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (NativeMethods.DwmExtendFrameIntoClientArea(_hwnd, ref whole) != 0) return;
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            Background = Brushes.Transparent;
            SetValue(HasGlassKey, true);
            // 이 창은 포커스를 받지 않는데, 시스템은 "쓰지 않는 창"의 유리를 단색으로 바꾼다 → 쓰는 창처럼 그리게 한다.
            NativeMethods.SendMessage(_hwnd, NativeMethods.WmNcActivate, 1, 0);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { /* 지원하지 않는 Windows — 불투명 배경으로 */ }
    }

    private void ApplyFrameColor()
    {
        if (_hwnd == 0) return;
        try
        {
            var c = FrameColor;
            int color = c.R | (c.G << 8) | (c.B << 16); // COLORREF 는 0x00BBGGRR
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DwmwaBorderColor, ref color, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { /* 선 없이 */ }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            // 크기가 바뀌는 순간: 붙은 구석이 제자리에 있도록 위치를 같이 고친다.
            case NativeMethods.WmWindowPosChanging:
                var pos = Marshal.PtrToStructure<NativeMethods.WindowPos>(lParam);
                if ((pos.Flags & NativeMethods.SwpNoSize) == 0)
                {
                    pos.X = _anchorRight ? _anchor.X - pos.Width : _anchor.X;
                    pos.Y = _anchorBottom ? _anchor.Y - pos.Height : _anchor.Y;
                    pos.Flags &= ~NativeMethods.SwpNoMove;
                    Marshal.StructureToPtr(pos, lParam, false);
                }
                break;
            // 유리가 단색으로 바뀌지 않게: 늘 "쓰는 창"으로 그린다.
            case NativeMethods.WmNcActivate when HasGlass && wParam == 0:
                handled = true;
                return NativeMethods.DefWindowProc(hwnd, msg, 1, lParam);
            // 해상도·작업 표시줄·배율이 바뀌었다: 같은 구석에 다시 붙인다.
            case NativeMethods.WmDisplayChange:
            case NativeMethods.WmSettingChange when wParam == SpiSetWorkArea:
            case NativeMethods.WmDpiChanged when !IsDragging:
                Dispatcher.BeginInvoke(Reanchor);
                break;
        }
        return 0;
    }

    /// <summary>기억한 자리(<see cref="Placement"/>)로 창을 옮긴다.</summary>
    public void Reanchor()
    {
        if (_hwnd == 0) return;
        nint monitor = FindMonitor(Placement.Monitor);
        if (!TryGetWorkArea(monitor, out var work, out _, out double scale)) return;
        _anchorRight = Placement.Right;
        _anchorBottom = Placement.Bottom;
        SetValue(OpensUpwardKey, _anchorBottom);
        if (!NativeMethods.GetWindowRect(_hwnd, out var rect)) return;
        // 기억한 거리가 지금 화면보다 멀 수 있다(해상도가 줄었다 · 작은 모니터로 바뀌었다) — 창이 화면 안에 다 들어오는 데까지만.
        int dx = Distance(Placement.OffsetX, work.Right - work.Left - (rect.Right - rect.Left));
        int dy = Distance(Placement.OffsetY, work.Bottom - work.Top - (rect.Bottom - rect.Top));
        _anchor.X = _anchorRight ? work.Right - dx : work.Left + dx;
        _anchor.Y = _anchorBottom ? work.Bottom - dy : work.Top + dy;
        MoveToAnchor();

        int Distance(double offset, int room)
        {
            int gap = (int)Math.Round(EdgeGap * scale);
            return Math.Clamp((int)Math.Round(offset * scale), gap, Math.Max(gap, room - gap));
        }
    }

    private void MoveToAnchor()
    {
        if (!NativeMethods.GetWindowRect(_hwnd, out var rect)) return;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        NativeMethods.SetWindowPos(_hwnd, 0, _anchorRight ? _anchor.X - width : _anchor.X, _anchorBottom ? _anchor.Y - height : _anchor.Y, 0, 0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    // ---------------------------------------------------------------- 끌어서 옮기기

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _pressed = NativeMethods.GetCursorPos(out _pressedAt);
        _anchorAtPress = _anchor;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (!_pressed || e.LeftButton != MouseButtonState.Pressed || !NativeMethods.GetCursorPos(out var now)) return;
        int dx = now.X - _pressedAt.X, dy = now.Y - _pressedAt.Y;
        if (!IsDragging)
        {
            if (Math.Abs(dx) < DragThreshold && Math.Abs(dy) < DragThreshold) return;
            // 안의 버튼이 쥐고 있던 마우스를 가져온다 — 버튼은 눌리지 않은 것으로 돌아간다. 이때 버튼이 "마우스를 놓쳤다"고
            // 알리는 소식이 이 창까지 올라오므로(OnLostMouseCapture), 끌기 표시는 가져온 뒤에 켠다.
            if (!CaptureMouse()) return;
            SetCurrentValue(IsDraggingProperty, true);
        }
        _anchor.X = _anchorAtPress.X + dx;
        _anchor.Y = _anchorAtPress.Y + dy;
        MoveToAnchor();
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        _pressed = false;
        if (!IsMouseCaptured) return; // 끌지 않았다 — 누르기는 안의 버튼이 처리한다
        e.Handled = true;
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        // 안의 요소가 놓친 소식도 여기로 올라온다 — 이 창이 아직 쥐고 있으면 끌기는 끝나지 않았다.
        if (IsMouseCaptured) return;
        _pressed = false;
        if (!IsDragging) return;
        SetCurrentValue(IsDraggingProperty, false);
        Settle();
    }

    // 놓았다: 창이 있는 모니터에서 가장 가까운 구석에 붙은 것으로 치고(화면 밖으로 나갔으면 안으로 들인다) 그 자리를 기억한다.
    private void Settle()
    {
        if (!NativeMethods.GetWindowRect(_hwnd, out var rect)) return;
        NativeMethods.NativePoint center = new() { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
        nint monitor = NativeMethods.MonitorFromPoint(center, NativeMethods.MonitorDefaultToNearest);
        if (!TryGetWorkArea(monitor, out var work, out string device, out double scale)) return;

        bool right = center.X >= (work.Left + work.Right) / 2, bottom = center.Y >= (work.Top + work.Bottom) / 2;
        double offsetX = (right ? work.Right - rect.Right : rect.Left - work.Left) / scale;
        double offsetY = (bottom ? work.Bottom - rect.Bottom : rect.Top - work.Top) / scale;
        Placement = new FloatingPlacement
        {
            Monitor = device, Right = right, Bottom = bottom,
            OffsetX = Math.Round(Math.Max(EdgeGap, offsetX)), OffsetY = Math.Round(Math.Max(EdgeGap, offsetY)),
        };
        Reanchor();
        PlacementChanged?.Invoke(Placement);
    }

    // ---------------------------------------------------------------- 모니터

    /// <summary>그 창이 있는 모니터의 장치 이름. 자리를 정한 적이 없을 때 "그 창이 있던 모니터"에 띄우려고 쓴다.</summary>
    public static string? MonitorOf(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !NativeMethods.GetWindowRect(hwnd, out var rect)) return null;
        NativeMethods.NativePoint center = new() { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
        nint monitor = NativeMethods.MonitorFromPoint(center, NativeMethods.MonitorDefaultToNearest);
        return TryGetWorkArea(monitor, out _, out string device, out _) ? device : null;
    }

    /// <summary>그 창이 있는 모니터의 작업 영역(그 창의 DIP). 아직 뜨지 않은 창이면 null.</summary>
    public static Rect? WorkAreaOf(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !NativeMethods.GetWindowRect(hwnd, out var rect)) return null;
        NativeMethods.NativePoint center = new() { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
        if (!TryGetWorkArea(NativeMethods.MonitorFromPoint(center, NativeMethods.MonitorDefaultToNearest), out var work, out _, out _)) return null;
        var dpi = VisualTreeHelper.GetDpi(window);
        return new Rect(work.Left / dpi.DpiScaleX, work.Top / dpi.DpiScaleY, (work.Right - work.Left) / dpi.DpiScaleX, (work.Bottom - work.Top) / dpi.DpiScaleY);
    }

    private static nint FindMonitor(string? device)
    {
        nint found = 0;
        if (device is not null)
        {
            NativeMethods.EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                if (!TryGetWorkArea(monitor, out _, out string name, out _) || name != device) return true;
                found = monitor;
                return false;
            }, 0);
        }
        return found != 0 ? found : NativeMethods.MonitorFromPoint(default, NativeMethods.MonitorDefaultToPrimary);
    }

    private static bool TryGetWorkArea(nint monitor, out NativeMethods.Rect work, out string device, out double scale)
    {
        NativeMethods.MonitorInfo info = new() { Size = Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        bool ok = NativeMethods.GetMonitorInfo(monitor, ref info);
        (work, device, scale) = (info.Work, info.Device ?? "", 1);
        if (!ok) return false;
        try
        {
            if (NativeMethods.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0) scale = dpi / 96.0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { /* 배율을 모르면 100% 로 */ }
        return true;
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 커스텀 다크 타이틀바(WindowChrome)를 사용하는 테마 윈도우 베이스.
/// <list type="bullet">
/// <item>캡션 버튼(최소화/최대화/복원/닫기)이 동작하도록 SystemCommands 커맨드 바인딩을 등록한다.</item>
/// <item>DWM 에 다크 모드·둥근 모서리·테두리 색을 알려 Windows 11 의 시스템 그림자/테두리가 테마와 맞게 그려지게 한다.</item>
/// <item>Windows 11 스냅 레이아웃: 최대화 버튼 위에서 <c>WM_NCHITTEST</c> 에 <c>HTMAXBUTTON</c> 을 돌려주면
///       시스템이 스냅 플라이아웃을 띄운다. 그 대신 그 영역의 마우스 메시지는 비클라이언트로 바뀌어 WPF 버튼이 받지 못하므로
///       호버 배경과 클릭(최대화/복원)을 여기서 직접 처리한다.</item>
/// <item>최대화 시 창이 화면 밖으로 밀리는 프레임 두께를 DPI 에 맞게 계산해 <see cref="ContentMargin"/> 으로 노출한다.</item>
/// </list>
/// </summary>
public partial class ThemedWindow : Window
{
    /// <summary>최대화 상태에서 콘텐츠를 안쪽으로 밀 여백(프레임이 화면 밖으로 나가는 만큼). 보통 때는 0.</summary>
    public static readonly DependencyProperty ContentMarginProperty = DependencyProperty.Register(
        nameof(ContentMargin), typeof(Thickness), typeof(ThemedWindow), new PropertyMetadata(default(Thickness)));

    public Thickness ContentMargin
    {
        get => (Thickness)GetValue(ContentMarginProperty);
        private set => SetValue(ContentMarginProperty, value);
    }

    /// <summary>제목 옆에 작고 흐리게 붙는 글(버전 등). 없으면 자리를 차지하지 않는다.</summary>
    public static readonly DependencyProperty TitleBarSubtitleProperty = DependencyProperty.Register(
        nameof(TitleBarSubtitle), typeof(string), typeof(ThemedWindow), new PropertyMetadata(null));

    public string? TitleBarSubtitle
    {
        get => (string?)GetValue(TitleBarSubtitleProperty);
        set => SetValue(TitleBarSubtitleProperty, value);
    }

    /// <summary>제목 표시줄의 창 버튼 왼쪽에 놓이는 내용(새 버전 배지 등).</summary>
    public static readonly DependencyProperty TitleBarContentProperty = DependencyProperty.Register(
        nameof(TitleBarContent), typeof(object), typeof(ThemedWindow), new PropertyMetadata(null));

    public object? TitleBarContent
    {
        get => GetValue(TitleBarContentProperty);
        set => SetValue(TitleBarContentProperty, value);
    }

    private static readonly DependencyPropertyKey HasBackdropKey = DependencyProperty.RegisterReadOnly(
        nameof(HasBackdrop), typeof(bool), typeof(ThemedWindow), new PropertyMetadata(false));

    public static readonly DependencyProperty HasBackdropProperty = HasBackdropKey.DependencyProperty;

    /// <summary>시스템이 이 창 뒤에 유리 배경을 깔고 있는지 — 그러면 창은 불투명한 바탕을 칠하지 않는다(스타일이 이 값을 본다).</summary>
    public bool HasBackdrop => (bool)GetValue(HasBackdropProperty);

    private Button? _maximizeButton;
    private Button? _restoreButton;
    private Button? _snapHovered;

    static ThemedWindow() => TextClarity.RegisterPopups();

    public ThemedWindow()
    {
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => SystemCommands.MaximizeWindow(this), (_, e) => e.CanExecute = CanResize));
        CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, _) => SystemCommands.RestoreWindow(this), (_, e) => e.CanExecute = CanResize));
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(this)));
        StateChanged += (_, _) => 
        {
            // 전체 화면에서 Win+↑ 로 최대화했다: 전체 화면을 끝내고 그 전의 자리에서 최대화한다.
            if (IsFullScreen && WindowState == WindowState.Maximized) ExitFullScreen(maximize: true);
            UpdateContentMargin();
        };
        InitializeFullScreen();
    }

    private bool CanResize => ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _maximizeButton = GetTemplateChild("Win_MaximizeButton") as Button;
        _restoreButton = GetTemplateChild("Win_RestoreButton") as Button;
        ApplyFullScreenTemplate();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        ApplyDwmAttributes();
        Theming.ThemeManager.Changed += ApplyDwmAttributes; // 테마가 바뀌면 시스템이 그리는 프레임도 맞춘다
        TextClarity.Apply(this, VisualTreeHelper.GetDpi(this));
        UpdateContentMargin();
        FitToScreen();
    }

    protected override void OnClosed(EventArgs e)
    {
        Theming.ThemeManager.Changed -= ApplyDwmAttributes;
        base.OnClosed(e);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        TextClarity.Apply(this, newDpi);
        UpdateContentMargin();
        FitToScreen();
    }

    private double? _ownMaxHeight;

    /// <summary>내용에 맞춰 크는 창이 화면보다 커지지 않게 한다(배율이 높은 작은 화면에서 버튼 줄이 화면 밖으로 나간다). 넘치는 본문은 창이 스크롤한다.</summary>
    private void FitToScreen()
    {
        if (SizeToContent == SizeToContent.Manual) return;
        // 가운데에 놓일 창(Owner)이 있는 화면을 본다 — 이 창은 아직 제자리에 놓이기 전이다.
        Window at = Owner ?? this;
        NativeMethods.MonitorInfo info = new() { Size = Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (!NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(new WindowInteropHelper(at).Handle, NativeMethods.MonitorDefaultToNearest), ref info)) return;
        _ownMaxHeight ??= MaxHeight;
        MaxHeight = Math.Min(_ownMaxHeight.Value, (info.Work.Bottom - info.Work.Top) / VisualTreeHelper.GetDpi(at).DpiScaleY);
    }

    /// <summary>
    /// DWM 힌트: 테마에 맞는 프레임(어둡게·밝게), 둥근 모서리(Win11), 테마색 1px 테두리. 지원하지 않는 OS(Win10 구버전)에선 조용히 실패한다.
    /// </summary>
    private void ApplyDwmAttributes()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        try
        {
            int dark = Theming.ThemeManager.IsLight ? 0 : 1;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
            int round = IsFullScreen ? NativeMethods.DwmwcpDoNotRound : NativeMethods.DwmwcpRound;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaWindowCornerPreference, ref round, sizeof(int));
            // 테두리는 테마의 경계색(CharcoalAsh). COLORREF 는 0x00BBGGRR.
            var edge = TryFindResource("CharcoalAshBrush") is SolidColorBrush brush ? brush.Color : Color.FromRgb(0x44, 0x44, 0x44);
            int color = IsFullScreen ? NativeMethods.DwmwaColorNone : edge.R | (edge.G << 8) | (edge.B << 16);
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaBorderColor, ref color, sizeof(int));
            ApplyBackdrop(hwnd);
        }
        catch { /* dwmapi 없음/미지원 — 기본 프레임으로 */ }
    }

    // 유리 배경: 시스템에 어떤 유리를 깔지 알리고, WPF 가 그리는 바탕을 비워 그 유리가 보이게 한다(스타일이 프레임을 창 전체로 넓힌다).
    // 창이 앞에 있지 않을 때는 시스템이 유리 대신 단색을 깐다(Windows 의 다른 앱과 같다).
    private void ApplyBackdrop(nint hwnd)
    {
        if (!Theming.ThemeManager.SupportsGlass) return;
        var glass = Theming.ThemeManager.Glass;
        int type = glass switch { Theming.WindowGlass.Mica => 2, Theming.WindowGlass.Acrylic => NativeMethods.DwmsbtTransientWindow, _ => 1 };
        bool on = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaSystemBackdropType, ref type, sizeof(int)) == 0 && glass != Theming.WindowGlass.None;
        // 프레임을 창 전체로 넓히면 시스템이 자기 창 버튼(최소화·최대화·닫기)을 오른쪽 위에 그린다 — 우리가 그린 버튼 밑에 한 벌이 더
        // 비쳐 겹쳐 보였다(사용자가 봤다). 시스템 메뉴 속성을 떼면 그리지 않는다(버튼·끌기·스냅은 우리가 처리하므로 그대로다).
        nint style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlStyle);
        nint wanted = on ? style & ~NativeMethods.WsSysMenu : style | NativeMethods.WsSysMenu;
        if (wanted != style)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlStyle, wanted);
            NativeMethods.SetWindowPos(hwnd, 0, 0, 0, 0, 0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged);
        }
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            target.BackgroundColor = on ? Colors.Transparent : TryFindResource("WindowBackgroundBrush") is SolidColorBrush fill ? fill.Color : Colors.Black;
        SetValue(HasBackdropKey, on);
    }

    /// <summary>최대화 시 OS 가 창을 프레임 두께만큼 화면 밖으로 밀어내므로 그만큼 콘텐츠 여백을 준다(DPI 반영).</summary>
    private void UpdateContentMargin()
    {
        if (WindowState != WindowState.Maximized)
        {
            ContentMargin = default;
            return;
        }

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            uint dpiValue = (uint)Math.Round(96 * dpi.DpiScaleX);
            double x = (NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCxFrame, dpiValue) + NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCxPaddedBorder, dpiValue)) / dpi.DpiScaleX;
            double y = (NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCyFrame, dpiValue) + NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCxPaddedBorder, dpiValue)) / dpi.DpiScaleY;
            ContentMargin = new Thickness(x, y, x, y);
        }
        catch
        {
            ContentMargin = new Thickness(8);
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case NativeMethods.WmWindowPosChanging when IsFullScreen:
                KeepFullScreen(hwnd, lParam);
                break;

            case NativeMethods.WmDisplayChange when IsFullScreen:
                RefitFullScreen();
                break;

            case NativeMethods.WmNcHitTest:
                if (CanResize && !IsFullScreen && HitTestMaximizeButton(lParam) is { } button)
                {
                    SetSnapHover(button);
                    handled = true;
                    return NativeMethods.HtMaxButton;
                }
                SetSnapHover(null);
                break;

            case NativeMethods.WmNcMouseLeave:
                SetSnapHover(null);
                break;

            case NativeMethods.WmNcLButtonDown when wParam == NativeMethods.HtMaxButton:
                handled = true; // 기본 처리(시스템 메뉴 등)를 막고 클릭은 WM_NCLBUTTONUP 에서 완성한다
                break;

            case NativeMethods.WmNcLButtonUp when wParam == NativeMethods.HtMaxButton:
                handled = true;
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                break;
        }
        return 0;
    }

    /// <summary>화면 좌표(lParam)가 현재 보이는 최대화/복원 버튼 위인지.</summary>
    private Button? HitTestMaximizeButton(nint lParam)
    {
        var button = _restoreButton is { IsVisible: true } ? _restoreButton : _maximizeButton;
        if (button is not { IsVisible: true, IsEnabled: true }) return null;

        long packed = lParam.ToInt64();
        Point screen = new((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
        Point local = button.PointFromScreen(screen);
        bool inside = local.X >= 0 && local.Y >= 0 && local.X < button.ActualWidth && local.Y < button.ActualHeight;
        return inside ? button : null;
    }

    /// <summary>비클라이언트로 처리되는 동안 WPF 호버 트리거가 안 돌므로 배경을 직접 칠한다.</summary>
    private void SetSnapHover(Button? button)
    {
        if (ReferenceEquals(_snapHovered, button)) return;
        _snapHovered?.ClearValue(BackgroundProperty);
        _snapHovered = button;
        if (button is not null && TryFindResource("CharcoalAshBrush") is Brush hover) button.Background = hover;
    }
}

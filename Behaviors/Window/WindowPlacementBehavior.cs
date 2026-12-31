using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>
/// 창 위치/크기를 기억하고 복원하는 첨부 동작. <see cref="PlacementProperty"/> 에 바인딩한 모델을
/// 창이 처음 뜰 때(SourceInitialized) 적용하고, 닫힐 때(Closing — 트레이로 숨기며 취소돼도 발생) 다시 써 넣은 뒤
/// <see cref="SaveCommandProperty"/> 를 실행한다. 저장된 위치가 현재 화면 밖이면(모니터 구성이 바뀜) 무시한다.
/// </summary>
public static class WindowPlacementBehavior
{
    public static readonly DependencyProperty PlacementProperty = DependencyProperty.RegisterAttached(
        "Placement", typeof(WindowPlacement), typeof(WindowPlacementBehavior), new PropertyMetadata(null, OnPlacementChanged));

    public static WindowPlacement? GetPlacement(DependencyObject o) => (WindowPlacement?)o.GetValue(PlacementProperty);

    public static void SetPlacement(DependencyObject o, WindowPlacement? value) => o.SetValue(PlacementProperty, value);

    public static readonly DependencyProperty SaveCommandProperty = DependencyProperty.RegisterAttached(
        "SaveCommand", typeof(ICommand), typeof(WindowPlacementBehavior), new PropertyMetadata(null));

    public static ICommand? GetSaveCommand(DependencyObject o) => (ICommand?)o.GetValue(SaveCommandProperty);

    public static void SetSaveCommand(DependencyObject o, ICommand? value) => o.SetValue(SaveCommandProperty, value);

    private static void OnPlacementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window w) return;
        w.SourceInitialized -= OnSourceInitialized;
        w.Closing -= OnClosing;
        if (e.NewValue is WindowPlacement)
        {
            w.SourceInitialized += OnSourceInitialized;
            w.Closing += OnClosing;
        }
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is not Window w) return;
        if (GetPlacement(w) is not { Width: > 0, Height: > 0 } p)
        {
            FitToScreen(w);
            return;
        }

        // 최소 크기보다 작거나 가상 화면(모든 모니터)과 겹치지 않으면 기억값을 버리고 기본 위치로.
        if (p.Width < w.MinWidth || p.Height < w.MinHeight) { FitToScreen(w); return; }
        Rect saved = new(p.Left, p.Top, p.Width, p.Height);
        Rect screen = new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                          SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Rect visible = Rect.Intersect(saved, screen);
        if (visible.IsEmpty || visible.Width < 100 || visible.Height < 60) { FitToScreen(w); return; } // 타이틀바를 잡을 만큼은 보여야 한다

        w.WindowStartupLocation = WindowStartupLocation.Manual;
        // 값을 먼저 다 읽어 둔 것(saved)으로 놓는다: 하나를 바꿀 때마다 "자리가 바뀌었다"가 와서 기억값(p)이 그 순간의 자리로 고쳐진다.
        bool maximized = p.IsMaximized;
        w.Left = saved.Left;
        w.Top = saved.Top;
        w.Width = saved.Width;
        w.Height = saved.Height;
        if (maximized) w.WindowState = WindowState.Maximized;
    }

    // 처음 여는 창: 기본 크기가 화면보다 크면 줄이고 그만큼 안으로 들인다. 안 그러면 가운데에 놓여 제목 표시줄이 화면 위로 나간다.
    private static void FitToScreen(Window w)
    {
        if (FloatingWindow.WorkAreaOf(w) is not { } area) return;
        if (w.Width > area.Width) (w.Width, w.Left) = (area.Width, area.Left);
        if (w.Height > area.Height) (w.Height, w.Top) = (area.Height, area.Top);
    }

    private static void OnClosing(object? sender, EventArgs e)
    {
        if (sender is Window w && Remember(w) && GetSaveCommand(w) is { } cmd && cmd.CanExecute(null)) cmd.Execute(null);
    }

    /// <summary>창의 지금 자리를 기억값에 적는다(파일에 남기는 것은 부르는 쪽). 적을 것이 없으면 false.</summary>
    public static bool Remember(Window w)
    {
        if (GetPlacement(w) is not { } p) return false;
        // 최소화 상태는 기억하지 않는다. 최소화되는 순간에는 창이 화면 밖(-32000)으로 옮겨졌다는 소식이 WindowState 보다 먼저 오므로 창에 직접 묻는다.
        if (w.WindowState == WindowState.Minimized || NativeMethods.IsIconic(new WindowInteropHelper(w).Handle)) return false;

        // 전체 화면이면 그 전의 자리를 기억한다(다음에 켰을 때 제목 표시줄 없는 창으로 시작하지 않게).
        var before = (w as ThemedWindow)?.BeforeFullScreen;
        Rect bounds = before?.Bounds ?? (w.WindowState == WindowState.Maximized ? w.RestoreBounds : new Rect(w.Left, w.Top, w.Width, w.Height));
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return false;

        p.Left = bounds.Left;
        p.Top = bounds.Top;
        p.Width = bounds.Width;
        p.Height = bounds.Height;
        p.IsMaximized = before?.Maximized ?? w.WindowState == WindowState.Maximized;
        return true;
    }
}

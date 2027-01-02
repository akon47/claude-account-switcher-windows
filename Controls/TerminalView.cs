using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using Microsoft.Terminal.Wpf;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 탭의 화면이 놓이는 자리. 탭마다 화면(<see cref="TerminalView"/>)은 하나뿐이고, 탭이 다른 칸이나 다른 창으로 옮겨 가면 그 화면을
/// 그대로 옮겨 온다 — 새로 만들지 않으므로 스크롤 위치·선택·화면 내용이 그대로다. DataContext 는 <see cref="TerminalSession"/>.
/// </summary>
public sealed class TerminalViewHost : Decorator
{
    // 탭이 닫히면(수집되면) 화면도 함께 놓인다.
    private static readonly ConditionalWeakTable<TerminalSession, TerminalView> Views = [];

    public TerminalViewHost()
    {
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => Attach();
    }

    private void Attach()
    {
        if (!IsLoaded || DataContext is not TerminalSession session) return;

        var view = Views.GetValue(session, s => new TerminalView(s));
        if (ReferenceEquals(Child, view)) return;
        if (VisualTreeHelper.GetParent(view) is TerminalViewHost previous) previous.Child = null; // 옮겨 오기 전 자리에서 뗀다
        Child = view;
    }
}

/// <summary>
/// 앱 안 탭 하나의 화면. Windows Terminal 과 같은 엔진(Microsoft.Terminal.Wpf)으로 VT 출력을 그리고, 키 입력은 그대로 연결로 넘긴다.
/// 컨트롤이 해 주지 않거나 위험하게 하는 것만 여기서 맡는다:
/// <list type="bullet">
/// <item>붙여넣기(Ctrl+V · Ctrl+Shift+V · Shift+Insert · 우클릭): 컨트롤은 클립보드 글을 날것으로 보내 여러 줄이 줄마다 "실행"된다.
///       프로그램이 켜 둔 묶음 붙여넣기 표식으로 감싸 한 덩어리로 넣는다.</item>
/// <item>복사(선택한 뒤 Ctrl+C · Ctrl+Shift+C · 우클릭): 컨트롤은 Ctrl+C 를 늘 중단 신호로 보낸다 — 글을 선택하고 누른 Ctrl+C 가
///       하던 작업을 끊지 않게, 선택이 있으면 복사만 한다.</item>
/// <item>링크: 컨트롤은 링크를 그리기만 하고 열지 않는다. 클릭한 자리의 줄을 읽어 주소가 있으면 연다(Ctrl+클릭은 바로,
///       그냥 클릭은 두 번 누르기(낱말 선택)와 겹치지 않게 잠깐 뒤에). claude 는 Ctrl+클릭만 링크로 치므로, 그냥 클릭으로도
///       열리게 하는 것은 이 앱이 얹은 편의다.</item>
/// <item>글자 크기: Ctrl + 휠(단축키는 창이 맡는다). 모든 탭이 함께 바뀐다(<see cref="TerminalAppearance"/>).</item>
/// </list>
/// 화면은 탭과 수명이 같다: 칸·창을 옮겨 다녀도(<see cref="TerminalViewHost"/>) 그대로이고, 탭이 닫힐 때 터미널 컨트롤을 놓는다.
/// </summary>
public sealed class TerminalView : Border
{
    // 창 배경(#1E1E1F)보다 한 단계 어두운 바탕 — 탭 줄·상태 막대와 화면이 자연스럽게 나뉜다.
    private static readonly Color Background0 = Color.FromRgb(0x18, 0x18, 0x19);
    private static readonly Color Foreground0 = Color.FromRgb(0xCC, 0xCC, 0xCC);

    /// <summary>이만큼(픽셀) 안에서 눌렀다 뗐으면 끌기가 아니라 클릭으로 본다.</summary>
    private const int ClickSlop = 3;

    /// <summary>마우스가 이만큼 멈춰 있으면 그 자리가 누를 수 있는 것(링크·경로)인지 본다.</summary>
    private static readonly TimeSpan HoverSettle = TimeSpan.FromMilliseconds(120);

    private readonly TerminalSession _session;
    private TerminalControl? _terminal;
    private HwndHost? _host;
    private Window? _window;
    private DispatcherTimer? _linkTimer;
    private DispatcherTimer? _hoverTimer;
    private nint _hoverHwnd;
    private Point _hoverPoint, _hoverSeenAt;
    private int _hoverSerial;
    private bool _overTarget;
    private Point? _pressedAt;
    private int _clickSerial;
    private bool _connected;
    private bool _activatingClick;
    private bool _waitingForHost;
    private bool _released;
    private readonly TerminalInputMethod _inputMethod;

    public TerminalView(TerminalSession session)
    {
        _session = session;
        _inputMethod = new TerminalInputMethod(this, session.Connection.SendInput, () => Columns, Background0, Foreground0);
        DataContext = session;
        Background = new SolidColorBrush(Background0);
        Padding = new Thickness(8, 6, 2, 4);
        Focusable = false;

        // 파일을 끌어다 놓으면 그 경로를 입력 자리에 넣는다. 터미널은 자식 창이라 놓는 자리에 따라 두 길 가운데 하나로 온다:
        // 창이 직접 받는 옛 방식(WM_DROPFILES — TryConnect 에서 받겠다고 알린다)과 WPF 의 끌어다 놓기(가장자리 여백 등).
        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => FocusIfActive();
        PreviewKeyDown += OnPreviewKeyDown;
        _session.PropertyChanged += OnSessionChanged;
        _session.FocusRequested += FocusIfActive;
        _session.Disposed += OnSessionDisposed;
        TerminalAppearance.Changed += OnAppearanceChanged;
    }

    // 창이 다시 앞으로 오면 쓰던 탭에 포커스를 돌려준다(다른 앱에 다녀와도 바로 칠 수 있게).
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.Activated -= OnWindowActivated;
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.Activated += OnWindowActivated;
            TypingPlace.Of(_window);
        }
        Attach();
    }

    // 화면에서 빠졌다 — 다른 칸·창으로 옮겨 가는 중일 수 있으므로 터미널은 그대로 둔다(놓는 것은 탭이 닫힐 때).
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.Activated -= OnWindowActivated;
        _window = null;
    }

    private void OnWindowActivated(object? sender, EventArgs e) => FocusIfActive();

    private void Attach()
    {
        if (!IsLoaded || _released) return;

        if (_terminal is null)
        {
            try
            {
                _terminal = new TerminalControl { AutoResize = true };
                Child = _terminal;
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
                                           or TypeInitializationException or InvalidOperationException)
            {
                // 이 PC 에서는 터미널 컨트롤을 쓸 수 없다. 프로그램을 띄우기 전이면 새 창으로 대신 열린다(LaunchService.FallBackToWindow).
                Child = new TextBlock { Margin = new Thickness(12), Text = ex.Message, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed };
                _session.Fail(ex);
                return;
            }
        }

        TryConnect();
    }

    // 컨트롤은 연결을 받자마자 Start() 를 부르는데, 안쪽 창(HwndHost)이 아직 없으면 그때 온 출력을 버린다.
    // 그래서 안쪽 창이 만들어진 뒤에 연결을 넘겨, 쌓아 둔 기록이 처음부터 그려지게 한다. 색·글꼴도 안쪽 창이 있어야 먹는다.
    private void TryConnect()
    {
        if (_terminal is null || _connected) return;

        if (FindHwndHost(_terminal) is not { Handle: not 0 } host)
        {
            if (_waitingForHost) return;
            _waitingForHost = true;
            LayoutUpdated += OnLayoutUpdated;
            return;
        }

        if (_waitingForHost)
        {
            _waitingForHost = false;
            LayoutUpdated -= OnLayoutUpdated;
        }

        ApplyTheme(_terminal);
        _inputMethod.SetFont(TerminalAppearance.ResolvedFontFamily, TerminalAppearance.FontSize);
        _host = host;
        _session.ScreenWindow = host.Handle;
        _inputMethod.Attach(host);
        _host.MessageHook += OnTerminalMessage;
        NativeMethods.DragAcceptFiles(host.Handle, true);
        _connected = true;
        _terminal.Connection = _session.Connection;
        ReportSizeLater();
        FocusIfActive();
    }

    // 컨트롤은 크기가 바뀔 때만 연결에 알린다. 연결을 붙인 것은 자리를 다 잡은 뒤라 그 알림이 오지 않는다 → 지금 크기를 직접 알린다
    // (안 그러면 프로그램이 창 크기와 상관없이 기본 크기로 돌고, 다시 붙은 탭은 화면을 새로 그릴 계기가 없다).
    // 칸·창을 옮겨 다시 놓였을 때도 같다.
    private void ReportSizeLater() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        if (_terminal is { Rows: > 0, Columns: > 0 } terminal && !_released) _session.Connection.ReportSize(terminal.Columns, terminal.Rows);
    });

    /// <summary>터미널의 지금 열 수(아직 자리를 잡지 않았으면 0).</summary>
    internal int Columns => _released ? 0 : _terminal?.Columns ?? 0;

    /// <summary>화면 확인(<c>--compose</c>)용: 조합 중인 글자를 띄워 보고, 그려진 것을 돌려준다(<see cref="TerminalInputMethod.Simulate"/>).</summary>
    internal void SimulateComposition(string composing) => _inputMethod.Simulate(composing);

    internal (FrameworkElement Content, Rect Box)? ShownComposition => _inputMethod.Shown;

    private void OnLayoutUpdated(object? sender, EventArgs e) => TryConnect();

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalSession.IsActive)) FocusIfActive();
    }

    private void OnAppearanceChanged()
    {
        if (_terminal is not null && _connected) ApplyTheme(_terminal);
        _inputMethod.SetFont(TerminalAppearance.ResolvedFontFamily, TerminalAppearance.FontSize);
    }

    /// <summary>
    /// 창에서 쓰는 탭이면 바로 칠 수 있게 포커스를 준다(화면에 놓인 뒤라야 받으므로 한 박자 늦춘다). 그사이라도 작업 패널의 입력칸에 쓰는 중이면 두고 온다
    /// (다른 앱에서 돌아오며 입력칸을 누르면, 창이 앞으로 온 소식이 누른 것보다 먼저 온다).
    /// </summary>
    private void FocusIfActive()
    {
        if (!_session.IsActive || !IsVisible) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_session.IsActive && IsVisible && Window.GetWindow(this) is { IsActive: true } window && !TypingPlace.Of(window).IsTyping) _terminal?.Focus();
        });
    }

    // 탭이 닫혔다. 터미널 컨트롤은 안쪽 창·그리기 스레드를 가진 네이티브 자원이라 여기서 바로 놓는다 — 쓰레기 수집을 기다리면
    // 닫은 탭마다 한참 남는다. 놓기 전에 연결을 끊어야 닫힌 컨트롤로 출력이 가지 않는다.
    private void OnSessionDisposed(TerminalSession session)
    {
        if (_released) return;
        _released = true;
        _session.PropertyChanged -= OnSessionChanged;
        _session.FocusRequested -= FocusIfActive;
        _session.Disposed -= OnSessionDisposed;
        TerminalAppearance.Changed -= OnAppearanceChanged;
        if (_window is not null) _window.Activated -= OnWindowActivated;
        _linkTimer?.Stop();
        _hoverTimer?.Stop();
        if (_waitingForHost) LayoutUpdated -= OnLayoutUpdated;

        _session.Connection.Suspend(); // 출력은 다른 스레드에서 온다 — 컨트롤을 놓기 전에 멈춘다
        if (_terminal is not null && _connected) _terminal.Connection = null;
        if (_host is not null) _host.MessageHook -= OnTerminalMessage;
        _inputMethod.Release();
        Child = null;
        _host?.Dispose();
        _host = null;
        _terminal = null;
    }

    // 키: WPF 가 안쪽 창으로 가는 키를 먼저 보여 준다. 여기서 처리한 키는 터미널로 가지 않는다.
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_terminal is null) return;
        var modifiers = Keyboard.Modifiers;
        const ModifierKeys ControlShift = ModifierKeys.Control | ModifierKeys.Shift;

        bool copy = (e.Key == Key.C && modifiers is ModifierKeys.Control or ControlShift) || (e.Key == Key.Insert && modifiers == ModifierKeys.Control);
        bool paste = (e.Key == Key.V && modifiers is ModifierKeys.Control or ControlShift) || (e.Key == Key.Insert && modifiers == ModifierKeys.Shift);

        // 선택한 글이 없으면 Ctrl+C 는 그대로 보낸다(중단 신호). 글이 아닌 것(그림)을 붙여넣을 때도 그대로 보내
        // 프로그램이 처리하게 둔다 — claude 는 클립보드의 그림을 직접 읽는다.
        if (copy) e.Handled = CopySelection();
        else if (paste) e.Handled = PasteClipboard();
        else if (IsNavigationKey(e, modifiers)) e.Handled = SendToTerminal();
    }

    // WPF 는 Tab 과 방향키를 "다음 컨트롤로 옮기기"로 쓴다 — 터미널에 포커스가 있어도 그렇다. 옮겨 갈 컨트롤(탭의 닫기 버튼, [+],
    // 상태 막대의 버튼)이 있으면 포커스가 그리로 가고 키는 터미널에 닿지 않는다: claude 에서 Tab 으로 추천 글을 받아들일 수 없었다
    // (사용자가 겪음). 이 키들은 터미널의 것이다. Ctrl+Tab(다음 탭)만 창의 단축키로 남긴다.
    private static bool IsNavigationKey(KeyEventArgs e, ModifierKeys modifiers) => e.Key switch
    {
        Key.Tab => !modifiers.HasFlag(ModifierKeys.Control),
        Key.Left or Key.Right or Key.Up or Key.Down => true,
        _ => false,
    };

    /// <summary>
    /// 지금 처리 중인 키 메시지를 터미널의 창에 직접 넘긴다 — WPF 가 "처리했다"고 친 키는 창에 가지 않으므로, 우리가 처리했다고 하려면
    /// 창에 넘기는 일도 우리가 해야 한다. 메시지 그대로 넘기므로 터미널이 평소처럼 키를 바꿔 보낸다(조합키·입력 방식 그대로).
    /// </summary>
    private bool SendToTerminal()
    {
        var message = ComponentDispatcher.CurrentKeyboardMessage;
        if (_host is not { Handle: not 0 } host || message.hwnd != host.Handle) return false;
        NativeMethods.TranslateMessage(ref message);
        NativeMethods.DispatchMessage(ref message);
        return true;
    }

    /// <summary>선택한 글을 클립보드로 옮긴다(선택은 풀린다). 선택이 없었으면 false.</summary>
    private bool CopySelection()
    {
        if (_terminal?.GetSelectedText() is not { Length: > 0 } text) return false;
        ClipboardHelper.TrySetText(text);
        return true;
    }

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) DropFiles(paths);
        e.Handled = true;
    }

    private void DropFiles(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return;
        _session.Touch(); // 놓은 칸이 쓰는 칸이 된다
        _session.NoteUserAction();
        _session.PasteFiles(paths);
        FocusIfActive();
    }

    // WM_DROPFILES 의 파일 목록을 꺼낸다(다 읽은 뒤 DragFinish 로 놓아 준다).
    private static List<string> ReadDroppedFiles(nint drop)
    {
        List<string> paths = [];
        try
        {
            uint count = NativeMethods.DragQueryFile(drop, 0xFFFFFFFF, null, 0);
            for (uint i = 0; i < count; i++)
            {
                uint length = NativeMethods.DragQueryFile(drop, i, null, 0);
                char[] buffer = new char[length + 1];
                if (NativeMethods.DragQueryFile(drop, i, buffer, (uint)buffer.Length) > 0) paths.Add(new string(buffer, 0, (int)length));
            }
        }
        finally { NativeMethods.DragFinish(drop); }
        return paths;
    }

    /// <summary>
    /// 클립보드의 글을 붙여넣는다. 글 없이 그림만 있으면(화면 캡처 등) 그림을 파일로 적어 그 경로를 넣는다 — 터미널로는 그림 자체를
    /// 보낼 수 없고, 창이 다른 프로그램(claude)은 이 PC 의 클립보드 그림을 읽지 못하는 일이 있다(사용자가 겪음: 파일을 복사한 것만 됐다).
    /// 둘 다 없으면 false(키를 그대로 프로그램에 보낸다 — 복사한 파일은 claude 가 스스로 읽는다).
    /// </summary>
    private bool PasteClipboard()
    {
        string? text = null;
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); }
        catch { /* 클립보드가 잠겨 있다 */ }
        if (string.IsNullOrEmpty(text))
        {
            if (ClipboardHelper.TrySaveImage(AppPaths.PastedImagesDir) is not { } image) return false;
            _session.NoteUserAction();
            _session.PasteFiles([image]);
            return true;
        }

        _session.NoteUserAction();
        _session.Paste(text);
        return true;
    }

    // 마우스: 안쪽 창이 받는 메시지를 먼저 본다. claude 의 전체 화면처럼 프로그램이 마우스를 직접 받는 동안에는 클릭·끌기·휠이
    // 그대로 프로그램으로 간다(컨트롤이 보낸다) — 여기서는 그 위에 몇 가지만 얹는다:
    //  · 누르면 이 탭의 칸이 창의 "쓰는 칸"이 된다.
    //  · 우클릭은 복사/붙여넣기(프로그램에 보내지 않는다. claude 는 우클릭을 쓰지 않는다). 파일·폴더 경로 위에서는 그 경로로 할 일을 고르는 메뉴.
    //  · 링크나 이 PC 에 있는 파일·폴더의 경로를 그냥 클릭하면 연다. Ctrl+클릭은 마우스를 받는 프로그램이 스스로 여므로(claude 의 규칙)
    //    그때는 앱이 나서지 않는다. 그런 것 위에 마우스가 멈추면 손 모양으로 바꿔 누를 수 있음을 알린다.
    //  · Ctrl + 휠은 글자 크기.
    private nint OnTerminalMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_inputMethod.Handle(hwnd, msg, wParam, lParam, out nint result))
        {
            handled = true;
            return result;
        }

        switch (msg)
        {
            case NativeMethods.WmMouseActivate:
                // 다른 창에 있다가 이 창을 고르려고 누른 클릭으로는 링크를 열지 않는다.
                // (왼쪽 단추만: 우클릭으로 고른 것까지 적어 두면 한참 뒤의 첫 클릭을 놓친다.)
                _activatingClick = (int)(lParam.ToInt64() >> 16 & 0xFFFF) == NativeMethods.WmLButtonDown && Window.GetWindow(this) is not { IsActive: true };
                _session.Touch();
                break;

            case NativeMethods.WmRButtonDown:
                _session.Touch();
                if (!CopySelection()) _ = PasteOrShowPathMenuAsync(hwnd, ClientPoint(lParam));
                handled = true; // 컨트롤의 날것 붙여넣기를 막는다
                break;

            case NativeMethods.WmMouseMove:
                var moved = ClientPoint(lParam);
                if (moved == _hoverPoint) break;
                (_hoverPoint, _hoverHwnd) = (moved, hwnd);
                _hoverSerial++;
                // 다른 줄로 갔으면 손 모양을 바로 푼다(같은 줄에서는 멈춘 뒤 다시 본다).
                if (_overTarget && Math.Abs(moved.Y - _hoverSeenAt.Y) > 10) _overTarget = false;
                _hoverTimer ??= new DispatcherTimer(HoverSettle, DispatcherPriority.Background, (_, _) =>
                {
                    _hoverTimer!.Stop();
                    _ = CheckHoverAsync();
                }, Dispatcher);
                _hoverTimer.Stop();
                if (((int)wParam.ToInt64() & NativeMethods.MkLButton) == 0) _hoverTimer.Start(); // 끌어서 고르는 중에는 보지 않는다
                break;

            case NativeMethods.WmSetCursor when _overTarget && ((int)lParam.ToInt64() & 0xFFFF) == NativeMethods.HtClient:
                NativeMethods.SetCursor(NativeMethods.LoadCursor(0, NativeMethods.IdcHand));
                handled = true;
                return 1;

            case NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown:
                _session.NoteUserAction(); // 기다리던 물음에 답하는 중이다
                break;

            case NativeMethods.WmDropFiles:
                DropFiles(ReadDroppedFiles(wParam));
                handled = true;
                return 0;

            case NativeMethods.WmLButtonDown:
                _session.Touch();
                _session.NoteUserAction();
                _clickSerial++; // 두 번째 누름(낱말 선택)이면 기다리던 링크는 열지 않는다
                _linkTimer?.Stop();
                bool appOpensLinks = _session.MouseTracking && Keyboard.Modifiers == ModifierKeys.Control;
                _pressedAt = _activatingClick || appOpensLinks ? null : ClientPoint(lParam);
                _activatingClick = false;
                break;

            case NativeMethods.WmLButtonUp when _pressedAt is { } pressed:
                _pressedAt = null;
                var released = ClientPoint(lParam);
                if (Math.Abs(released.X - pressed.X) <= ClickSlop && Math.Abs(released.Y - pressed.Y) <= ClickSlop)
                    _ = OpenTargetAtAsync(hwnd, released, immediately: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                break;

            case NativeMethods.WmMouseWheel when ((int)wParam.ToInt64() & NativeMethods.MkControl) != 0:
                short delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                if (delta != 0) TerminalAppearance.FontSize = (short)(TerminalAppearance.FontSize + (delta > 0 ? 1 : -1));
                handled = true;
                break;
        }
        return 0;
    }

    private static Point ClientPoint(nint lParam)
    {
        long packed = lParam.ToInt64();
        return new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
    }

    /// <summary>화면의 한 자리에 있는, 누를 수 있는 것: 링크(웹 주소)이거나 이 PC 에 있는 파일·폴더.</summary>
    private sealed record Target(string? Url, TerminalPath? Path)
    {
        public void Open()
        {
            if (Url is not null) TerminalLinks.Open(Url);
            else if (Path is not null) TerminalPaths.Open(Path);
        }
    }

    /// <summary>
    /// 그 자리의 줄(과 위·아랫줄)을 읽어 링크나 경로를 찾는다. 화면을 읽는 일과 디스크에 묻는 일은 백그라운드에서 한다
    /// (자기 창을 UI 스레드에서 자동화로 읽으면 멈출 수 있고, 끊긴 네트워크 경로는 오래 걸릴 수 있다).
    /// </summary>
    private async Task<Target?> TargetAtAsync(nint hwnd, Point client)
    {
        if (_host is not { } host || _released) return null;
        var dpi = VisualTreeHelper.GetDpi(host);
        Point screen = host.PointToScreen(new Point(client.X / dpi.DpiScaleX, client.Y / dpi.DpiScaleY));
        if (await Task.Run(() => TerminalScreenReader.LinesAt(hwnd, screen)) is not var (line, index, previous, next)) return null;
        if (_session.LinkAt(line, index) is { } url) return new Target(url, null);

        string folder = _session.WorkingDirectory;
        string? linked = _session.FileLinkAt(line, index);
        return await Task.Run(() => (linked is null ? null : TerminalPaths.FromLink(linked, folder)) ?? TerminalPaths.Find(line, index, previous, next, folder)) is { } path ? new Target(null, path) : null;
    }

    /// <summary>클릭한 자리에 링크나 경로가 있으면 연다.</summary>
    private async Task OpenTargetAtAsync(nint hwnd, Point client, bool immediately)
    {
        int serial = _clickSerial;
        if (await TargetAtAsync(hwnd, client) is not { } target || serial != _clickSerial) return;

        if (immediately)
        {
            target.Open();
            return;
        }

        _linkTimer?.Stop();
        _linkTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(NativeMethods.GetDoubleClickTime()), DispatcherPriority.Normal, (timer, _) =>
        {
            ((DispatcherTimer)timer!).Stop();
            target.Open();
        }, Dispatcher);
        _linkTimer.Start();
    }

    // 마우스가 멈춘 자리가 누를 수 있는 것인지 보고 손 모양을 켜거나 끈다. 멈춰 있는 동안에는 "커서를 정하라"는 소식이 오지 않으므로
    // 한 번 일으킨다 — 켜졌으면 위에서 손 모양으로, 꺼졌으면 컨트롤이 제 모양으로 정한다.
    private async Task CheckHoverAsync()
    {
        int serial = _hoverSerial;
        nint hwnd = _hoverHwnd;
        Point at = _hoverPoint;
        bool over = await TargetAtAsync(hwnd, at) is not null;
        if (serial != _hoverSerial || _released) return;
        if (over) _hoverSeenAt = at;
        if (over == _overTarget) return;
        _overTarget = over;
        NativeMethods.PostMessage(hwnd, NativeMethods.WmSetCursor, hwnd, NativeMethods.HtClient | (NativeMethods.WmMouseMove << 16));
    }

    // 우클릭: 파일·폴더 경로 위면 그 경로로 할 일을 고르게 하고, 아니면 예전처럼 바로 붙여넣는다.
    private async Task PasteOrShowPathMenuAsync(nint hwnd, Point client)
    {
        if (await TargetAtAsync(hwnd, client) is { Path: { } path }) ShowPathMenu(path);
        else if (!_released) PasteClipboard();
    }

    /// <summary>마지막으로 띄운 경로 메뉴(화면 확인에서 찍으려고 남겨 둔다).</summary>
    internal ContextMenu? PathMenu { get; private set; }

    private void ShowPathMenu(TerminalPath path)
    {
        var l = LocalizationManager.Instance;
        string name = System.IO.Path.GetFileName(path.FullPath.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : path.FullPath;
        if (name.Length > 48) name = name[..22] + "…" + name[^22..];

        ContextMenu menu = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        PathMenu = menu;
        // 실행 파일·스크립트처럼 바로 열지 않는 종류는 "열기"를 내놓지 않는다 — 탐색기에서 보이기만 한다.
        if (TerminalPaths.OpensDirectly(path)) menu.Items.Add(Item(l.Tr("TermPathOpen", name), () => TerminalPaths.Open(path), bold: true));
        menu.Items.Add(Item(l["TermPathReveal"], () => TerminalPaths.Reveal(path), bold: !TerminalPaths.OpensDirectly(path)));
        menu.Items.Add(Item(l["TermPathCopy"], () => ClipboardHelper.TrySetText(path.FullPath)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(l["TermPaste"], () => PasteClipboard()));
        menu.Closed += (_, _) => FocusIfActive();
        menu.IsOpen = true;

        static MenuItem Item(string header, Action run, bool bold = false)
        {
            MenuItem item = new() { Header = header, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
            item.Click += (_, _) => run();
            return item;
        }
    }

    private static HwndHost? FindHwndHost(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is HwndHost host) return host;
            if (FindHwndHost(child) is { } found) return found;
        }
        return null;
    }

    // Windows Terminal 기본 색(Campbell). COLORREF 는 0x00BBGGRR 이다.
    private static void ApplyTheme(TerminalControl terminal)
    {
        static uint Rgb(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16));

        TerminalTheme theme = new()
        {
            DefaultBackground = Rgb(Background0.R, Background0.G, Background0.B),
            DefaultForeground = Rgb(Foreground0.R, Foreground0.G, Foreground0.B),
            DefaultSelectionBackground = Rgb(0x26, 0x4F, 0x78),
            CursorStyle = CursorStyle.BlinkingBar,
            ColorTable =
            [
                Rgb(0x0C, 0x0C, 0x0C), Rgb(0xC5, 0x0F, 0x1F), Rgb(0x13, 0xA1, 0x0E), Rgb(0xC1, 0x9C, 0x00),
                Rgb(0x00, 0x37, 0xDA), Rgb(0x88, 0x17, 0x98), Rgb(0x3A, 0x96, 0xDD), Rgb(0xCC, 0xCC, 0xCC),
                Rgb(0x76, 0x76, 0x76), Rgb(0xE7, 0x48, 0x56), Rgb(0x16, 0xC6, 0x0C), Rgb(0xF9, 0xF1, 0xA5),
                Rgb(0x3B, 0x78, 0xFF), Rgb(0xB4, 0x00, 0x9E), Rgb(0x61, 0xD6, 0xD6), Rgb(0xF2, 0xF2, 0xF2),
            ],
        };
        terminal.SetTheme(theme, TerminalAppearance.ResolvedFontFamily, TerminalAppearance.FontSize, Background0);
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Services.Terminal;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 터미널 탭의 입력기(IME) 처리. 한글·일본어·중국어처럼 글자를 조합해 넣는 입력을 맡는다.
/// <para>
/// 터미널 컨트롤에는 입력기 지원(TSF)이 들어 있지만 WPF 안에서는 한글이 깨진다: 다음 글자로 넘어갈 때 조합 중인 낱자를 곧바로 확정해
/// 보내 버린다("안녕" → "안ㄴㅕㅇ"). 컨트롤이 입력기를 "콘솔용"으로 켜야 맞게 되는데, WPF 와 함께 쓰면 문제가 있어(컨트롤 소스의 설명:
/// Windows 10 에서 죽고 11 에서 이모지 입력이 안 된다) WPF 용 껍데기가 그 표시를 일부러 뺀다. 그 표시는 스레드 전체에 걸리고 한번 켜면
/// 끌 수 없어서 우리가 따로 켤 수도 없다(앱의 다른 입력칸까지 걸린다).
/// </para>
/// <para>
/// 그래서 터미널 창에서는 컨트롤의 입력기 지원을 떼어 내고, 오래된 방식(IMM)의 창 메시지로 조합을 직접 받는다 — 코드 편집기들이
/// WPF 에서 쓰는 방법이다:
/// </para>
/// <list type="bullet">
/// <item>WPF 가 이 컨트롤로 가는 키를 자기 입력기 처리에 먼저 넘기지 않게 한다(<see cref="InputMethod.IsInputMethodSuspendedProperty"/>).</item>
/// <item>컨트롤이 처음 포커스를 받으며 묶어 둔 TSF 문서를 창에서 떼고, 포커스를 한 번 다시 넣어 입력기가 이 창을 "평범한 창"으로 보게 한다.</item>
/// <item>조합 중인 글자는 터미널의 커서 자리에 우리가 그리고(윈도우의 기본 조합 창은 화면 구석에 뜬다), 확정된 글자는 프로그램에 보낸다.
///       보낸 글자는 프로그램이 그릴 때까지 계속 보여 준다(그 틈에 글자가 깜빡이지 않게).</item>
/// </list>
/// </summary>
internal sealed class TerminalInputMethod
{
    private static readonly Guid ThreadManagerClass = new("529A9E6B-6587-4F23-AB9E-9C7D683E3C50");
    private static readonly TimeSpan CursorPoll = TimeSpan.FromMilliseconds(40);

    /// <summary>확정해 보낸 글자를 프로그램이 이 시간 안에 그리지 않으면(비밀번호 입력처럼 되비치지 않는 자리) 그만 보여 준다.</summary>
    private static readonly TimeSpan EchoTimeout = TimeSpan.FromMilliseconds(300);

    private readonly FrameworkElement _owner;
    private readonly Action<string> _send;
    private readonly Func<int> _columns;
    private readonly Popup _preview;
    private readonly FrameworkElement _gap;
    private readonly StackPanel _sentCells;
    private readonly StackPanel _composingCells;
    private readonly Border _composingBox;
    private readonly Brush _foreground;
    private readonly Brush _background;
    private readonly DispatcherTimer _cursorTimer;
    private FontFamily _font = new("Consolas");
    private double _fontSize = 12;
    private nint _window;
    private bool _detached;
    private bool _locating;

    // 그리는 자리. 조합을 시작한 커서 칸(_origin, 화면 픽셀)에 표시 창을 붙박아 두고, 프로그램이 글자를 그려 커서가 오른쪽으로
    // 간 만큼(_skipCells)은 창에서 잘라 내 터미널의 글자가 그대로 보이게 한다 — 표시 창을 옮기지 않으므로 옮기는 순간의 어긋남이 없다.
    private Rect? _origin;
    private int _skipCells;

    // 확정해서 프로그램에 보냈지만 프로그램이 아직 그리지 않은 글자. 그 틈(한두 프레임)에 글자가 사라졌다 나타나지 않게 우리가 보여 준다:
    // "안" 다음에 ㄴ 을 치면 "안"이 확정되고 ㄴ 의 조합이 시작되는데, 터미널에 "안"이 그려지는 것은 프로그램이 되비친 뒤다.
    private string _sent = "";
    private DateTime _sentAt;
    private string _composing = "";

    /// <param name="owner">터미널을 품은 요소(조합 글자의 자리를 이 요소 기준으로 잡는다).</param>
    /// <param name="send">확정된 글자를 프로그램에 보낸다.</param>
    /// <param name="columns">터미널의 지금 열 수(아직 모르면 0) — 한 칸의 너비를 구하는 데 쓴다.</param>
    public TerminalInputMethod(FrameworkElement owner, Action<string> send, Func<int> columns, Color background, Color foreground)
    {
        _owner = owner;
        _send = send;
        _columns = columns;
        _foreground = new SolidColorBrush(foreground);
        _background = new SolidColorBrush(background);
        _gap = new FrameworkElement();
        _sentCells = new StackPanel { Orientation = Orientation.Horizontal, Background = _background };
        _composingCells = new StackPanel { Orientation = Orientation.Horizontal };
        _composingBox = new Border
        {
            Background = _background,
            BorderBrush = _foreground,
            BorderThickness = new Thickness(0, 0, 0, 1), // 조합 중이라는 밑줄
            Child = _composingCells,
            SnapsToDevicePixels = true,
        };
        StackPanel line = new() { Orientation = Orientation.Horizontal, Children = { _gap, _sentCells, _composingBox } };
        _preview = new Popup
        {
            PlacementTarget = owner,
            Placement = PlacementMode.Relative,
            // 비치는 창으로 만들지 않는다: 그러면 WPF 가 글자를 회색 농담으로만 다듬는데 터미널은 ClearType(색 번짐)으로 그려서,
            // 우리가 그린 글자가 터미널의 글자로 바뀌는 순간 가장자리 색이 달라 글자가 떨려 보인다(픽셀로 확인).
            // 비울 자리(_gap)는 창의 모양에서 잘라 낸다(Render).
            AllowsTransparency = false,
            Focusable = false,
            IsHitTestVisible = false,
            Child = line,
        };
        _cursorTimer = new DispatcherTimer(CursorPoll, DispatcherPriority.Input, (_, _) => LocateCursor(), owner.Dispatcher) { IsEnabled = false };
    }

    /// <summary>터미널 컨트롤의 안쪽 창이 생겼을 때 한 번.</summary>
    public void Attach(HwndHost host)
    {
        _window = host.Handle;
        InputMethod.SetIsInputMethodSuspended(host, true);
    }

    /// <summary>조합 글자를 그릴 글꼴(터미널과 같게 — 같은 글꼴·크기면 터미널이 그린 글자와 픽셀까지 겹친다).</summary>
    public void SetFont(string family, double points)
    {
        _font = new FontFamily(family + ", Malgun Gothic, Yu Gothic UI, Microsoft YaHei UI");
        _fontSize = points * 96 / 72;
    }

    /// <summary>
    /// 터미널 창으로 온 메시지 가운데 입력기 것을 처리한다. 처리했으면 true(<paramref name="result"/> 를 돌려준다).
    /// </summary>
    public bool Handle(nint hwnd, int msg, nint wParam, nint lParam, out nint result)
    {
        result = 0;
        switch (msg)
        {
            case NativeMethods.WmSetFocus when !_detached:
                // 컨트롤이 방금(이 메시지를 받으면서) 자기 TSF 문서를 이 창에 묶었다. 떼고, 포커스를 다시 넣어 입력기가 새로 본다.
                _detached = DetachDocument(hwnd);
                if (_detached)
                {
                    _owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                    {
                        if (NativeMethods.GetFocus() != hwnd) return;
                        NativeMethods.SetFocus(0);
                        NativeMethods.SetFocus(hwnd);
                    });
                }
                return false;

            case NativeMethods.WmKillFocus:
                Clear();
                return false;

            case NativeMethods.WmImeSetContext:
                // 조합 창은 우리가 그린다 — 윈도우의 기본 조합 창(화면 구석에 뜬다)은 띄우지 않게 한다. 후보 목록 창은 그대로 둔다.
                result = NativeMethods.DefWindowProc(hwnd, msg, wParam, (nint)((long)lParam & ~NativeMethods.IscShowUiCompositionWindow));
                return true;

            case NativeMethods.WmImeStartComposition:
                Begin();
                return true;

            case NativeMethods.WmImeComposition:
                OnComposition(hwnd, (long)lParam);
                return true;

            case NativeMethods.WmImeEndComposition:
                _composing = "";
                Render();
                return true;

            case NativeMethods.WmLButtonDown or NativeMethods.WmRButtonDown when _composing.Length > 0:
                Complete(hwnd); // 조합 중에 다른 곳을 누르면 그 글자를 확정한다(입력칸들이 하는 대로)
                return false;

            default:
                return false;
        }
    }

    /// <summary>탭이 닫힐 때.</summary>
    public void Release()
    {
        Clear();
        _window = 0;
    }

    private void OnComposition(nint hwnd, long flags)
    {
        nint context = NativeMethods.ImmGetContext(hwnd);
        if (context == 0) return;
        try
        {
            // 확정된 글자를 먼저 보낸다(한 메시지에 확정과 다음 조합이 함께 오는 입력기도 있다).
            if ((flags & NativeMethods.GcsResultStr) != 0 && Read(context, NativeMethods.GcsResultStr) is { Length: > 0 } done)
            {
                _send(done);
                if (_preview.IsOpen)
                {
                    _sent += done;
                    _sentAt = DateTime.UtcNow;
                }
            }

            Show((flags & NativeMethods.GcsCompStr) != 0 ? Read(context, NativeMethods.GcsCompStr) : "");
        }
        finally
        {
            NativeMethods.ImmReleaseContext(hwnd, context);
        }
    }

    private void Begin()
    {
        if (!_preview.IsOpen) _origin = null; // 지난번 자리에 그리지 않는다 — 커서를 다시 읽은 뒤에 보인다
        LocateCursor();
    }

    private void Show(string composing)
    {
        _composing = composing;
        Render();
        if (_composing.Length > 0) LocateCursor();
    }

    /// <summary>
    /// 화면 확인(<c>--compose</c>)용: 입력기 없이 조합 중인 글자를 띄운다 — 입력기가 조합을 시작해 이 글자를 알려 왔을 때와 같은 길
    /// (커서 읽기 → 자리·칸 너비 → 그리기)을 탄다. 입력기에서 글자를 받는 부분만 건너뛴다.
    /// </summary>
    internal void Simulate(string composing)
    {
        Begin();
        Show(composing);
    }

    /// <summary>조합 표시가 떠 있으면 그 내용과, 밑줄을 친 조합 글자의 네모(화면 픽셀). 화면 확인에서 그 너비를 잰다.</summary>
    internal (FrameworkElement Content, Rect Box)? Shown =>
        _preview is { IsOpen: true, Child: FrameworkElement content } && _composingBox.IsVisible
            ? (content, new Rect(_composingBox.PointToScreen(default), _composingBox.PointToScreen(new Point(_composingBox.ActualWidth, _composingBox.ActualHeight))))
            : null;

    private static string Read(nint context, int what)
    {
        int bytes = NativeMethods.ImmGetCompositionString(context, what, null, 0);
        if (bytes <= 0) return "";
        var buffer = new char[bytes / 2];
        bytes = NativeMethods.ImmGetCompositionString(context, what, buffer, bytes);
        return bytes > 0 ? new string(buffer, 0, bytes / 2) : "";
    }

    private static void Complete(nint hwnd)
    {
        nint context = NativeMethods.ImmGetContext(hwnd);
        if (context == 0) return;
        NativeMethods.ImmNotifyIME(context, NativeMethods.NiCompositionStr, NativeMethods.CpsComplete, 0);
        NativeMethods.ImmReleaseContext(hwnd, context);
    }

    // 커서 자리는 컨트롤이 알려 주지 않아 UI 자동화로 읽는다(백그라운드 스레드에서 — 자기 창을 UI 스레드에서 읽으면 멈출 수 있다).
    // 보여 줄 것이 있는 동안에는 되풀이해서 읽는다: 글자가 확정되면 프로그램이 그 글자를 그리며 커서를 옮기는데, 그것은 조금 뒤의 일이다.
    private void LocateCursor()
    {
        if (_locating || _window == 0) return;
        _locating = true;
        nint hwnd = _window;
        Task.Run(() => TerminalScreenReader.CursorRect(hwnd)).ContinueWith(task =>
        {
            _locating = false;
            if (task.Status != TaskStatus.RanToCompletion || task.Result is not { } read || _window == 0) return;
            Rect rect = SingleCell(read, hwnd, _columns());
            OnCursor(rect);
            PlaceImeWindows(hwnd, rect);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// 읽은 커서 네모를 한 칸짜리로 다듬는다. UI 자동화가 주는 것은 "커서가 놓인 글자"의 네모라서, 커서가 글의 끝(빈칸)이 아니라 글자 위에 있고
    /// 그 글자가 한글처럼 넓으면 두세 칸짜리가 온다 — claude 가 입력 자리에 흐린 추천 글을 띄워 둔 때가 그렇다(커서가 추천 글의 첫 글자 위에
    /// 있다). 그 너비를 한 칸으로 믿으면 조합 글자와 밑줄이 몇 배로 길게 그려진다(사용자가 겪음). 왼쪽·위·높이는 맞으므로 너비만 고친다:
    /// 한 칸의 너비 = 터미널 창의 너비 ÷ 열 수(칸은 정수 픽셀이고, 남는 폭은 한 칸보다 작다).
    /// </summary>
    internal static Rect SingleCell(Rect cursor, nint hwnd, int columns)
    {
        if (columns <= 0 || !NativeMethods.GetWindowRect(hwnd, out var window)) return cursor;
        int cell = (window.Right - window.Left) / columns;
        return cell > 0 ? new Rect(cursor.Left, cursor.Top, cell, cursor.Height) : cursor;
    }

    private void OnCursor(Rect cursor)
    {
        // 같은 줄에서 칸 단위로 오른쪽에 있으면 그만큼은 프로그램이 그린 것이다 — 보여 주던 확정 글자를 그만큼 내려놓는다.
        int cells = _origin is { } origin && Math.Abs(cursor.Top - origin.Top) < 0.5 && origin.Width > 0
            ? (int)Math.Round((cursor.Left - origin.Left) / origin.Width)
            : -1;
        if (_origin is null || cells < 0 || Math.Abs(_origin.Value.Left + (cells * _origin.Value.Width) - cursor.Left) > 0.5)
        {
            // 처음이거나, 줄이 바뀌었거나, 칸에 맞지 않게 옮겨 갔다 — 여기서 새로 시작한다.
            _origin = cursor;
            _skipCells = 0;
            _sent = "";
        }
        else if (cells != _skipCells)
        {
            _sent = DropCells(_sent, cells - _skipCells);
            _skipCells = cells;
        }
        else if (_sent.Length > 0 && DateTime.UtcNow - _sentAt > EchoTimeout)
        {
            _sent = "";
        }
        Render();
    }

    /// <summary>앞에서부터 이만큼의 칸을 차지하는 글자를 뺀다. 칸이 글자 경계에 맞지 않으면(프로그램이 다른 것을 그렸다) 다 버린다.</summary>
    private static string DropCells(string text, int cells)
    {
        if (cells <= 0) return "";
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        int index = 0;
        while (cells > 0 && elements.MoveNext())
        {
            string element = elements.GetTextElement();
            cells -= CellsOf(element);
            index += element.Length;
        }
        return cells == 0 ? text[index..] : "";
    }

    private void Render()
    {
        if (_sent.Length == 0 && _composing.Length == 0)
        {
            _cursorTimer.Stop();
            _preview.IsOpen = false;
            _skipCells = 0;
            return;
        }

        _cursorTimer.Start();
        if (_origin is not { } origin || !_owner.IsVisible || PresentationSource.FromVisual(_owner) is null) return;

        var dpi = VisualTreeHelper.GetDpi(_owner);
        double cellWidth = origin.Width / dpi.DpiScaleX, cellHeight = origin.Height / dpi.DpiScaleY;
        _gap.Width = _skipCells * cellWidth;
        _sentCells.Height = cellHeight;
        _composingBox.Height = cellHeight; // 밑줄이 칸의 맨 아랫줄에 온다
        Fill(_sentCells, _sent, cellWidth);
        Fill(_composingCells, _composing, cellWidth);
        _composingBox.Visibility = _composing.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        Point at = _owner.PointFromScreen(origin.TopLeft);
        _preview.HorizontalOffset = at.X;
        _preview.VerticalOffset = at.Y;
        _preview.IsOpen = true;

        // 프로그램이 이미 그린 칸은 창의 모양에서 잘라 낸다(오른쪽·아래는 넉넉히 — 내용이 늘면 창도 커진다).
        if (PresentationSource.FromVisual(_gap) is HwndSource popup)
        {
            int cut = (int)Math.Round(_skipCells * origin.Width);
            NativeMethods.SetWindowRgn(popup.Handle, cut > 0 ? NativeMethods.CreateRectRgn(cut, 0, short.MaxValue, short.MaxValue) : 0, true);
        }
    }

    // 글자마다 터미널의 칸 너비에 맞춰 놓는다(한글·한자는 두 칸). 글자를 이어 쓰면 글꼴의 너비대로 놓여 터미널의 칸과 어긋난다.
    private void Fill(StackPanel cells, string text, double cellWidth)
    {
        cells.Children.Clear();
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            cells.Children.Add(new TextBlock
            {
                Text = element,
                Width = CellsOf(element) * cellWidth,
                FontFamily = _font,
                FontSize = _fontSize,
                Foreground = _foreground,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
    }

    /// <summary>터미널에서 이 글자가 차지하는 칸 수: 한글·한자·가나·전각 문자·그림 문자는 둘, 나머지는 하나.</summary>
    private static int CellsOf(string element)
    {
        int code = char.ConvertToUtf32(element, 0);
        bool wide = code is (>= 0x1100 and <= 0x115F) or (>= 0x2E80 and <= 0xA4CF and not 0x303F) or (>= 0xAC00 and <= 0xD7A3)
            or (>= 0xF900 and <= 0xFAFF) or (>= 0xFE30 and <= 0xFE4F) or (>= 0xFF00 and <= 0xFF60) or (>= 0xFFE0 and <= 0xFFE6)
            or (>= 0x1F300 and <= 0x1FAFF) or (>= 0x20000 and <= 0x3FFFD);
        return wide ? 2 : 1;
    }

    private void Clear()
    {
        _sent = "";
        _composing = "";
        Render();
    }

    // 후보 목록(한자 변환·일본어·중국어)이 커서 아래에 뜨게 자리를 알려 준다.
    private static void PlaceImeWindows(nint hwnd, Rect cursor)
    {
        nint context = NativeMethods.ImmGetContext(hwnd);
        if (context == 0) return;

        NativeMethods.NativePoint point = new() { X = (int)cursor.Left, Y = (int)cursor.Bottom };
        NativeMethods.ScreenToClient(hwnd, ref point);
        NativeMethods.CompositionForm composition = new() { Style = NativeMethods.CfsPoint, Point = point };
        NativeMethods.ImmSetCompositionWindow(context, ref composition);
        NativeMethods.CandidateForm candidate = new() { Index = 0, Style = NativeMethods.CfsCandidatePos, Point = point };
        NativeMethods.ImmSetCandidateWindow(context, ref candidate);
        NativeMethods.ImmReleaseContext(hwnd, context);
    }

    /// <summary>이 창에 묶인 TSF 문서를 뗀다. 묶인 것이 있어서 뗐으면 true.</summary>
    private static bool DetachDocument(nint hwnd)
    {
        try
        {
            var manager = (IThreadManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ThreadManagerClass)!)!;
            int hr = manager.AssociateFocus(hwnd, 0, out nint previous);
            if (previous != 0) Marshal.Release(previous);
            return hr >= 0 && previous != 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException)
        {
            return false; // 입력기 서비스가 없는 환경
        }
    }

    // ITfThreadMgr. 쓰는 것은 AssociateFocus 하나지만, 그 자리에 닿으려면 앞의 메서드들을 순서대로 적어야 한다.
    [ComImport, Guid("AA80E801-2021-11D2-93E0-0060B067B86E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IThreadManager
    {
        [PreserveSig] int Activate(out uint clientId);
        [PreserveSig] int Deactivate();
        [PreserveSig] int CreateDocumentMgr(out nint documentManager);
        [PreserveSig] int EnumDocumentMgrs(out nint enumerator);
        [PreserveSig] int GetFocus(out nint documentManager);
        [PreserveSig] int SetFocus(nint documentManager);
        [PreserveSig] int AssociateFocus(nint window, nint documentManager, out nint previous);
    }
}

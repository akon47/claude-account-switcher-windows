using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>탭 끌기에서 화면 요소가 맡는 역할(<see cref="TabDrag.RoleProperty"/>).</summary>
public enum TabDragRole
{
    None,

    /// <summary>탭 머리 하나(DataContext = <see cref="TerminalSession"/>). 여기서 끌기가 시작된다.</summary>
    Tab,

    /// <summary>칸 전체(DataContext = <see cref="PaneGroup"/>).</summary>
    Pane,

    /// <summary>칸의 탭 줄. 여기에 놓으면 그 자리에 끼워 넣는다.</summary>
    Strip,

    /// <summary>칸의 본문(터미널). 가장자리에 놓으면 그쪽으로 칸을 나누고, 가운데에 놓으면 그 칸으로 옮긴다.</summary>
    Body,
}

/// <summary>
/// 탭을 끌어 옮긴다: 탭 줄 안에서 순서 바꾸기 · 다른 칸(다른 창 포함)의 탭 줄에 끼워 넣기 · 칸의 가장자리에 놓아 그쪽으로 나누기 ·
/// 칸 가운데에 놓아 그 칸으로 옮기기 · 창 밖에 놓아 새 창으로 떼어 내기. Esc 나 우클릭이면 그만둔다.
/// <para>
/// 자기 탭 줄 안에서는 탭이 마우스를 따라 움직이고, 지나친 옆 탭들이 미끄러져 자리를 내준다(<see cref="LiveReorder"/>) — 놓기 전에
/// 어디로 갈지가 그대로 보인다. 탭 줄을 벗어나면 탭들은 제자리로 돌아가고, 아래의 이름표와 놓을 자리 표시로 바뀐다.
/// </para>
/// <para>
/// OLE 끌어놓기를 쓰지 않고 마우스를 붙잡아(capture) 화면 좌표로 직접 본다 — 터미널은 자식 창이라 그 위에서는 WPF 가 마우스를
/// 받지 못하고, 놓을 자리 표시도 WPF 장식(adorner)으로는 터미널 위에 그릴 수 없다. 그래서 끄는 동안의 표시(따라다니는 탭 이름표와
/// 놓을 자리 표시)는 따로 띄운 투명한 창으로 그린다(클릭이 통과하고, 포커스를 가져가지 않는다).
/// </para>
/// </summary>
public static class TabDrag
{
    /// <summary>칸의 가장자리에서 이 비율 안쪽에 놓으면 그쪽으로 나눈다(나머지 가운데는 "그 칸으로 옮기기").</summary>
    private const double EdgeZone = 0.2;

    /// <summary>탭 줄 위아래로 이만큼(픽셀)은 탭 줄로 쳐 준다 — 얇은 줄을 정확히 맞추지 않아도 되게.</summary>
    private const int StripSlop = 6;

    public static readonly DependencyProperty RoleProperty = DependencyProperty.RegisterAttached(
        "Role", typeof(TabDragRole), typeof(TabDrag), new PropertyMetadata(TabDragRole.None, OnRoleChanged));

    public static TabDragRole GetRole(DependencyObject o) => (TabDragRole)o.GetValue(RoleProperty);

    public static void SetRole(DependencyObject o, TabDragRole value) => o.SetValue(RoleProperty, value);

    /// <summary>끌려서 떠 있는 탭인지(탭 머리에 붙는다) — 다른 탭 위를 지나가므로 바탕을 불투명하게 그린다.</summary>
    public static readonly DependencyProperty IsLiftedProperty = DependencyProperty.RegisterAttached(
        "IsLifted", typeof(bool), typeof(TabDrag), new PropertyMetadata(false));

    public static bool GetIsLifted(DependencyObject o) => (bool)o.GetValue(IsLiftedProperty);

    public static void SetIsLifted(DependencyObject o, bool value) => o.SetValue(IsLiftedProperty, value);

    private static readonly List<WeakReference<FrameworkElement>> Panes = [];

    private static FrameworkElement? _source;
    private static TerminalSession? _session;
    private static NativeMethods.NativePoint _pressedAt;
    private static bool _dragging;
    private static OverlayWindow? _ghost;
    private static OverlayWindow? _preview;
    private static DispatcherTimer? _watch;
    private static Drop? _drop;
    private static LiveReorder? _live;

    /// <summary>놓으면 일어날 일. <paramref name="Group"/> 이 null 이면 창 밖 = 새 창으로 떼어 내기.</summary>
    /// <param name="Line">놓을 자리 표시가 면이 아니라 선인지(다른 칸의 탭 줄에 끼워 넣을 때).</param>
    private sealed record Drop(PaneGroup? Group, int? Index, SplitSide? Side, Int32Rect Preview, bool Line = false);

    private static void OnRoleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        switch ((TabDragRole)e.NewValue)
        {
            case TabDragRole.Tab:
                element.PreviewMouseLeftButtonDown += OnTabPressed;
                element.PreviewMouseMove += OnTabMoved;
                element.PreviewMouseLeftButtonUp += OnTabReleased;
                element.PreviewMouseRightButtonDown += (_, _) => Cancel();
                element.LostMouseCapture += (_, _) => Cancel();
                break;
            case TabDragRole.Pane:
                Panes.RemoveAll(reference => !reference.TryGetTarget(out _));
                Panes.Add(new WeakReference<FrameworkElement>(element));
                break;
        }
    }

    private static void OnTabPressed(object sender, MouseButtonEventArgs e)
    {
        // 탭 안의 버튼(닫기)을 누른 것은 끌기가 아니다.
        if (sender is not FrameworkElement { DataContext: TerminalSession session } element) return;
        if (e.OriginalSource is DependencyObject origin && FindAncestor<ButtonBase>(origin) is not null) return;

        _source = element;
        _session = session;
        NativeMethods.GetCursorPos(out _pressedAt);
    }

    private static void OnTabMoved(object sender, MouseEventArgs e)
    {
        if (_source is null || _session is null || !ReferenceEquals(sender, _source)) return;
        if (e.LeftButton != MouseButtonState.Pressed) { Cancel(); return; }
        NativeMethods.GetCursorPos(out var cursor);

        if (!_dragging)
        {
            var dpi = VisualTreeHelper.GetDpi(_source);
            if (Math.Abs(cursor.X - _pressedAt.X) < SystemParameters.MinimumHorizontalDragDistance * dpi.DpiScaleX
                && Math.Abs(cursor.Y - _pressedAt.Y) < SystemParameters.MinimumVerticalDragDistance * dpi.DpiScaleY) return;
            // 마우스를 붙잡는 순간 WPF 가 마우스 이동을 한 번 더 일으켜 이 함수가 겹쳐 불린다 — 먼저 "끄는 중"으로 적어 두지 않으면
            // 안쪽 호출이 띄운 표시 창 위에 바깥 호출이 또 띄워, 앞의 것이 닫히지 않고 화면에 남는다(실제로 남았다).
            _dragging = true;
            if (!_source.CaptureMouse()) { Cancel(); return; }
            if (_source is null || _session is null) return; // 붙잡는 사이에 그만두었다
            OverlayWindow.CloseAll();
            _ghost = OverlayWindow.Ghost(_session.Profile.Name, _session.TabDetail);
            _preview = OverlayWindow.Preview();
            _live = LiveReorder.Begin(_source, _session, _pressedAt.X);
            StartWatching();
        }

        if ((NativeMethods.GetAsyncKeyState(NativeMethods.VkEscape) & 0x8000) != 0) { Cancel(); return; }

        // 자기 탭 줄 안: 탭이 마우스를 따라가고 옆 탭들이 자리를 내준다. 따로 띄운 이름표·놓을 자리 표시는 쓰지 않는다.
        if (_live is { } live && live.Holds(cursor))
        {
            live.Follow(cursor.X);
            _ghost?.MoveTo(-32000, -32000);
            _preview?.Hide();
            _drop = null;
            return;
        }
        _live?.LetGo(); // 탭 줄을 벗어났다 — 탭들은 제자리로

        _ghost?.MoveTo(cursor.X + 14, cursor.Y + 12);
        _drop = Resolve(cursor, _session, TopWindowAt(cursor));
        if (_drop is { Group: not null, Preview: { Width: > 0, Height: > 0 } rect }) _preview?.ShowAt(rect, _drop.Line);
        else _preview?.Hide();
    }

    private static void OnTabReleased(object sender, MouseButtonEventArgs e)
    {
        if (_dragging) e.Handled = true;
        Finish();
    }

    /// <summary>끌기를 끝낸다: 끌던 중이면 지금 마우스 자리에 놓는다.</summary>
    private static void Finish()
    {
        if (!_dragging || _session is not { } session)
        {
            Reset();
            return;
        }

        NativeMethods.GetCursorPos(out var cursor);
        var live = _live is { } reorder && reorder.Holds(cursor) ? reorder : null;
        if (live is not null) _live = null; // 아래 Reset 이 제자리로 돌려놓지 않게 — 놓은 자리로 옮긴다
        Reset();
        if (live is not null) live.Drop();
        else DropAt(session, cursor.X, cursor.Y);
    }

    // 끄는 동안 마우스 단추를 직접 지켜본다. 단추를 뗀 소식이 오지 않는 때가 있다(다른 프로그램이 마우스를 가져간 사이에 뗐을 때 등) —
    // 그대로 두면 끌기가 끝나지 않아 표시 창이 화면에 남는다.
    private static void StartWatching()
    {
        _watch ??= new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Input, (_, _) =>
        {
            int button = SystemParameters.SwapButtons ? NativeMethods.VkRButton : NativeMethods.VkLButton;
            if (!_dragging) _watch!.Stop();
            else if ((NativeMethods.GetAsyncKeyState(NativeMethods.VkEscape) & 0x8000) != 0) Cancel(); // 마우스가 멈춰 있으면 이동 소식이 없다
            else if ((NativeMethods.GetAsyncKeyState(button) & 0x8000) == 0) Finish();
        }, Application.Current.Dispatcher);
        _watch.Start();
    }

    /// <summary>
    /// 탭을 화면의 이 자리(픽셀)에 놓는다: 탭 줄이면 그 자리에 끼우고, 칸의 가장자리면 나누고, 가운데면 그 칸으로 옮기고,
    /// 앱의 창 밖이면 새 창으로 떼어 낸다. 마우스로 끌다 놓았을 때 부르고, 화면 확인(--screenshot --drop)도 같은 길로 부른다.
    /// 무슨 일이 일어났으면 true.
    /// </summary>
    /// <param name="window">화면 확인용: 그 자리의 맨 위 창을 찾는 대신 이 창이라고 친다(<paramref name="pretendTop"/> 과 함께. null = 창 밖).</param>
    public static bool DropAt(TerminalSession session, int screenX, int screenY, Window? window = null, bool pretendTop = false)
    {
        NativeMethods.NativePoint cursor = new() { X = screenX, Y = screenY };
        var drop = Resolve(cursor, session, pretendTop ? window : TopWindowAt(cursor));
        var workspace = Application.Current.Windows.OfType<Window>()
            .Select(w => w.DataContext).OfType<TerminalWindowViewModel>().FirstOrDefault()?.Workspace;
        if (drop is null || workspace is null) return false;

        if (drop.Group is null) return workspace.Detach(session, new Point(screenX, screenY)) is not null;
        if (drop.Side is { } side) return workspace.Split(session, drop.Group, side);
        workspace.Move(session, drop.Group, drop.Index);
        return true;
    }

    private static void Cancel()
    {
        if (_source is not null || _dragging) Reset();
    }

    private static void Reset()
    {
        var source = _source;
        _source = null;
        _session = null;
        _dragging = false;
        _drop = null;
        _live?.LetGo();
        _live = null;
        _watch?.Stop();
        _ghost = null;
        _preview = null;
        OverlayWindow.CloseAll(); // 변수에 든 것만이 아니라 띄운 것을 모두 — 어떤 길로 끝나든 남는 창이 없게
        if (source is { IsMouseCaptured: true }) source.ReleaseMouseCapture();
    }

    /// <summary>
    /// 화면의 이 자리에 놓으면 일어날 일. 앱의 창 위지만 칸이 아닌 곳(제목 표시줄·상태 막대)이거나 아무 일도 아닌 자리
    /// (자기 칸의 하나뿐인 탭을 그 칸에 놓기)면 null. 앱의 창 밖이면 떼어 내기.
    /// </summary>
    /// <summary>
    /// 화면의 그 자리에서 맨 위에 있는 대화 창(없으면 null). 다른 프로그램 창이 대화 창을 가리고 있으면 그 뒤의 칸에 놓이지 않게 한다.
    /// 끄는 동안 띄운 표시 창은 클릭이 통과하게 해 두어 여기에 잡히지 않는다.
    /// </summary>
    private static Window? TopWindowAt(NativeMethods.NativePoint cursor)
    {
        nint top = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(cursor), NativeMethods.GaRoot);
        return Application.Current.Windows.OfType<Window>()
            .FirstOrDefault(w => w.DataContext is TerminalWindowViewModel && new WindowInteropHelper(w).Handle == top);
    }

    private static Drop? Resolve(NativeMethods.NativePoint cursor, TerminalSession session, Window? window)
    {
        if (window is null) return new Drop(null, null, null, default);

        foreach (var reference in Panes)
        {
            if (!reference.TryGetTarget(out var pane) || !pane.IsVisible || pane.DataContext is not PaneGroup group) continue;
            if (!ReferenceEquals(Window.GetWindow(pane), window) || !Contains(ScreenRect(pane), cursor, 0)) continue;

            bool own = group.Tabs.Contains(session);
            if (FindRole(pane, TabDragRole.Strip) is { } strip && Contains(ScreenRect(strip), cursor, StripSlop))
            {
                var stripRect = ScreenRect(strip);
                var tabs = FindAllRoles(strip, TabDragRole.Tab).Select(ScreenRect).ToList();
                int index = tabs.Count(tab => cursor.X > tab.X + tab.Width / 2);
                // 자기 자리의 앞이나 뒤에 놓으면 순서가 그대로다 — 놓을 자리 표시를 그리지 않는다(끌기 시작하자마자 자기 탭의
                // 왼쪽·오른쪽으로 선이 오가서 옮겨지는 것처럼 보였다: 사용자 지적). 실제로 순서가 바뀌는 자리에서만 그린다.
                if (own && group.Tabs.IndexOf(session) is var at && (index == at || index == at + 1)) return null;
                int x = index == 0 ? (tabs.Count > 0 ? tabs[0].X : stripRect.X)
                    : tabs[index - 1].X + tabs[index - 1].Width;
                // 탭 사이에 서는 가는 선(탭 줄 위아래로 조금 들여서).
                return new Drop(group, index, null, new Int32Rect(x - 1, stripRect.Y + 5, 2, Math.Max(4, stripRect.Height - 7)), Line: true);
            }

            if (FindRole(pane, TabDragRole.Body) is not { } body) return null;
            var rect = ScreenRect(body);
            if (!Contains(rect, cursor, 0)) return null;
            double rx = (cursor.X - rect.X) / (double)Math.Max(1, rect.Width), ry = (cursor.Y - rect.Y) / (double)Math.Max(1, rect.Height);
            SplitSide? side = rx < EdgeZone ? SplitSide.Left : rx > 1 - EdgeZone ? SplitSide.Right
                : ry < EdgeZone ? SplitSide.Top : ry > 1 - EdgeZone ? SplitSide.Bottom : null;

            if (own && group.Tabs.Count == 1) return null; // 하나뿐인 탭을 자기 칸에 — 바뀔 것이 없다
            if (side is null) return own ? null : new Drop(group, null, null, rect);

            Int32Rect half = side switch
            {
                SplitSide.Left => new(rect.X, rect.Y, rect.Width / 2, rect.Height),
                SplitSide.Right => new(rect.X + rect.Width / 2, rect.Y, rect.Width - rect.Width / 2, rect.Height),
                SplitSide.Top => new(rect.X, rect.Y, rect.Width, rect.Height / 2),
                _ => new(rect.X, rect.Y + rect.Height / 2, rect.Width, rect.Height - rect.Height / 2),
            };
            return new Drop(group, null, side, half);
        }
        return null;
    }

    private static Int32Rect ScreenRect(FrameworkElement element)
    {
        if (PresentationSource.FromVisual(element) is null) return default;
        Point a = element.PointToScreen(new Point(0, 0)), b = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new Int32Rect((int)Math.Round(a.X), (int)Math.Round(a.Y), (int)Math.Round(b.X - a.X), (int)Math.Round(b.Y - a.Y));
    }

    private static bool Contains(Int32Rect rect, NativeMethods.NativePoint point, int slop) =>
        point.X >= rect.X && point.X < rect.X + rect.Width && point.Y >= rect.Y - slop && point.Y < rect.Y + rect.Height + slop;

    private static FrameworkElement? FindRole(DependencyObject root, TabDragRole role) => FindAllRoles(root, role).FirstOrDefault();

    private static IEnumerable<FrameworkElement> FindAllRoles(DependencyObject root, TabDragRole role)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && GetRole(element) == role) yield return element;
            // 칸 안에 다른 칸이 들어 있지는 않지만(칸은 잎이다), 역할이 붙은 요소 아래로는 더 찾지 않아도 된다.
            else foreach (var found in FindAllRoles(child, role)) yield return found;
        }
    }

    private static T? FindAncestor<T>(DependencyObject from) where T : DependencyObject
    {
        for (DependencyObject? current = from; current is not null;
             current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (current is T hit) return hit;
        }
        return null;
    }

    /// <summary>
    /// 끌기를 시작할 때 센 자리(끌리는 탭을 뺀 <paramref name="others"/> 가운데 몇째 앞인지)를 지금의 탭 줄에서 찾는다. 끄는 사이에 탭이
    /// 닫히거나 새로 열렸을 수 있으므로 번호가 아니라 그 자리의 이웃 탭으로 찾는다.
    /// </summary>
    public static int InsertAt(IList<TerminalSession> tabs, IReadOnlyList<TerminalSession> others, int slot)
    {
        foreach (var after in others.Skip(slot))
        {
            if (tabs.IndexOf(after) is var at and >= 0) return at;
        }
        foreach (var before in others.Take(slot).Reverse())
        {
            if (tabs.IndexOf(before) is var at and >= 0) return at + 1;
        }
        return tabs.Count;
    }

    /// <summary>
    /// 자기 탭 줄 안에서 끄는 동안: 끌리는 탭은 마우스를 따라 좌우로 움직이고(탭 줄 밖으로는 나가지 않는다), 그 탭의 가운데가 옆 탭의
    /// 가운데를 지나면 그 탭이 끌리는 탭의 폭만큼 미끄러져 자리를 내준다. 모델(탭의 순서)은 놓을 때 한 번만 바꾼다 — 끄는 동안에는
    /// 그리는 자리만 옮기므로(RenderTransform) 탭의 화면 요소가 다시 만들어지지 않고, 마우스를 붙잡은 것도 풀리지 않는다.
    /// </summary>
    private sealed class LiveReorder
    {
        private static readonly Duration Slide = TimeSpan.FromMilliseconds(170);

        /// <summary>탭 줄 위아래로 이만큼(픽셀)까지는 탭 줄 안으로 친다 — 옆으로 끌다 조금 오르내려도 튀어나가지 않게.</summary>
        private const int Band = 26;

        private readonly FrameworkElement _tab, _strip;
        private readonly ShrinkingTabPanel _panel;
        private readonly List<FrameworkElement> _items;
        private readonly double[] _left, _width, _shift;
        private readonly TerminalSession _session;
        private readonly PaneGroup _group;
        private readonly List<TerminalSession> _others;
        private readonly int _at, _pressedX;
        private readonly double _scale;
        private int _slot;
        private bool _active;

        private LiveReorder(FrameworkElement tab, FrameworkElement strip, ShrinkingTabPanel panel, List<FrameworkElement> items, int at,
            TerminalSession session, PaneGroup group, int pressedX)
        {
            (_tab, _strip, _panel, _items, _at, _session, _group, _pressedX) = (tab, strip, panel, items, at, session, group, pressedX);
            _left = [.. items.Select(item => LayoutInformation.GetLayoutSlot(item).X)];
            _width = [.. items.Select(item => LayoutInformation.GetLayoutSlot(item).Width)];
            _shift = new double[items.Count];
            _scale = VisualTreeHelper.GetDpi(tab).DpiScaleX;
            _slot = at;
            _others = [.. group.Tabs.Where(tab => !ReferenceEquals(tab, session))];
        }

        /// <summary>끌기를 시작한 탭으로 준비한다. 탭이 하나뿐이면(바꿀 순서가 없다) null.</summary>
        public static LiveReorder? Begin(FrameworkElement tab, TerminalSession session, int pressedX)
        {
            // 탭 머리 → 탭 줄 패널의 자식(탭 하나의 그릇) → 패널 → 탭 줄.
            DependencyObject? item = tab;
            while (item is not null && VisualTreeHelper.GetParent(item) is not ShrinkingTabPanel) item = VisualTreeHelper.GetParent(item);
            if (item is not FrameworkElement container || VisualTreeHelper.GetParent(container) is not ShrinkingTabPanel panel) return null;

            DependencyObject? up = panel;
            while (up is not null && !(up is FrameworkElement element && GetRole(element) == TabDragRole.Strip)) up = VisualTreeHelper.GetParent(up);
            if (up is not FrameworkElement { DataContext: PaneGroup group } strip) return null;

            var items = panel.Children.OfType<FrameworkElement>().ToList();
            int at = items.IndexOf(container);
            return at < 0 || items.Count < 2 ? null : new LiveReorder(tab, strip, panel, items, at, session, group, pressedX);
        }

        /// <summary>마우스가 아직 이 탭 줄에 있는지.</summary>
        public bool Holds(NativeMethods.NativePoint cursor) => Contains(ScreenRect(_strip), cursor, Band);

        /// <summary>마우스의 가로 자리(화면 픽셀)에 맞춰 탭들을 놓는다.</summary>
        public void Follow(int cursorX)
        {
            if (!_active)
            {
                _active = true;
                SetIsLifted(_tab, true);
                Panel.SetZIndex(_items[_at], 1);
            }

            // 끌리는 탭: 마우스가 간 만큼. 첫 탭의 왼쪽 끝과 마지막 탭의 오른쪽 끝 사이에서만.
            double moved = Math.Clamp((cursorX - _pressedX) / _scale, _left[0] - _left[_at], _left[^1] + _width[^1] - _width[_at] - _left[_at]);
            Shift(_at, moved, animate: false);

            // 옆 탭: 끌리는 탭의 가운데가 그 탭의 (원래) 가운데를 지났으면 끌리는 탭의 폭만큼 비켜 준다.
            double center = _left[_at] + _width[_at] / 2 + moved;
            int slot = _at;
            for (int i = 0; i < _items.Count; i++)
            {
                if (i == _at) continue;
                double middle = _left[i] + _width[i] / 2, want = 0;
                if (i < _at && center < middle) { want = _width[_at]; slot--; }
                else if (i > _at && center > middle) { want = -_width[_at]; slot++; }
                if (want == _shift[i]) continue;
                _shift[i] = want;
                Shift(i, want, animate: true);
            }
            _slot = slot;
        }

        /// <summary>탭 줄을 벗어났거나 그만뒀다: 탭들이 제자리로 미끄러져 돌아간다.</summary>
        public void LetGo()
        {
            if (!_active) return;
            _active = false;
            SetIsLifted(_tab, false);
            Panel.SetZIndex(_items[_at], 0);
            Array.Clear(_shift);
            for (int i = 0; i < _items.Count; i++) Shift(i, 0, animate: true);
        }

        /// <summary>놓았다: 지금 보이는 자리대로 순서를 바꾸고, 끌리던 탭은 놓인 데서 제자리로 미끄러져 들어간다.</summary>
        public void Drop()
        {
            double visual = _left[_at] + Offset(_items[_at]);
            SetIsLifted(_tab, false);
            for (int i = 0; i < _items.Count; i++)
            {
                Panel.SetZIndex(_items[i], 0);
                Shift(i, 0, animate: false); // 옆 탭들은 곧 배치가 그 자리에 놓는다(보이는 자리는 그대로다)
            }

            if (_slot != _at)
            {
                _group.Window.Workspace.Move(_session, _group, InsertAt(_group.Tabs, _others, _slot));
                _panel.UpdateLayout();
            }
            if (_panel.Children.OfType<FrameworkElement>().FirstOrDefault(item => ReferenceEquals(item.DataContext, _session)) is not { } landed) return;
            var transform = Transform(landed);
            transform.X = visual - LayoutInformation.GetLayoutSlot(landed).X;
            transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Slide) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        private static TranslateTransform Transform(FrameworkElement item)
        {
            if (item.RenderTransform is TranslateTransform { IsFrozen: false } existing) return existing;
            TranslateTransform created = new();
            item.RenderTransform = created;
            return created;
        }

        private static double Offset(FrameworkElement item) => item.RenderTransform is TranslateTransform transform ? transform.X : 0;

        private void Shift(int index, double x, bool animate)
        {
            var transform = Transform(_items[index]);
            if (animate)
            {
                transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, Slide) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                return;
            }
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            transform.X = x;
        }
    }

    /// <summary>
    /// 끄는 동안 띄우는 표시 창: 테두리 없이 투명하고, 늘 위에 있고, 클릭이 통과하며, 포커스를 가져가지 않는다.
    /// 자리와 크기는 화면 픽셀로 직접 준다(모니터마다 배율이 달라도 어긋나지 않게).
    /// </summary>
    private sealed class OverlayWindow : Window
    {
        private static readonly List<OverlayWindow> Open = [];

        /// <summary>띄워 둔 표시 창을 모두 닫는다.</summary>
        public static void CloseAll()
        {
            foreach (var window in Open.ToList()) window.Close();
            Open.Clear();
        }

        private OverlayWindow(UIElement content)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Manual;
            Width = 1;
            Height = 1;
            Left = -32000;
            Top = -32000;
            Content = content;
            Open.Add(this);
        }

        /// <summary>마우스를 따라다니는 탭 이름표.</summary>
        public static OverlayWindow Ghost(string name, string detail)
        {
            StackPanel line = new() { Orientation = Orientation.Horizontal };
            line.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
            line.Children.Add(new TextBlock { Text = detail, Margin = new Thickness(7, 0, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(0x9E, 0xA2, 0xAE)) });
            Border chip = new()
            {
                Child = line,
                Padding = new Thickness(11, 6, 11, 6),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x2D, 0x2D, 0x2E)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4)),
                BorderThickness = new Thickness(1),
            };
            OverlayWindow window = new(chip) { SizeToContent = SizeToContent.WidthAndHeight, FontFamily = new FontFamily("Segoe UI"), FontSize = 12 };
            window.Show();
            return window;
        }

        private static readonly Brush AreaFill = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x78, 0xD4));
        private static readonly Brush AreaEdge = new SolidColorBrush(Color.FromArgb(0xD0, 0x60, 0xCD, 0xFF));
        private static readonly Brush LineFill = new SolidColorBrush(Color.FromRgb(0x60, 0xCD, 0xFF));

        /// <summary>놓을 자리 표시: 칸을 나누거나 옮길 자리는 옅은 하늘색 면, 탭 사이에 끼울 자리는 가는 하늘색 선.</summary>
        public static OverlayWindow Preview() => new(new Border());

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            nint hwnd = new WindowInteropHelper(this).Handle;
            nint style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle,
                style | NativeMethods.WsExTransparent | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate);
        }

        public void MoveTo(int x, int y) =>
            NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, NativeMethods.HwndTopmost, x, y, 0, 0,
                NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);

        public void ShowAt(Int32Rect rect, bool line)
        {
            if (Content is Border mark)
            {
                (mark.Background, mark.BorderBrush) = (line ? LineFill : AreaFill, AreaEdge);
                (mark.BorderThickness, mark.CornerRadius) = (new Thickness(line ? 0 : 1), new CornerRadius(line ? 1 : 3));
            }
            if (!IsVisible) Show();
            NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, NativeMethods.HwndTopmost, rect.X, rect.Y, rect.Width, rect.Height,
                NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
        }
    }
}

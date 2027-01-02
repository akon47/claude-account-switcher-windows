using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 창의 입력칸(작업 패널)에 글을 쓰는 중인지. 그동안은 탭이 바뀌거나 창이 다시 앞으로 와도 터미널이 스스로 포커스를 가져가지 않는다 —
/// 가져가면 치던 글이 돌고 있는 대화에 들어간다. 사용자가 창의 다른 곳을 누르거나 단축키를 쓰면 쓰기를 마친 것으로 본다.
/// </summary>
internal sealed class TypingPlace
{
    private static readonly ConditionalWeakTable<Window, TypingPlace> Places = [];

    private readonly Window _window;
    private bool _left;

    private TypingPlace(Window window)
    {
        _window = window;
        window.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => { if (e.NewFocus is TextBoxBase) _left = false; }), handledEventsToo: true);
        window.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) => _left = !IsInBox(e.OriginalSource as DependencyObject)), handledEventsToo: true);
        window.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, e) => _left = IsCommand(e)), handledEventsToo: true);
    }

    /// <summary>이 창을 지켜본다(여러 번 불러도 한 번만).</summary>
    public static TypingPlace Of(Window window) => Places.GetValue(window, static w => new(w));

    public bool IsTyping => !_left && FocusManager.GetFocusedElement(_window) is TextBoxBase { IsVisible: true };

    private static bool IsInBox(DependencyObject? at)
    {
        for (; at is not null; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at)) if (at is TextBoxBase) return true;
        return false;
    }

    // 창의 단축키. 글을 고치는 키(복사 · 붙여넣기 · 낱말 옮기기 등)는 쓰는 일의 하나다.
    private static bool IsCommand(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is >= Key.F1 and <= Key.F12) return true;
        // Ctrl+Alt 는 AltGr 이다(독일어 자판의 @ 등) — 글을 치는 키다.
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) is ModifierKeys.None or (ModifierKeys.Control | ModifierKeys.Alt)) return false;
        return key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.A or Key.C or Key.V or Key.X or Key.Y or Key.Z
            or Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.Back or Key.Delete or Key.Insert);
    }
}

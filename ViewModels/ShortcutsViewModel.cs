using ClaudeAccountSwitcher.Localization;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>단축키 한 줄: 하는 일과 그 키들(여럿이면 "다음 · 이전"처럼 짝이다).</summary>
public sealed record ShortcutRow(string Text, params string[] Keys);

/// <summary>단축키 한 묶음(탭 · 화면 · 글과 링크).</summary>
public sealed record ShortcutGroup(string Title, params ShortcutRow[] Rows);

/// <summary>
/// 대화 창의 단축키 목록(F1). 메뉴에 적히지 않는 것(탭 넘기기 · 칸 옮기기 · 글자 크기 …)까지 한곳에서 본다.
/// 실제로 듣는 곳은 <c>Views/TerminalWindow.xaml</c> 의 InputBindings 와 <c>Controls/TerminalView</c> — 거기를 바꾸면 여기도 고친다.
/// </summary>
public sealed class ShortcutsViewModel
{
    private static LocalizationManager L => LocalizationManager.Instance;

    public IReadOnlyList<ShortcutGroup> Groups { get; } =
    [
        new(L["KeysTabs"],
            new(L["TermDuplicate"], "Ctrl+Shift+T"),
            new(L["TermCloseTab"], "Ctrl+Shift+W"),
            new(L["KeysReopen"], "Ctrl+Shift+Z"),
            new(L["KeysStepTab"], "Ctrl+Tab", "Ctrl+Shift+Tab"),
            new(L["KeysJumpTab"], "Ctrl+1 – 8", "Ctrl+9"),
            new(L["KeysNextWaiting"], "Ctrl+Shift+A"),
            new(L["CtxRename"], "F2")),
        new(L["KeysView"],
            new(L["KeysFullScreen"], "F11"),
            new(L["TermSplitRight"], "Ctrl+Shift+D"),
            new(L["TermSplitDown"], "Alt+Shift+D"),
            new(L["KeysStepPane"], "F6", "Shift+F6"),
            new(L["TermZoomPane"], "Ctrl+Shift+M"),
            new(L["KeysFontSize"], "Ctrl++", "Ctrl+−", "Ctrl+0")),
        new(L["KeysWork"],
            new(L["WorkNewTask"], "Ctrl+Shift+N"),
            new(L["KeysTasks"], "Ctrl+Shift+J"),
            new(L["KeysChanges"], "Ctrl+Shift+G"),
            new(L["KeysSendBox"], "Ctrl+Enter")),
        new(L["KeysText"],
            new(L["KeysFind"], "Ctrl+Shift+F"),
            new(L["KeysCopy"], "Ctrl+C"),
            new(L["KeysPaste"], "Ctrl+V"),
            new(L["KeysOpen"], L["KeysClick"])),
    ];
}

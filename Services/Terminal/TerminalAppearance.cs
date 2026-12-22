namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 터미널 글자 크기(모든 탭 공통). 대화 창에서 Ctrl + 휠 · Ctrl+= · Ctrl+- · Ctrl+0 으로 바꾸면 열려 있는 터미널이 모두 따라온다.
/// 값은 설정(<c>AppData.TerminalFontSize</c>)에 남는다.
/// </summary>
public static class TerminalAppearance
{
    public const short DefaultFontSize = 11;
    public const short MinFontSize = 7;
    public const short MaxFontSize = 28;

    private static short _fontSize = DefaultFontSize;

    /// <summary>글자 크기가 바뀌었다.</summary>
    public static event Action? Changed;

    public static short FontSize
    {
        get => _fontSize;
        set
        {
            short clamped = Math.Clamp(value, MinFontSize, MaxFontSize);
            if (clamped == _fontSize) return;
            _fontSize = clamped;
            Changed?.Invoke();
        }
    }
}

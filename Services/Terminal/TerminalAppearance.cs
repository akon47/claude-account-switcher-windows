using System.Globalization;
using System.Windows.Media;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 터미널 글자 크기와 글꼴(모든 탭 공통). 대화 창에서 Ctrl + 휠 · Ctrl+= · Ctrl+- · Ctrl+0 으로 크기를 바꾸거나 설정에서 글꼴을
/// 고르면 열려 있는 터미널이 모두 따라온다. 값은 설정(<c>AppData.TerminalFontSize</c> · <c>TerminalFontFamily</c>)에 남는다.
/// </summary>
public static class TerminalAppearance
{
    public const short DefaultFontSize = 11;
    public const short MinFontSize = 7;
    public const short MaxFontSize = 28;

    private static short _fontSize = DefaultFontSize;

    /// <summary>글자 크기나 글꼴이 바뀌었다.</summary>
    public static event Action? Changed;

    private static string? _fontFamily;

    private static readonly Lazy<HashSet<string>> Installed = new(() =>
        Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase));

    // 고르지 않았을 때: 이 PC 에 있는 것 가운데 터미널에 맞는 글꼴(Windows 11 에는 첫째가 들어 있다).
    private static readonly Lazy<string> DefaultFamily = new(() =>
        new[] { "Cascadia Mono", "Cascadia Code", "D2Coding", "Consolas" }.FirstOrDefault(Installed.Value.Contains) ?? "Consolas");

    /// <summary>사용자가 고른 글꼴(없으면 null = 자동). 이 PC 에 없는 글꼴이면 자동으로 돌아간다.</summary>
    public static string? FontFamily
    {
        get => _fontFamily;
        set
        {
            string? family = string.IsNullOrWhiteSpace(value) ? null : value;
            if (family == _fontFamily) return;
            _fontFamily = family;
            Changed?.Invoke();
        }
    }

    /// <summary>자동일 때 쓰는 글꼴의 이름.</summary>
    public static string DefaultFontFamily => DefaultFamily.Value;

    /// <summary>터미널에 실제로 넘기는 글꼴.</summary>
    public static string ResolvedFontFamily => _fontFamily is { } chosen && Installed.Value.Contains(chosen) ? chosen : DefaultFamily.Value;

    /// <summary>
    /// 이 PC 의 고정폭 글꼴들(이름순). 터미널은 글자를 칸에 맞춰 놓으므로 폭이 일정한 글꼴만 고르게 한다 — 좁은 글자와 넓은 글자의
    /// 폭이 같은 글꼴을 고정폭으로 본다. 글꼴이 많으면 시간이 걸리므로 백그라운드에서 부른다.
    /// </summary>
    public static IReadOnlyList<string> MonospaceFonts()
    {
        List<string> names = [];
        foreach (var family in Fonts.SystemFontFamilies)
        {
            try
            {
                if (!new Typeface(family, System.Windows.FontStyles.Normal, System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal)
                        .TryGetGlyphTypeface(out var glyphs)) continue;
                if (!glyphs.CharacterToGlyphMap.TryGetValue('i', out ushort narrow) || !glyphs.CharacterToGlyphMap.TryGetValue('W', out ushort wide)) continue;
                if (Math.Abs(glyphs.AdvanceWidths[narrow] - glyphs.AdvanceWidths[wide]) < 0.001) names.Add(family.Source);
            }
            catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or ArgumentException or UnauthorizedAccessException)
            {
                // 읽을 수 없는 글꼴 파일 — 건너뛴다
            }
        }
        names.Sort(StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true));
        return names;
    }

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

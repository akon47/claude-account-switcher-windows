using System.Text.RegularExpressions;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 작업 폴더(cwd)를 claude 의 <c>projects\&lt;enc&gt;</c> 폴더명으로 인코딩한다.
/// claude 는 cwd 의 영숫자([a-zA-Z0-9])가 아닌 모든 문자를 <c>-</c> 로 바꾼다(문자당 1개, 병합 없음).
/// 실제 폴더로 검증: <c>C:\Users\..\OneDrive\문서\..</c> → <c>C--Users-..-OneDrive----..</c>
/// (<c>\문서\</c> = 4문자 → <c>----</c>), <c>aurora_player_mobile</c> → <c>aurora-player-mobile</c>.
/// 다른 PC 로 옮겨 작업 폴더가 바뀌었을 때, 새 폴더 기준으로 대상 enc 폴더명을 다시 만들어 resume 가
/// 세션을 찾게 하려고 쓴다.
/// </summary>
public static partial class ProjectFolderEncoder
{
    // claude 는 200자를 넘는 이름을 200자로 자르고 "-<해시>"를 붙인다(경로 길이 제한 대비). 해시는 cwd 문자열의
    // 31 곱셈 해시(32비트)의 절댓값을 36진수로 쓴 것 — 긴 작업 폴더에서 claude 가 만든 폴더명과 같아야 resume 가 찾는다.
    private const int MaxLength = 200;

    public static string Encode(string cwd)
    {
        string s = NonAlphaNum().Replace(cwd, "-");
        if (s.Length <= MaxLength) return s;

        int h = 0;
        foreach (char c in cwd) h = unchecked((h * 31) + c);
        return s[..MaxLength] + "-" + ToBase36(Math.Abs((long)h));
    }

    /// <summary>이 작업 폴더의 대화가 이 projects 폴더에 놓이는지(드라이브 글자의 대소문자는 가리지 않는다).</summary>
    public static bool Matches(string cwd, string projectFolder) => string.Equals(Encode(cwd), projectFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// claude 가 만드는 projects 폴더 이름의 꼴인지(영숫자와 '-'. 예전 이름을 생각해 '_' 와 '.' 까지 받는다). 밖에서 온 이름(다른 PC 에서 가져온 번들 등)을 경로에 쓰기 전에 확인한다 —
    /// <c>..</c> 나 경로 구분자가 든 이름은 계정 폴더 밖을 가리킨다.
    /// </summary>
    public static bool IsFolderName([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? name) => name is { Length: > 0 and <= 255 } && SafeName().IsMatch(name) && name.Trim('.').Length == name.Length;

    /// <summary>claude 의 대화 ID 꼴(하이픈 넣은 GUID 36자)인지. 대화 ID 는 명령줄(--resume)과 파일 이름에 그대로 쓰인다.</summary>
    public static bool IsSessionId([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id) => id is { Length: 36 } && Guid.TryParseExact(id, "D", out _);

    private static string ToBase36(long value)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (value == 0) return "0";
        System.Text.StringBuilder sb = new();
        while (value > 0) { sb.Insert(0, digits[(int)(value % 36)]); value /= 36; }
        return sb.ToString();
    }

    [GeneratedRegex("[^a-zA-Z0-9]")]
    private static partial Regex NonAlphaNum();

    [GeneratedRegex("^[a-zA-Z0-9_.-]+$")]
    private static partial Regex SafeName();
}

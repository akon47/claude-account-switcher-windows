using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>터미널 화면의 글자에서 웹 주소를 찾고 연다.</summary>
public static partial class TerminalLinks
{
    // 공백·따옴표·꺾쇠, 그리고 화면 틀을 그리는 세로줄 글자에서 끊는다.
    [GeneratedRegex(@"https?://[^\s<>""'`│┃║|]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    /// <summary>
    /// 한 줄에서 <paramref name="index"/> 자리를 지나는 웹 주소. 없으면 null. 문장 끝에 붙은 마침표·쉼표와,
    /// 짝이 맞지 않는 닫는 괄호(주소를 괄호로 감싼 경우)는 주소에서 뗀다.
    /// </summary>
    public static string? UrlAt(string line, int index)
    {
        foreach (Match match in UrlRegex().Matches(line))
        {
            string url = TrimTrailing(match.Value);
            if (index >= match.Index && index < match.Index + url.Length) return url;
        }
        return null;
    }

    /// <summary>웹 주소(http/https)를 기본 브라우저로 연다. 다른 종류의 주소는 열지 않는다 — 화면의 글자는 믿을 수 없는 입력이다.</summary>
    public static bool Open(string url)
    {
        if (!IsWeb(url)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(new Uri(url).AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch { return false; } // 기본 브라우저가 없거나 실행 실패
    }

    /// <summary>앱이 여는 주소(http/https)인지.</summary>
    public static bool IsWeb(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary><c>file://</c> 주소가 가리키는 경로(이 PC 의 이름이 적혀 있으면 이 PC 의 경로로). 다른 종류의 주소면 null.</summary>
    public static string? FilePath(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile) return null;
        bool here = uri.Host.Length == 0 || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        return here ? Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/').Replace('/', '\\') : uri.LocalPath;
    }

    private static string TrimTrailing(string url)
    {
        int end = url.Length;
        while (end > 0)
        {
            char last = url[end - 1];
            if (last is '.' or ',' or ';' or ':' or '!' or '?' or '"' or '\'') end--;
            else if (last is ')' or ']' or '}' && !IsBalanced(url.AsSpan(0, end), last)) end--;
            else break;
        }
        return url[..end];
    }

    /// <summary>닫는 괄호가 주소 안에서 짝을 이루는지(위키 주소처럼 괄호가 주소의 일부인 경우를 지킨다).</summary>
    private static bool IsBalanced(ReadOnlySpan<char> url, char close)
    {
        char open = close switch { ')' => '(', ']' => '[', _ => '{' };
        int depth = 0;
        foreach (char c in url)
        {
            if (c == open) depth++;
            else if (c == close) depth--;
        }
        return depth >= 0;
    }
}

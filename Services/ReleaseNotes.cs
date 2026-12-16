using System.Text.RegularExpressions;
using ClaudeAccountSwitcher.Localization;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 릴리스 노트를 사용자가 읽기 좋은 글로 다듬습니다. CI 가 만든 노트는 커밋 메시지 목록이라
/// <c>- feat(client): … (28b5e04)</c> 처럼 개발용 표시가 붙어 있습니다. 표시를 떼고 "새로워진 점"과 "고친 점"으로 묶으며,
/// 쓰는 사람과 상관없는 항목(문서·빌드·테스트 등)은 뺍니다.
/// <para>Simple Remote Desktop · SimpleVPN · Claude Account Switcher 가 같은 규칙을 씁니다. 한쪽을 고치면 나머지도 맞춥니다.</para>
/// </summary>
public static class ReleaseNotes
{
    private static readonly Regex CommitLine = new(
        @"^(?<type>[a-z]+)(\([^)]*\))?!?:\s+(?<text>.+)$",
        RegexOptions.CultureInvariant);

    private static readonly Regex CommitHash = new(@"\s*\([0-9a-f]{7,40}\)$", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> InternalTypes = new(StringComparer.Ordinal)
    {
        "docs", "ci", "chore", "test", "build", "refactor",
    };

    /// <summary>노트를 화면에 보일 글로 바꿉니다.</summary>
    /// <param name="notes">릴리스 노트 원문 (마크다운)</param>
    /// <returns>다듬은 글. 보여 줄 것이 없으면 빈 글자</returns>
    public static string Format(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return string.Empty;
        }

        var added = new List<string>();
        var changed = new List<string>();
        var hidden = new List<string>();
        var plain = new List<string>();

        foreach (var raw in notes.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim().Replace("**", string.Empty);

            // 제목·비교 링크·파일 표는 창에 이미 있는 내용이거나 개발용이다.
            if (line.Length == 0 || line[0] is '#' or '|' || line.StartsWith("전체 변경", StringComparison.Ordinal)
                || line.StartsWith("Full Changelog", StringComparison.Ordinal))
            {
                continue;
            }

            if (!line.StartsWith("- ", StringComparison.Ordinal) && !line.StartsWith("* ", StringComparison.Ordinal))
            {
                plain.Add(line);
                continue;
            }

            var text = CommitHash.Replace(line[2..].Trim(), string.Empty);
            var match = CommitLine.Match(text);
            if (!match.Success)
            {
                plain.Add("• " + text);
                continue;
            }

            var type = match.Groups["type"].Value;
            var target = type == "feat" ? added : InternalTypes.Contains(type) ? hidden : changed;
            target.Add("• " + match.Groups["text"].Value);
        }

        var sections = new List<string>();
        if (plain.Count > 0)
        {
            sections.Add(string.Join(Environment.NewLine, plain));
        }

        if (added.Count > 0)
        {
            sections.Add(LocalizationManager.Instance["UpdNotesNew"] + Environment.NewLine + string.Join(Environment.NewLine, added));
        }

        if (changed.Count > 0)
        {
            sections.Add(LocalizationManager.Instance["UpdNotesFixed"] + Environment.NewLine + string.Join(Environment.NewLine, changed));
        }

        // 안쪽 변경뿐인 릴리스면 빈 칸 대신 그 내용이라도 보인다.
        if (sections.Count == 0 && hidden.Count > 0)
        {
            sections.Add(string.Join(Environment.NewLine, hidden));
        }

        return string.Join(Environment.NewLine + Environment.NewLine, sections);
    }
}

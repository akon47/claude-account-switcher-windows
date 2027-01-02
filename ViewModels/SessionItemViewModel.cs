using System.IO;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>세션 목록의 한 행(표시용). 원본 <see cref="SessionEntry"/> 를 감싼다.</summary>
public sealed class SessionItemViewModel
{
    public required SessionEntry Entry { get; init; }

    /// <summary>프로젝트 이름(작업 폴더의 마지막 구성요소). cwd 가 비면 인코딩된 폴더명으로 대체.</summary>
    public string Project => ProjectNameOf(Entry);

    /// <summary>전체 작업 폴더 경로(툴팁).</summary>
    public string Cwd => Entry.Cwd;

    /// <summary>Claude Code 가 붙인 세션 이름(ai-title). 없으면 빈 문자열.</summary>
    public string Name => Entry.Name ?? "";

    /// <summary>번들에 이 세션의 작업 폴더가 함께 담겨 있는지(가져오기 목록에서 📁 표시).</summary>
    public bool HasWorkdir => Entry.BundleWorkdirPath is not null;

    public string Preview => Entry.Preview ?? "";

    /// <summary>검색어가 이름·미리보기가 아니라 대화 내용에서 찾아졌을 때, 그 자리의 앞뒤 글. 아니면 null.</summary>
    public string? Snippet { get; set; }

    /// <summary>목록의 미리보기 칸: 내용에서 찾았으면 그 자리의 글, 아니면 대화의 미리보기.</summary>
    public string PreviewText => Snippet ?? Preview;

    public string ProfileName => Entry.ProfileName;

    /// <summary>여러 계정의 대화를 함께 보고 있어 어느 계정의 것인지 적는다.</summary>
    public bool ShowAccount { get; init; }

    /// <summary>상대 시각(방금/N분 전/N시간 전/N일 전) — 최근 대화 파악용.</summary>
    public string When => RelativeTime(Entry.LastModified);

    /// <summary>
    /// 이 세션이 있는 계정 폴더의 대화 보관 기간(일). null 이면 Claude Code 가 지우지 않는 곳(번들·백업)이라 만료 표시가 없다.
    /// </summary>
    public int? RetentionDays { get; init; }

    /// <summary>Claude Code 가 이 대화를 지우기까지 남은 날(보관 기간 − 마지막 사용 이후 경과, 올림). 만료 표시가 없으면 null.</summary>
    public int? DaysLeft => RetentionDays is int days
        ? Math.Max(0, (int)Math.Ceiling((SessionRetention.DeletesAt(Entry.LastModified, days) - DateTime.Now).TotalDays))
        : null;

    /// <summary>곧 지워진다(7일 이내) — 목록에서 주황 "N일 후 삭제" 로 알린다.</summary>
    public bool IsExpiringSoon => DaysLeft is <= ExpiringSoonDays;

    /// <summary>"3일 후 삭제" / "오늘 삭제" (곧 지워질 때만).</summary>
    public string ExpiryText => DaysLeft switch
    {
        null or > ExpiringSoonDays => "",
        0 => LocalizationManager.Instance["SessExpiresToday"],
        { } d => LocalizationManager.Instance.Tr("SessExpiresIn", d),
    };

    /// <summary>마지막 사용 칸의 툴팁: 정확한 시각 + (보관 기간이 있으면) 언제 지워지는지.</summary>
    public string WhenTip => RetentionDays is int days && SessionRetention.DeletesAt(Entry.LastModified, days) != DateTime.MaxValue
        ? LocalizationManager.Instance.Tr("SessWhenTip", Entry.LastModified.ToString("g"), SessionRetention.DeletesAt(Entry.LastModified, days).ToString("d"), days)
        : Entry.LastModified.ToString("g");

    private const int ExpiringSoonDays = 7;

    /// <summary>검색어 한 낱말이 이름·프로젝트·미리보기·작업 폴더 중 어디든 들어 있는지(대소문자 무시).</summary>
    public bool Matches(string word) =>
        Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)
        || Project.Contains(word, StringComparison.CurrentCultureIgnoreCase)
        || Preview.Contains(word, StringComparison.CurrentCultureIgnoreCase)
        || Cwd.Contains(word, StringComparison.CurrentCultureIgnoreCase)
        || (ShowAccount && ProfileName.Contains(word, StringComparison.CurrentCultureIgnoreCase));

    public static string ProjectNameOf(SessionEntry e) =>
        string.IsNullOrEmpty(e.Cwd)
            ? e.ProjectFolder
            : Path.GetFileName(e.Cwd.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : e.Cwd;

    public static string RelativeTime(DateTime at)
    {
        var span = DateTime.Now - at;
        var L = LocalizationManager.Instance;
        return span switch
        {
            { TotalMinutes: < 1 } => L["TimeJustNow"],
            { TotalHours: < 1 } => L.Tr("TimeMinutesAgo", (int)span.TotalMinutes),
            { TotalDays: < 1 } => L.Tr("TimeHoursAgo", (int)span.TotalHours),
            { TotalDays: < 30 } => L.Tr("TimeDaysAgo", (int)span.TotalDays),
            _ => at.ToString("yyyy-MM-dd"),
        };
    }
}

using System.IO;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 대화 기록 보관 기간. Claude Code 는 세션을 시작할 때마다 백그라운드에서 <c>cleanupPeriodDays</c>(기본 30일)보다 오래된
/// 대화(트랜스크립트·서브에이전트·되감기 기록·계획 등)를 지운다 — 사용자가 모르는 사이에 이어할 대화가 사라진다.
/// 앱에서 기간을 고르면 모든 설정 폴더(~/.claude + 각 프로필의 CLAUDE_CONFIG_DIR)의 settings.json 에 같은 값을 쓴다.
/// <para>
/// 규칙: 값이 있으면 앱이 이 설정의 주인이다(시작할 때·실행 직전에 다시 맞춘다). "Claude 기본값"(null)으로 되돌리면
/// 앱이 써 둔 값과 같은 것만 지우고, 사용자가 직접 넣은 다른 값은 건드리지 않는다. 그때 지우지 못한 폴더(파일이 잠김 · 지웠다 되돌린 계정)는
/// <see cref="AppData.RetentionCleanup"/> 에 남아 다음에 다시 지운다.
/// 0 은 Claude Code 가 거부하므로(예전엔 기록을 아예 안 남겼다) "계속 보관"은 문서가 권하는 큰 값(3650일)으로 쓴다.
/// 나이는 마지막으로 쓴 시각(파일 수정 시각) 기준이다.
/// </para>
/// </summary>
public static class SessionRetention
{
    public const string SettingKey = "cleanupPeriodDays";

    /// <summary>Claude Code 의 기본 보관 기간(설정이 없을 때).</summary>
    public const int ClaudeDefaultDays = 30;

    /// <summary>"계속 보관" 에 쓰는 값(약 10년).</summary>
    public const int KeepDays = 3650;

    /// <summary>설정 화면의 선택지. null = Claude 기본값(앱이 관리하지 않음).</summary>
    public static IReadOnlyList<int?> Choices { get; } = [null, 90, 180, 365, KeepDays];

    /// <summary>앱이 맞추는 설정 폴더 전부: plain `claude` 의 ~/.claude + 각 프로필 폴더.</summary>
    public static IEnumerable<string> ConfigDirs(IEnumerable<Profile> profiles) =>
        [AppPaths.ClaudeHome, .. profiles.Select(p => p.ConfigDir)];

    /// <summary>보관 기간을 바꾼다(파일에는 아직 쓰지 않는다 — 이어서 <see cref="Apply"/>). 지금까지의 값은 나중에 걷어 낼 수 있게 적어 둔다.</summary>
    public static void Change(AppData data, int? days)
    {
        int[] written = [.. data.RetentionCleanup?.Values ?? []];
        if (data.SessionRetentionDays is int previous && !written.Contains(previous)) written = [.. written, previous];
        data.RetentionCleanup = written.Length == 0 ? null : new RetentionCleanup { Values = written };
        data.SessionRetentionDays = days;
    }

    private static readonly Lock Gate = new();

    /// <summary>
    /// 모든 설정 폴더를 고른 보관 기간에 맞춘다. 맞추지 못한 폴더(settings.json 이 깨졌거나 쓸 수 없음)를 돌려준다. 겹쳐 불러도 차례로
    /// 돌고 저마다 지금 고른 값을 읽으므로, 연달아 바꿔도 마지막에 고른 값이 남는다.
    /// </summary>
    public static IReadOnlyList<string> Apply(IEnumerable<Profile> profiles, AppData data)
    {
        lock (Gate) return [.. ConfigDirs(profiles).Where(dir => !Ensure(dir, data))];
    }

    /// <summary>
    /// 설정 폴더 하나를 고른 보관 기간에 맞춘다(바뀐 게 없으면 쓰지 않는다). 맞춰졌으면 true. 폴더가 아직 없으면(로그인 전) 건너뛴다 —
    /// 만든 뒤 실행할 때 다시 맞춘다.
    /// </summary>
    public static bool Ensure(string configDir, AppData data)
    {
        if (!Directory.Exists(configDir)) return true;
        string path = ClaudeSettingsJson.PathIn(configDir);

        if (data.SessionRetentionDays is int days)
        {
            ClaudeSettingsJson.Update(path, root =>
            {
                if (ReadDays(root) == days) return false;
                root[SettingKey] = days;
                return true;
            });
            return ClaudeSettingsJson.ReadInt(path, SettingKey) == days;
        }

        // 폴더마다 한 번만 걷는다 — 그 뒤에 사용자가 직접 같은 값을 적었으면 그것은 사용자의 것이다.
        if (data.RetentionCleanup is not { } cleanup || cleanup.Done.Contains(configDir, StringComparer.OrdinalIgnoreCase)) return true;
        bool IsOurs(JsonObject root) => ReadDays(root) is int value && cleanup.Values.Contains(value);
        ClaudeSettingsJson.Update(path, root => IsOurs(root) && root.Remove(SettingKey));
        if (ClaudeSettingsJson.Read(path) is not { } now || IsOurs(now)) return false;
        lock (cleanup) cleanup.Done = [.. cleanup.Done, configDir];
        return true;
    }

    /// <summary>이 설정 폴더에서 실제로 적용되는 보관 기간(없거나 잘못된 값이면 Claude 기본값).</summary>
    public static int EffectiveDays(string configDir) =>
        ClaudeSettingsJson.ReadInt(ClaudeSettingsJson.PathIn(configDir), SettingKey) is int v and >= 1 ? v : ClaudeDefaultDays;

    /// <summary>
    /// 트랜스크립트 경로가 속한 설정 폴더(…\projects\&lt;enc&gt;\&lt;id&gt;.jsonl 의 두 단계 위). 형태가 다르면 null.
    /// </summary>
    public static string? ConfigDirOf(string transcriptPath)
    {
        string? projects = Path.GetDirectoryName(Path.GetDirectoryName(transcriptPath));
        return projects is not null && string.Equals(Path.GetFileName(projects), "projects", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(projects)
            : null;
    }

    /// <summary>마지막 사용 시각과 보관 기간으로 Claude Code 가 지울 시각. 달력에 담을 수 없을 만큼 먼 뒤면(직접 적은 아주 큰 값) <see cref="DateTime.MaxValue"/>.</summary>
    public static DateTime DeletesAt(DateTime lastModified, int days) =>
        days >= (DateTime.MaxValue - lastModified).TotalDays ? DateTime.MaxValue : lastModified.AddDays(days);

    /// <summary>모든 설정 폴더의 대화 수와 디스크 사용량(projects + file-history). 설정 화면 안내용 — 느릴 수 있어 백그라운드에서 부른다.</summary>
    public static (int Sessions, long Bytes) Measure(IEnumerable<Profile> profiles)
    {
        int sessions = 0;
        long bytes = 0;
        EnumerationOptions everything = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (string dir in ConfigDirs(profiles).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (string sub in (string[])["projects", "file-history"])
            {
                string root = Path.Combine(dir, sub);
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", everything))
                    {
                        bytes += f.Length;
                        if (sub == "projects" && f.Extension == ".jsonl" && f.Directory?.Parent?.Name == "projects"
                            && !f.Name.StartsWith("agent-", StringComparison.OrdinalIgnoreCase))
                            sessions++;
                    }
                }
                catch { /* 세는 사이에 폴더가 사라졌다 */ }
            }
        }
        return (sessions, bytes);
    }

    private static int? ReadDays(JsonObject root) =>
        root[SettingKey] is JsonValue v && v.TryGetValue(out int i) ? i
        : root[SettingKey] is JsonValue dv && dv.TryGetValue(out double dd) && dd == Math.Floor(dd) && dd is >= int.MinValue and <= int.MaxValue ? (int)dd
        : null;
}

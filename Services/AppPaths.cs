using System.IO;

namespace ClaudeAccountSwitcher.Services;

/// <summary>앱이 사용하는 모든 경로를 한곳에서 관리.</summary>
public static class AppPaths
{
    /// <summary>
    /// 화면 확인용(--screenshot) 실행: 실행 중인 앱과 같은 데이터를 읽기만 한다. 목록 저장과 토큰 갱신을 하지 않아
    /// 사용자의 계정 목록·로그인이 바뀌지 않는다.
    /// </summary>
    public static bool IsReadOnly { get; set; }

    /// <summary>
    /// 화면 확인·시험용: 사용자 홈(~/.claude 가 있는 곳)과 앱 데이터 폴더를 다른 곳으로 돌린다(--screenshot 의 --home / --data).
    /// 실제 계정 목록·로그인을 건드리지 않고 꾸며 놓은 폴더로 화면과 전환 동작을 확인할 수 있다. 평소에는 null.
    /// </summary>
    public static string? HomeOverride { get; set; }

    /// <inheritdoc cref="HomeOverride"/>
    public static string? DataOverride { get; set; }

    public static string UserHome =>
        HomeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>plain `claude` 명령이 사용하는 기본 설정 폴더(~/.claude).</summary>
    public static string ClaudeHome => Path.Combine(UserHome, ".claude");

    public static string ClaudeCredentials => Path.Combine(ClaudeHome, ".credentials.json");

    public static string AppDataDir => DataOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ClaudeAccountSwitcher");

    public static string ProfilesDir => Path.Combine(AppDataDir, "profiles");
    public static string BackupsDir => Path.Combine(AppDataDir, "backups");
    public static string DataFile => Path.Combine(AppDataDir, "profiles.json");

    public static void EnsureDirs()
    {
        Directory.CreateDirectory(AppDataDir);
        Directory.CreateDirectory(ProfilesDir);
        Directory.CreateDirectory(BackupsDir);
    }
}

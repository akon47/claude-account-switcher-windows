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

    /// <summary>앱 안 탭마다 claude 가 상태(모델·한도)를 적어 주는 파일을 두는 곳. 탭이 닫히면 지우고, 앱을 켤 때 주인 없는 것을 비운다.</summary>
    public static string TerminalStatusDir => Path.Combine(AppDataDir, "terminal", "status");

    /// <summary>탭에 붙여넣은 클립보드의 그림을 파일로 적어 두는 곳(하루 지나면 치운다).</summary>
    public static string PastedImagesDir => Path.Combine(AppDataDir, "terminal", "pasted");

    /// <summary>호스트가 쥐고 있는(앱이 꺼져도 도는) 탭을 적어 두는 곳. 앱을 켜면 여기를 보고 다시 붙는다.</summary>
    public static string TerminalRecordsDir => Path.Combine(AppDataDir, "terminal", "hosts");

    /// <summary>
    /// 열어 둔 대화 탭을 적어 두는 곳(탭마다 계정·폴더·대화 ID). PC 가 꺼져 탭이 사라져도 다음에 켤 때 여기를 보고 다시 연다.
    /// 호스트의 기록(<see cref="TerminalRecordsDir"/>)과 따로 둔다 — 그쪽은 프로그램이 끝나면 호스트가 지운다.
    /// </summary>
    public static string TerminalTabsDir => Path.Combine(AppDataDir, "terminal", "tabs");

    /// <summary>
    /// 터미널 호스트 실행 파일을 복사해 두고 띄우는 곳 — 설치 폴더 밖이어야 한다(설치 폴더에서 돌면 업데이트가 그 파일을 바꾸지 못한다).
    /// 실행 파일이라 로밍되는 %APPDATA% 가 아니라 %LOCALAPPDATA% 에 둔다.
    /// </summary>
    public static string TerminalHostDir => DataOverride is { } data
        ? Path.Combine(data, "terminal-host")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeAccountSwitcher", "terminal-host");

    /// <summary>
    /// 미리 받아 서명까지 확인해 둔 새 버전을 두는 곳(설치 파일 + 서명된 설명서). 다음에 앱이 켜질 때 여기 것을 다시 확인하고 설치한다.
    /// 실행 파일이라 로밍되는 %APPDATA% 가 아니라 %LOCALAPPDATA% 에 둔다.
    /// </summary>
    public static string StagedUpdateDir => DataOverride is { } data
        ? Path.Combine(data, "update")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeAccountSwitcher", "update");

    public static void EnsureDirs()
    {
        Directory.CreateDirectory(AppDataDir);
        Directory.CreateDirectory(ProfilesDir);
        Directory.CreateDirectory(BackupsDir);
    }
}

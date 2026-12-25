using System.IO;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// Windows 에 든 프로그램(cmd · PowerShell · 탐색기)의 전체 경로. 이름만으로 띄우면(<c>"powershell.exe"</c>) Windows 는 시스템 폴더보다
/// <b>지금의 작업 폴더를 먼저</b> 뒤진다 — 탐색기 메뉴로 뜬 앱의 작업 폴더는 사용자가 우클릭한 폴더라서, 내려받은 저장소에 같은 이름의
/// 파일이 들어 있으면 그것이 대신 실행된다. 그래서 늘 전체 경로로 띄운다(앱도 켜지자마자 작업 폴더를 설치 폴더로 옮긴다 — <c>App.OnStartup</c>).
/// </summary>
public static class SystemTools
{
    public static string Cmd { get; } = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    /// <summary>Windows PowerShell(5.1). 모든 Windows 에 있다.</summary>
    public static string PowerShell { get; } = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    public static string Explorer { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>그 실행 파일이 PowerShell 인지(예전 버전이 이름만 적어 둔 탭 기록도 알아본다).</summary>
    public static bool IsPowerShell(string fileName) =>
        string.Equals(Path.GetFileName(fileName), "powershell.exe", StringComparison.OrdinalIgnoreCase);
}

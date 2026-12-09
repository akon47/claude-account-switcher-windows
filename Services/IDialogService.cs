using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>스킵 권한 다이얼로그 결과. (취소하면 null 로 반환)</summary>
public sealed record SkipPermissionsResult(bool SkipPermissions, bool Remember);

/// <summary>
/// 진행률 다이얼로그에 보낼 한 번의 상태. <paramref name="Percent"/> 가 null 이면 끝을 모르는 작업(흐르는 막대),
/// <paramref name="Detail"/> 은 막대 아래 작은 글씨(예: "123 MB / 287 MB"), <paramref name="CanCancel"/> 이 false 면
/// 취소 버튼·Esc·창 닫기를 잠근다(끊으면 안 되는 단계).
/// </summary>
public sealed record ProgressReport(string Status, double? Percent = null, string? Detail = null, bool CanCancel = true);

/// <summary>세션 유지 방식 다이얼로그 결과. Schedule 이 null 이면 "항상" 모드. (취소하면 결과 자체가 null)</summary>
public sealed record KeepAliveSettingsResult(KeepAliveSchedule? Schedule);

/// <summary>테마가 적용된 다이얼로그를 띄우는 서비스. ViewModel은 WPF 창을 직접 참조하지 않는다.</summary>
public interface IDialogService
{
    /// <summary>텍스트 입력. 취소하면 null.</summary>
    string? ShowInput(string title, string message, string defaultValue = "");

    /// <summary>예/아니오 확인. 예면 true.</summary>
    bool Confirm(string title, string message);

    void ShowInfo(string title, string message);

    void ShowError(string message);

    /// <summary>--dangerously-skip-permissions 부여 여부를 묻는다. 취소하면 null.</summary>
    SkipPermissionsResult? AskSkipPermissions(string profileName);

    /// <summary>설정 창을 모달로 연다.</summary>
    void ShowSettings();

    /// <summary>프로필의 세션 유지 방식(항상 / 시간표)을 설정한다. 취소하면 null.</summary>
    KeepAliveSettingsResult? ShowKeepAliveSettings(Profile profile);

    /// <summary>계정별 세션 훑어보기 + 다른 계정으로 이어하기(resume) 창을 모달로 연다.</summary>
    void ShowSessionBrowser();

    /// <summary>저장 위치를 고른다(내보내기). 취소하면 null.</summary>
    string? ShowSaveFile(string title, string filter, string defaultFileName);

    /// <summary>열 파일을 고른다(가져오기). 취소하면 null.</summary>
    string? ShowOpenFile(string title, string filter);

    /// <summary>폴더를 고른다. 취소하면 null.</summary>
    string? PickFolder(string title, string? initialDir);

    /// <summary>
    /// 진행률 다이얼로그를 띄우고 <paramref name="work"/>(백그라운드 작업)를 실행한다.
    /// 완료하면 true, 사용자가 취소하면 false. 작업이 예외를 던지면 그대로 전파(호출부에서 처리).
    /// </summary>
    Task<bool> RunWithProgress(string title, string status, Func<IProgress<double>, CancellationToken, Task> work);

    /// <summary>
    /// <see cref="RunWithProgress"/> 와 같지만 작업이 문구·진행률·세부 문구·취소 가능 여부를 단계마다 바꿀 수 있다
    /// (<see cref="ProgressReport"/>). 완료하면 true, 사용자가 취소하면 false.
    /// </summary>
    /// <param name="canCancel">처음부터 취소를 받지 않을 작업이면 false(첫 보고가 오기 전에도 취소 버튼이 잠긴다).</param>
    Task<bool> RunWithReport(string title, string status, Func<IProgress<ProgressReport>, CancellationToken, Task> work, bool canCancel = true);
}

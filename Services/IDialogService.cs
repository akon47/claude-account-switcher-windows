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

/// <summary>세션 유지 방식 다이얼로그 결과. Enabled=false 면 끄기, Schedule 이 null 이면 "항상" 모드. (취소하면 결과 자체가 null)</summary>
public sealed record KeepAliveSettingsResult(bool Enabled, KeepAliveSchedule? Schedule);

/// <summary>API 키 계정 다이얼로그 결과: 계정 이름과 연결 정보. (취소하면 결과 자체가 null)</summary>
public sealed record ApiKeyAccountResult(string Name, ApiKeySettings Settings);

/// <summary><see cref="IDialogService.Choose"/> 에서 고른 것.</summary>
public enum DialogChoice { Cancel, Ok, Other }

/// <summary>테마가 적용된 다이얼로그를 띄우는 서비스. ViewModel은 WPF 창을 직접 참조하지 않는다.</summary>
public interface IDialogService
{
    /// <summary>텍스트 입력. 취소하면 null.</summary>
    string? ShowInput(string title, string message, string defaultValue = "", string hint = "");

    /// <summary>
    /// 확인 질문. 확인(<paramref name="okText"/>, 기본 "확인")이면 true. 버튼에는 "예/아니오" 대신 실제로 일어날 일을 적는다.
    /// 메시지의 첫 문단(빈 줄 앞)은 굵은 제목으로, 나머지는 흐린 본문으로 보인다.
    /// <paramref name="danger"/> 면 확인 버튼이 빨강이고 Enter 로는 눌리지 않는다(실수로 위험한 동작을 고르지 않게).
    /// </summary>
    bool Confirm(string title, string message, string? okText = null, string? cancelText = null, bool danger = false);

    /// <summary>
    /// 확인 질문인데 확인하는 길이 둘이다(예: [실행]과 [관리자 권한으로 실행]). Enter 는 <paramref name="okText"/> 쪽이다.
    /// <paramref name="otherText"/> 가 null 이면 그 버튼은 보이지 않는다.
    /// </summary>
    DialogChoice Choose(string title, string message, string okText, string? otherText);

    void ShowInfo(string title, string message);

    void ShowError(string message);

    /// <summary>--dangerously-skip-permissions 부여 여부를 묻는다. 취소하면 null.</summary>
    SkipPermissionsResult? AskSkipPermissions(string profileName);

    /// <summary>설정 창을 모달로 연다.</summary>
    void ShowSettings();

    /// <summary>앱 업데이트 창(확인 → 안내 → 받기 → 적용). 이미 떠 있으면 앞으로 가져온다.</summary>
    void ShowUpdate();

    /// <summary>프로필의 세션 유지 방식(항상 / 시간표)을 설정한다. 취소하면 null.</summary>
    KeepAliveSettingsResult? ShowKeepAliveSettings(Profile profile);

    /// <summary>
    /// API 키 계정의 키·주소·모델·이름을 입력받는다. <paramref name="existing"/> 을 주면 그 계정을 고친다
    /// (저장된 키는 다시 보여 주지 않고, 칸을 비워 두면 그대로 쓴다). 취소하면 null.
    /// </summary>
    ApiKeyAccountResult? ShowApiKeyAccount(Profile? existing = null);

    /// <summary>계정별 세션 훑어보기 + 다른 계정으로 이어하기(resume) 창을 모달로 연다.</summary>
    void ShowSessionBrowser();

    /// <summary>계정별 남은 한도의 추이 창을 연다. <paramref name="profile"/> 을 주면 그 계정부터 보여 준다.</summary>
    void ShowUsageHistory(Profile? profile = null);

    /// <summary>이 탭의 대화(명령 탭이면 화면과 지나간 출력)에서 글을 찾는 창을 연다.</summary>
    void ShowFind(Terminal.TerminalSession session);

    /// <summary>대화 창의 단축키 목록을 보인다.</summary>
    void ShowShortcuts();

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

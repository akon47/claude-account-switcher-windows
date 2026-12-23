using System.Collections.ObjectModel;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>화면 구석의 권한 확인 창: 기다리는 요청마다 [거절][허용][탭 열기].</summary>
public sealed partial class ApprovalViewModel(ApprovalService approvals)
{
    public ObservableCollection<ApprovalRequest> Requests => approvals.Requests;

    /// <summary>그 탭을 열어 달라(창은 App 이 가진다).</summary>
    public event Action<TerminalSession>? OpenTabRequested;

    [RelayCommand]
    private void Allow(ApprovalRequest request) => approvals.Answer(request, allow: true);

    [RelayCommand]
    private void Deny(ApprovalRequest request) => approvals.Answer(request, allow: false);

    /// <summary>답하지 않고 닫는다. 터미널의 확인 창은 남는다.</summary>
    [RelayCommand]
    private void Dismiss(ApprovalRequest request) => approvals.Dismiss(request);

    [RelayCommand]
    private void OpenTab(ApprovalRequest request)
    {
        approvals.Dismiss(request);
        OpenTabRequested?.Invoke(request.Session);
    }
}

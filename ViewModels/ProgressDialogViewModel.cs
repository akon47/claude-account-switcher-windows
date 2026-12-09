using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>다운로드·설치 등 진행률 표시 다이얼로그의 ViewModel. 끝을 모르는 단계는 흐르는 막대로 보여 준다.</summary>
public sealed partial class ProgressDialogViewModel : ObservableObject
{
    [ObservableProperty]
    private string _status = "";

    /// <summary>0~100 진행률.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private double _progress;

    /// <summary>진행률을 모르는 단계(흐르는 막대, 퍼센트 숨김).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private bool _isIndeterminate;

    /// <summary>막대 아래 작은 글씨(예: "123 MB / 287 MB"). 없으면 퍼센트만.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private string? _detail;

    /// <summary>지금 취소할 수 있는지. false 면 취소 버튼·Esc·창 닫기가 잠긴다(끊으면 안 되는 단계).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel = true;

    public string ProgressText => (IsIndeterminate, Detail) switch
    {
        (true, var d) => d ?? "",
        (false, { Length: > 0 } d) => $"{Progress:0}%  ·  {d}",
        _ => $"{Progress:0}%",
    };

    /// <summary>취소(취소 버튼·Esc·창 닫기)를 요청할 때 발생. 호출 측이 작업 토큰을 취소하도록 구독한다.</summary>
    public event Action? CancelRequested;

    /// <summary>작업이 보낸 상태를 화면에 옮긴다.</summary>
    public void Apply(ProgressReport report)
    {
        Status = report.Status;
        IsIndeterminate = report.Percent is null;
        Progress = report.Percent ?? 0;
        Detail = report.Detail;
        CanCancel = report.CanCancel;
    }

    /// <summary>
    /// 취소 버튼 + Esc + 창 닫힘(WindowClosingCommandBehavior)에서 호출된다.
    /// 취소할 수 없는 단계면 실행되지 않고, 창 닫기도 막힌다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => CancelRequested?.Invoke();
}

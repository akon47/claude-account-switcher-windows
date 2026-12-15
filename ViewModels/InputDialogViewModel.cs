using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>텍스트 입력 다이얼로그 ViewModel. 비어 있으면 확인을 누를 수 없다(빈 이름의 계정이 생기지 않게).</summary>
public sealed partial class InputDialogViewModel : ObservableObject
{
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _message = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    private string _input = "";

    /// <summary>입력칸 아래 작은 도움말(예: "나중에 F2로 바꿀 수 있어요"). 비어 있으면 숨긴다.</summary>
    [ObservableProperty] private string _hint = "";

    /// <summary>창의 DialogResult로 흘려보낼 값(DialogResultBehavior). 확인 시 true.</summary>
    [ObservableProperty] private bool? _dialogResult;

    private bool CanAccept() => !string.IsNullOrWhiteSpace(Input);

    [RelayCommand(CanExecute = nameof(CanAccept))]
    private void Accept() => DialogResult = true;
}

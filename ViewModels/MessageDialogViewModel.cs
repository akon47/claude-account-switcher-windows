using System.Windows;
using ClaudeAccountSwitcher.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

public enum MessageDialogKind { Info, Error, Question }

/// <summary>
/// 정보/오류/확인 메시지 다이얼로그 ViewModel. 메시지의 첫 문단(빈 줄 앞)은 굵은 제목, 나머지는 흐린 본문으로 나눠 보여 준다
/// — 무엇을 묻는지가 한눈에 들어오고 설명은 필요할 때만 읽게.
/// </summary>
public sealed partial class MessageDialogViewModel : ObservableObject
{
    private static LocalizationManager L => LocalizationManager.Instance;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(Body), nameof(HasBody))]
    private string _message = "";

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private MessageDialogKind _kind = MessageDialogKind.Info;

    /// <summary>창의 DialogResult로 흘려보낼 값(DialogResultBehavior). 확인/예 시 true.</summary>
    [ObservableProperty] private bool? _dialogResult;

    /// <summary>확인 버튼 문구(없으면 종류별 기본값). "예" 대신 실제 동작("삭제", "교체")을 적는다.</summary>
    public string? OkTextOverride { get; init; }

    public string? CancelTextOverride { get; init; }

    /// <summary>위험한 동작: 확인 버튼이 빨강이고 Enter 기본 버튼은 취소 쪽이 된다.</summary>
    public bool IsDanger { get; init; }

    public bool OkIsDefault => !IsDanger;

    /// <summary>버튼이 확인 하나뿐인 창(안내 · 오류)은 Esc 도 확인이다.</summary>
    public bool OkIsCancel => !ShowCancel;

    public string Heading => Split().Heading;

    public string Body => Split().Body;

    public bool HasBody => Body.Length > 0;

    public bool ShowCancel => Kind == MessageDialogKind.Question;
    public Visibility CancelVisibility => ShowCancel ? Visibility.Visible : Visibility.Collapsed;

    public string OkText => OkTextOverride ?? L[Kind == MessageDialogKind.Question ? "DlgConfirm" : "DlgOk"];

    public string CancelText => CancelTextOverride ?? L["DlgCancel"];

    [RelayCommand]
    private void Accept() => DialogResult = true;

    private (string Heading, string Body) Split()
    {
        string text = Message.Replace("\r\n", "\n").Trim();
        int i = text.IndexOf("\n\n", StringComparison.Ordinal);
        return i < 0 ? (text, "") : (text[..i].Trim(), text[(i + 2)..].Trim());
    }

    partial void OnKindChanged(MessageDialogKind value)
    {
        OnPropertyChanged(nameof(ShowCancel));
        OnPropertyChanged(nameof(CancelVisibility));
        OnPropertyChanged(nameof(OkText));
    }
}

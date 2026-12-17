using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>
/// API 키 계정 추가·수정 다이얼로그 VM. 꼭 필요한 건 키 하나뿐이고(주소·모델·이름은 비워 두면 기본값), 수정할 때는 저장된 키를
/// 다시 보여 주지 않는다 — 끝자리만 알려 주고, 칸을 비워 두면 그 키를 그대로 쓴다.
/// </summary>
public sealed partial class ApiKeyDialogViewModel : ObservableObject
{
    private static LocalizationManager L => LocalizationManager.Instance;

    // 수정 중인 계정의 지금 연결 정보(키 칸을 비워 두면 이 키를 그대로 쓴다). 새 계정이거나 키가 지워졌으면 null.
    private ApiKeySettings? _current;

    /// <summary>이미 있는 계정을 고치는 중인지(제목·버튼 문구가 달라진다).</summary>
    public bool IsEdit { get; private set; }

    public string Title => L[IsEdit ? "ApiDlgEditTitle" : "ApiDlgAddTitle"];

    public string AcceptText => L[IsEdit ? "ApiBtnSave" : "ApiBtnAdd"];

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    private string _key = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    [NotifyPropertyChangedFor(nameof(HasBaseUrlError), nameof(NamePlaceholder))]
    private string _baseUrl = "";

    [ObservableProperty]
    private string _model = "";

    /// <summary>키를 Authorization: Bearer 로 보낼지. 아래 세그먼트(API 키 | 인증 토큰)가 바인딩된다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHeaderKey), nameof(IsBearer), nameof(AuthDescription))]
    private bool _useBearer;

    public bool IsHeaderKey
    {
        get => !UseBearer;
        set { if (value) UseBearer = false; }
    }

    public bool IsBearer
    {
        get => UseBearer;
        set { if (value) UseBearer = true; }
    }

    public string AuthDescription => L[UseBearer ? "ApiAuthTokenDesc" : "ApiAuthKeyDesc"];

    /// <summary>이름 칸이 비었을 때 보이는 안내: 비워 두면 붙을 이름(연결 서버로 정한다).</summary>
    public string NamePlaceholder => L.Tr("ApiNamePlaceholder", SuggestedName);

    /// <summary>키 칸이 비었을 때 보이는 안내: 새 계정이면 키 모양, 수정이면 "지금 키(…ab12) 그대로".</summary>
    public string KeyPlaceholder => _current is { } c ? L.Tr("ApiKeyKeep", ApiKeyAccount.Hint(c.Key)) : "sk-ant-…";

    public string BaseUrlPlaceholder => "https://" + ApiKeyAccount.DefaultHost;

    /// <summary>주소를 적었는데 http(s) 주소가 아니다(칸 아래 빨간 안내, 저장 잠금).</summary>
    public bool HasBaseUrlError => !ApiKeyAccount.TryNormalizeBaseUrl(BaseUrl, out _);

    /// <summary>창의 DialogResult 로 흘려보낼 값(DialogResultBehavior). 확인 시 true.</summary>
    [ObservableProperty]
    private bool? _dialogResult;

    private string SuggestedName =>
        ApiKeyAccount.TryNormalizeBaseUrl(BaseUrl, out string? url) && !ApiKeyAccount.IsAnthropic(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.Host
            : L["ApiDefaultName"];

    /// <summary>수정할 계정의 값으로 채운다(키는 채우지 않는다).</summary>
    public void LoadFrom(Profile profile, ApiKeySettings? current)
    {
        IsEdit = true;
        _current = current;
        Name = profile.Name;
        BaseUrl = current?.BaseUrl ?? profile.ApiBaseUrl ?? "";
        Model = current?.Model ?? profile.ApiModel ?? "";
        UseBearer = current?.UseBearer ?? profile.ApiUsesBearer;
    }

    /// <summary>확인했을 때의 결과: 이름(비웠으면 제안 이름)과 연결 정보(키를 비웠으면 지금 키).</summary>
    public ApiKeyAccountResult Result
    {
        get
        {
            ApiKeyAccount.TryNormalizeBaseUrl(BaseUrl, out string? url);
            string key = Key.Trim() is { Length: > 0 } typed ? typed : _current?.Key ?? "";
            string? model = Model.Trim() is { Length: > 0 } m ? m : null;
            string name = Name.Trim() is { Length: > 0 } n ? n : SuggestedName;
            return new(name, new ApiKeySettings(key, UseBearer, url, model));
        }
    }

    // 키에는 공백이 없다 — 줄바꿈이 섞여 붙여 넣어지면(두 줄 복사) 그대로 저장하지 않는다.
    private bool CanAccept() =>
        !HasBaseUrlError && (Key.Trim() is { Length: > 0 } typed ? !typed.Any(char.IsWhiteSpace) : _current is not null);

    [RelayCommand(CanExecute = nameof(CanAccept))]
    private void Accept() => DialogResult = true;
}

using ClaudeAccountSwitcher.Controls;

namespace ClaudeAccountSwitcher.Views;

/// <summary>API 키 계정 추가·수정 다이얼로그(키 · 주소 · 모델 · 보내는 방식 · 이름). 로직은 ApiKeyDialogViewModel 에 있다.</summary>
public sealed partial class ApiKeyDialog : ThemedWindow
{
    public ApiKeyDialog() => InitializeComponent();
}

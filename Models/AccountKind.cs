namespace ClaudeAccountSwitcher.Models;

/// <summary>계정이 Claude Code 에 로그인하는 방법.</summary>
public enum AccountKind
{
    /// <summary>claude.ai 구독(Pro·Max·Ultra …) 로그인. 자격증명은 <c>.credentials.json</c>.</summary>
    Subscription,

    /// <summary>API 키(+연결 주소). 값은 계정 폴더 <c>settings.json</c> 의 <c>env</c> 에 둔다.</summary>
    ApiKey,
}

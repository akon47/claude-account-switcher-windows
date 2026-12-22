using System.Text;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>프로그램(claude)이 알려 주는 상태.</summary>
public enum ProgramState
{
    /// <summary>입력을 기다리며 쉬는 중.</summary>
    Idle,

    /// <summary>일하는 중.</summary>
    Working,

    /// <summary>맡은 일을 끝냈다.</summary>
    Done,

    /// <summary>사용자가 답해야 나아간다(권한 확인·질문·로그인).</summary>
    Blocked,

    /// <summary>오류로 멈췄다.</summary>
    Error,
}

/// <summary>
/// 프로그램 상태 보고 하나(OSC 7501). 본문은 <c>키=값</c> 을 <c>:</c> 로 이은 꼴이다 —
/// <c>state=blocked:kind=permission:app=claude-code:msg=&lt;base64&gt;</c>. <c>title</c> 과 <c>msg</c> 는 base64(UTF-8)로 온다.
/// </summary>
/// <param name="Kind">막힌 이유(permission / question / auth). 그 밖의 상태에서는 null.</param>
/// <param name="Message">프로그램이 덧붙인 한마디(권한을 묻는 도구 이름 등). 없으면 null.</param>
public sealed record ProgramStatus(ProgramState State, string? Kind, string? Message)
{
    /// <summary>막힌 까닭: 권한 확인을 기다린다.</summary>
    public const string Permission = "permission";

    /// <summary>막힌 까닭: 사용자에게 한 질문의 답을 기다린다.</summary>
    public const string Question = "question";

    /// <summary>보고 본문을 읽는다. 상태가 없거나 모르는 상태면 null(<c>state=clear</c> 는 쉬는 중으로 본다).</summary>
    public static ProgramStatus? Parse(string report)
    {
        string? state = null, kind = null, message = null;
        foreach (string field in report.Split(':'))
        {
            int equals = field.IndexOf('=');
            if (equals <= 0) continue;
            string value = field[(equals + 1)..];
            switch (field[..equals])
            {
                case "state": state = value; break;
                case "kind": kind = value; break;
                case "msg": message = Decode(value); break;
            }
        }

        ProgramState? parsed = state switch
        {
            "idle" or "clear" => ProgramState.Idle,
            "working" => ProgramState.Working,
            "done" => ProgramState.Done,
            "blocked" => ProgramState.Blocked,
            "error" => ProgramState.Error,
            _ => null,
        };
        return parsed is { } s ? new ProgramStatus(s, string.IsNullOrEmpty(kind) ? null : kind, string.IsNullOrWhiteSpace(message) ? null : message) : null;
    }

    private static string? Decode(string base64)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(base64)); }
        catch (FormatException) { return null; }
    }
}

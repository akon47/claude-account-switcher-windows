namespace ClaudeAccountSwitcher.Models;

/// <summary>
/// 대화 창 하나의 배치를 적어 둔 것(칸의 나무). 앱을 다시 켜서 호스트의 탭에 다시 붙었을 때 탭을 예전 칸에 되돌려 놓는 데 쓴다.
/// 탭 묶음이면 <see cref="Tabs"/> 만 있고, 나눈 칸이면 <see cref="SideBySide"/> · <see cref="First"/> · <see cref="Second"/> 가 있다.
/// </summary>
public sealed class PaneLayout
{
    /// <summary>나눈 칸이면 좌우(true)인지 상하(false)인지. 탭 묶음이면 null.</summary>
    public bool? SideBySide { get; set; }

    /// <summary>나눈 칸에서 첫째 칸이 차지하는 비율(0~1).</summary>
    public double Ratio { get; set; } = 0.5;

    public PaneLayout? First { get; set; }

    public PaneLayout? Second { get; set; }

    /// <summary>탭 묶음의 탭들(탭 Id, 왼쪽부터).</summary>
    public List<string>? Tabs { get; set; }

    /// <summary>그 묶음에서 보이던 탭.</summary>
    public string? Selected { get; set; }

    /// <summary>떼어 낸 창이면 그 창의 자리(나무의 뿌리에만 적는다). 대화 창의 자리는 <c>AppData.TerminalWindowPlacement</c> 에 있다.</summary>
    public WindowPlacement? Window { get; set; }
}

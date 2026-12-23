namespace ClaudeAccountSwitcher.Models;

/// <summary>
/// 떠 있는 작은 창의 자리 기억값. 화면 좌표가 아니라 "어느 모니터의 어느 구석에서 얼마나 떨어져 있는지"로 적는다 —
/// 해상도·배율·작업 표시줄이 바뀌어도 같은 구석에 붙어 있다. 그 모니터가 없으면 주 모니터의 같은 구석으로 간다.
/// </summary>
public sealed class FloatingPlacement
{
    /// <summary>모니터의 장치 이름(<c>\\.\DISPLAY1</c>). null 이면 주 모니터.</summary>
    public string? Monitor { get; set; }

    /// <summary>작업 영역의 오른쪽에 붙는지(아니면 왼쪽).</summary>
    public bool Right { get; set; } = true;

    /// <summary>작업 영역의 아래에 붙는지(아니면 위).</summary>
    public bool Bottom { get; set; } = true;

    /// <summary>붙은 쪽 가장자리에서 떨어진 거리(DIP).</summary>
    public double OffsetX { get; set; } = 16;

    public double OffsetY { get; set; } = 16;
}

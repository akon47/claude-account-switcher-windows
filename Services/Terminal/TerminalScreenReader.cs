using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 터미널 화면의 글자를 읽는다. 터미널 컨트롤은 화면 글자를 내주는 함수가 없지만(선택한 글만 준다), 화면 읽기 프로그램을 위한
/// UI 자동화(TextPattern)는 제공한다 — 그 길로 "이 자리의 줄"을 읽어 링크와 파일 경로를 찾는다.
/// <para>자기 창을 UI 스레드에서 자동화로 읽으면 서로 기다리다 멈출 수 있어, 반드시 백그라운드 스레드에서 부른다.</para>
/// </summary>
public static class TerminalScreenReader
{
    /// <summary>
    /// 화면 좌표의 줄 · 그 줄에서 그 자리 글자의 위치 · 바로 윗줄과 아랫줄(없으면 null). 줄을 넘겨 잘린 긴 경로를 이어 붙여 찾을 때 쓴다.
    /// </summary>
    public static (string Line, int Index, string? Previous, string? Next)? LinesAt(nint terminalHwnd, Point screenPoint)
    {
        try
        {
            if (TextOf(terminalHwnd) is not { } text) return null;
            var at = text.RangeFromPoint(screenPoint);
            var line = at.Clone();
            line.ExpandToEnclosingUnit(TextUnit.Line);
            var before = line.Clone();
            before.MoveEndpointByRange(TextPatternRangeEndpoint.End, at, TextPatternRangeEndpoint.Start);
            return (line.GetText(-1), before.GetText(-1).Length, Neighbor(line, -1), Neighbor(line, 1));
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }

        static string? Neighbor(TextPatternRange line, int step)
        {
            var other = line.Clone();
            if (other.Move(TextUnit.Line, step) != step) return null; // 화면의 첫 줄 · 마지막 줄
            other.ExpandToEnclosingUnit(TextUnit.Line);
            return other.GetText(-1);
        }
    }

    /// <summary>지금 보이는 화면의 글자(줄바꿈 포함). 읽지 못하면 null. 화면 확인(--screenshot)에서 쓴다.</summary>
    public static string? VisibleText(nint terminalHwnd)
    {
        try
        {
            return TextOf(terminalHwnd) is { } text ? string.Concat(text.GetVisibleRanges().Select(range => range.GetText(-1))) : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>
    /// 터미널 커서가 있는 칸(화면 픽셀). 읽지 못하면 null. 조합 중인 글자를 그 자리에 그리려고 읽는다.
    /// 선택한 글이 없을 때 "선택 범위"로 커서 자리의 빈 범위가 온다 — 글자 하나로 넓혀 그 칸의 네모를 얻는다.
    /// </summary>
    public static Rect? CursorRect(nint terminalHwnd)
    {
        try
        {
            if (TextOf(terminalHwnd)?.GetSelection() is not [var cursor, ..]) return null;
            var cell = cursor.Clone();
            cell.ExpandToEnclosingUnit(TextUnit.Character);
            return cell.GetBoundingRectangles() is [var rect, ..] && !rect.IsEmpty ? rect : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static TextPattern? TextOf(nint hwnd) =>
        AutomationElement.FromHandle(hwnd).TryGetCurrentPattern(TextPattern.Pattern, out object pattern) ? pattern as TextPattern : null;
}

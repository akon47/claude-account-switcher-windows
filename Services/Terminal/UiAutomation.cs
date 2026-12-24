using System.Runtime.InteropServices;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// Windows 의 UI 자동화를 COM 으로 직접 부른다(글자 읽기에 쓰는 것만).
/// <para>.NET 이 주는 <c>System.Windows.Automation</c> 은 Windows 11 21H2(22000)에서 범위를 <b>배열로</b> 주는 함수(<c>GetSelection</c> ·
/// <c>GetVisibleRanges</c>)가 망가진 범위를 준다 — 늘리거나 복사하면 "없는 요소" 오류, 글을 읽으면(<c>GetText</c>) 잡을 수 없는 메모리 접근
/// 오류로 앱이 통째로 꺼진다(win-ci 에서 확인, 2026-12-25). 같은 일을 COM 으로 하면 괜찮다.</para>
/// <para>인터페이스의 함수는 UIAutomationClient.h 의 <b>순서 그대로</b>여야 한다(이름이 아니라 자리로 부른다). 안 쓰는 자리는 <c>Skip…</c> 으로 채운다.</para>
/// </summary>
internal static class UiAutomation
{
    private const int TextPatternId = 10014;

    private static readonly Lazy<IUIAutomation> Client = new(() =>
        (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E"), throwOnError: true)!)!);

    /// <summary>창이 내놓는 글(TextPattern). 없으면 null. 백그라운드 스레드에서 부른다.</summary>
    public static IUIAutomationTextPattern? TextOf(nint hwnd) =>
        Client.Value.ElementFromHandle(hwnd)?.GetCurrentPattern(TextPatternId) as IUIAutomationTextPattern;

    /// <summary>읽는 동안 창이 사라지거나 바뀌면 나는 오류들 — "읽지 못했다"로 친다.</summary>
    public static bool IsUnavailable(Exception ex) =>
        ex is COMException or InvalidOperationException or ArgumentException or TimeoutException or InvalidCastException;
}

internal enum TextUnit { Character, Format, Word, Line, Paragraph, Page, Document }

internal enum TextEnd { Start, End }

[StructLayout(LayoutKind.Sequential)]
internal struct ScreenPoint
{
    public int X;
    public int Y;
}

[ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    void SkipCompareElements();
    void SkipCompareRuntimeIds();
    void SkipGetRootElement();
    IUIAutomationElement? ElementFromHandle(nint hwnd);
}

[ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void SkipSetFocus();
    void SkipGetRuntimeId();
    void SkipFindFirst();
    void SkipFindAll();
    void SkipFindFirstBuildCache();
    void SkipFindAllBuildCache();
    void SkipBuildUpdatedCache();
    void SkipGetCurrentPropertyValue();
    void SkipGetCurrentPropertyValueEx();
    void SkipGetCachedPropertyValue();
    void SkipGetCachedPropertyValueEx();
    void SkipGetCurrentPatternAs();
    void SkipGetCachedPatternAs();

    [return: MarshalAs(UnmanagedType.IUnknown)]
    object? GetCurrentPattern(int patternId);
}

[ComImport, Guid("32EBA289-3583-42C9-9C59-3B6D9A1E9B6A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextPattern
{
    IUIAutomationTextRange? RangeFromPoint(ScreenPoint point);
    void SkipRangeFromChild();
    IUIAutomationTextRangeArray? GetSelection();
    IUIAutomationTextRangeArray? GetVisibleRanges();
    IUIAutomationTextRange? GetDocumentRange();
}

[ComImport, Guid("CE4AE76A-E717-4C98-81EA-47371D028EB6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextRangeArray
{
    int GetLength();
    IUIAutomationTextRange GetElement(int index);
}

[ComImport, Guid("A543CC6A-F4AE-494B-8239-C814481187A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextRange
{
    IUIAutomationTextRange Clone();
    void SkipCompare();
    void SkipCompareEndpoints();
    void ExpandToEnclosingUnit(TextUnit unit);
    void SkipFindAttribute();
    IUIAutomationTextRange? FindText([MarshalAs(UnmanagedType.BStr)] string text, [MarshalAs(UnmanagedType.Bool)] bool backward, [MarshalAs(UnmanagedType.Bool)] bool ignoreCase);
    void SkipGetAttributeValue();

    /// <summary>왼쪽 · 위 · 너비 · 높이가 줄마다 이어진다(화면 픽셀). 보이지 않으면 비어 있다.</summary>
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)]
    double[]? GetBoundingRectangles();

    void SkipGetEnclosingElement();

    [return: MarshalAs(UnmanagedType.BStr)]
    string? GetText(int maxLength);

    int Move(TextUnit unit, int count);
    void SkipMoveEndpointByUnit();
    void MoveEndpointByRange(TextEnd end, IUIAutomationTextRange target, TextEnd targetEnd);
}

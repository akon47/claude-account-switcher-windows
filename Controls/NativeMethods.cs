using System.Runtime.InteropServices;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>앱이 쓰는 Win32/DWM 호출 모음(P/Invoke 는 여기 한곳에). 대부분 ThemedWindow 용.</summary>
internal static class NativeMethods
{
    public const nint HwndBroadcast = 0xFFFF;
    public const int WmSettingChange = 0x001A;
    public const int SmtoAbortIfHung = 0x0002;

    public const int WmNcHitTest = 0x0084;
    public const int WmNcLButtonDown = 0x00A1;
    public const int WmNcLButtonUp = 0x00A2;
    public const int WmNcMouseLeave = 0x02A2;
    public const int HtMaxButton = 9;

    public const int SmCxFrame = 32;
    public const int SmCyFrame = 33;
    public const int SmCxPaddedBorder = 92;

    public const int DwmwaUseImmersiveDarkMode = 20;
    public const int DwmwaWindowCornerPreference = 33;
    public const int DwmwaBorderColor = 34;
    public const int DwmwcpDoNotRound = 1;
    public const int DwmwcpRound = 2;
    public const int DwmwaTransitionsForceDisabled = 3;
    public const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

    public const int WmMouseWheel = 0x020A;
    public const int WmEnable = 0x000A;
    public const int MkControl = 0x0008;
    public const int VkEscape = 0x1B;
    public const int VkLButton = 0x01;
    public const int VkRButton = 0x02;
    public const int GaRoot = 2;
    public const int GwlExStyle = -20;
    public const int GwlStyle = -16;
    public const nint WsSysMenu = 0x00080000;
    public const uint SwpFrameChanged = 0x0020;
    public const int WsExTransparent = 0x00000020;
    public const int WsExToolWindow = 0x00000080;
    public const int WsExNoActivate = 0x08000000;
    public const uint SwpNoSize = 0x0001;
    public const uint SwpNoActivate = 0x0010;
    public const uint SwpShowWindow = 0x0040;
    public static readonly nint HwndTopmost = -1;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativePoint
    {
        public int X;
        public int Y;
    }

    // 탭 끌기: 마우스가 창 밖이나 터미널(자식 창) 위에 있어도 어디인지 알아야 해서 화면 좌표로 직접 본다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    public static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    public static extern nint GetAncestor(nint hwnd, int flags);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    public const int WmMouseActivate = 0x0021;
    public const int WmSetCursor = 0x0020;
    public const int WmMouseMove = 0x0200;
    public const int MkLButton = 0x0001;
    public const int HtClient = 1;
    public const int IdcHand = 32649;

    // 터미널에서 누를 수 있는 것(링크·경로) 위에 마우스가 있을 때 손 모양으로 바꾼다.
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")]
    public static extern nint LoadCursor(nint instance, nint name);

    [DllImport("user32.dll")]
    public static extern nint SetCursor(nint cursor);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(nint hwnd, int msg, nint wParam, nint lParam);
    public const int WmLButtonDown = 0x0201;
    public const int WmLButtonUp = 0x0202;
    public const int WmRButtonDown = 0x0204;

    /// <summary>두 번 누르기로 치는 시간(ms). 사용자가 Windows 설정에서 바꿀 수 있다.</summary>
    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    public const int AsfwAny = -1;

    /// <summary>다른 프로세스가 자기 창을 앞으로 가져오는 것을 허락한다(사용자가 방금 이 프로세스를 눌러 띄웠을 때만 통한다).</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AllowSetForegroundWindow(int processId);

    public const uint PwRenderFullContent = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // 창 하나를 그 내용(DirectX 로 그리는 자식 창 포함)까지 비트맵에 그린다 — 화면 확인(--screenshot)에서 터미널을 찍을 때만 쓴다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PrintWindow(nint hwnd, nint hdc, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(nint hwnd, out Rect rect);

    [DllImport("user32.dll")]
    public static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(nint hwnd, nint hdc);

    [DllImport("gdi32.dll")]
    public static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    public static extern nint CreateCompatibleBitmap(nint hdc, int width, int height);

    [DllImport("gdi32.dll")]
    public static extern nint SelectObject(nint hdc, nint obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(nint obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(nint hdc);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetricsForDpi(int index, uint dpi);

    // 터미널 탭의 입력기(IME) 처리: 조합 글자를 창 메시지로 받아 직접 그린다(TerminalInputMethod).
    // 절전 막기(SetThreadExecutionState): 부른 스레드에 걸리는 요청이라 걸고 푸는 일을 같은 스레드에서 한다.
    public const uint EsContinuous = 0x80000000;
    public const uint EsSystemRequired = 0x00000001;

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreateDirectory(string path, IntPtr securityAttributes);

    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint flags);

    // 작업 표시줄 단추 깜빡이기.
    public const uint FlashTray = 0x00000002;
    public const uint FlashUntilForeground = 0x0000000C;

    [StructLayout(LayoutKind.Sequential)]
    public struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FlashWindowEx(ref FlashInfo info);

    // 파일 끌어다 놓기(자식 창이 직접 받는 옛 방식).
    public const int WmDropFiles = 0x0233;

    [DllImport("shell32.dll")]
    public static extern void DragAcceptFiles(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern uint DragQueryFile(nint drop, uint index, [Out] char[]? buffer, uint size);

    [DllImport("shell32.dll")]
    public static extern void DragFinish(nint drop);

    [DllImport("user32.dll")]
    public static extern nint SendMessage(nint hwnd, int msg, nint wParam, nint lParam);

    public const int WmKeyDown = 0x0100;
    public const int WmSysKeyDown = 0x0104;
    public const int WmSetFocus = 0x0007;
    public const int WmKillFocus = 0x0008;
    public const int WmImeStartComposition = 0x010D;
    public const int WmImeEndComposition = 0x010E;
    public const int WmImeComposition = 0x010F;
    public const int WmImeSetContext = 0x0281;
    public const int GcsCompStr = 0x0008;
    public const int GcsResultStr = 0x0800;
    public const long IscShowUiCompositionWindow = 0x80000000;
    public const uint CfsPoint = 0x0002;
    public const uint CfsCandidatePos = 0x0040;
    public const uint NiCompositionStr = 0x0015;
    public const uint CpsComplete = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    public struct CompositionForm
    {
        public uint Style;
        public NativePoint Point;
        public Rect Area;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CandidateForm
    {
        public uint Index;
        public uint Style;
        public NativePoint Point;
        public Rect Area;
    }

    // WPF 가 가로채는 키(Tab·방향키)를 터미널의 창에 직접 넘길 때 쓴다(TerminalView.SendToTerminal).
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TranslateMessage(ref System.Windows.Interop.MSG message);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    public static extern nint DispatchMessage(ref System.Windows.Interop.MSG message);

    [DllImport("user32.dll")]
    public static extern nint SetFocus(nint hwnd);

    [DllImport("user32.dll")]
    public static extern nint GetFocus();

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    public static extern nint DefWindowProc(nint hwnd, int msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ScreenToClient(nint hwnd, ref NativePoint point);

    /// <summary>창의 보이는 모양을 정한다(영역은 창이 가져가므로 따로 지우지 않는다). 0 이면 원래 모양.</summary>
    [DllImport("user32.dll")]
    public static extern int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    public static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("imm32.dll")]
    public static extern nint ImmGetContext(nint hwnd);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ImmReleaseContext(nint hwnd, nint context);

    /// <summary>조합 중이거나 확정된 글자. 돌려주는 값과 <paramref name="bufferBytes"/> 는 바이트 수다(글자 수의 두 배).</summary>
    [DllImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW", CharSet = CharSet.Unicode)]
    public static extern int ImmGetCompositionString(nint context, int index, [Out] char[]? buffer, int bufferBytes);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ImmSetCompositionWindow(nint context, ref CompositionForm form);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ImmSetCandidateWindow(nint context, ref CandidateForm form);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ImmNotifyIME(nint context, uint action, uint index, uint value);

    [StructLayout(LayoutKind.Sequential)]
    public struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, byte[] input, int inputSize, nint output, int outputSize, out int returned, nint overlapped);

    /// <summary>지금 화면에 무언가를 띄워도 되는지. <see cref="QunsAcceptsNotifications"/> 가 아니면 전체 화면·발표·방해 금지 중이다.</summary>
    [DllImport("shell32.dll")]
    public static extern int SHQueryUserNotificationState(out int state);

    public const int QunsAcceptsNotifications = 5;
    public const int QunsBusy = 2;

    // 떠 있는 작은 창(FloatingWindow): 유리 배경 · 모니터의 작업 영역 · 크기가 바뀔 때 자리 맞추기.
    public const int DwmwaSystemBackdropType = 38;
    public const int DwmsbtTransientWindow = 3; // 아크릴(뒤가 흐리게 비친다)
    public const int WmWindowPosChanging = 0x0046;
    public const int WmDisplayChange = 0x007E;
    public const int WmNcActivate = 0x0086;
    public const int WmDpiChanged = 0x02E0;
    public const uint SwpNoMove = 0x0002;
    public const uint SwpNoZOrder = 0x0004;
    public const int MonitorDefaultToNearest = 2;
    public const int MonitorDefaultToPrimary = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPos
    {
        public nint Hwnd;
        public nint InsertAfter;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    [DllImport("dwmapi.dll")]
    public static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromPoint(NativePoint point, int flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromWindow(nint hwnd, int flags);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromRect(ref Rect rect, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowEnabled(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(nint hwnd);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint hwnd, out int processId);

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessBasicInformation
    {
        public nint ExitStatus, Peb, Affinity, Priority, Id, Parent;
    }

    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationProcess(nint process, int kind, out ProcessBasicInformation info, int size, out int written);

    public delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);

    /// <summary>모니터의 배율(96 = 100%). 종류 0 = 화면에 실제로 쓰이는 배율.</summary>
    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    // 화면에 실제로 보이는 모습 그대로 찍기(유리 배경은 창을 그려 달라는 방식으로는 찍히지 않는다 — 화면 확인에서만 쓴다).
    public const uint SrcCopy = 0x00CC0020;

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);

    /// <summary>
    /// Windows 가 끝날 때 이 프로세스에 알리는 차례(클수록 먼저, 기본 0x280). 탭의 프로그램보다 먼저 듣고 "지금 끝나는 탭은 사용자가
    /// 닫은 것이 아니다"를 적어 두려고 올린다.
    /// </summary>
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessShutdownParameters(uint level, uint flags);

    /// <summary>환경 변수 변경 알림(WM_SETTINGCHANGE "Environment") 등 브로드캐스트용. 응답 없는 창은 건너뛴다.</summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint SendMessageTimeout(nint hWnd, int msg, nint wParam, string lParam, int flags, int timeoutMs, out nint result);
}

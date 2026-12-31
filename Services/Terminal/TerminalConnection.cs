using System.Text;
using Microsoft.Terminal.Wpf;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 터미널 컨트롤과 가상 콘솔 사이의 연결. 지나간 출력을 모아 두었다가 컨트롤이 (다시) 붙으면 처음부터 다시 보여 주므로,
/// 창을 닫았다 다시 열어도 화면이 그대로다.
/// <para>
/// 출력(<see cref="Write"/>)은 프로그램의 출력을 읽는 스레드에서 곧바로 온다 — UI 스레드를 거치면 창이 다른 일(탭 줄 다시 그리기·
/// 애니메이션)을 하는 동안 밀려서, claude 의 움직이는 표시(일하는 중의 글자 색 흐름)가 뚝뚝 끊겨 보인다(사용자 지적).
/// 컨트롤은 출력을 어느 스레드에서 받아도 된다(안에서 잠근다). 그래서 지난 출력과 "붙어 있는지"는 잠금으로 지킨다.
/// 나머지(입력·크기)는 UI 스레드에서만 다룬다.
/// </para>
/// </summary>
public sealed class TerminalConnection : ITerminalConnection
{
    /// <summary>다시 그릴 때 보여 줄 출력의 최대 길이(글자). 넘으면 앞에서부터 버린다.</summary>
    private const int MaxHistoryLength = 2 * 1024 * 1024;

    /// <summary>지난 출력을 다시 그린 직후 이만큼은 컨트롤이 보내는 입력(옛 물음에 대한 답)을 버린다.</summary>
    private static readonly TimeSpan ReplayMute = TimeSpan.FromMilliseconds(300);

    private readonly Lock _gate = new();
    private readonly StringBuilder _history = new();
    private readonly TerminalModes _dropped = new(); // 잘라 버린 출력이 켜 둔 상태(대체 화면 · 마우스 · 키 방식) — 다시 그릴 때 먼저 켠다
    private DateTime _mutedUntil;
    private bool _started;

    public event EventHandler<TerminalOutputEventArgs>? TerminalOutput;

    /// <summary>사용자가 터미널에 입력했다(키 입력을 VT 시퀀스로 바꾼 글).</summary>
    public event Action<string>? InputReceived;

    /// <summary>터미널 크기가 바뀌었다(열, 행).</summary>
    public event Action<int, int>? Resized;

    public int Columns { get; private set; } = 120;

    public int Rows { get; private set; } = 30;

    /// <summary>컨트롤이 붙어 크기를 한 번이라도 알려 왔는지. 그 전에 프로그램을 띄우면 기본 크기로 그렸다가 다시 그리게 된다.</summary>
    public bool HasSize { get; private set; }

    /// <summary>출력을 더한다. 컨트롤이 붙어 있으면 바로 그린다.</summary>
    public void Write(string text)
    {
        if (text.Length == 0) return;

        lock (_gate)
        {
            _history.Append(text);
            if (_history.Length > MaxHistoryLength) TrimHistory();

            if (_started) TerminalOutput?.Invoke(this, new TerminalOutputEventArgs(text));
        }
    }

    // 되도록 줄이 바뀐 자리에서 자른다. VT 시퀀스 한가운데서는 자르지 않는다.
    private void TrimHistory()
    {
        int cut = _history.Length - (MaxHistoryLength * 3 / 4), at = 0;
        string text = _history.ToString();
        while (at < cut || _dropped.Unfinished > 0 || (at < cut + 4096 && text[at - 1] != '\n'))
        {
            if (at == text.Length) break;
            _dropped.Track(text[at++]);
        }
        _history.Remove(0, at);
    }

    /// <summary>
    /// 컨트롤에 출력을 그만 보낸다(지난 출력은 계속 모은다). 컨트롤을 놓기 직전에 부른다 — 돌아왔을 때는 다른 스레드에서 보내던
    /// 출력도 끝나 있어, 사라진 컨트롤로 출력이 가지 않는다. 컨트롤이 다시 붙으면 처음부터 다시 그린다.
    /// </summary>
    public void Suspend()
    {
        lock (_gate) _started = false;
    }

    /// <summary>사용자 입력처럼 프로그램에 보낸다(붙여넣기 등).</summary>
    public void SendInput(string data)
    {
        if (data.Length > 0) InputReceived?.Invoke(data);
    }

    void ITerminalConnection.Start()
    {
        lock (_gate)
        {
            _started = true;
            if (_history.Length == 0) return;
            MuteInput(ReplayMute);
            TerminalOutput?.Invoke(this, new TerminalOutputEventArgs(_dropped.Restore() + _history));
        }
    }

    // 터미널 컨트롤이 보내는 입력: 사용자의 타자와, 프로그램의 물음에 대한 터미널의 답. 지난 출력을 되살리는 동안에는
    // 그 속의 옛 물음에 터미널이 또 답하므로 받지 않는다(받으면 그 답이 엉뚱한 입력으로 프로그램에 들어간다).
    void ITerminalConnection.WriteInput(string data)
    {
        if (DateTime.UtcNow >= _mutedUntil) SendInput(data);
    }

    /// <summary>이 시간 동안 터미널 컨트롤이 보내는 입력을 버린다(지난 출력을 되살리는 동안).</summary>
    public void MuteInput(TimeSpan duration)
    {
        DateTime until = DateTime.UtcNow + duration;
        if (until > _mutedUntil) _mutedUntil = until;
    }

    void ITerminalConnection.Resize(uint rows, uint columns) => ReportSize((int)columns, (int)rows);

    /// <summary>
    /// 터미널의 크기(열, 행)를 알린다. 컨트롤은 크기가 "바뀔 때"만 알려 주므로, 이미 자리를 잡은 컨트롤에 연결을 붙였을 때는
    /// 화면 쪽이 지금 크기를 직접 알려야 한다(안 그러면 프로그램이 기본 크기로 돈다).
    /// </summary>
    public void ReportSize(int columns, int rows)
    {
        if (rows <= 0 || columns <= 0) return;
        bool first = !HasSize;
        HasSize = true;
        if (!first && rows == Rows && columns == Columns) return;

        Rows = rows;
        Columns = columns;
        Resized?.Invoke(Columns, Rows);
    }

    // 컨트롤이 떨어졌다. 다시 붙으면 기록부터 다시 보여 준다.
    void ITerminalConnection.Close() => Suspend();
}

using System.Text;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 지나간 출력이 켜 둔 터미널의 상태(대체 화면 · 키와 마우스 방식 · 묶음 붙여넣기 · 커서 숨김 · 창 제목)를 따라간다. 보관한 출력의 앞부분을
/// 잘라 버릴 때 그 속에서 켜진 상태까지 잃지 않게, 남은 출력 앞에 <see cref="Restore"/> 를 붙여 되살린다. 앱과 호스트가 이 파일을 함께 컴파일한다.
/// <para>글자 하나씩 받는다. 바이트로 받을 때는(호스트) 바이트마다 글자 하나로 넘기고, 되살리는 글도 그대로 바이트로 되돌린다(Latin-1).</para>
/// </summary>
public sealed class TerminalModes
{
    // 9001 = 키를 win32 방식으로 보내기: 프로그램이 아니라 가상 콘솔이 시작할 때 터미널에 요청한다. 빠지면 다시 붙은 터미널이
    // Esc 를 날것으로 보내 claude 가 받지 못한다. 대체 화면과 커서는 따로 다룬다.
    private static readonly int[] Restored = [9001, 1, 1000, 1002, 1003, 1004, 1005, 1006, 1015, 2004, 2026];

    private const int MaxSequenceLength = 1024;

    private enum State { Ground, Escape, Csi, Osc, OscEscape }

    private readonly HashSet<int> _modes = [];
    private readonly StringBuilder _sequence = new();
    private State _state;
    private bool _cursorHidden;
    private string? _title;

    public TerminalModes() { }

    /// <summary>지금 상태의 사본.</summary>
    public TerminalModes(TerminalModes other)
    {
        _modes.UnionWith(other._modes);
        _sequence.Append(other._sequence);
        (_state, _cursorHidden, _title, AlternateScreen, Unfinished) = (other._state, other._cursorHidden, other._title, other.AlternateScreen, other.Unfinished);
    }

    /// <summary>프로그램이 전체 화면(대체 화면)에 있는지.</summary>
    public bool AlternateScreen { get; private set; }

    /// <summary>아직 끝나지 않은 시퀀스의 길이(없으면 0) — 이만큼의 뒤에 다른 것을 끼워 넣으면 그 시퀀스가 깨진다.</summary>
    public int Unfinished { get; private set; }

    /// <summary>모드 켜고 끄기(CSI ? … h/l)와 창 제목(OSC 0/2)만 골라낸다.</summary>
    public void Track(char c)
    {
        switch (_state)
        {
            case State.Ground:
                if (c == '\u001b') _state = State.Escape;
                break;

            case State.Escape:
                Begin(c);
                break;

            case State.Csi:
                if (c is >= '@' and <= '~')
                {
                    EndCsi(c);
                    _state = State.Ground;
                }
                else if (_sequence.Length < MaxSequenceLength) _sequence.Append(c);
                break;

            case State.Osc:
                if (c == '\a')
                {
                    EndOsc();
                    _state = State.Ground;
                }
                else if (c == '\u001b') _state = State.OscEscape;
                else if (_sequence.Length < MaxSequenceLength) _sequence.Append(c);
                break;

            case State.OscEscape:
                EndOsc();
                Begin(c);
                if (_state != State.Ground) Unfinished = 1; // 이 OSC 는 여기서 끝났고, 새 시퀀스의 ESC 는 앞 글자다
                break;
        }
        Unfinished = _state == State.Ground ? 0 : Unfinished + 1;
    }

    private void Begin(char c)
    {
        _sequence.Clear();
        _state = c switch { '[' => State.Csi, ']' => State.Osc, _ => State.Ground };
    }

    /// <summary>새 터미널을 지금 상태로 만드는 출력. 켜 둔 것이 없으면 빈 글.</summary>
    public string Restore()
    {
        StringBuilder text = new();
        if (AlternateScreen) text.Append("\u001b[?1049h");
        foreach (int mode in Restored)
        {
            if (_modes.Contains(mode)) text.Append($"\u001b[?{mode}h");
        }
        if (_cursorHidden) text.Append("\u001b[?25l");
        if (_title is not null) text.Append($"\u001b]0;{_title}\a");
        return text.ToString();
    }

    private void EndCsi(char final)
    {
        if (final is not ('h' or 'l') || _sequence.Length < 2 || _sequence[0] != '?') return;
        bool on = final == 'h';
        foreach (string part in _sequence.ToString(1, _sequence.Length - 1).Split(';'))
        {
            if (!int.TryParse(part, out int mode)) continue;
            switch (mode)
            {
                case 47 or 1047 or 1049: AlternateScreen = on; break;
                case 25: _cursorHidden = !on; break;
                default:
                    if (on) _modes.Add(mode);
                    else _modes.Remove(mode);
                    break;
            }
        }
    }

    private void EndOsc()
    {
        if (_sequence.Length >= 2 && _sequence[0] is '0' or '2' && _sequence[1] == ';') _title = _sequence.ToString(2, _sequence.Length - 2);
    }
}

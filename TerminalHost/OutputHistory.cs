using System.Text;

namespace ClaudeAccountSwitcher.TerminalHost;

/// <summary>
/// 지나간 출력을 보관하고, 앱이 (다시) 붙었을 때 화면을 되살릴 수 있게 터미널의 상태를 따라간다.
/// <para>
/// 되살리기는 두 갈래다. 프로그램이 평소 화면(줄이 위로 밀려 올라가는 화면)에 있으면 보관한 출력을 그대로 다시 흘려보낸다 —
/// 지난 글이 스크롤 기록으로 돌아온다. 전체 화면(대체 화면 — claude 의 화면이 이것이다)에 있으면 보관한 출력은 같은 화면을 수없이
/// 다시 그린 것뿐이라 흘려보내지 않고, "대체 화면으로 들어가라"만 알린 뒤 앱이 크기를 살짝 바꿔 프로그램이 화면을 새로 그리게 한다.
/// 어느 쪽이든 끝에 지금 켜져 있는 모드(마우스 추적·묶음 붙여넣기·커서 숨김)와 창 제목을 다시 알린다 — 보관한 출력이 잘려
/// 그 모드를 켜던 대목이 없어졌어도 터미널이 지금 상태와 맞는다.
/// </para>
/// </summary>
internal sealed class OutputHistory(int capacity)
{
    /// <summary>앱이 붙을 때 다시 켜 줄 모드(DECSET). 대체 화면과 커서는 따로 다룬다.</summary>
    // 9001 = 키를 win32 방식으로 보내기: 프로그램이 아니라 가상 콘솔이 시작할 때 터미널에 요청한다. 빠지면 다시 붙은 터미널이
    // Esc 를 날것으로 보내 claude 가 받지 못한다.
    private static readonly int[] RestoredModes = [9001, 1, 1000, 1002, 1003, 1004, 1005, 1006, 1015, 2004, 2026];

    private const int MaxSequenceLength = 1024;

    private enum State { Ground, Escape, Csi, Osc, OscEscape }

    private readonly byte[] _buffer = new byte[capacity];
    private readonly HashSet<int> _modes = [];
    private readonly List<byte> _sequence = [];
    private int _start;
    private int _length;
    private State _state;
    private bool _cursorHidden;
    private byte[]? _title;

    /// <summary>프로그램이 전체 화면(대체 화면)에 있는지.</summary>
    public bool AlternateScreen { get; private set; }

    public void Append(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) Track(b);

        if (data.Length >= _buffer.Length) data = data[^_buffer.Length..];
        int overflow = _length + data.Length - _buffer.Length;
        if (overflow > 0)
        {
            _start = (_start + overflow) % _buffer.Length;
            _length -= overflow;
        }
        int end = (_start + _length) % _buffer.Length;
        int first = Math.Min(data.Length, _buffer.Length - end);
        data[..first].CopyTo(_buffer.AsSpan(end));
        data[first..].CopyTo(_buffer);
        _length += data.Length;
    }

    /// <summary>붙은 앱에 보낼 되살리기 출력.</summary>
    public byte[] Replay()
    {
        using MemoryStream replay = new();
        if (AlternateScreen)
        {
            replay.Write("\u001b[?1049h"u8);
        }
        else
        {
            // 잘린 자리가 시퀀스·글자 한가운데일 수 있다 → 첫 줄바꿈 뒤부터 보낸다.
            int skip = 0;
            if (_length == _buffer.Length)
            {
                while (skip < _length && _buffer[(_start + skip) % _buffer.Length] != (byte)'\n') skip++;
                skip = Math.Min(_length, skip + 1);
            }
            for (int i = skip; i < _length; i++) replay.WriteByte(_buffer[(_start + i) % _buffer.Length]);
        }

        foreach (int mode in RestoredModes)
        {
            if (_modes.Contains(mode)) replay.Write(Encoding.ASCII.GetBytes($"\u001b[?{mode}h"));
        }
        if (_cursorHidden) replay.Write("\u001b[?25l"u8);
        if (_title is not null)
        {
            replay.Write("\u001b]0;"u8);
            replay.Write(_title);
            replay.WriteByte(0x07);
        }
        return replay.ToArray();
    }

    // 출력 바이트를 하나씩 보며 모드 켜고 끄기(CSI ? … h/l)와 창 제목(OSC 0/2)만 골라낸다. UTF-8 의 뒤따르는 바이트는
    // 0x80 이상이라 제어 바이트(ESC, BEL)와 겹치지 않는다.
    private void Track(byte b)
    {
        switch (_state)
        {
            case State.Ground:
                if (b == 0x1B) _state = State.Escape;
                break;

            case State.Escape:
                _sequence.Clear();
                _state = b switch { (byte)'[' => State.Csi, (byte)']' => State.Osc, _ => State.Ground };
                break;

            case State.Csi:
                if (b is >= 0x40 and <= 0x7E)
                {
                    EndCsi(b);
                    _state = State.Ground;
                }
                else if (_sequence.Count < MaxSequenceLength) _sequence.Add(b);
                break;

            case State.Osc:
                if (b == 0x07)
                {
                    EndOsc();
                    _state = State.Ground;
                }
                else if (b == 0x1B) _state = State.OscEscape;
                else if (_sequence.Count < MaxSequenceLength) _sequence.Add(b);
                break;

            case State.OscEscape:
                EndOsc();
                _sequence.Clear();
                _state = b switch { (byte)'[' => State.Csi, (byte)']' => State.Osc, _ => State.Ground };
                break;
        }
    }

    private void EndCsi(byte final)
    {
        if (final is not ((byte)'h' or (byte)'l') || _sequence.Count < 2 || _sequence[0] != (byte)'?') return;
        bool on = final == (byte)'h';
        foreach (string part in Encoding.ASCII.GetString(_sequence.ToArray(), 1, _sequence.Count - 1).Split(';'))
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
        if (_sequence.Count >= 2 && _sequence[0] is (byte)'0' or (byte)'2' && _sequence[1] == (byte)';')
            _title = _sequence.Skip(2).ToArray();
    }
}

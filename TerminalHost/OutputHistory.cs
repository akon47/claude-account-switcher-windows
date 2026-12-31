using System.IO;
using System.Text;
using ClaudeAccountSwitcher.Services.Terminal;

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
    private readonly byte[] _buffer = new byte[capacity];
    private readonly TerminalModes _now = new();
    private readonly TerminalModes _dropped = new(); // 보관한 출력이 시작하는 자리의 상태(잘려 나간 출력이 켜 둔 것)
    private int _start;
    private int _length;

    /// <summary>프로그램이 전체 화면(대체 화면)에 있는지.</summary>
    public bool AlternateScreen => _now.AlternateScreen;

    // 바이트를 글자 하나로 넘긴다. UTF-8 의 뒤따르는 바이트는 0x80 이상이라 제어 바이트(ESC, BEL)와 겹치지 않는다.
    public void Append(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) _now.Track((char)b);

        ReadOnlySpan<byte> kept = data.Length > _buffer.Length ? data[^_buffer.Length..] : data;
        int overflow = _length + kept.Length - _buffer.Length;
        if (overflow > 0)
        {
            for (int i = 0; i < overflow; i++) _dropped.Track((char)At(i));
            foreach (byte b in data[..^kept.Length]) _dropped.Track((char)b);
            _start = (_start + overflow) % _buffer.Length;
            _length -= overflow;
        }
        int end = (_start + _length) % _buffer.Length;
        int first = Math.Min(kept.Length, _buffer.Length - end);
        kept[..first].CopyTo(_buffer.AsSpan(end));
        kept[first..].CopyTo(_buffer);
        _length += kept.Length;
    }

    private byte At(int index) => _buffer[(_start + index) % _buffer.Length];

    /// <summary>붙은 앱에 보낼 되살리기 출력.</summary>
    public byte[] Replay()
    {
        using MemoryStream replay = new();
        int tail = _length - Math.Min(_length, _now.Unfinished); // 끝에 걸린 반쪽 시퀀스는 맨 뒤에 둔다 — 그 뒤의 출력이 이어진다
        if (!_now.AlternateScreen)
        {
            int skip = 0;
            if (_length == _buffer.Length)
            {
                // 잘린 자리가 시퀀스·글자 한가운데일 수 있다 → 첫 줄바꿈 뒤부터 보내고, 그 앞에서 켜진 상태를 먼저 알린다.
                TerminalModes before = new(_dropped);
                while (skip < tail)
                {
                    byte b = At(skip++);
                    before.Track((char)b);
                    if (b == (byte)'\n' && before.Unfinished == 0) break;
                }
                replay.Write(Encoding.Latin1.GetBytes(before.Restore()));
            }
            for (int i = skip; i < tail; i++) replay.WriteByte(At(i));
        }
        replay.Write(Encoding.Latin1.GetBytes(_now.Restore()));
        for (int i = tail; i < _length; i++) replay.WriteByte(At(i));
        return replay.ToArray();
    }
}

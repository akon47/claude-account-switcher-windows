using System.Text;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 터미널 출력에서 앱이 알아야 하는 것만 골라낸다. 화면 그리기는 터미널 컨트롤이 하고, 여기는 그 옆에서 같은 출력을 훑는다:
/// <list type="bullet">
/// <item>프로그램이 정한 창 제목(OSC 0/2) — claude 는 대화 주제를 제목으로 둔다.</item>
/// <item>묶음 붙여넣기 모드(DECSET 2004) — 켜져 있으면 붙여넣은 글을 표식으로 감싸 보내야 줄바꿈이 "실행"으로 읽히지 않는다.</item>
/// <item>마우스 추적 모드(DECSET 1000/1002/1003) — 켜져 있으면 클릭은 프로그램의 것이라 앱이 가로채지 않는다.</item>
/// <item>하이퍼링크(OSC 8) — 화면에는 글자만 보이고 주소는 출력에만 있다. 그려진 줄과 주소를 기억해 두었다가 클릭할 때 찾는다(<see cref="HyperlinkMap"/>).</item>
/// <item>프로그램 상태(OSC 7501) — claude 가 "일하는 중 / 확인 필요 / 끝남"을 터미널에 알려 준다. 터미널이 지원한다고 답해야
///       보내기 시작하므로, 물음(<c>OSC 7501 ; ?</c>)이 오면 <see cref="TakeStatusQuery"/> 로 알려 답을 보내게 한다.
///       <b>지금 Windows 에 든 가상 콘솔에서는 이 답이 인정되지 않는다</b>(2026-12, 26200 에서 확인): claude 는 물음 뒤에 장치 속성
///       물음(DA1)을 붙여 보내 "DA1 의 답보다 먼저 온 답"만 받는데, 가상 콘솔이 DA1 에는 터미널을 거치지 않고 스스로 바로 답한다.
///       그래서 평소에는 창 제목의 글리프(<see cref="TitleShowsWorking"/>)로 상태를 읽고, 이 길은 DA1 까지 터미널로 넘겨주는
///       가상 콘솔(새 Windows, 또는 앱에 함께 넣은 것)을 만나면 저절로 쓰인다.</item>
/// <item>창 제목의 상태 글리프 — claude 는 쉬는 동안 제목 앞에 ✳ 를, 일하는 동안 돌아가는 글리프(◐ ◑ …)를 둔다.</item>
/// </list>
/// 출력은 조각나서 오므로 글자 단위 상태 기계로 읽는다(조각 경계에 걸린 시퀀스가 다음 조각에서 이어진다).
/// </summary>
public sealed class TerminalOutputScanner
{
    /// <summary>
    /// 상태 물음에 대한 답: 이 터미널이 알아듣는 상태와 "막힘"의 종류. 이 답을 받은 뒤부터 프로그램이 상태를 알려 온다.
    /// </summary>
    public const string StatusQueryReply = "\u001b]7501;?:states=idle,working,done,blocked,error:kinds=permission,question,auth\u001b\\";

    private const int MaxSequenceLength = 4096;

    private enum State { Ground, Escape, Csi, Osc, OscEscape }

    private readonly StringBuilder _sequence = new();
    private readonly HyperlinkMap _links = new();
    private State _state;
    private int _erased;

    /// <summary>프로그램이 마지막으로 정한 창 제목. 아직 없으면 null.</summary>
    public string? Title { get; private set; }

    /// <summary>
    /// 창 제목이 말해 주는 상태: 일하는 중이면 true, 쉬는 중이면 false, 제목에 상태 글리프가 없으면(셸·다른 프로그램) null.
    /// </summary>
    public bool? TitleShowsWorking => Title is not { Length: > 1 } title || char.IsLetterOrDigit(title[0]) || title[1] != ' ' ? null : title[0] != IdleGlyph;

    /// <summary>claude 가 쉬는 동안 제목 앞에 두는 글리프(✳).</summary>
    private const char IdleGlyph = '\u2733';

    /// <summary>프로그램이 묶음 붙여넣기를 켜 두었는지.</summary>
    public bool BracketedPaste { get; private set; }

    /// <summary>프로그램이 마우스 입력을 직접 받고 있는지(그동안 클릭·휠은 프로그램으로 간다).</summary>
    public bool MouseTracking { get; private set; }

    /// <summary>프로그램이 전체 화면(대체 화면)에 있는지. 다시 붙었을 때 화면을 새로 그려 달라고 해야 하는 프로그램이다.</summary>
    public bool AlternateScreen { get; private set; }

    /// <summary>프로그램이 마지막으로 알려 준 상태. 알려 온 적이 없으면 null.</summary>
    public ProgramStatus? Status { get; private set; }

    private bool _statusQueried;

    /// <summary>프로그램이 상태 보고를 지원하느냐고 물어 왔으면 true(한 번만) — 부른 쪽이 <see cref="StatusQueryReply"/> 를 입력으로 보낸다.</summary>
    public bool TakeStatusQuery()
    {
        bool queried = _statusQueried;
        _statusQueried = false;
        return queried;
    }

    /// <summary>출력 조각을 훑는다. 제목이 바뀌었으면 true.</summary>
    public bool Scan(ReadOnlySpan<char> chunk)
    {
        string? before = Title;
        foreach (char c in chunk)
        {
            switch (_state)
            {
                case State.Ground:
                    if (c == '\u001b') _state = State.Escape;
                    else _links.Add(c);
                    break;

                case State.Escape:
                    _sequence.Clear();
                    if (c is '8' or 'D' or 'E' or 'M') _links.Break(fromStart: c == 'E'); // 커서를 되돌린다 · 한 줄 옮긴다
                    _state = c switch { '[' => State.Csi, ']' => State.Osc, _ => State.Ground };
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
                    // ESC \ 로 끝난다. 다른 글자가 오면 새 시퀀스가 시작된 것 — 이 OSC 는 거기서 끝난 것으로 본다.
                    EndOsc();
                    _sequence.Clear();
                    _state = c switch { '\\' => State.Ground, '[' => State.Csi, ']' => State.Osc, _ => State.Ground };
                    break;
            }
        }
        return Title != before;
    }

    /// <summary>
    /// 화면의 한 줄에서 <paramref name="index"/> 자리의 글자가 하이퍼링크의 글자면 그 주소. 아니면(어느 링크인지 알 수 없어도) null.
    /// </summary>
    /// <param name="columns">화면의 폭 — 이보다 긴 줄은 여러 줄로 나뉘어 보인다.</param>
    public string? HyperlinkAt(string line, int index, int columns = int.MaxValue) => _links.At(line, index, columns);

    // 커서를 옮기거나 줄을 지우는 시퀀스: 이어서 적히는 글이 앞의 글과 같은 줄에 이어지는지를 링크 찾기에 알려 준다.
    private void TrackCursor(char final)
    {
        string parameters = _sequence.ToString();
        int erased = _erased;
        _erased = 0;
        switch (final)
        {
            case 'H' or 'f': _links.Break(fromStart: !parameters.Contains(';') || parameters[(parameters.IndexOf(';') + 1)..] is "" or "1"); break;
            case 'G': _links.Break(fromStart: parameters is "" or "1"); break;
            case 'E' or 'F': _links.Break(fromStart: true); break;
            case 'A' or 'B' or 'D' or 'd' or 'P' or '@' or 'u': _links.Break(fromStart: false); break;
            case 'K' when parameters is "" or "0": _links.EraseToEnd(); break;
            case 'X': _erased = int.TryParse(parameters, out int count) ? count : 1; break;
            case 'C':
                // 가상 콘솔은 이어진 빈칸을 "지우고 건너뛰기"로 줄여 보낸다 — 빈칸을 적은 것과 같다.
                int skipped = int.TryParse(parameters, out int columns) ? columns : 1;
                if (skipped != erased) _links.Break(fromStart: false);
                else for (int i = 0; i < skipped; i++) _links.Add(' ');
                break;
        }
    }

    private void EndCsi(char final)
    {
        TrackCursor(final);
        if (final is not ('h' or 'l') || _sequence.Length < 2 || _sequence[0] != '?') return;

        bool on = final == 'h';
        foreach (var mode in _sequence.ToString(1, _sequence.Length - 1).Split(';'))
        {
            switch (mode)
            {
                case "2004": BracketedPaste = on; break;
                case "1000" or "1002" or "1003": MouseTracking = on; break;
                case "1049" or "1047" or "47": AlternateScreen = on; break;
            }
        }
    }

    private void EndOsc()
    {
        string body = _sequence.ToString();
        if (body.StartsWith("0;", StringComparison.Ordinal) || body.StartsWith("2;", StringComparison.Ordinal))
        {
            Title = body[2..].Trim();
        }
        else if (body.StartsWith("7501;", StringComparison.Ordinal))
        {
            string report = body[5..];
            if (report == "?") _statusQueried = true;
            else if (ProgramStatus.Parse(report) is { } status) Status = status;
        }
        else if (body.StartsWith("8;", StringComparison.Ordinal) && body.IndexOf(';', 2) is >= 0 and var separator)
        {
            // OSC 8 ; 매개변수 ; 주소 — 주소가 비어 있으면 링크가 끝난 것.
            string uri = body[(separator + 1)..];
            _links.Open(uri.Length > 0 ? uri : null);
        }
    }
}

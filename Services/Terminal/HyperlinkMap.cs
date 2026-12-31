using System.Text;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 화면에 그려진 하이퍼링크(OSC 8)의 자리를 기억한다. 터미널 컨트롤은 그 자리의 주소를 알려 주지 않으므로 출력에서 읽어 두었다가 화면의 글자와
/// 맞춰 찾는데, 링크의 글자만으로 찾으면 글자가 같은 다른 링크("PR" · "Source")나 우연히 같은 보통 글이 엉뚱한 주소로 열린다.
/// 그래서 링크마다 그 줄의 앞뒤 글을 함께 기억하고, 그것까지 맞을 때만 그 링크로 친다.
/// </summary>
internal sealed class HyperlinkMap
{
    private const int MaxLineLength = 4096;
    private const int MaxLinks = 512;

    /// <summary>커서가 건너뛰지 않고 이어서 적힌 글 한 토막(대개 화면의 한 줄).</summary>
    private sealed class Run(bool fromStart)
    {
        public StringBuilder Text { get; } = new();

        /// <summary>줄의 맨 앞에서 시작했는지. 아니면 앞에 다른 글이 더 있을 수 있다.</summary>
        public bool FromStart { get; } = fromStart;

        /// <summary>줄의 끝까지인지. 아니면 뒤에 다른 글이 더 있을 수 있다.</summary>
        public bool ToEnd { get; set; }

        public int Width { get; private set; }

        public void Add(char c)
        {
            Text.Append(c);
            Width += c >= 0x1100 ? 2 : 1;
            ToEnd = false;
        }
    }

    private sealed record Link(Run Run, int Start, string Text, string Uri);

    private readonly List<Link> _links = [];
    private Run _run = new(fromStart: true); // 새 터미널도, 되살린 출력도 줄의 맨 앞에서 시작한다
    private string? _uri;
    private int _linkStart;
    private bool _returned; // 줄 맨 앞으로 돌아왔다(\r) — 줄바꿈이 뒤따르는지 덮어 적는지 아직 모른다

    /// <summary>링크가 시작됐다(주소) · 끝났다(null).</summary>
    public void Open(string? uri)
    {
        Commit();
        _uri = uri;
    }

    public void Add(char c)
    {
        switch (c)
        {
            case '\r':
                Commit();
                _returned = true;
                return;
            case '\n':
                _run.ToEnd = true;
                Break(fromStart: true);
                return;
            case '\b' or '\t' or '\v' or '\f':
                Break(fromStart: false);
                return;
        }
        if (char.IsControl(c)) return;
        if (_returned || _run.Text.Length >= MaxLineLength) Break(fromStart: _returned);
        _run.Add(c);
    }

    /// <summary>커서가 다른 자리로 갔다 — 뒤의 글은 앞의 글과 이어지지 않는다.</summary>
    /// <param name="fromStart">줄의 맨 앞으로 갔는지.</param>
    public void Break(bool fromStart)
    {
        Commit();
        // 같은 줄이 다시 그려진 것이면(claude 는 화면을 자주 다시 그린다) 예전 것은 버린다.
        var here = _links.Where(l => ReferenceEquals(l.Run, _run)).ToList();
        if (here.Count > 0)
            _links.RemoveAll(l => !ReferenceEquals(l.Run, _run) && l.Run.FromStart == _run.FromStart && l.Run.ToEnd == _run.ToEnd
                && here.Any(h => h.Uri == l.Uri && h.Start == l.Start && h.Text == l.Text) && l.Run.Text.Equals(_run.Text));
        _run = new Run(fromStart);
        _linkStart = 0;
        _returned = false;
    }

    /// <summary>커서부터 줄 끝까지 지웠다(CSI K).</summary>
    public void EraseToEnd()
    {
        if (_returned) Break(fromStart: true);
        _run.ToEnd = true;
    }

    // 지금까지 적힌 링크 글자를 한 토막으로 기억한다(화면에서는 줄 단위로 찾는다).
    private void Commit()
    {
        int start = _linkStart, end = _run.Text.Length;
        _linkStart = end;
        if (_uri is null) return;
        while (start < end && char.IsWhiteSpace(_run.Text[start])) start++;
        while (end > start && char.IsWhiteSpace(_run.Text[end - 1])) end--;
        if (start == end) return;
        if (_links.Count >= MaxLinks) _links.RemoveRange(0, MaxLinks / 2); // 오래 켜 둔 탭에서 끝없이 쌓이지 않게
        _links.Add(new Link(_run, start, _run.Text.ToString(start, end - start), _uri));
    }

    /// <summary>
    /// 화면의 한 줄에서 <paramref name="index"/> 자리에 있는 링크의 주소. 링크가 아니거나, 앞뒤 글까지 같은 링크의 주소가 서로 달라
    /// 어느 것인지 알 수 없으면 null.
    /// </summary>
    /// <param name="columns">화면의 폭. 이보다 긴 줄은 화면에서 여러 줄로 나뉘어 보인다.</param>
    public string? At(string row, int index, int columns)
    {
        int best = -1;
        string? uri = null;
        foreach (var link in _links)
        {
            for (int at = row.IndexOf(link.Text, StringComparison.Ordinal); at >= 0 && at <= index; at = row.IndexOf(link.Text, at + 1, StringComparison.Ordinal))
            {
                if (index >= at + link.Text.Length || Fit(link, row, at, columns) is not { } fit || fit < best) continue;
                uri = fit > best || uri == link.Uri ? link.Uri : null;
                best = fit;
            }
        }
        return uri;
    }

    // 그 자리의 앞뒤 글이 링크가 적힌 줄과 맞으면 얼마나 맞는지(클수록 분명하다), 어긋나면 null.
    private static int? Fit(Link link, string row, int at, int columns)
    {
        var run = link.Run;
        string line = run.Text.ToString(), before = line[..link.Start], after = line[(link.Start + link.Text.Length)..].TrimEnd();
        string rowBefore = row[..at], rowAfter = row[(at + link.Text.Length)..].TrimEnd();
        bool wrapped = run.Width > columns;

        bool head = run.FromStart ? Bare(rowBefore) == Bare(before) : rowBefore.EndsWith(before, StringComparison.Ordinal);
        if (!head && !(wrapped && before.EndsWith(rowBefore, StringComparison.Ordinal))) return null;

        bool tail = run.ToEnd ? rowAfter == after : rowAfter.StartsWith(after, StringComparison.Ordinal) || after.StartsWith(rowAfter, StringComparison.Ordinal);
        if (!tail && !(wrapped && after.StartsWith(rowAfter, StringComparison.Ordinal))) return null;

        int fit = before.Length + after.Length;
        // 앞뒤를 하나도 모르는 토막(그 자리만 다시 그렸다)은 낱말이나 경로의 한가운데와는 맞추지 않는다.
        return !run.FromStart && !run.ToEnd && fit == 0 && (rowBefore.Length > 0 && IsWordPart(rowBefore[^1]) || rowAfter.Length > 0 && IsWordPart(rowAfter[0])) ? null : fit;
    }

    // 줄 앞의 들여쓰기와 표시 글리프는 보지 않는다 — claude 는 도는 동안 줄 앞의 점(●)을 깜빡인다.
    private static string Bare(string text)
    {
        int start = 0;
        while (start < text.Length && !char.IsLetterOrDigit(text[start])) start++;
        return text[start..];
    }

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c is '\\' or '/' or '.' or '-' or '_' or ':';
}

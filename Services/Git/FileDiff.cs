using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeAccountSwitcher.Services.Git;

public enum DiffLineKind { Context, Added, Removed, Hunk, Note }

/// <summary>
/// 화면의 한 줄. 지운 줄과 그 자리에 더한 줄이 짝이면 글을 셋으로 나눠 달라진 가운데(<see cref="Changed"/>)만 더 진하게 칠한다.
/// </summary>
/// <param name="Hunk">몇째 덩어리의 줄인지.</param>
/// <param name="Text">파일에 적힌 그대로의 글(복사 · 메모에 쓴다).</param>
public sealed record DiffLine(DiffLineKind Kind, int? Old, int? New, string Text, int Hunk, string Before = "", string Changed = "", string After = "")
{
    public string Sign => Kind switch { DiffLineKind.Added => "+", DiffLineKind.Removed => "−", _ => "" };

    /// <summary>줄 번호: 지금 파일의 번호, 지운 줄이면 예전 번호.</summary>
    public int? Number => New ?? Old;
}

/// <summary>한 파일의 바뀐 내용(<c>git diff</c> 의 글을 읽은 것).</summary>
public sealed partial class FileDiff
{
    /// <summary>한 줄에 그리는 가장 많은 글자(압축한 js 처럼 한 줄이 수만 자인 파일이 있다).</summary>
    private const int MaxLineLength = 2000;

    private readonly byte[] _raw;
    private readonly int _headerEnd;
    private readonly List<(int Start, int End)> _hunks = [];

    public static FileDiff Empty { get; } = new([], truncated: false);

    public IReadOnlyList<DiffLine> Lines { get; }

    public bool IsBinary { get; }

    /// <summary>너무 길어서 앞부분만 읽었다.</summary>
    public bool Truncated { get; }

    public FileDiff(byte[] raw, bool truncated)
    {
        _raw = raw;
        Truncated = truncated;
        var encoding = EncodingOf(raw, truncated);
        List<DiffLine> lines = [];
        int at = 0, oldLine = 0, newLine = 0, oldLeft = 0, newLeft = 0;
        bool header = true;
        while (at < raw.Length)
        {
            int end = Array.IndexOf(raw, (byte)'\n', at);
            int next = end < 0 ? raw.Length : end + 1;
            if (end < 0) end = raw.Length;
            string line = encoding.GetString(raw, at, end - at);
            if (oldLeft > 0 || newLeft > 0 || (line.StartsWith('\\') && !header))
            {
                _hunks[^1] = (_hunks[^1].Start, next);
                string text = line.Length > 0 ? line[1..].TrimEnd('\r') : "";
                switch (line.Length > 0 ? line[0] : ' ')
                {
                    case '+': lines.Add(new(DiffLineKind.Added, null, newLine++, text, _hunks.Count - 1)); newLeft--; break;
                    case '-': lines.Add(new(DiffLineKind.Removed, oldLine++, null, text, _hunks.Count - 1)); oldLeft--; break;
                    case '\\': lines.Add(new(DiffLineKind.Note, null, null, text.Trim(), _hunks.Count - 1)); break;
                    default: lines.Add(new(DiffLineKind.Context, oldLine++, newLine++, text, _hunks.Count - 1)); oldLeft--; newLeft--; break;
                }
            }
            else if (HunkHeader().Match(line) is { Success: true } m)
            {
                if (header) (_headerEnd, header) = (at, false);
                _hunks.Add((at, next));
                (oldLine, oldLeft, newLine, newLeft) = (Number(m, 1, 0), Number(m, 2, 1), Number(m, 3, 0), Number(m, 4, 1));
                lines.Add(new(DiffLineKind.Hunk, null, null, m.Groups[5].Value.Trim(), _hunks.Count - 1));
            }
            else if (line.StartsWith("Binary files ", StringComparison.Ordinal)) IsBinary = true;
            at = next;
        }
        MarkChanges(lines);
        Lines = lines;
    }

    /// <summary>
    /// 그 덩어리 하나만 담은 패치(<c>git apply</c> 에 넘긴다). 내용은 받은 바이트 그대로고 머리의 줄 번호만 고친다: 앞 덩어리를 빼고 넘기면 적용한 뒤의
    /// 번호가 그만큼 어긋나는데, git 은 그 번호에서부터 맞는 자리를 찾는다 — 같은 글이 되풀이되는 파일에서는 다른 자리에 적용된다.
    /// </summary>
    /// <param name="reverse">거꾸로 적용할 패치인지(<c>git apply -R</c>).</param>
    public byte[] Patch(int hunk, bool reverse)
    {
        var (start, end) = _hunks[hunk];
        int line = Array.IndexOf(_raw, (byte)'\n', start) is >= 0 and var at ? at : _raw.Length;
        string head = Encoding.Latin1.GetString(_raw, start, line - start);
        var m = HunkHeader().Match(head);
        int oldCount = Number(m, 2, 1), newCount = Number(m, 4, 1);
        // 줄이 하나도 없는 쪽의 번호는 "그 줄 다음"을 뜻한다.
        int before = reverse ? Number(m, 3, 0) - Math.Min(newCount, 1) : Number(m, 1, 0) - Math.Min(oldCount, 1);
        string fixedHead = $"@@ -{before + Math.Min(oldCount, 1)},{oldCount} +{before + Math.Min(newCount, 1)},{newCount} @@{m.Groups[5].Value}";
        return [.. _raw.AsSpan(0, _headerEnd), .. Encoding.Latin1.GetBytes(fixedHead), .. _raw.AsSpan(line, end - line)];
    }

    /// <summary>한 바이트도 다르지 않은 내용인지.</summary>
    public bool IsSame(FileDiff other) => _raw.AsSpan().SequenceEqual(other._raw);

    private static int Number(Match m, int group, int missing) =>
        m.Groups[group].Success ? int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture) : missing;

    // UTF-8 이 아니면 이 PC 의 옛 글자판(한국어 Windows 면 CP949)으로 읽는다. 잘린 글은 마지막 글자가 깨져 있을 수 있어 그 몇 바이트는 보지 않는다.
    private static Encoding EncodingOf(byte[] raw, bool truncated)
    {
        try
        {
            int length = truncated ? Math.Max(0, Array.LastIndexOf(raw, (byte)'\n')) : raw.Length;
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(raw, 0, length);
            return Encoding.UTF8;
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.InstalledUICulture.TextInfo.ANSICodePage) ?? Encoding.Latin1;
        }
    }

    // 이어진 지운 줄들 바로 뒤에 더한 줄들이 오면 차례로 짝지어, 앞뒤의 같은 글을 떼고 달라진 가운데를 적는다.
    private static void MarkChanges(List<DiffLine> lines)
    {
        for (int i = 0; i < lines.Count;)
        {
            int removed = i;
            while (i < lines.Count && lines[i].Kind == DiffLineKind.Removed) i++;
            int added = i;
            while (added > removed && i < lines.Count && lines[i].Kind == DiffLineKind.Added) i++;
            int pairs = Math.Min(added - removed, i - added);
            for (int k = removed; k < Math.Max(i, removed + 1); k++)
            {
                int? other = k < added ? (k - removed < pairs ? added + k - removed : null) : k - added < pairs && k < i ? removed + k - added : null;
                lines[k] = Split(lines[k], other is { } o ? lines[o].Text : null);
            }
            if (i == removed) i++;
        }
    }

    private static DiffLine Split(DiffLine line, string? other)
    {
        string text = Shown(line.Text);
        if (other is null) return line with { Before = text };
        other = Shown(other);
        int shorter = Math.Min(text.Length, other.Length), head = 0, tail = 0;
        while (head < shorter && text[head] == other[head]) head++;
        if (head > 0 && char.IsHighSurrogate(text[head - 1])) head--; // 이모지를 반으로 가르지 않는다
        while (tail < shorter - head && text[^(tail + 1)] == other[^(tail + 1)]) tail++;
        if (tail > 0 && char.IsLowSurrogate(text[^tail])) tail--;
        // 겹치는 것이 거의 없으면 통째로 바뀐 줄이다 — 줄 전체를 진하게 칠하면 오히려 읽기 어렵다.
        if ((text[..head].Trim().Length + text[^tail..].Trim().Length) * 3 < text.Trim().Length) return line with { Before = text };
        return line with { Before = text[..head], Changed = text[head..^tail], After = text[^tail..] };
    }

    private static string Shown(string text) => (text.Length > MaxLineLength ? text[..MaxLineLength] + "…" : text).Replace("\t", "    ");

    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@(.*)$")]
    private static partial Regex HunkHeader();
}

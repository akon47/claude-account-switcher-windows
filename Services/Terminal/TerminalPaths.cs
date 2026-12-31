using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>화면에서 찾은, 이 PC 에 실제로 있는 파일이나 폴더.</summary>
public sealed record TerminalPath(string FullPath, bool IsDirectory);

/// <summary>
/// 터미널 화면의 글자에서 파일·폴더 경로를 찾고 연다. Claude 는 답에 경로를 자주 적는다("화면은 여기서 볼 수 있어요: C:\…\sheet.png",
/// <c>Views/Main.xaml:120</c>) — 끌어서 복사해 탐색기에 붙여 넣는 대신 누르면 바로 열리게 한다.
/// <para>
/// 경로처럼 생긴 글자를 다 믿지 않는다: <b>이 PC 에 실제로 있는 것만</b> 경로로 친다. 그래서 빈칸이 든 경로(어디서 끝나는지 글자만으로는
/// 알 수 없다)나 줄이 넘어가 잘린 긴 경로도 "있는 것 가운데 가장 긴 것"으로 맞게 찾는다.
/// </para>
/// </summary>
public static partial class TerminalPaths
{
    /// <summary>
    /// 한 번 누를 때 디스크에 물어보는 횟수의 한도. 넓은 창의 문단에서는 경로 뒤에 이어지는 낱말마다 한 번씩 줄여 가며 물으므로(세 줄이면 200번
    /// 남짓) 넉넉해야 한다. 느린 드라이브에 오래 붙잡히지 않게 하는 것은 <see cref="DiskProbe"/> 가 맡는다.
    /// </summary>
    private const int MaxProbes = 400;

    private static readonly TimeSpan MaxProbeTime = TimeSpan.FromSeconds(2);

    // 경로 안에 올 수 없거나, 화면에서 경로를 감싸는 데 쓰이는 글자. 여기서 경로가 끝난다.
    private static readonly char[] Stops = ['<', '>', '"', '|', '?', '*', '`', '\'', '\t', '│', '┃', '║'];

    // 상대 경로의 낱말을 끊는 글자(빈칸 포함).
    private static readonly char[] Breaks = [.. Stops, ' ', '(', ')', '[', ']', '{', '}', ',', '='];

    // 절대 경로의 머리: 드라이브(C:\ · C:/) · 네트워크(\\서버\ — 물어봐도 되는 곳만: MayProbe) · 홈(~\ · ~/).
    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:[\\/]|\\\\[^\\/\s]+[\\/]|(?<![A-Za-z0-9\\/])~[\\/]")]
    private static partial Regex RootRegex();

    // 끝에 붙은 줄·칸 번호(App.cs:120 · App.cs:120:8).
    [GeneratedRegex(@":\d+(?::\d+)?$")]
    private static partial Regex LineSuffixRegex();

    [GeneratedRegex(@"\.[A-Za-z0-9]{1,10}$")]
    private static partial Regex ExtensionRegex();

    /// <summary>
    /// 화면의 한 줄에서 <paramref name="index"/> 자리를 지나는 경로. 없으면 null.
    /// </summary>
    /// <param name="previous">바로 윗줄(없으면 null) — 긴 경로가 줄을 넘겨 잘렸을 때 이어 붙여 본다.</param>
    /// <param name="next">바로 아랫줄.</param>
    /// <param name="workingDirectory">그 탭의 작업 폴더 — <c>src/App.cs</c> 같은 상대 경로를 여기서부터 찾는다.</param>
    /// <param name="probe">그 경로가 있는지: 폴더면 true, 파일이면 false, 없으면 null. 주지 않으면 디스크에 묻는다.</param>
    public static TerminalPath? Find(string line, int index, string? previous, string? next, string workingDirectory, Func<string, bool?>? probe = null)
    {
        Probes probes = new(probe ?? DiskProbe());
        string current = line.TrimEnd();
        if (index < 0 || index >= current.Length) return null;

        // 이어지는 줄은 들여쓰기를 떼고 붙인다(Claude 는 넘어간 줄을 들여 쓴다). 이어 붙인 쪽을 먼저 본다 — 잘린 앞부분이 우연히 있는
        // 폴더일 수 있다(C:\work\ 에서 줄이 넘어갔을 때 폴더가 아니라 그 안의 파일을 열어야 한다).
        int indent = current.Length - current.TrimStart().Length;
        string? above = previous?.TrimEnd() is { Length: > 0 } p && index >= indent ? p : null;
        string? below = next?.Trim() is { Length: > 0 } n ? n : null;
        (string Text, int Index)?[] views =
        [
            above is not null && below is not null ? (above + current[indent..] + below, above.Length + index - indent) : null,
            below is not null ? (current + below, index) : null,
            above is not null ? (above + current[indent..], above.Length + index - indent) : null,
            (current, index),
        ];
        foreach (var view in views)
        {
            if (view is var (text, at) && FindIn(text, at, workingDirectory, probes) is { } found) return found;
        }
        return null;
    }

    private static TerminalPath? FindIn(string text, int index, string workingDirectory, Probes probes)
    {
        // 절대 경로: 누른 자리 앞에서 시작하는 머리마다, 경로가 끝날 수 있는 자리를 긴 쪽부터 줄여 가며 실제로 있는지 본다.
        foreach (Match root in RootRegex().Matches(text).Reverse())
        {
            if (root.Index > index) continue;
            int stop = text.IndexOfAny(Stops, root.Index);
            string raw = text[root.Index..(stop < 0 ? text.Length : stop)];
            foreach (string candidate in Shorter(raw))
            {
                if (root.Index + candidate.Length <= index) break; // 누른 자리가 경로 밖이다
                if (Resolve(Expand(candidate), workingDirectory, probes.Ask) is { } found) return found;
                if (probes.Spent) return null;
            }
        }

        // 상대 경로: 누른 낱말 하나. 경로처럼 생긴 것만(구분자가 있거나 확장자가 있다) — 아무 낱말이나 폴더 이름과 같다고 열지 않는다.
        int start = text.LastIndexOfAny(Breaks, index) + 1, end = text.IndexOfAny(Breaks, index);
        if (start > index) return null; // 누른 글자가 끊는 글자다
        string word = Clean(text[start..(end < 0 ? text.Length : end)]);
        if (word.Length == 0 || word.Contains("://", StringComparison.Ordinal) || Path.IsPathRooted(word)) return null;
        string bare = LineSuffixRegex().Replace(word, "");
        if (!bare.Contains('/') && !bare.Contains('\\') && !ExtensionRegex().IsMatch(bare)) return null;
        // git 이 붙이는 a/ · b/ 머리는 떼고도 본다.
        string[] tries = bare.Length > 2 && bare[1] == '/' && bare[0] is 'a' or 'b' ? [bare, bare[2..]] : [bare];
        foreach (string relative in tries)
        {
            if (Resolve(Path.Combine(workingDirectory, relative), workingDirectory, probes.Ask) is { } found) return found;
        }
        return null;
    }

    // 끝에서부터 줄여 본다: 통째로 → 끝의 문장 부호를 떼고 → 마지막 빈칸 앞까지 → …
    private static IEnumerable<string> Shorter(string raw)
    {
        string text = raw;
        while (text.Length > 0)
        {
            // 이름의 끝이 괄호나 부호일 수 있다("…\shop (1)") — 하나씩 떼며 본다.
            string clean = Clean(text);
            for (string name = text.TrimEnd(); name.Length > clean.Length; name = name[..^1].TrimEnd())
            {
                if (name[^1] != ':') yield return name;
            }
            if (clean.Length > 0) yield return clean;
            int space = text.TrimEnd().LastIndexOf(' ');
            if (space <= 0) yield break;
            text = text[..space];
        }
    }

    // 문장 끝에 붙은 부호와 닫는 괄호를 뗀다("…\sheet.png." · "(C:\a\b.txt)").
    private static string Clean(string text) => text.TrimEnd().TrimEnd('.', ',', ';', ':', '!', ')', ']', '}').TrimEnd();

    private static string Expand(string path) =>
        path.Length >= 2 && path[0] == '~' && path[1] is '\\' or '/' ? Path.Combine(AppPaths.UserHome, path[2..]) : path;

    private static TerminalPath? Resolve(string path, string workingDirectory, Func<string, bool?> probe)
    {
        foreach (string candidate in (string[])[path, LineSuffixRegex().Replace(path, "")])
        {
            if (candidate.Length == 0) return null;
            string full;
            try { full = Path.GetFullPath(candidate.Replace('/', '\\')); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!MayProbe(full, workingDirectory)) return null;
            if (probe(full) is { } isDirectory) return new TerminalPath(full, isDirectory);
            if (!LineSuffixRegex().IsMatch(path)) break;
        }
        return null;
    }

    /// <summary>
    /// 그 경로가 있는지 물어봐도 되는지. 화면의 글자는 누가 썼는지 모르는 글이다(읽은 웹 페이지·파일·도구 출력이 그대로 비친다) —
    /// <c>\\어떤서버\공유</c> 가 있는지 묻는 것만으로 Windows 는 그 서버에 접속해 <b>사용자의 로그인 정보(NTLM)</b>를 내민다. 마우스를 올리기만 해도
    /// 묻게 되므로, 네트워크 경로는 사용자가 이미 쓰고 있는 곳(그 탭의 작업 폴더와 같은 공유)과 이 PC 안의 WSL 만 본다.
    /// 장치 경로(<c>\\.\</c> · <c>\\?\</c>)는 보지 않는다.
    /// </summary>
    public static bool MayProbe(string fullPath, string workingDirectory)
    {
        if (!fullPath.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        string[] parts = fullPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] is "." or "?") return false;
        if (parts[0].Equals("wsl$", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("wsl.localhost", StringComparison.OrdinalIgnoreCase)) return true;
        string share = $@"\\{parts[0]}\{parts[1]}";
        return workingDirectory.Equals(share, StringComparison.OrdinalIgnoreCase)
            || workingDirectory.StartsWith(share + @"\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>프로그램이 링크로 건 경로가 이 PC 에 있으면 그 파일·폴더. 물어봐도 되는 곳인지는 화면의 글자와 똑같이 따진다.</summary>
    public static TerminalPath? FromLink(string path, string workingDirectory)
    {
        return Path.IsPathFullyQualified(path) ? Resolve(path, workingDirectory, DiskProbe()) : null;
    }

    // 줄을 이어 붙여 보는 네 가지가 같은 경로를 되풀이해 묻는다 — 한 번만 묻고, 횟수를 센다.
    private sealed class Probes(Func<string, bool?> probe)
    {
        private readonly Dictionary<string, bool?> _asked = [];

        public bool Spent => _asked.Count >= MaxProbes;

        public bool? Ask(string path) => _asked.TryGetValue(path, out var known) || Spent ? known : _asked[path] = probe(path);
    }

    // 디스크에 묻는다. 드라이브(공유)가 없으면 그 안의 것은 묻지 않고, 느린 곳에서는 시간이 다 되면 그만둔다.
    private static Func<string, bool?> DiskProbe()
    {
        Dictionary<string, bool> roots = new(StringComparer.OrdinalIgnoreCase);
        var elapsed = Stopwatch.StartNew();
        return path =>
        {
            if (elapsed.Elapsed > MaxProbeTime) return null;
            string root = Path.GetPathRoot(path) ?? "";
            if (!roots.TryGetValue(root, out bool ready)) roots[root] = ready = Directory.Exists(root);
            return !ready ? null : Directory.Exists(path) ? true : File.Exists(path) ? false : null;
        };
    }

    // 기본 프로그램으로 바로 열어도 되는 종류(보기만 하는 것: 그림·문서·글·소스). 여기 없는 것 — 실행 파일·스크립트·바로 가기·모르는 종류 — 은
    // 열지 않고 탐색기에서 골라 보인다. 화면의 글자는 믿을 수 없는 입력이라, 누르는 것만으로 무언가 실행되면 안 된다.
    // 프로젝트 파일(.csproj · .sln …)도 넣지 않는다: 개발 도구는 프로젝트를 열면서 그 안에 적힌 빌드 단계를 돌린다.
    private static readonly HashSet<string> Viewable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff", ".svg",
        ".pdf", ".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".json", ".jsonl", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf",
        ".html", ".htm", ".css", ".scss", ".less", ".docx", ".xlsx", ".pptx", ".rtf",
        ".cs", ".xaml", ".razor", ".vb", ".fs",
        ".ts", ".tsx", ".jsx", ".vue", ".svelte", ".c", ".h", ".cpp", ".hpp", ".cc", ".java", ".kt", ".go", ".rs", ".swift", ".sql", ".proto",
        ".gitignore", ".editorconfig", ".env", ".lock", ".diff", ".patch", ".mp4", ".mov", ".webm", ".mp3", ".wav",
    };

    /// <summary>누르면 기본 프로그램으로 바로 여는 종류인지. 아니면 탐색기에서 골라 보이기만 한다.</summary>
    public static bool OpensDirectly(TerminalPath path) => path.IsDirectory || Viewable.Contains(Path.GetExtension(path.FullPath));

    /// <summary>
    /// 화면 확인(--screenshot)용: 실제로 여는 대신 무엇을 어떻게 열려 했는지만 받는다(둘째 인자: 탐색기에서 골라 보이기인지).
    /// </summary>
    internal static Action<TerminalPath, bool>? Intercept { get; set; }

    /// <summary>폴더는 탐색기로, 보기만 하는 파일은 기본 프로그램으로 연다. 그 밖의 파일은 탐색기에서 그 파일을 골라 보인다.</summary>
    public static bool Open(TerminalPath path)
    {
        if (!OpensDirectly(path)) return Reveal(path);
        if (Intercept is { } intercept)
        {
            intercept(path, false);
            return true;
        }
        try
        {
            if (path.IsDirectory) Process.Start(new ProcessStartInfo(SystemTools.Explorer, $"\"{path.FullPath}\"") { UseShellExecute = false });
            else Process.Start(new ProcessStartInfo(path.FullPath) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return Reveal(path); // 그 종류를 여는 프로그램이 없다 등
        }
    }

    /// <summary>탐색기에서 그 파일(폴더)이 든 폴더를 열고 그것을 골라 보인다.</summary>
    public static bool Reveal(TerminalPath path)
    {
        if (Intercept is { } intercept)
        {
            intercept(path, true);
            return true;
        }
        try
        {
            Process.Start(new ProcessStartInfo(SystemTools.Explorer, $"/select,\"{path.FullPath}\"") { UseShellExecute = false });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}

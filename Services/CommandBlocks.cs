using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>명령이 어느 셸의 것인지.</summary>
public enum CommandShell { PowerShell, Cmd, Bash }

/// <summary>Claude 가 답에 적어 준 명령 하나.</summary>
public sealed record CommandBlock(CommandShell Shell, string Text)
{
    /// <summary>메뉴에 보일 첫 줄(더 있으면 줄 수를 덧붙이는 것은 화면이 한다).</summary>
    public string FirstLine => Text.Split('\n')[0];

    public int LineCount => Text.Split('\n').Length;
}

/// <summary>
/// "PowerShell 에 붙여 넣으세요" 하고 적어 준 명령을 Claude 의 마지막 답에서 꺼낸다. 화면의 글자가 아니라 대화 기록의 원문에서 읽는다 —
/// 화면에서는 긴 명령이 여러 줄로 꺾이고 앞뒤에 장식이 붙어, 끌어서 복사하면 깨지기 쉽다. 셸 이름이 적힌 코드 블록만 명령으로 친다
/// (이름이 없는 블록은 출력이나 설정 파일일 수 있다).
/// </summary>
public static partial class CommandBlocks
{
    // 기록의 끝에서 이만큼만 읽는다. 마지막 답은 늘 끝에 있다.
    private const int TailBytes = 512 * 1024;

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?<fence>`{3,}|~{3,})[ \t]*(?<lang>[\w-]*)(?<rest>.*)$")]
    private static partial Regex FenceRegex();

    // for 의 변수(대화형으로 적은 %f). 배치 파일에서는 %%f 라야 한다.
    [GeneratedRegex(@"\bfor\b(?<options>[^\n]*?)(?<!%)%(?<name>[a-z])\s+in\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForVariableRegex();

    // %f · %~nxf 하나. %NAME% 과 이미 %%f 인 것은 아니다.
    [GeneratedRegex(@"(?<!%)%(?:~(?i:[fdpnxsatz])*(?:\$[^:%\n]+:)?)?(?<name>[A-Za-z])(?!\w*%(?!\w))")]
    private static partial Regex VariableUseRegex();

    [GeneratedRegex(@"^PS [^>\n]*> ?|^\$ ")]
    private static partial Regex PromptRegex();

    /// <summary>답 하나의 글에서 명령들을 적힌 순서대로.</summary>
    public static IEnumerable<CommandBlock> Parse(string markdown)
    {
        // 줄마다 본다: 이름이 없거나 셸이 아닌 블록도 블록으로 알아야 그 안에 적힌 보기(```powershell …)를 명령으로 치지 않는다.
        string[] lines = markdown.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var open = FenceRegex().Match(lines[i]);
            if (!open.Success || (open.Groups["fence"].Value[0] == '`' && open.Groups["rest"].Value.Contains('`'))) continue; // 한 줄 안의 `코드`
            string fence = open.Groups["fence"].Value;
            int end = Array.FindIndex(lines, i + 1, line => line.Trim() is var mark && mark.Length >= fence.Length && mark.All(c => c == fence[0]));
            if (end < 0) yield break; // 닫히지 않았다 — 나머지는 모두 그 블록이다

            CommandShell? shell = open.Groups["lang"].Value.ToLowerInvariant() switch
            {
                "powershell" or "pwsh" or "ps1" or "ps" => CommandShell.PowerShell,
                "cmd" or "bat" or "batch" or "dos" => CommandShell.Cmd,
                "bash" or "sh" or "shell" or "zsh" => CommandShell.Bash,
                _ => null,
            };
            var body = lines[(i + 1)..end];
            i = end;
            if (shell is not { } kind) continue;
            // 목록 안의 블록은 들여 쓰여 있다. 앞에 붙은 프롬프트("PS C:\> ", "$ ")도 명령이 아니다.
            string indent = open.Groups["indent"].Value;
            string text = string.Join('\n', body
                .Select(line => PromptRegex().Replace(line.StartsWith(indent, StringComparison.Ordinal) ? line[indent.Length..] : line, ""))).Trim('\n', ' ');
            if (text.Length > 0) yield return new CommandBlock(kind, text);
        }
    }

    /// <summary>대화 기록에서 마지막 답(사용자의 마지막 말 다음에 Claude 가 쓴 글 전부)의 명령들. 읽을 수 없으면 빈 목록.</summary>
    public static IReadOnlyList<CommandBlock> FromTranscript(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool cut = stream.Length > TailBytes;
            if (cut) stream.Seek(-TailBytes, SeekOrigin.End);
            using StreamReader reader = new(stream);
            if (cut) reader.ReadLine(); // 잘린 줄

            List<CommandBlock> blocks = [];
            while (reader.ReadLine() is { } line)
            {
                if (!line.Contains("\"type\":\"assistant\"") && !line.Contains("\"type\":\"user\"")) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) continue;
                    if (!root.TryGetProperty("type", out var type) || !root.TryGetProperty("message", out var message)
                        || !message.TryGetProperty("content", out var content)) continue;
                    if (type.ValueEquals("user"))
                    {
                        // 도구 결과도 user 로 적힌다 — 사용자가 한 말일 때만 새 차례다.
                        if (content.ValueKind == JsonValueKind.String || content.EnumerateArray().Any(b => b.GetProperty("type").ValueEquals("text"))) blocks.Clear();
                    }
                    else if (type.ValueEquals("assistant") && content.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var b in content.EnumerateArray().Where(b => b.GetProperty("type").ValueEquals("text")))
                            blocks.AddRange(Parse(b.GetProperty("text").GetString() ?? ""));
                    }
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { /* 적는 중이거나 모르는 꼴 */ }
            }
            return blocks.Distinct().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    /// <summary>돌릴 명령을 적어 두는 폴더(하루 지난 것은 치운다).</summary>
    public static string Folder => Path.Combine(AppPaths.AppDataDir, "terminal", "commands");

    /// <summary>
    /// 명령을 파일로 적고, 그 파일을 돌리는 셸 명령 한 줄을 만든다. 명령줄에 바로 싣지 않으므로 따옴표·여러 줄이 깨지지 않는다.
    /// PowerShell 은 글로 읽어 돌린다 — 스크립트 파일 실행을 막아 둔 PC(기본값)에서도 되고, 변수와 cd 가 그 창에 남아 다음 명령에 이어진다.
    /// </summary>
    public static (ShellKind Shell, string Line) Prepare(CommandBlock block)
    {
        string dir = Folder;
        Directory.CreateDirectory(dir);
        foreach (string old in Directory.EnumerateFiles(dir).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
        {
            try { File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에 */ }
        }

        // 글자로 시작해야 한다: 숫자로만 되었거나 "12e34567" 꼴이면 PowerShell 이 수로 읽어 파일을 찾지 못한다(서른 번에 한 번쯤 그랬다).
        string id = "c" + Guid.NewGuid().ToString("N")[..8], file = Path.Combine(dir, id);
        if (block.Shell == CommandShell.Cmd)
        {
            file += ".cmd";
            File.WriteAllText(file, BatchText(block.Text));
            return (ShellKind.Cmd, $"\"{file}\"");
        }

        if (block.Shell == CommandShell.Bash && ClaudeCli.LocateGitBash() is { } bash)
        {
            file += ".sh";
            File.WriteAllText(file, block.Text + "\n");
            File.WriteAllText(Path.Combine(dir, id + ".txt"), $"& '{Quote(bash)}' -l '{Quote(file.Replace('\\', '/'))}'");
        }
        else File.WriteAllText(file + ".txt", block.Text);
        return (ShellKind.PowerShell, $". claude-run {id}"); // Launcher.PrepareShell 이 심어 둔 함수
    }

    /// <summary>cmd 명령을 담은 배치 파일의 내용.</summary>
    public static string BatchText(string text) => "@chcp 65001 >nul\r\n" + ForBatchFile(text).Replace("\n", "\r\n") + "\r\n";

    /// <summary>
    /// 프롬프트에 치도록 적힌 cmd 명령을 배치 파일에서 똑같이 돌게 고친다: for 의 변수는 프롬프트에서 <c>%f</c>, 파일에서는 <c>%%f</c> 다
    /// (그대로 두면 파일에서는 문법 오류가 난다).
    /// </summary>
    public static string ForBatchFile(string text)
    {
        HashSet<char> names = [];
        foreach (Match m in ForVariableRegex().Matches(text))
        {
            char first = m.Groups["name"].Value[0], last = char.IsUpper(first) ? 'Z' : 'z';
            // for /f 는 조각(tokens)마다 다음 글자를 이어서 쓴다: %a %b %c …
            bool tokens = m.Groups["options"].Value.Contains("/f", StringComparison.OrdinalIgnoreCase);
            for (char c = first; c <= (tokens ? last : first); c++) names.Add(c);
        }
        return names.Count == 0 ? text : VariableUseRegex().Replace(text, m => names.Contains(m.Groups["name"].Value[0]) ? "%" + m.Value : m.Value);
    }

    private static string Quote(string s) => s.Replace("'", "''");
}

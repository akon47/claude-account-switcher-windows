using System.Diagnostics;
using System.IO;
using System.Text;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>앱 안 탭: 출력 훑기(제목·모드·링크), 주소 찾기, claude 상태 읽기, 가상 콘솔, 상태줄 스크립트의 상태 다리.</summary>
[Collection("AppPaths")]
public class TerminalTests
{
    private const string Esc = "\u001b";

    [Fact]
    public void Scanner_reads_title_even_when_split_across_chunks()
    {
        TerminalOutputScanner scanner = new();

        Assert.False(scanner.Scan($"hello {Esc}]0;✳ Fix lo"));
        Assert.Null(scanner.Title);
        Assert.True(scanner.Scan("gin bug\a more"));
        Assert.Equal("✳ Fix login bug", scanner.Title);

        // ESC \ 로 끝나는 꼴, 같은 제목이면 "바뀜"이 아니다
        Assert.False(scanner.Scan($"{Esc}]2;✳ Fix login bug{Esc}\\"));
        // 끝 표시 없이 다른 시퀀스가 이어지면 거기서 끝난 것으로 본다
        Assert.True(scanner.Scan($"{Esc}]2;other{Esc}[0m"));
        Assert.Equal("other", scanner.Title);
    }

    [Fact]
    public void Scanner_tracks_paste_and_mouse_modes()
    {
        TerminalOutputScanner scanner = new();
        Assert.False(scanner.BracketedPaste);
        Assert.False(scanner.MouseTracking);

        scanner.Scan($"{Esc}[?2004h{Esc}[?1000;1006h");
        Assert.True(scanner.BracketedPaste);
        Assert.True(scanner.MouseTracking);

        scanner.Scan($"{Esc}[?10");
        scanner.Scan("00l");
        Assert.False(scanner.MouseTracking);
        Assert.True(scanner.BracketedPaste);

        scanner.Scan($"{Esc}[?2004l");
        Assert.False(scanner.BracketedPaste);
    }

    [Fact]
    public void Scanner_remembers_hyperlink_targets_by_their_visible_text()
    {
        TerminalOutputScanner scanner = new();
        // 색 지정이 끼어 있고, 링크 글자가 두 줄에 걸쳐 다시 그려지는 경우
        scanner.Scan($"see {Esc}]8;;https://example.com/a/very/long/path{Esc}\\{Esc}[4mLearn{Esc}[0m more{Esc}[2;1Hnext line{Esc}]8;;{Esc}\\ tail");

        string line = "  see Learn more  ";
        Assert.Equal("https://example.com/a/very/long/path", scanner.HyperlinkAt(line, line.IndexOf("more", StringComparison.Ordinal)));
        Assert.Null(scanner.HyperlinkAt(line, 2)); // "see" 는 링크가 아니다
        Assert.Equal("https://example.com/a/very/long/path", scanner.HyperlinkAt("next line", 0));
        Assert.Null(scanner.HyperlinkAt(" tail", 1));
    }

    [Fact]
    public void Scanner_reads_working_or_idle_from_the_title_glyph()
    {
        TerminalOutputScanner scanner = new();
        Assert.Null(scanner.TitleShowsWorking);

        scanner.Scan($"{Esc}]0;Claude: 회사\a"); // 앱이 셸에 붙인 제목 — 상태 글리프가 아니다
        Assert.Null(scanner.TitleShowsWorking);

        scanner.Scan($"{Esc}]0;\u2733 Claude Code\a");
        Assert.False(scanner.TitleShowsWorking);

        scanner.Scan($"{Esc}]0;\u25D0 Fix login bug\a");
        Assert.True(scanner.TitleShowsWorking);
    }

    [Fact]
    public void Scanner_notices_the_status_query_once_and_reads_status_reports()
    {
        TerminalOutputScanner scanner = new();
        Assert.False(scanner.TakeStatusQuery());

        scanner.Scan($"{Esc}]7501;?{Esc}\\{Esc}[c");
        Assert.True(scanner.TakeStatusQuery());
        Assert.False(scanner.TakeStatusQuery());
        Assert.Null(scanner.Status);

        string message = Convert.ToBase64String(Encoding.UTF8.GetBytes("Bash: npm test"));
        scanner.Scan($"{Esc}]7501;state=blocked:kind=permission:app=claude-code:msg={message}\a");
        Assert.Equal(new ProgramStatus(ProgramState.Blocked, "permission", "Bash: npm test"), scanner.Status);

        scanner.Scan($"{Esc}]7501;state=working\a");
        Assert.Equal(ProgramState.Working, scanner.Status!.State);
        Assert.Null(scanner.Status.Kind);

        // 모르는 상태·깨진 보고는 버리고 직전 상태를 둔다
        scanner.Scan($"{Esc}]7501;state=dancing\a{Esc}]7501;nonsense\a");
        Assert.Equal(ProgramState.Working, scanner.Status.State);

        scanner.Scan($"{Esc}]7501;state=clear\a");
        Assert.Equal(ProgramState.Idle, scanner.Status.State);
    }

    [Theory]
    [InlineData("see https://example.com/docs/a?b=1 now", 10, "https://example.com/docs/a?b=1")]
    [InlineData("see https://example.com/docs/a?b=1 now", 2, null)]
    [InlineData("끝에 마침표 https://example.com/x.", 12, "https://example.com/x")]
    [InlineData("(https://example.com/x)", 5, "https://example.com/x")]
    [InlineData("https://en.wikipedia.org/wiki/Foo_(bar)", 5, "https://en.wikipedia.org/wiki/Foo_(bar)")]
    [InlineData("│ https://example.com/x │", 4, "https://example.com/x")]
    [InlineData("ftp://example.com/x", 3, null)]
    public void Url_is_found_under_the_clicked_character(string line, int index, string? expected) =>
        Assert.Equal(expected, TerminalLinks.UrlAt(line, index));

    [Fact]
    public void Status_is_read_from_the_json_claude_gives_the_status_line()
    {
        const string json = """
            { "model": { "id": "claude-opus-5-6", "display_name": "Opus 5.6" },
              "effort": { "level": "high" },
              "context_window": { "used_percentage": 42.5 },
              "rate_limits": { "five_hour": { "used_percentage": 23.5, "resets_at": 1738425600 },
                               "seven_day": { "used_percentage": 41.2, "resets_at": 1738857600 } } }
            """;

        var status = TerminalStatus.Parse(Encoding.UTF8.GetBytes(json));

        Assert.NotNull(status);
        Assert.Equal("Opus 5.6", status!.Model);
        Assert.Equal("high", status.Effort);
        Assert.Equal(42.5, status.ContextUsedPercent);
        Assert.Equal(76.5, status.Session!.RemainingPercent);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1738425600), status.Session.ResetsAt);
        Assert.Equal(58.8, status.Weekly!.RemainingPercent, 3);

        // 첫 답이 오기 전·API 키 계정: 한도와 컨텍스트가 없다
        var early = TerminalStatus.Parse("""{ "model": { "display_name": "Opus" }, "context_window": { "used_percentage": null } }"""u8);
        Assert.NotNull(early);
        Assert.Null(early!.Session);
        Assert.Null(early.Weekly);
        Assert.Null(early.ContextUsedPercent);

        Assert.Null(TerminalStatus.Parse("not json"u8));
    }

    [Fact]
    public async Task Pseudo_console_runs_a_program_and_reports_its_output_and_exit_code()
    {
        StringBuilder output = new();
        TaskCompletionSource<int> exited = new();
        var environment = new Dictionary<string, string?> { ["CAS_TEST_VALUE"] = "한글값" };

        using var pty = PseudoConsole.Start("cmd.exe /D /C \"echo value=%CAS_TEST_VALUE% & exit 7\"", Path.GetTempPath(), environment, 100, 30,
            data => { lock (output) output.Append(Encoding.UTF8.GetString(data.Span)); },
            code => exited.TrySetResult(code));

        Assert.Equal(7, await exited.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        lock (output) Assert.Contains("value=한글값", output.ToString());
    }

    [Fact]
    public async Task Pseudo_console_passes_typed_input_to_the_program()
    {
        StringBuilder output = new();
        TaskCompletionSource<int> exited = new();

        using var pty = PseudoConsole.Start("cmd.exe /D /Q", Path.GetTempPath(), null, 100, 30,
            data => { lock (output) output.Append(Encoding.UTF8.GetString(data.Span)); },
            code => exited.TrySetResult(code));
        pty.Write("echo typed-marker\r exit 3\r"u8);

        Assert.Equal(3, await exited.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        lock (output) Assert.Contains("typed-marker", output.ToString());
    }

    [Fact]
    public void Status_line_script_hands_the_status_to_a_tab_and_stays_silent_there()
    {
        using var h = new FakeHome();
        Profile p = new() { Name = "회사", Email = "dev@example.com", SubscriptionType = "max" };
        Directory.CreateDirectory(p.ConfigDir);
        string script = Path.Combine(p.ConfigDir, "cas-statusline.ps1");
        string json = """{"model":{"display_name":"Opus"},"session_name":"한글 이름","rate_limits":{"five_hour":{"used_percentage":25}}}""";

        // 글자 상태줄은 꺼 두고 탭만 쓰는 경우에도 스크립트는 깔린다
        StatusLineProvisioner.Ensure(p, showLine: false, bridge: true);
        Assert.True(File.Exists(script));

        string statusFile = Path.Combine(h.Root, "status.json");
        Assert.Equal("", RunScript(script, json, statusFile));
        Assert.Equal(json, File.ReadAllText(statusFile, Encoding.UTF8)); // 한글도 깨지지 않고 그대로
        Assert.Equal("", RunScript(script, json, statusFile: null));     // 새 창에서는 설정대로 조용하다

        // 글자 상태줄을 켠 계정: 새 창에서는 한 줄을 내고, 탭에서는 내지 않는다
        StatusLineProvisioner.Ensure(p, showLine: true, bridge: true);
        string line = RunScript(script, json, statusFile: null);
        Assert.Contains("dev@example.com", line);
        Assert.EndsWith("75%", line);
        Assert.Equal("", RunScript(script, json, statusFile));

        // 둘 다 끄면 걷어 낸다
        StatusLineProvisioner.Ensure(p, showLine: false, bridge: false);
        Assert.False(File.Exists(script));
    }

    /// <summary>claude 가 하듯 상태 JSON 을 표준 입력(UTF-8)으로 주고 스크립트를 돌려 표준 출력을 받는다.</summary>
    private static string RunScript(string script, string stdin, string? statusFile)
    {
        ProcessStartInfo psi = new("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (statusFile is null) psi.Environment.Remove(StatusLineProvisioner.StatusFileVariable);
        else psi.Environment[StatusLineProvisioner.StatusFileVariable] = statusFile;

        using var process = Process.Start(psi)!;
        byte[] bytes = Encoding.UTF8.GetBytes(stdin);
        process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(30_000));
        return output;
    }

    [Fact]
    public void A_tab_that_cannot_start_its_program_reports_it_so_the_app_can_open_a_window_instead()
    {
        using var home = new FakeHome();
        bool hostWasDisabled = TerminalHostLocator.Disabled;
        TerminalHostLocator.Disabled = true; // 앱이 직접 띄우는 길(호스트가 없는 PC·호스트를 못 띄운 때와 같다)
        try
        {
            string missing = Path.Combine(Path.GetTempPath(), "cas-no-such-" + Guid.NewGuid().ToString("N") + ".exe");
            Profile profile = new() { Id = "p1", Name = "A" };
            TerminalSession session = new(profile, new ShellCommand(missing, "", Path.GetTempPath(), null), TerminalKind.Chat);
            Exception? failure = null;
            session.StartFailed += (_, error) => failure = error;

            session.Connection.ReportSize(100, 30); // 크기를 알면 기다리지 않고 바로 띄운다
            session.Start();

            Assert.NotNull(failure);
            Assert.False(session.IsExited); // 듣는 쪽(앱)이 탭을 닫고 새 창으로 연다 — 탭에 오류를 적고 끝내지 않는다
            session.Dispose();

            // 듣는 쪽이 없으면 탭에 까닭을 적고 끝난 탭으로 남는다.
            TerminalSession alone = new(profile, new ShellCommand(missing, "", Path.GetTempPath(), null), TerminalKind.Chat);
            alone.Connection.ReportSize(100, 30);
            alone.Start();
            Assert.True(alone.IsExited);
            alone.Dispose();
        }
        finally
        {
            TerminalHostLocator.Disabled = hostWasDisabled;
        }
    }

    [Fact]
    public void Scanner_knows_when_the_program_is_on_the_full_screen()
    {
        // 다시 붙었을 때 "화면 다시 그리기"를 보낼지 가리는 데 쓴다: 전체 화면 프로그램에만 보낸다.
        TerminalOutputScanner scanner = new();
        scanner.Scan("plain output\r\n");
        Assert.False(scanner.AlternateScreen);
        scanner.Scan("\u001b[?1049h\u001b[?25l");
        Assert.True(scanner.AlternateScreen);
        scanner.Scan("\u001b[?10");
        scanner.Scan("49l"); // 조각 경계에 걸려도
        Assert.False(scanner.AlternateScreen);
    }
}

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

    [Fact]
    public void Only_fixed_width_fonts_are_offered_and_a_missing_font_falls_back_to_the_default()
    {
        var fonts = TerminalAppearance.MonospaceFonts();
        Assert.Contains("Consolas", fonts);
        Assert.DoesNotContain("Arial", fonts);
        Assert.DoesNotContain("Segoe UI", fonts);

        try
        {
            TerminalAppearance.FontFamily = "Consolas";
            Assert.Equal("Consolas", TerminalAppearance.ResolvedFontFamily);
            TerminalAppearance.FontFamily = "이 PC 에 없는 글꼴";
            Assert.Equal(TerminalAppearance.DefaultFontFamily, TerminalAppearance.ResolvedFontFamily);
        }
        finally { TerminalAppearance.FontFamily = null; }
    }

    [Fact]
    public void Dropped_files_become_paths_on_one_line_quoted_when_they_hold_spaces()
    {
        Assert.Equal(@"C:\work\a.png ", TerminalSession.FormatPaths([@"C:\work\a.png"]));
        Assert.Equal("\"C:\\my work\\스크린샷 1.png\" D:\\b.txt ", TerminalSession.FormatPaths([@"C:\my work\스크린샷 1.png", @"D:\b.txt"]));
        // 명령으로 읽힐 수 있는 것(따옴표·줄바꿈이 든 이름)은 넣지 않는다.
        Assert.Equal("", TerminalSession.FormatPaths(["C:\\a\"b.txt", "C:\\a\nb.txt", ""]));
    }

    [Fact]
    public void A_picture_on_the_clipboard_is_saved_as_a_png_file_to_paste_by_path()
    {
        using var home = new FakeHome();
        string folder = Path.Combine(home.Root, "pasted");
        string? saved = null;

        // 클립보드의 데이터 꼴(비트맵, 알파 자리가 0 으로 온다)을 그대로 만들어 넘긴다. 데이터 개체는 STA 스레드에서 다룬다.
        Thread thread = new(() =>
        {
            byte[] pixels = new byte[4 * 3 * 2];
            for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (0x10, 0x80, 0xF0, 0x00);
            var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(3, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, 12);
            saved = ClipboardHelper.SaveImage(new System.Windows.DataObject(System.Windows.DataFormats.Bitmap, bitmap), folder);

            Assert.Null(ClipboardHelper.SaveImage(new System.Windows.DataObject("글만 있다"), folder));
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.NotNull(saved);
        Assert.Equal(".png", Path.GetExtension(saved));
        using FileStream file = File.OpenRead(saved!);
        var frame = System.Windows.Media.Imaging.BitmapFrame.Create(file, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        Assert.Equal((3, 2), (frame.PixelWidth, frame.PixelHeight));
        byte[] read = new byte[4];
        new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), read, 4, 0);
        Assert.Equal(new byte[] { 0x10, 0x80, 0xF0, 0xFF }, read); // 색은 그대로, 투명하지 않게
    }

    [Fact]
    public void A_tab_name_given_by_the_user_replaces_the_folder_and_is_kept_in_the_record()
    {
        using var home = new FakeHome();
        TerminalSession session = new(new Profile { Id = "p1", Name = "A" }, new ShellCommand("cmd.exe", "", @"C:\work\site", null), TerminalKind.Chat);
        Assert.Equal("site", session.TabDetail);

        // 호스트가 쥔 탭은 기록이 있다 — 이름을 바꾸면 기록에도 적혀 앱을 다시 켜도 남는다.
        TerminalRecord.Save(session, new ShellCommand("cmd.exe", "", @"C:\work\site", null));
        session.CustomName = "결제 버그";
        Assert.Equal("결제 버그", session.TabDetail);
        Assert.Equal("결제 버그", Assert.Single(TerminalRecord.LoadAll()).Name);

        session.CustomName = null;
        Assert.Equal("site", session.TabDetail);
        Assert.Null(Assert.Single(TerminalRecord.LoadAll()).Name);

        // 기록이 없는 탭(이미 끝났거나 앱이 직접 쥔 탭)은 기록을 새로 만들지 않는다.
        TerminalRecord.Delete(session.Id);
        session.CustomName = "x";
        Assert.Empty(TerminalRecord.LoadAll());
        session.Dispose();
    }

    [Fact]
    public void Attention_hooks_are_added_beside_the_users_own_and_removed_without_touching_them()
    {
        // 사용자가 걸어 둔 훅이 있다: 같은 이름(PermissionRequest)에 하나, 우리가 쓰지 않는 이름(Stop)에 하나.
        var root = System.Text.Json.Nodes.JsonNode.Parse("""
            { "model": "opus",
              "hooks": { "PermissionRequest": [ { "matcher": "Bash", "hooks": [ { "type": "command", "command": "my-audit.exe" } ] } ],
                         "Stop": [ { "hooks": [ { "type": "command", "command": "notify.exe" } ] } ] } }
            """)!.AsObject();

        Assert.True(AttentionHooks.Apply(root, "powershell -File \"C:/x/cas-hook.ps1\""));
        var hooks = root["hooks"]!.AsObject();
        Assert.Equal(2, hooks["PermissionRequest"]!.AsArray().Count);            // 사용자 것 + 우리 것
        Assert.Equal("my-audit.exe", (string?)hooks["PermissionRequest"]![0]!["hooks"]![0]!["command"]);
        Assert.Equal("AskUserQuestion", (string?)hooks["PreToolUse"]![0]!["matcher"]); // 질문 도구에만 건다(도구를 쓸 때마다 부르지 않는다)
        Assert.Single(hooks["Elicitation"]!.AsArray());
        Assert.Single(hooks["Stop"]!.AsArray());

        Assert.False(AttentionHooks.Apply(root, "powershell -File \"C:/x/cas-hook.ps1\"")); // 다시 해도 바뀌는 것이 없다(늘어나지 않는다)
        Assert.True(AttentionHooks.Apply(root, "powershell -File \"D:/moved/cas-hook.ps1\"")); // 경로가 바뀌면 우리 것만 갈아 끼운다
        Assert.Equal(2, root["hooks"]!["PermissionRequest"]!.AsArray().Count);

        Assert.True(AttentionHooks.Apply(root, null)); // 걷어 내기
        hooks = root["hooks"]!.AsObject();
        Assert.Single(hooks["PermissionRequest"]!.AsArray());
        Assert.Equal("my-audit.exe", (string?)hooks["PermissionRequest"]![0]!["hooks"]![0]!["command"]);
        Assert.False(hooks.ContainsKey("PreToolUse"));
        Assert.False(hooks.ContainsKey("Elicitation"));
        Assert.Single(hooks["Stop"]!.AsArray());
        Assert.Equal("opus", (string?)root["model"]);

        // 훅이 우리 것뿐이었으면 hooks 자체가 사라진다.
        var bare = new System.Text.Json.Nodes.JsonObject();
        AttentionHooks.Apply(bare, "powershell -File \"C:/x/cas-hook.ps1\"");
        AttentionHooks.Apply(bare, null);
        Assert.Empty(bare);
    }

    [Fact]
    public void The_hook_script_records_what_claude_is_waiting_for_and_stays_silent()
    {
        using var home = new FakeHome();
        Profile p = new() { Id = "hook1", Name = "A" };
        AttentionHooks.Ensure(p, enabled: true);
        Assert.True(AttentionHooks.IsInstalled(p));
        string script = Path.Combine(p.ConfigDir, "cas-hook.ps1");
        string statusFile = Path.Combine(home.Root, "tab.json");

        // 이 앱의 탭이 아니면(환경 변수 없음) 아무것도 하지 않는다.
        Assert.Equal("", RunHook(script, null, """{"hook_event_name":"PermissionRequest","tool_name":"Bash"}"""));
        Assert.False(File.Exists(AttentionHooks.EventsFile(statusFile)));

        // 탭에서는 사건을 한 줄씩 적고, 아무것도 출력하지 않는다(출력이 있으면 claude 가 그것을 훅의 결정으로 읽는다).
        Assert.Equal("", RunHook(script, statusFile, """{"session_id":"s","hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{"command":"한글 \"따옴표\""}}"""));
        Assert.Equal("", RunHook(script, statusFile, """{"hook_event_name":"PreToolUse","tool_name":"AskUserQuestion"}"""));
        Assert.Equal("", RunHook(script, statusFile, """{"hook_event_name":"Elicitation","mcp_server_name":"x"}"""));
        string[] lines = File.ReadAllLines(AttentionHooks.EventsFile(statusFile));
        Assert.Equal(["PermissionRequest\tBash\t", "PreToolUse\tAskUserQuestion\t", "Elicitation\t\t"], lines); // 앱이 답할 준비가 안 됐으면 요청 번호가 없다

        Assert.Equal(ProgramStatus.Permission, AttentionHooks.Parse(lines[0])!.Kind);
        Assert.Equal(ProgramStatus.Question, AttentionHooks.Parse(lines[1])!.Kind);
        Assert.Equal(ProgramStatus.Question, AttentionHooks.Parse(lines[2])!.Kind);
        Assert.Equal(ProgramStatus.Question, AttentionHooks.Parse("PermissionRequest\tAskUserQuestion")!.Kind); // 질문 도구는 두 훅을 다 부른다
        Assert.Null(AttentionHooks.Parse("PreToolUse\tBash")); // 다른 도구는 기다림이 아니다

        AttentionHooks.Ensure(p, enabled: false);
        Assert.False(AttentionHooks.IsInstalled(p));
        Assert.False(File.Exists(script));
    }

    [Fact]
    public void A_tab_told_that_claude_is_waiting_needs_attention_until_the_user_acts()
    {
        using var home = new FakeHome();
        TerminalSession session = new(new Profile { Id = "p1", Name = "A" }, new ShellCommand("cmd.exe", "", Path.GetTempPath(), null), TerminalKind.Chat) { HasAttentionHooks = true };
        List<ProgramStatus?> notified = [];
        session.AttentionRequested += (_, status) => notified.Add(status);

        session.ReportWaiting(new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null));
        Assert.True(session.NeedsAttention);
        Assert.Equal(ProgramStatus.Permission, Assert.Single(notified)!.Kind);

        session.ReportWaiting(new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null)); // 같은 물음 — 또 알리지 않는다
        Assert.Single(notified);

        session.NoteUserAction(); // 답했다
        Assert.False(session.NeedsAttention);
        Assert.Null(session.Program);
        session.Dispose();
    }

    // 권한을 물으며 멈췄는데 훅이 늦으면 "작업이 끝났어요"가 먼저 뜨고 권한 확인 창이 이어 떴다. claude 가 적어 둔 상태가 "묻는 중"이면 기다린다.
    [Fact]
    public void A_question_whose_hook_is_late_is_not_reported_as_finished()
    {
        using var home = new FakeHome();
        Profile p = new() { Id = "p1", Name = "A" };
        string folder = Path.Combine(home.Root, "work"), sessions = Path.Combine(p.ConfigDir, "sessions");
        Directory.CreateDirectory(sessions);
        using var me = Process.GetCurrentProcess();
        void Status(string status) => File.WriteAllText(Path.Combine(sessions, me.Id + ".json"), new System.Text.Json.Nodes.JsonObject
        {
            ["pid"] = me.Id, ["procStart"] = me.StartTime.ToFileTimeUtc().ToString(), ["sessionId"] = "s", ["cwd"] = folder, ["status"] = status,
        }.ToJsonString());
        TerminalSession session = new(p, new ShellCommand("cmd.exe", "", folder, null), TerminalKind.Chat) { HasAttentionHooks = true };
        List<ProgramStatus?> notified = [];
        session.AttentionRequested += (_, status) => notified.Add(status);
        var due = DateTime.Now;
        void Stop() => typeof(TerminalSession).GetField("_idleNotifyAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(session, due);

        Status("waiting");
        Stop();
        session.Tick(due.AddSeconds(5));
        Assert.Empty(notified);
        Assert.False(session.HasUnread);
        session.ReportWaiting(new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null)); // 늦게 온 훅
        session.Tick(due.AddSeconds(6));
        Assert.Equal(ProgramStatus.Permission, Assert.Single(notified)!.Kind);
        session.NoteUserAction();

        notified.Clear();
        Stop();
        session.Tick(due.AddSeconds(16)); // 훅이 끝내 오지 않았다 — 끝났다고 하지 않고 확인이 필요하다고 한다
        Assert.Equal(ProgramState.Blocked, Assert.Single(notified)!.State);

        notified.Clear();
        Status("idle");
        Stop();
        session.Tick(due.AddSeconds(1));
        Assert.Equal(ProgramState.Done, Assert.Single(notified)!.State);
        session.Dispose();
    }

    private static string RunHook(string script, string? statusFile, string stdin)
    {
        ProcessStartInfo info = new("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script }) info.ArgumentList.Add(arg);
        if (statusFile is null) info.Environment.Remove(StatusLineProvisioner.StatusFileVariable);
        else info.Environment[StatusLineProvisioner.StatusFileVariable] = statusFile;

        using var process = Process.Start(info)!;
        process.StandardInput.Write(stdin);
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }
}

using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.TerminalHost;
using ClaudeAccountSwitcher.ViewModels;
using Microsoft.Terminal.Wpf;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 탭이 뜻밖의 일을 견디는 것: 호스트가 끝났거나 기록을 읽을 수 없을 때, 아주 큰 붙여넣기, 오래 쌓인 출력, 죽은 프로그램, 다시 켠 뒤 잇기.
/// </summary>
[Collection("AppPaths")]
public sealed class TerminalResilienceTests : IDisposable
{
    private const string Esc = "\u001b";
    private static readonly string HostPath = Path.Combine(AppContext.BaseDirectory, "terminal-host", HostProtocol.HostFileName);
    private static readonly FieldInfo ResolvedHost = typeof(TerminalHostLocator).GetField("_resolved", BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly FakeHome _home = new();
    private readonly Profile _profile = new() { Id = "acct", Name = "A" };
    private readonly string _folder;

    public TerminalResilienceTests()
    {
        _folder = Path.Combine(_home.Root, "work");
        Directory.CreateDirectory(_folder);
        Directory.CreateDirectory(AppPaths.TerminalStatusDir);
        Directory.CreateDirectory(AppPaths.TerminalRecordsDir);
    }

    public void Dispose()
    {
        ResolvedHost.SetValue(null, null);
        foreach (var host in OurHosts()) { host.Kill(); host.WaitForExit(5000); }
        _home.Dispose();
    }

    // 이 시험의 출력 폴더에서 뜬 호스트만(쓰고 있는 앱의 호스트는 경로가 달라 걸리지 않는다).
    private static List<Process> OurHosts() => [.. Process.GetProcessesByName(Path.GetFileNameWithoutExtension(HostPath)).Where(p =>
    {
        try { return string.Equals(p.MainModule?.FileName, HostPath, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    })];

    private static void Sta(Action body)
    {
        Exception? error = null;
        Thread thread = new(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); // 앱의 UI 스레드처럼
            try { body(); }
            catch (Exception ex) { error = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static bool Pump(Func<bool> until, double seconds)
    {
        for (var watch = Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < seconds; Thread.Sleep(20))
        {
            DispatcherFrame frame = new();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.SystemIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            if (until()) return true;
        }
        return until();
    }

    private ShellCommand Cmd() => new(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/D /Q /K echo ready", _folder, null);

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    // 규약대로 말하는 가짜 호스트.
    private sealed class FakeHost : IDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly StringBuilder _input = new();

        public FakeHost(string id, string replay, int delay = 0)
        {
            _pipe = new(HostProtocol.PipeName(id), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            _ = Task.Run(async () =>
            {
                await _pipe.WaitForConnectionAsync();
                await Task.Delay(delay);
                Send(replay);
                while (await HostProtocol.ReadAsync(_pipe) is var (type, payload))
                    if (type == HostProtocol.Input) lock (_input) _input.Append(Encoding.UTF8.GetString(payload));
            });
        }

        public void Send(string text) => HostProtocol.Write(_pipe, HostProtocol.Output, Encoding.UTF8.GetBytes(text));

        public string Received { get { lock (_input) return _input.ToString(); } }

        public void Dispose() => _pipe.Dispose();
    }

    private void OnTab(string replay, TerminalKind kind, Action<TerminalSession, FakeHost> body, int delay = 0) => Sta(() =>
    {
        string id = NewId();
        using FakeHost host = new(id, replay, delay);
        TerminalSession session = new(_profile, Cmd() with { FileName = SystemTools.PowerShell }, kind, id);
        Assert.True(session.Reattach());
        try { body(session, host); }
        finally { session.Detach(); }
    });

    // ---------------------------------------------------------------- 호스트와 기록

    [Fact]
    public void Starting_up_does_not_wait_for_hosts_that_ended_with_the_PC()
    {
        for (int i = 0; i < 6; i++)
        {
            string id = NewId();
            File.WriteAllText(TerminalRecord.PathOf(id), JsonSerializer.Serialize(new TerminalRecord { Id = id, ProfileId = "acct", FileName = "cmd.exe", WorkingDirectory = _folder }));
        }
        using TerminalService service = new();
        var watch = Stopwatch.StartNew();
        Assert.Equal(0, service.RestoreSessions([_profile]));
        Assert.True(watch.ElapsedMilliseconds < 1800, $"{watch.ElapsedMilliseconds} ms");
        Assert.Empty(Directory.GetFiles(AppPaths.TerminalRecordsDir));
    }

    [Theory]
    [InlineData("intact")]
    [InlineData("broken")]
    [InlineData("locked")]
    public void A_running_tab_is_joined_again_even_when_its_record_cannot_be_read(string record) => Sta(() =>
    {
        ResolvedHost.SetValue(null, HostPath);
        TerminalService first = new();
        var tab = first.Open(_profile, Cmd(), TerminalKind.Chat);
        Assert.True(Pump(() => tab.SurvivesApp, 20));
        string path = TerminalRecord.PathOf(tab.Id);
        first.Dispose(); // 앱이 떠난다

        FileStream? hold = null;
        if (record == "broken") File.WriteAllText(path, "{\"Id\":");
        if (record == "locked") hold = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
        TerminalService second = new();
        int opened = 0;
        second.RestoreSessions([_profile], (_, _) => { opened++; return Cmd(); });
        hold?.Dispose();

        var back = Assert.Single(second.Sessions);
        Assert.Equal((tab.Id, 0), (back.Id, opened)); // 새로 띄우지 않았다
        Assert.Single(OurHosts());
        Assert.True(File.Exists(path)); // 다음에도 다시 붙을 수 있다
        second.Close(back);
        Assert.True(Pump(() => OurHosts().Count == 0, 10));
        second.Dispose();
    });

    [Fact]
    public void A_record_that_is_only_locked_is_not_deleted()
    {
        string locked = TerminalRecord.PathOf("locked"), broken = TerminalRecord.PathOf("broken");
        File.WriteAllText(locked, JsonSerializer.Serialize(new TerminalRecord { Id = "locked" }));
        File.WriteAllText(broken, "{");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Delete)) Assert.Empty(TerminalRecord.LoadAll());
        Assert.False(File.Exists(broken));
        Assert.Equal("locked", Assert.Single(TerminalRecord.LoadAll()).Id);
    }

    [Fact]
    public void A_host_that_could_not_start_its_program_is_not_waited_for()
    {
        HostSpec spec = new() { PipeName = HostProtocol.PipeName(NewId()), CommandLine = "cas-no-such-program.exe", WorkingDirectory = _folder };
        var watch = Stopwatch.StartNew();
        Assert.Throws<InvalidOperationException>(() => HostedTerminal.Start(HostPath, spec, _ => { }, _ => { }));
        Assert.True(watch.Elapsed.TotalSeconds < 6, $"{watch.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public void A_host_that_cannot_be_reached_is_not_left_running()
    {
        string name = HostProtocol.PipeName(NewId());
        using NamedPipeServerStream other = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using NamedPipeClientStream busy = new(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        busy.Connect(2000); // 통로가 이미 쓰이고 있다
        Assert.Throws<InvalidOperationException>(() => HostedTerminal.Start(HostPath,
            new HostSpec { PipeName = name, CommandLine = Cmd().CommandLine, WorkingDirectory = _folder }, _ => { }, _ => { }));
        for (int i = 0; i < 50 && OurHosts().Count > 0; i++) Thread.Sleep(100);
        Assert.Empty(OurHosts());
    }

    [Fact]
    public void A_huge_paste_does_not_cut_the_tab_off()
    {
        int? exit = null;
        var terminal = HostedTerminal.Start(HostPath, new HostSpec { PipeName = HostProtocol.PipeName(NewId()), CommandLine = Cmd().CommandLine, WorkingDirectory = _folder },
            _ => { }, code => exit = code);
        byte[] big = new byte[17 * 1024 * 1024];
        Array.Fill(big, (byte)'a');
        terminal.Write(big);
        for (int i = 0; i < 30 && exit is null; i++) Thread.Sleep(100);
        Assert.Null(exit);
        terminal.Close();
    }

    // ---------------------------------------------------------------- 오래 쌓인 출력

    [Fact]
    public void A_screen_attached_late_still_gets_the_terminal_modes()
    {
        TerminalConnection connection = new();
        connection.Write($"{Esc}[?9001h{Esc}[?1049h{Esc}[?1000h{Esc}[?1006h{Esc}[?2004h{Esc}[?1002h{Esc}[?1002l");
        string frame = $"{Esc}[5;1H{Esc}[38;5;174mWorking{Esc}[0m";
        for (int n = 0; n < 2_300_000; n += frame.Length) connection.Write(frame);

        StringBuilder shown = new();
        connection.TerminalOutput += (_, e) => shown.Append(e.Data);
        ((ITerminalConnection)connection).Start();
        string text = shown.ToString();
        Assert.True(text.Length < 2_200_000);
        foreach (string mode in (string[])["?9001h", "?1049h", "?1000h", "?1006h", "?2004h"]) Assert.Contains(mode, text);
        Assert.DoesNotContain("?1002h", text); // 껐던 것은 켜지 않는다
        // 시퀀스 가운데에서 잘랐으면 그 조각이 글자로 남는다.
        string letters = System.Text.RegularExpressions.Regex.Replace(text, @"\u001b\[[\d;?]*[A-Za-z]", "");
        Assert.Matches("^(?:Working|orking|rking|king|ing|ng|g)?(?:Working)*$", letters);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(6000)]
    public void The_replay_of_a_shell_does_not_spill_the_full_screen_program_that_ran_in_it(int frames)
    {
        OutputHistory history = new(64 * 1024);
        void Out(string s) => history.Append(Encoding.UTF8.GetBytes(s));
        Out($"PS> claude\r\n{Esc}[?1049h{Esc}[?1000h");
        for (int i = 0; i < frames; i++) Out($"{Esc}[3;1Hframe {i}\r\n");
        Out($"{Esc}[?1000l{Esc}[?1049l안녕 PS> ");
        string replay = Encoding.UTF8.GetString(history.Replay());
        Assert.True(replay.IndexOf("?1049h", StringComparison.Ordinal) is >= 0 and var enter && enter < replay.IndexOf("frame", StringComparison.Ordinal));
        Assert.EndsWith($"{Esc}[?1000l{Esc}[?1049l안녕 PS> ", replay);
    }

    [Theory]
    [InlineData($"{Esc}[?10", "49h", true)]
    [InlineData($"{Esc}]0;제", "목\a", false)]
    public void A_sequence_cut_by_reattaching_is_continued(string sent, string rest, bool alternate)
    {
        OutputHistory history = new(4096);
        history.Append(Encoding.UTF8.GetBytes($"{Esc}[?2004htext" + sent));
        string replay = Encoding.UTF8.GetString(history.Replay());
        Assert.EndsWith(sent, replay);
        TerminalOutputScanner scanner = new();
        scanner.Scan(replay + rest);
        Assert.True(scanner.BracketedPaste);
        Assert.Equal(alternate, scanner.AlternateScreen);
        if (!alternate) Assert.Equal("제목", scanner.Title);
    }

    // ---------------------------------------------------------------- 탭의 상태

    [Fact]
    public void A_status_that_was_locked_for_a_moment_is_read_on_the_next_tick()
    {
        using TerminalService service = new();
        var tab = service.Open(_profile, Cmd(), TerminalKind.Chat);
        File.WriteAllText(tab.StatusFile, """{"session_id":"0b6f3c1e-58a4-4f0e-9a51-6d2f0c7a9e11"}""");
        using (new FileStream(tab.StatusFile, FileMode.Open, FileAccess.Read, FileShare.None)) service.ReadNow();
        Assert.Null(tab.Status);
        service.ReadNow();
        Assert.NotNull(tab.Status);
    }

    [Theory]
    [InlineData("\u2733 Fix login")]
    [InlineData("Claude: A")] // claude 가 죽어 셸이 되돌린 제목
    [InlineData("")]
    public void A_tab_stops_showing_work_when_the_working_title_goes_away(string title) =>
        OnTab($"{Esc}]0;\u25D0 Fix login\a", TerminalKind.Chat, (session, host) =>
        {
            Assert.True(Pump(() => session.IsBusy, 5));
            host.Send($"{Esc}]0;{title}\a");
            Assert.True(Pump(() => { session.Tick(DateTime.Now); return !session.IsBusy; }, 5), $"title is '{session.ProgramTitle}'");
        });

    [Fact]
    public void A_full_screen_program_is_asked_to_redraw_even_when_the_host_is_slow() =>
        OnTab($"{Esc}[?1049h", TerminalKind.Chat, (session, host) =>
        {
            Pump(() => false, 0.2);
            session.Connection.ReportSize(100, 30);
            Assert.True(Pump(() => host.Received.Contains('\f'), 6));
        }, delay: 1200);

    [Theory]
    [InlineData("https://example.com/a", "https://example.com/a", null)]
    [InlineData("file:///C:/work/shop/Views/Main.xaml", null, @"C:\work\shop\Views\Main.xaml")]
    [InlineData("vscode://file/C:/a", null, null)]
    public void A_link_under_the_mouse_is_one_the_app_can_open(string uri, string? web, string? file) =>
        OnTab($"Update({Esc}]8;;{uri}{Esc}\\Views\\Main.xaml{Esc}]8;;{Esc}\\)\r\n", TerminalKind.Chat, (session, _) =>
        {
            const string Row = "Update(Views\\Main.xaml)";
            Pump(() => (session.LinkAt(Row, 10) ?? session.FileLinkAt(Row, 10)) is not null, 2);
            Assert.Equal((web, file), (session.LinkAt(Row, 10), session.FileLinkAt(Row, 10)));
        });

    // ---------------------------------------------------------------- 쉬는 셸

    [Theory]
    [InlineData("\r")]
    [InlineData("\u001b[13;28;13;1;0;1_")] // win32 방식의 Enter
    public void A_shell_is_idle_only_until_Enter_is_pressed(string enter) =>
        OnTab($"{Esc}]0;Claude: ready 3\a", TerminalKind.Shell, (session, host) =>
        {
            Assert.True(Pump(() => session.ProgramTitle == "Claude: ready 3", 5));
            Assert.False(session.IsAtPrompt); // 다시 붙은 탭: 그동안 무엇을 띄웠는지 모른다
            host.Send($"{Esc}]0;Claude: ready 4\a");
            Assert.True(Pump(() => session.IsAtPrompt, 5));
            session.Connection.SendInput("python\u001b[13;28;13;0;0;1_"); // 글과 "Enter 를 뗌"은 실행이 아니다
            Assert.True(session.IsAtPrompt);
            session.Connection.SendInput(enter);
            Assert.False(session.IsAtPrompt);
            host.Send($"{Esc}]0;Claude: ready 5\a");
            Assert.True(Pump(() => session.IsAtPrompt, 5));
        });

    [Fact]
    public void A_real_shell_announces_every_prompt()
    {
        Directory.CreateDirectory(_profile.ConfigDir);
        var (_, line) = CommandBlocks.Prepare(new CommandBlock(CommandShell.PowerShell, "'first'"));
        var command = Launcher.PrepareShell(_profile, _folder, ShellKind.PowerShell, line);
        TerminalOutputScanner scanner = new();
        StringBuilder screen = new();
        var decoder = Encoding.UTF8.GetDecoder();
        using PseudoConsole console = PseudoConsole.Start(command.CommandLine, _folder, null, 120, 30, data =>
        {
            char[] chars = new char[data.Length];
            int count = decoder.GetChars(data.Span, chars, false);
            lock (scanner) { scanner.Scan(chars.AsSpan(0, count)); screen.Append(chars, 0, count); }
        }, _ => { });
        bool Titled(string title)
        {
            for (int i = 0; i < 900; i++, Thread.Sleep(100)) lock (scanner) if (scanner.Title == title) return true;
            return false;
        }
        Assert.True(Titled(Launcher.PromptTitle + "1"), $"title={scanner.Title}\n{screen}");
        Thread.Sleep(300);
        console.Write("Read-Host ask\r"u8);
        Thread.Sleep(1500);
        lock (scanner) Assert.Equal(Launcher.PromptTitle + "1", scanner.Title); // 물음이 떠 있는 동안 제목은 그대로다 — Enter 로 가려야 한다
        console.Write("answer\r"u8);
        Assert.True(Titled(Launcher.PromptTitle + "2"), $"title={scanner.Title}\n{screen}");
        lock (scanner) Assert.Contains("PS ", screen.ToString()); // 원래 프롬프트가 그대로 보인다
    }

    // ---------------------------------------------------------------- 배치와 다시 열기

    [Fact]
    public void Dropping_a_tab_on_the_edge_of_the_empty_window_leaves_no_empty_pane()
    {
        using TerminalService terminals = new();
        TerminalWorkspace workspace = new(terminals, null!, null!, null!, null!, null!);
        var tab = terminals.Open(_profile, Cmd(), TerminalKind.Chat);
        workspace.Detach(tab);
        Assert.True(workspace.Split(tab, workspace.Main.ActiveGroup, SplitSide.Right));
        Assert.Same(tab, Assert.Single(Assert.Single(workspace.Main.Root.Groups).Tabs));
        Assert.Same(workspace.Main.Root, workspace.Main.ActiveGroup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // worktree 폴더를 이미 지웠다 — 적어 둔 폴더에서 새 대화
    public void A_tab_that_moved_into_a_worktree_is_reopened_there(bool exists)
    {
        const string Id = "0b6f3c1e-58a4-4f0e-9a51-6d2f0c7a9e11";
        string worktree = Path.Combine(_folder, ".claude", "worktrees", "calm-fox");
        if (exists) Directory.CreateDirectory(worktree);
        string projects = Path.Combine(_profile.ConfigDir, "projects", ProjectFolderEncoder.Encode(worktree));
        Directory.CreateDirectory(projects);
        File.WriteAllLines(Path.Combine(projects, Id + ".jsonl"),
            [JsonSerializer.Serialize(new { type = "user", cwd = _folder }), "{\"cwd\":", JsonSerializer.Serialize(new { type = "user", cwd = worktree })]);
        RememberedTab tab = new() { Id = "t", ProfileId = "acct", WorkingDirectory = _folder, SessionId = Id };
        var found = tab.InConversationFolder(_profile);
        Assert.Equal(exists ? worktree : _folder, found.WorkingDirectory);
        Assert.Equal(exists ? Id : null, found.ResumableSession(_profile));
    }

    // ---------------------------------------------------------------- 명령을 쳐 넣다 물러나기

    // 화면의 글자를 읽을 수 있는 보이지 않는 글 칸 — claude 의 입력칸 노릇을 한다.
    private sealed class Prompt : IDisposable
    {
        private readonly System.Windows.Controls.TextBox _box = new() { AcceptsReturn = true, Width = 700, Height = 300 };
        private readonly System.Windows.Interop.HwndSource _source;

        public Prompt(TerminalSession session, string draft)
        {
            Draft = draft;
            _source = new(new System.Windows.Interop.HwndSourceParameters("prompt", 700, 300)
                { WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080, PositionX = -31000, PositionY = -31000 }) { RootVisual = _box };
            Draw();
            session.ScreenWindow = _source.Handle;
            session.Connection.InputReceived += Type;
        }

        public string Draft { get; private set; }

        public int Entered { get; private set; }

        private void Type(string text)
        {
            foreach (char c in text)
            {
                if (c == '\x7f') Draft = Draft.Length > 0 ? Draft[..^1] : "";
                else if (c == '\r') Entered++;
                else Draft += c;
            }
            Draw();
        }

        private void Draw() => _box.Text = "answer\r\n──────────\r\n❯ " + Draft + "\r\n──────────\r\n  auto mode";

        public void Dispose() => _source.Dispose();
    }

    [Theory]
    [InlineData("", null, "/reload-plugins", 1)]
    [InlineData("fix the login", null, "fix the login", 0)]
    [InlineData("fix the login", " page", "fix the login page", 0)]
    public void What_the_user_was_writing_stays_when_the_command_backs_off(string draft, string? typed, string expected, int entered) =>
        OnTab("", TerminalKind.Chat, (session, _) =>
        {
            using Prompt screen = new(session, draft);
            var run = session.RunClaudeCommandAsync("/reload-plugins");
            Assert.True(Pump(() => screen.Draft.Contains("/reload-plugins"), 30), "the command was not typed");
            foreach (char c in typed ?? "") session.Connection.SendInput(c.ToString());
            Assert.True(Pump(() => run.IsCompleted, 60));
            Assert.Equal((expected, entered, entered == 1), (screen.Draft, screen.Entered, run.Result));
        });

    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { " ", "page" }, " page")]
    [InlineData(new[] { "\u001b[80;25;112;1;0;1_", "\u001b[80;25;112;0;0;1_", "\u001b[I" }, "p")] // win32 방식의 키 · 포커스
    [InlineData(new[] { "ab", "\x7f" }, "a")]
    [InlineData(new[] { "\u001b[D" }, null)] // 커서를 옮겼다 — 아무것도 지우지 않는다
    public void Backing_off_removes_only_the_command(string[] typed, string? kept)
    {
        const string Command = "/reload-plugins";
        var type = typeof(TerminalSession).GetNestedType("TypedMeanwhile", BindingFlags.NonPublic)!;
        object meanwhile = Activator.CreateInstance(type, Command.Length)!;
        foreach (string data in typed) type.GetMethod("Add")!.Invoke(meanwhile, [data]);
        string undo = (string)type.GetMethod("Undo")!.Invoke(meanwhile, [])!;
        Assert.Equal(kept is null ? "" : new string('\x7f', Command.Length + kept.Length) + kept, undo);
    }
}

using System.IO;
using System.Text;
using ClaudeAccountSwitcher.Services.Terminal;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 터미널 호스트를 실제로 띄워 본다: 프로그램 실행 · 출력 · 앱이 떨어져 나간 뒤에도 살아 있기 · 다시 붙었을 때 지난 화면 되살리기 ·
/// 종료 코드 · 탭 닫기. 호스트 exe 는 시험 빌드가 <c>terminal-host\</c> 로 복사해 둔다.
/// </summary>
[Collection("AppPaths")]
public class TerminalHostTests : IDisposable
{
    private static readonly string HostPath = Path.Combine(AppContext.BaseDirectory, "terminal-host", HostProtocol.HostFileName);

    private readonly FakeHome _home = new();
    private readonly string _id = Guid.NewGuid().ToString("N")[..12];
    private readonly StringBuilder _output = new();
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose()
    {
        // 시험이 중간에 실패해도 호스트를 남기지 않는다.
        HostedTerminal.Attach(HostProtocol.PipeName(_id), _ => { }, _ => { })?.Close();
        _home.Dispose();
    }

    private HostSpec Spec(string commandLine, string? recordFile = null) => new()
    {
        PipeName = HostProtocol.PipeName(_id),
        CommandLine = commandLine,
        WorkingDirectory = Path.GetTempPath(),
        Environment = new() { ["CAS_HOST_TEST"] = "값" },
        Columns = 100,
        Rows = 30,
        RecordFile = recordFile,
    };

    private void Collect(ReadOnlyMemory<byte> data)
    {
        lock (_output) _output.Append(Encoding.UTF8.GetString(data.Span));
    }

    private async Task WaitForAsync(string marker, StringBuilder? from = null)
    {
        from ??= _output;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            lock (from) if (from.ToString().Contains(marker, StringComparison.Ordinal)) return;
            await Task.Delay(50);
        }
        string seen;
        lock (from) seen = from.ToString();
        Assert.Fail($"'{marker}' 가 출력에 나타나지 않았다. 받은 출력: {seen}");
    }

    [Fact]
    public async Task Host_keeps_the_program_alive_while_the_app_is_away_and_replays_the_screen_on_return()
    {
        Assert.True(File.Exists(HostPath), $"호스트 exe 가 없다: {HostPath}");
        string record = Path.Combine(_home.Root, "record.json");
        File.WriteAllText(record, "{}");

        var first = HostedTerminal.Start(HostPath, Spec("cmd.exe /D /Q", record), Collect, code => _exited.TrySetResult(code));
        Assert.True(first.SurvivesApp);
        first.Write("echo before-%CAS_HOST_TEST%\r"u8);
        await WaitForAsync("before-값");

        // 앱이 떠난다(종료·업데이트). 프로그램은 계속 돌아야 한다.
        first.Detach();
        await Task.Delay(300);
        Assert.False(_exited.Task.IsCompleted);
        Assert.True(File.Exists(record));

        // 앱이 돌아왔다: 지난 화면이 다시 오고, 입력도 그대로 통한다.
        StringBuilder second = new();
        TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var again = HostedTerminal.Attach(HostProtocol.PipeName(_id), data => { lock (second) second.Append(Encoding.UTF8.GetString(data.Span)); },
            code => exited.TrySetResult(code));
        Assert.NotNull(again);
        await WaitForAsync("before-값", second);

        again!.Write("echo after-return\r"u8);
        await WaitForAsync("after-return", second);
        again.Resize(80, 20);

        // 프로그램이 끝나면 종료 코드가 오고, 호스트가 자기 기록을 치우고 끝난다.
        again.Write("exit 5\r"u8);
        Assert.Equal(5, await exited.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        for (int i = 0; i < 40 && File.Exists(record); i++) await Task.Delay(100);
        Assert.False(File.Exists(record));
        Assert.Null(HostedTerminal.Attach(HostProtocol.PipeName(_id), _ => { }, _ => { }));
    }

    [Fact]
    public async Task Returning_to_a_full_screen_program_restores_the_keyboard_mode_the_console_asked_for()
    {
        // 가상 콘솔은 시작할 때 터미널에 "키를 win32 방식으로 보내라"(?9001h)고 한다. 전체 화면 프로그램(claude)에 다시 붙을 때는
        // 지난 출력을 다시 흘리지 않으므로 그 모드를 따로 되살려야 한다 — 빠지면 Esc 가 날것으로 나가 프로그램이 받지 못한다.
        const string Win32Input = "\u001b[?9001h", AlternateScreen = "\u001b[?1049h";
        var first = HostedTerminal.Start(HostPath, Spec("cmd.exe /D /Q"), Collect, code => _exited.TrySetResult(code));
        first.Write("powershell -NoProfile -Command \"[Console]::Write([char]27 + '[?1049h' + 'in-' + 'alt')\"\r"u8);
        await WaitForAsync("in-alt");
        bool asked, passedThrough;
        lock (_output)
        {
            asked = _output.ToString().Contains(Win32Input, StringComparison.Ordinal);
            // Windows 11 21H2(22000) 의 가상 콘솔은 전체 화면 전환을 스스로 그려 버리고 ?1049h 를 넘기지 않는다 →
            // 호스트는 전체 화면인 줄 모르고 평소처럼 지난 출력을 다시 흘린다(그 출력이 곧 콘솔이 그린 화면이다).
            passedThrough = _output.ToString().Contains(AlternateScreen, StringComparison.Ordinal);
        }

        first.Detach();
        await Task.Delay(300);

        StringBuilder second = new();
        var again = HostedTerminal.Attach(HostProtocol.PipeName(_id), data => { lock (second) second.Append(Encoding.UTF8.GetString(data.Span)); }, _ => { });
        Assert.NotNull(again);
        if (!passedThrough)
        {
            await WaitForAsync("in-alt", second); // 전체 화면 신호가 없는 Windows: 지난 출력을 다시 흘려 화면을 되살린다
            again!.Close();
            return;
        }
        await WaitForAsync(AlternateScreen, second);
        await Task.Delay(300);
        string replay;
        lock (second) replay = second.ToString();
        Assert.DoesNotContain("in-alt", replay); // 전체 화면이면 지난 출력을 다시 흘리지 않는다(프로그램이 새로 그린다)
        if (asked) Assert.Contains(Win32Input, replay); // 이 Windows 의 가상 콘솔이 요청했다면 반드시 되살린다
        again!.Close();
    }

    [Fact]
    public async Task Closing_the_tab_ends_the_program_and_the_host()
    {
        var terminal = HostedTerminal.Start(HostPath, Spec("cmd.exe /D /Q"), Collect, code => _exited.TrySetResult(code));
        terminal.Write("echo ready\r"u8);
        await WaitForAsync("ready");

        terminal.Close();

        // 호스트가 사라질 때까지 기다린다(통로가 없어지면 다시 붙을 수 없다).
        HostedTerminal? late = null;
        for (int i = 0; i < 40; i++)
        {
            late = HostedTerminal.Attach(HostProtocol.PipeName(_id), _ => { }, _ => { });
            if (late is null) break;
            late.Detach();
            await Task.Delay(150);
        }
        Assert.Null(late);
    }

    [Fact]
    public void Attaching_to_a_host_that_is_not_there_gives_nothing()
    {
        Assert.Null(HostedTerminal.Attach(HostProtocol.PipeName("nope" + _id), _ => { }, _ => { }));
    }
}

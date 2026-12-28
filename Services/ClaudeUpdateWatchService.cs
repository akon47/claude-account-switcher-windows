using System.Windows.Threading;
using ClaudeAccountSwitcher.Services.Terminal;

namespace ClaudeAccountSwitcher.Services;

/// <summary>탭에서 도는 claude 의 버전과, 그보다 새로 설치된 버전.</summary>
public sealed record ClaudeUpdate(string Running, string Installed);

/// <summary>
/// 탭이 켜진 뒤 claude 가 업데이트됐는지 지켜본다(claude 는 스스로 새 버전을 받아 놓고 "다시 시작하면 적용"이라고만 한다).
/// 화면의 글을 읽지 않고, 도는 claude 가 적어 둔 자기 버전과 설치된 실행 파일의 버전을 견준다 — 그래서 다른 탭이 받아 놓은 업데이트도 안다.
/// </summary>
public sealed class ClaudeUpdateWatchService(TerminalService terminals, ClaudeCliService cli) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private DispatcherTimer? _timer;
    private bool _checking;

    public void Start()
    {
        _timer = new DispatcherTimer(Interval, DispatcherPriority.Background, async (_, _) => await CheckAsync(), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    /// <summary>지금 한 번 살핀다(평소에는 5초마다 스스로 한다).</summary>
    public async Task CheckAsync()
    {
        // 위치를 여기서 다시 찾지 않는다: 업데이트가 파일을 바꾸는 순간에 찾으면 다른 곳의 claude 를 설치본으로 기억해 버린다.
        if (cli.Path is not { } path) return;
        await CheckAsync(await Task.Run(() => ClaudeCli.FileVersion(path)));
    }

    /// <summary>설치된 버전이 이것일 때 어느 탭이 뒤처졌는지 살핀다.</summary>
    public async Task CheckAsync(Version? installed)
    {
        if (installed is null || _checking) return; // 바꾸는 중이거나 버전을 알 수 없는 설치(npm)다
        _checking = true;
        try
        {
            var tabs = terminals.Sessions.Where(s => s is { Kind: TerminalKind.Chat, IsExited: false })
                .Select(s => (Tab: s, s.Profile.ConfigDir, s.WorkingDirectory, Id: terminals.Describe(s).SessionId)).ToList();
            var found = await Task.Run(() =>
            {
                var live = tabs.Select(t => t.ConfigDir).Distinct().ToDictionary(dir => dir, ClaudeSessions.LiveSessions);
                return tabs.Select(t => (t.Tab, ClaudeSessions.Find(live[t.ConfigDir], t.Id, t.WorkingDirectory)?.Version)).ToList();
            });
            foreach (var (tab, running) in found)
                tab.Update = ClaudeCli.ParseVersion(running) is { } version && version < installed ? new(running!, installed.ToString(3)) : null;
        }
        finally { _checking = false; }
    }

    public void Dispose() => _timer?.Stop();
}

using System.IO;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services.Terminal;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// MCP 서버 설정이 바뀌는 것을 지켜본다. 두 가지를 한다:
/// ① "모든 계정에 같은 설정"을 켰으면 ~/.claude.json 에 더하거나 뺀 서버를 곧바로 모든 계정에 맞춘다(예전에는 새로 띄울 때, 그것도 그 계정의
/// claude 가 하나도 돌지 않을 때만 맞춰서 탭을 늘 열어 두면 들어오지 않았다).
/// ② 탭이 켜진 뒤 그 탭이 읽는 서버 설정이 달라졌으면 탭에 적는다(<see cref="TerminalSession.McpChanged"/>) — 상태 막대에 [불러오기]가 뜬다.
/// </summary>
public sealed class McpWatchService(TerminalService terminals, ProfileStore store) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    // 탭마다 마지막으로 읽은 파일들의 시각 — 그대로면 다시 읽지 않는다.
    private readonly Dictionary<string, string> _stamps = [];
    private DispatcherTimer? _timer;
    private string? _sharedStamp;
    private bool _checking;

    public void Start()
    {
        _timer = new DispatcherTimer(Interval, DispatcherPriority.Background, async (_, _) => await CheckAsync(), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    /// <summary>지금 한 번 살핀다(평소에는 3초마다 스스로 한다).</summary>
    public async Task CheckAsync()
    {
        if (_checking) return; // 앞의 것이 아직 읽는 중이다
        _checking = true;
        try
        {
            var tabs = terminals.Sessions.Where(s => s is { Kind: TerminalKind.Chat, IsExited: false }).ToList();
            foreach (string gone in _stamps.Keys.Except(tabs.Select(t => t.Id)).ToList()) _stamps.Remove(gone);

            var work = tabs.Select(t => (Tab: t, Json: t.Profile.ClaudeJsonPath, Folder: t.WorkingDirectory, Known: _stamps.GetValueOrDefault(t.Id))).ToList();
            var changed = await Task.Run(() => work
                .Select(w => (w.Tab, w.Json, w.Folder, w.Known, Stamp: Stamp(McpServers.Files(w.Json, w.Folder)))).Where(w => w.Stamp != w.Known)
                .Select(w => (w.Tab, w.Stamp, Servers: McpServers.Fingerprint(w.Json, w.Folder))).ToList());
            foreach (var (tab, stamp, servers) in changed)
            {
                if (servers is null) continue; // 쓰는 중이라 읽지 못했다 — 다음에
                _stamps[tab.Id] = stamp;
                tab.ReportMcp(servers);
            }

            // 탭들의 처음 모습을 적어 둔 다음에 맞춘다 — 그래야 지금 들어가는 서버도 "바뀌었다"로 보인다.
            var profiles = store.Data.Profiles.ToList();
            if (store.Data.ShareConfig != true)
            {
                _sharedStamp = null;
                // 껐을 때 걷지 못한 계정(그때 claude 가 파일을 쥐고 있었거나 앱이 꺼졌다)이 있으면 다시 걷는다.
                await Task.Run(() => SharedConfig.ApplyAll(profiles.Where(SharedConfig.HasLeftovers), () => store.Data.ShareConfig == true));
                return;
            }
            _sharedStamp = await Task.Run(() => Share(profiles, _sharedStamp));
        }
        finally { _checking = false; }
    }

    // 다 맞췄으면 그때의 파일 시각을, 하나라도 못 했으면(claude 가 쓰는 중) null 을 돌려준다 — 다음에 다시 한다.
    private static string? Share(List<Profile> profiles, string? done)
    {
        string stamp = Stamp([ClaudeConfig.HomeConfigPath]) + "|" + string.Join(',', profiles.Select(p => p.Id));
        if (stamp == done) return done;
        bool all = true;
        foreach (var p in profiles) all &= SharedConfig.ApplyMcp(p);
        return all ? stamp : null;
    }

    private static string Stamp(IEnumerable<string> files) => string.Join('|', files.Select(f =>
    {
        FileInfo file = new(f);
        return file.Exists ? $"{file.LastWriteTimeUtc.Ticks}:{file.Length}" : "-";
    }));

    public void Dispose() => _timer?.Stop();
}

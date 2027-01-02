using System.Windows.Threading;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>한도가 얼마 남지 않았다. Weekly 면 주간 한도, 아니면 5시간 한도. Better 는 대신 쓸 만한 계정(없으면 null).</summary>
public sealed record LowUsageAlert(Profile Profile, bool Weekly, UsageWindow Window, Profile? Better);

/// <summary>
/// 관리 창을 열지 않아도 모든 구독 계정의 남은 한도를 10분마다 살핀다: 추이를 적고(<see cref="UsageHistory"/>), 한도가 10% 아래로
/// 떨어지는 순간 알린다. 탭의 claude 가 실시간으로 알려 준 값도 여기로 온다(<see cref="Observe"/>).
/// </summary>
public sealed class UsageMonitor
{
    /// <summary>남은 양이 이 아래로 떨어지면 알린다(%).</summary>
    public const double LowPercent = 10;

    private const double RecoveredPercent = 40;

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private readonly ProfileStore _store;
    private readonly UsageService _usage;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<(string Id, bool Weekly), double> _seen = [];
    private readonly Dictionary<(string Id, bool Weekly), DateTimeOffset?> _alerted = []; // 알린 한도 → 그 한도가 풀리는 시각
    private bool _busy;

    public UsageMonitor(ProfileStore store, UsageService usage, UsageHistory history, Terminal.TerminalService terminals)
    {
        _store = store;
        _usage = usage;
        var dispatcher = Dispatcher.CurrentDispatcher;
        usage.Fetched += (id, value) => dispatcher.BeginInvoke(() =>
        {
            history.Add(id, value, DateTimeOffset.Now);
            if (_store.Data.Profiles.FirstOrDefault(p => p.Id == id) is { } p) Observe(p, value);
        });
        terminals.StatusReported += (session, status) =>
        {
            if (!session.Profile.IsApiKey) Observe(session.Profile, new SessionUsage(status.Session, status.Weekly, []));
        };
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
        _timer.Tick += async (_, _) => await PollAsync();
    }

    /// <summary>한도가 10% 아래로 막 떨어졌다. 같은 한도는 다시 넉넉해질 때까지 한 번만 온다.</summary>
    public event Action<LowUsageAlert>? RunningLow;

    /// <summary>조회한 값으로 계정의 남은 한도나 로그인 상태가 바뀌었다(화면이 따라 그린다).</summary>
    public event Action<Profile>? Updated;

    public void Start()
    {
        _timer.Start();
        _ = PollAsync();
    }

    /// <summary>모든 구독 계정을 조회한다(5분 안에 조회한 값이 있으면 그것). 값은 <see cref="Profile.LastUsage"/> 에 들어간다.</summary>
    public async Task PollAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            foreach (var p in _store.Data.Profiles.Where(p => !p.IsApiKey && ProfileStore.HasLogin(p)).ToList())
            {
                var result = await _usage.GetSessionUsageAsync(_store.CredentialSources(p), p.Id);
                var before = (p.LastUsage, p.NeedsRelogin);
                if (result.State != UsageState.Unavailable) p.NeedsRelogin = result.NeedsRelogin;
                if (result.Usage is { } usage) p.LastUsage = usage;
                if (before != (p.LastUsage, p.NeedsRelogin)) Updated?.Invoke(p);
            }
        }
        catch { /* 다음 번에 다시 */ }
        finally { _busy = false; }

        // 바꿀 계정의 값이 오래돼 다시 확인하던 참이었으면, 새 값으로 한 번 더 본다.
        if (_recheck is not { } r) return;
        _recheck = null;
        CheckAutoSwitch(r.Profile, r.Usage, DateTimeOffset.Now, mayAsk: false);
    }

    /// <summary>
    /// 새 값을 본다. 직전에 본 값이 10% 위였는데 아래로 내려왔을 때만 알린다 — 앱을 켤 때 이미 낮은 계정까지 한꺼번에 알리지 않는다.
    /// 다 쓴 것(0%)은 탭의 "한도를 다 썼어요" 알림이 맡는다.
    /// </summary>
    public void Observe(Profile p, SessionUsage usage)
    {
        CheckAutoSwitch(p, usage, DateTimeOffset.Now);
        bool weekly = Crossed(p.Id, true, usage.Weekly), session = Crossed(p.Id, false, usage.Session);
        if (!weekly && !session) return;
        var window = weekly ? usage.Weekly! : usage.Session!; // 둘 다면 더 오래 막히는 주간을 말한다
        RunningLow?.Invoke(new LowUsageAlert(p, weekly, window, AccountAdvisor.Best(_store.Data.Profiles, DateTimeOffset.Now, p.Id, ClaudeModel.Of)));
    }

    /// <summary>
    /// 기본 계정의 한도가 바닥났고 넉넉히 남은 다른 계정이 있다 — 기본 계정을 그 계정으로 바꿀 때다(설정 "기본 계정의 한도를 다 쓰면 …"을
    /// 켰을 때만 온다). 바꾸는 일은 듣는 쪽이 한다.
    /// </summary>
    public event Action<Profile, Profile>? AutoSwitchDue;

    /// <summary>한 번 바꾸자고 한 뒤에는 이 시간 동안 다시 하지 않는다(사용자가 되돌렸을 때 곧바로 또 바꾸지 않게).</summary>
    internal static readonly TimeSpan AutoSwitchCooldown = TimeSpan.FromMinutes(30);

    private DateTimeOffset? _autoSwitchedAt;
    private (Profile Profile, SessionUsage Usage)? _recheck;

    /// <param name="mayAsk">바꿀 만한 계정의 값이 오래됐으면 서버에 다시 물어보고 정할지. 물어본 뒤의 두 번째 확인은 false.</param>
    internal void CheckAutoSwitch(Profile p, SessionUsage usage, DateTimeOffset now, bool mayAsk = true)
    {
        if (!_store.Data.AutoSwitchDefault || p.Id != _store.Data.ActiveProfileId) return;
        if (_autoSwitchedAt is { } at && now >= at && now - at < AutoSwitchCooldown) return;
        string? model = ClaudeModel.In(AppPaths.ClaudeHome); // 기본 계정은 ~/.claude 의 설정으로 돈다
        var usable = _store.Data.Profiles.Where(_store.HasCredentials).ToList();
        if (AccountAdvisor.SwitchTarget(p, usage, usable, now, model) is not { } target)
        {
            if (!mayAsk || AccountAdvisor.SwitchTarget(p, usage, usable, now, model, freshOnly: false) is null) return;
            _recheck = (p, usage);
            _ = PollAsync(); // 이미 묻는 중이면 그것이 끝날 때 다시 본다
            return;
        }
        _autoSwitchedAt = now;
        AutoSwitchDue?.Invoke(p, target);
    }

    private bool Crossed(string id, bool weekly, UsageWindow? window)
    {
        if (window is null) return false;
        bool known = _seen.TryGetValue((id, weekly), out double before);
        _seen[(id, weekly)] = window.RemainingPercent;
        // 한도가 다시 찼으면 다음에 또 알린다. 쉬던 탭의 claude 는 예전 값을 되풀이해 알려 준다 — 알린 그 한도의(또는 더 앞의) 값이면 찬 것이 아니다.
        if (window.RemainingPercent > RecoveredPercent && _alerted.TryGetValue((id, weekly), out var alertedReset)
            && (window.ResetsAt is null || alertedReset is null || window.ResetsAt > alertedReset + TimeSpan.FromMinutes(5)))
            _alerted.Remove((id, weekly));
        // 조회한 값과 탭이 알려 준 값은 조금씩 어긋나 10% 언저리를 오갈 수 있다. 그래서 다시 찰 때까지는 한 번만.
        return known && before > LowPercent && window.RemainingPercent is > 0 and <= LowPercent && _alerted.TryAdd((id, weekly), window.ResetsAt);
    }
}

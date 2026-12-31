using System.IO;
using System.Windows.Threading;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 세션(5시간) 자동 유지 백그라운드 감시자.
/// KeepSessionAlive 가 켜진 프로필을 주기적으로 점검해, 활성 5시간 창이 없으면(= 리셋됐으면)
/// 즉시 claude 에 한마디(headless)를 보내 새 5시간 창을 곧바로 시작시킨다.
///
/// 두 가지 모드(프로필별):
/// - 항상(KeepAliveSchedule == null): 24시간 내내, 창이 없으면 바로 시작. 창 시각은 매일 밀린다.
/// - 시간표(KeepAliveSchedule): 첫 리셋 시각에 맞춰 정렬된 슬롯(첫 리셋−5h 부터 5시간 간격 N개) 안에서만
///   동작한다. 슬롯 안에서 창이 없으면 바로 시작하고, 공백 구간(마지막 창 종료 ~ 다음 날 첫 창 시작)에는
///   조회조차 하지 않아 매일 같은 시간표로 되돌아온다.
///
/// 동작 전제: 트레이 앱이 떠 있어야 한다(앱은 "시작 시 자동 실행"으로 상주). PC 가 꺼져 있거나 절전이면
/// 어떤 방식으로도 발동 불가 — 이는 별도 서비스로 빼도 동일한 한계라 앱 내부 감시자로 둔다.
///
/// 판정 규칙(스팸 방지):
/// - 유효한 usage 응답인데 5시간 창이 없거나(resets_at null = 100%, 활성 창 없음) 그 시각이 이미 '지났다'
///   → 활성 창 없음 → 한마디 발동.
/// - 플랜 자체에 5시간 창이 없으면(인증된 Ultra: five_hour null) 발동할 이유가 없다 → 건너뛴다.
/// - resets_at 이 미래면 창이 살아있으므로 발동하지 않는다.
/// - usage 가 null(무료 플랜/조회 실패 등)이면 확신 없음 → 발동하지 않는다.
/// - 주간(7일) 한도가 소진됐으면 발동해도 못 쓰므로 건너뛴다.
/// - 발동 후엔 쿨다운 동안 재발동을 막는다(엔드포인트가 새 창을 반영하기까지의 지연 흡수).
/// </summary>
public sealed class SessionKeepAliveService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);

    // 발동 직후 usage 엔드포인트가 새 창을 반영하기까지의 지연을 흡수하는 중복발동 방지 쿨다운.
    private static readonly TimeSpan FireCooldown = TimeSpan.FromMinutes(5);

    private readonly ProfileStore _store;
    private readonly UsageService _usage;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, DateTime> _lastFired = [];
    private bool _busy;

    public SessionKeepAliveService(ProfileStore store, UsageService usage)
    {
        _store = store;
        _usage = usage;
        _timer = new DispatcherTimer { Interval = PollInterval };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    /// <summary>감시 시작(앱 시작 시 1회). 토글이 하나도 안 켜져 있어도 무해하게 돈다. 첫 점검은 곧바로 한 번.</summary>
    public void Start()
    {
        _timer.Start();
        _ = TickAsync();
    }

    private async Task TickAsync()
    {
        if (_busy) return; // 직전 틱이 아직 진행 중이면 건너뛴다(겹침 방지)
        _busy = true;
        try
        {
            var targets = _store.Data.Profiles
                .Where(p => p.KeepSessionAlive && !p.IsApiKey && _store.HasCredentials(p)) // API 키 계정엔 5시간 한도가 없다
                .ToList(); // 컬렉션 변경 대비 스냅샷
            if (targets.Count == 0) return;

            // claude 가 없으면 보낼 수 없으니 사용량 조회도 하지 않는다. 찾기는 PATH 를 훑을 수 있어 백그라운드에서.
            if (await Task.Run(ClaudeCli.Locate) is null) return;

            foreach (var p in targets)
            {
                // 시계를 되돌렸으면(나이가 음수) 쉬는 시간이 그만큼 길어지지 않게 지난 것으로 친다.
                if (_lastFired.TryGetValue(p.Id, out var t) && DateTime.UtcNow - t is var since && since >= TimeSpan.Zero && since < FireCooldown) continue;

                // 시간표 모드: 공백 구간(마지막 창 종료 ~ 다음 날 첫 창 시작)에는 조회조차 하지 않는다.
                // (그래야 다음 날 첫 창이 정확히 시간표대로 시작한다 — 여기서 발동하면 시각이 밀린다.)
                if (p.KeepAliveSchedule is { } schedule && KeepAliveScheduler.CurrentSlot(schedule, DateTime.Now) is null) continue;

                var sources = _store.CredentialSources(p); // 활성이면 ~/.claude 우선, 아니면 프로필 보관본

                // 캐시된 창이 곧 끝나거나(2분 내) 이미 지났거나 창 정보가 애매하면(resets_at 없음)
                // 강제 새로고침으로 리셋 순간을 놓치지 않는다.
                var result = await _usage.GetSessionUsageAsync(sources, p.Id);
                var cached = result.Usage;
                if (cached is { HasSessionWindow: false }) continue; // 5시간 창이 없는 플랜 — 유지할 세션이 없다

                bool soonOrPast = cached?.Session is { } s && (s.ResetsAt is null || s.ResetsAt <= DateTimeOffset.UtcNow.AddMinutes(2));
                if (soonOrPast) result = await _usage.GetSessionUsageAsync(sources, p.Id, force: true);
                // 조회가 실패하면 서비스가 직전 값을 준다 — 그 값의 초기화 시각이 지난 것은 "창이 없다"는 뜻이 아니다.
                // (예전에는 이것을 가리지 않아, 오프라인·429 동안 5분마다 한마디를 보냈다.)
                if (result.IsStale) continue;
                var usage = result.Usage;

                // 유효한 usage 응답(=활성 5시간 창 정보를 받음)인데 5시간 창이 없거나(resets_at 없음, 100%)
                // 이미 지났다 = 활성 창 없음 → 한마디로 새 5시간 창을 시작한다.
                // (usage 가 null 이면 무료 플랜/조회 실패 등 불확실 → 발동 안 함.)
                // 단, 주간 한도가 소진됐으면 발동해도 어차피 못 쓰므로 건너뛴다(무의미한 재시도 방지).
                bool noActiveWindow = usage is { HasSessionWindow: true, WeeklyExhausted: false, Session: { } win }
                    && (win.ResetsAt is null || win.ResetsAt <= DateTimeOffset.UtcNow);
                if (!noActiveWindow) continue;

                // 활성 프로필이라도 ~/.claude 가 정말 이 계정일 때만 라이브 토큰으로 발동한다(어긋나 있으면 남의 계정에 발동한다).
                // 묻는 사이에 끄거나, 지우거나, 기본 계정을 바꿨을 수 있다 — 지금의 상태로 다시 본다.
                if (!p.KeepSessionAlive || !_store.Data.Profiles.Contains(p) || !_store.HasCredentials(p)) continue;
                if (p.KeepAliveSchedule is { } now && KeepAliveScheduler.CurrentSlot(now, DateTime.Now) is null) continue;
                bool useHome = p.Id == _store.Data.ActiveProfileId && File.Exists(AppPaths.ClaudeCredentials) && ProfileStore.HomeBelongsTo(p);
                // headless 실행도 Claude Code 의 오래된 대화 정리를 돌린다 → 그 전에 보관 기간을 맞춰 둔다.
                SessionRetention.Ensure(useHome ? AppPaths.ClaudeHome : p.ConfigDir, _store.Data);
                if (Launcher.FireKeepAlive(p, useHome)) _lastFired[p.Id] = DateTime.UtcNow;
            }
        }
        catch { /* best effort — 다음 틱에 다시 시도 */ }
        finally { _busy = false; }
    }
}

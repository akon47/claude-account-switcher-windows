using System.IO;
using System.Text.Json;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>지운 계정(되돌리기용): 목록 자리·기본 계정 여부와, 폴더를 옮겨 둔 곳(옮기지 못했으면 null).</summary>
public sealed record DeletedProfile(Profile Profile, int Index, bool WasActive, string? ArchivedDir);

/// <summary>프로필 저장소 + 핵심 동작(캡처/전환/삭제). UI 에 의존하지 않는다.</summary>
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public AppData Data { get; private set; } = new();

    /// <summary>
    /// profiles.json 을 읽는다. 깨져 있으면(쓰다 꺼짐 등) 직전 저장 때 남긴 .bak 로 폴백한다 —
    /// 설정 파일 하나가 망가졌다고 계정 목록이 통째로 사라지지 않게.
    /// </summary>
    public void Load()
    {
        AppPaths.EnsureDirs();
        // 처음 설치한 사용자는 "앱 안의 탭으로 열기"를 켠 채로 시작한다. 쓰던 사용자(파일에 그 값이 없다)는 꺼진 채로 두고 안내만 한다.
        // "자동으로 업데이트"도 처음 설치하면 켜짐, 쓰던 사용자는 지금처럼 알리기만(설정에서 켤 수 있다).
        Data = TryRead(AppPaths.DataFile) ?? TryRead(AppPaths.DataFile + ".bak") ?? new() { OpenInApp = true, ShareConfig = true, AutoInstallUpdates = true };

        static AppData? TryRead(string path)
        {
            try { return File.Exists(path) ? JsonSerializer.Deserialize<AppData>(File.ReadAllText(path)) : null; }
            catch { return null; }
        }
    }

    /// <summary>임시 파일에 쓴 뒤 교체하고, 직전 내용은 .bak 로 남긴다(쓰는 도중 꺼져도 둘 중 하나는 온전하다).</summary>
    public void Save()
    {
        if (AppPaths.IsReadOnly) return;

        AppPaths.EnsureDirs();
        string path = AppPaths.DataFile;
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Data, JsonOpts));
        if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
        else File.Move(tmp, path);
    }

    /// <summary>
    /// profiles.json 에 없는 프로필 폴더 중 사용자 데이터가 전혀 없는 빈 껍데기(자격증명도 세션도 없음 —
    /// 로그인 전에 창을 닫고 삭제했거나 삭제가 일부 실패해 남은 plugins/ 만 든 폴더)만 지운다.
    /// 자격증명(API 키 포함)이나 projects 가 있는 폴더는 profiles.json 이 깨졌을 가능성에 대비해 절대 건드리지 않는다.
    /// </summary>
    public void PruneOrphanDirs()
    {
        try
        {
            if (!Directory.Exists(AppPaths.ProfilesDir)) return;
            HashSet<string> known = new(Data.Profiles.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
            foreach (string dir in Directory.GetDirectories(AppPaths.ProfilesDir))
            {
                if (known.Contains(Path.GetFileName(dir))) continue;
                if (dir.EndsWith(ReloginSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    // 다시 로그인의 임시 폴더: 계정이 없어졌거나, 끝내지 않은 채 하루가 지났으면 치운다(끝난 것은 관리 창이 옮긴다).
                    bool owned = known.Contains(Path.GetFileName(dir)[..^ReloginSuffix.Length]);
                    bool finished = File.Exists(Path.Combine(dir, ".credentials.json"));
                    if (owned && (finished || Directory.GetLastWriteTimeUtc(dir) > DateTime.UtcNow.AddDays(-1))) continue;
                    try { Junction.DeleteTree(dir); } catch { /* 다음 시작 때 다시 */ }
                    continue;
                }
                if (File.Exists(Path.Combine(dir, ".credentials.json"))) continue;
                if (File.Exists(Path.Combine(dir, ".claude.json"))) continue;
                if (Directory.Exists(Path.Combine(dir, "projects"))) continue;
                if (ApiKeyAccount.Read(dir) is not null) continue; // API 키 계정은 자격증명 파일 없이 설정에 키만 있다
                try { Junction.DeleteTree(dir); } catch { /* 잠김 등 — 다음 시작 때 다시 */ }
            }
        }
        catch { /* best effort */ }
    }

    public Profile? Active =>
        Data.ActiveProfileId is null ? null : Data.Profiles.FirstOrDefault(p => p.Id == Data.ActiveProfileId);

    /// <summary>이 계정으로 claude 를 띄울 수 있는지. 로그인이 파일이 아닌 곳에 있는 계정(<see cref="Profile.LoginOutOfReach"/>)도 띄울 수는 있다.</summary>
    public bool HasCredentials(Profile p) => HasLogin(p) || p.LoginOutOfReach;

    /// <summary>이 계정으로 claude 를 쓸 수 있는 정보가 저장돼 있는지: 구독은 자격증명 파일, API 키 계정은 설정에 든 키.</summary>
    public static bool HasLogin(Profile p) =>
        p.IsApiKey ? ApiKeyAccount.Read(p.ConfigDir) is not null : File.Exists(p.CredentialsPath);

    /// <summary>등록된 API 키 계정들의 연결 정보(~/.claude 에 얹힌 키가 앱의 것인지 가릴 때 쓴다).</summary>
    private List<ApiKeySettings> ApiSettings() =>
        Data.Profiles.Where(p => p.IsApiKey).Select(p => ApiKeyAccount.Read(p.ConfigDir)).OfType<ApiKeySettings>().ToList();

    /// <summary>
    /// ~/.claude 에 지금 들어있는 자격증명이 이 프로필의 것인지(계정 정보 ~/.claude.json 의 oauthAccount 로 판정).
    /// 전환 없이 오래 두면 ActiveProfileId 와 ~/.claude 의 실제 계정이 어긋날 수 있어(다른 계정의 낡은 토큰이
    /// 남아 있는 상태) 이 확인이 필요하다. 어느 한쪽 이메일을 모르면 true(예전 동작 유지) —
    /// **확실히 다를 때만** false 로 본다.
    /// </summary>
    public static bool HomeBelongsTo(Profile p)
    {
        string? homeEmail = ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath)?.Email;
        if (string.IsNullOrEmpty(homeEmail) || string.IsNullOrEmpty(p.Email)) return true;
        return string.Equals(homeEmail, p.Email, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 이 계정의 자격증명 후보 경로(우선순위 순). 사용량 조회·상태 판정에 쓴다.
    /// - 활성 프로필이면 ~/.claude 의 라이브 토큰이 먼저(단 그 계정이 이 프로필과 같을 때만).
    /// - 그 다음은 프로필 보관본 — 격리 실행(CLAUDE_CONFIG_DIR)으로 claude 가 계속 갱신하는 사본이라,
    ///   ~/.claude 가 오래돼 죽어 있어도 이쪽은 살아 있는 경우가 많다.
    /// 하나라도 살아 있으면 그 계정은 쓸 수 있는 것이므로 "다시 로그인 필요"로 단정하지 않는다.
    /// </summary>
    public IReadOnlyList<string> CredentialSources(Profile p)
    {
        List<string> sources = new(2);
        if (p.IsApiKey) return sources; // 구독 자격증명이 없다(사용량·플랜 조회 대상이 아니다)
        if (p.Id == Data.ActiveProfileId && File.Exists(AppPaths.ClaudeCredentials) && HomeBelongsTo(p))
            sources.Add(AppPaths.ClaudeCredentials);
        if (File.Exists(p.CredentialsPath)) sources.Add(p.CredentialsPath);
        return sources;
    }

    public void RefreshMetadata(Profile p)
    {
        if (p.IsApiKey)
        {
            p.LoginExpiresAt = null;
            // 키가 지워졌어도(설정 파일을 손으로 고침) 주소·끝자리는 마지막 값을 남겨 어느 계정인지 알아볼 수 있게 한다.
            if (ApiKeyAccount.Read(p.ConfigDir) is { } api) StoreApi(p, api);
            return;
        }

        if (CredentialsReader.Read(p.CredentialsPath) is { } meta)
        {
            p.SubscriptionType = meta.SubscriptionType;
            p.RateLimitTier = meta.RateLimitTier;
            p.LoginExpiresAt = meta.LoginExpiresAt;
        }
        else p.LoginExpiresAt = null;

        // 기본 계정이면 ~/.claude 의 로그인이 더 나중에 끝날 수 있다(그쪽에서 다시 로그인한 경우) → 둘 중 늦은 쪽.
        if (p.Id == Data.ActiveProfileId && HomeBelongsTo(p) && CredentialsReader.Read(AppPaths.ClaudeCredentials)?.LoginExpiresAt is { } home
            && (p.LoginExpiresAt is null || home > p.LoginExpiresAt))
            p.LoginExpiresAt = home;

        // 계정 정보: 격리 로그인 폴더의 .claude.json 우선, 없으면 저장해 둔 oauthAccount.json
        StoreAccount(p, ClaudeConfig.FromClaudeJson(p.ClaudeJsonPath) ?? ClaudeConfig.FromObjectFile(p.OAuthAccountPath));
    }

    /// <summary>계정 정보를 프로필에 반영하고 oauthAccount.json 으로 보관한다(내용이 달라졌을 때만 쓴다).</summary>
    private static void StoreAccount(Profile p, OAuthAccountInfo? info)
    {
        if (info is null) return;
        p.Email = info.Email;
        p.DisplayName = info.DisplayName;
        p.OrganizationName = info.OrganizationName;
        // 플랜은 더 최근에 서버에서 받은 쪽을 쓴다(앱이 직접 조회한 값이 claude 의 캐시보다 새로우면 덮지 않는다).
        if (info.OrganizationType is { Length: > 0 } && (p.PlanCheckedAt is null || info.FetchedAt > p.PlanCheckedAt))
        {
            p.PlanType = info.OrganizationType;
            p.PlanTier = info.OrganizationRateLimitTier;
            p.PlanDisplayName = info.PlanDisplayName;
            p.PlanCheckedAt = info.FetchedAt ?? DateTime.MinValue;
        }
        else if (p.PlanType is null)
        {
            p.PlanDisplayName = info.PlanDisplayName;
        }
        try
        {
            if (File.Exists(p.OAuthAccountPath) && File.ReadAllText(p.OAuthAccountPath) == info.Raw) return;
            File.WriteAllText(p.OAuthAccountPath, info.Raw);
        }
        catch { /* best effort */ }
    }

    /// <summary>
    /// 앱이 서버(oauth/profile)에서 방금 받은 플랜을 반영한다. 표시 라벨이 바뀌었으면 true(저장·화면 갱신이 필요하다).
    /// </summary>
    public bool ApplyLivePlan(Profile p, PlanInfo plan)
    {
        if (string.IsNullOrEmpty(plan.OrganizationType)) return false;
        string before = p.PlanLabel;
        p.PlanType = plan.OrganizationType;
        p.PlanTier = plan.RateLimitTier;
        p.PlanDisplayName = plan.DisplayName;
        p.PlanCheckedAt = DateTime.UtcNow;
        return p.PlanLabel != before;
    }

    public void RefreshAll()
    {
        foreach (var p in Data.Profiles) RefreshMetadata(p);
    }

    /// <summary>현재 ~/.claude 에 로그인된 계정을 새 프로필로 캡처한다.</summary>
    public Profile CaptureCurrent(string name)
    {
        if (!File.Exists(AppPaths.ClaudeCredentials))
        {
            throw new InvalidOperationException(LocalizationManager.Instance["ErrNoHomeLogin"]);
        }

        Profile p = new() { Name = name };
        Directory.CreateDirectory(p.ConfigDir);
        File.Copy(AppPaths.ClaudeCredentials, p.CredentialsPath, overwrite: true);
        RefreshMetadata(p);
        // 현재 전역 계정(~/.claude.json)의 oauthAccount 를 이 프로필에 저장
        StoreAccount(p, ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath));
        p.LastUsed = DateTime.Now;

        Data.Profiles.Add(p);
        Data.ActiveProfileId = p.Id; // 현재 자격증명 == 이 프로필
        Save();
        return p;
    }

    private static void StoreApi(Profile p, ApiKeySettings api)
    {
        p.ApiBaseUrl = api.BaseUrl;
        p.ApiKeyHint = ApiKeyAccount.Hint(api.Key);
        p.ApiUsesBearer = api.UseBearer;
        p.ApiModel = api.Model;
    }

    /// <summary>API 키 계정을 새로 만든다. 계정 폴더에 키를 쓰지 못하면 아무것도 남기지 않고 예외.</summary>
    public Profile CreateApiKey(string name, ApiKeySettings settings)
    {
        Profile p = new() { Name = name, Kind = AccountKind.ApiKey };
        if (!ApiKeyAccount.Write(p.ConfigDir, settings))
        {
            try { Junction.DeleteTree(p.ConfigDir); } catch { /* best effort */ }
            throw new InvalidOperationException(LocalizationManager.Instance["ErrApiSave"]);
        }

        StoreApi(p, settings);
        Data.Profiles.Add(p);
        Save();
        return p;
    }

    /// <summary>
    /// API 키 계정의 이름·연결 정보를 바꾼다. 기본 계정이면 ~/.claude 에 얹어 둔 값도 함께 바꾼다
    /// (안 그러면 터미널의 claude 만 예전 키로 남는다).
    /// </summary>
    public void UpdateApiKey(Profile p, string name, ApiKeySettings settings)
    {
        var previous = ApiKeyAccount.Read(p.ConfigDir);
        if (!ApiKeyAccount.Write(p.ConfigDir, settings))
            throw new InvalidOperationException(LocalizationManager.Instance["ErrApiSave"]);

        p.Name = name;
        StoreApi(p, settings);
        Save();

        if (p.Id != Data.ActiveProfileId) return;
        // 예전 키가 그대로 얹혀 있을 때만 바꾼다(사용자가 ~/.claude 를 직접 고쳐 다른 키를 쓰는 중이면 건드리지 않는다).
        if (previous is not null && ApiKeyAccount.Read(AppPaths.ClaudeHome) is { } home && home.Key != previous.Key) return;
        if (!ApiKeyAccount.ApplyToHome(settings))
            throw new InvalidOperationException(LocalizationManager.Instance["ErrHomeSettings"]);
    }

    /// <summary>빈 프로필을 만든다. 이후 격리 로그인으로 자격증명을 채운다.</summary>
    public Profile CreateForLogin(string name)
    {
        Profile p = new() { Name = name };
        Directory.CreateDirectory(p.ConfigDir);
        Data.Profiles.Add(p);
        Save();
        return p;
    }

    /// <summary>
    /// 기존 프로필을 다시 로그인할 수 있도록 저장된 자격증명을 백업 후 비운다.
    /// 이후 이 프로필로 격리 실행하면(CLAUDE_CONFIG_DIR) 자격증명이 없어 claude 가 로그인 프롬프트를 띄운다.
    /// 구독/플랜이 바뀌었을 때 재로그인으로 갱신하는 용도(삭제 후 재추가와 동일 효과, 프로필·세션은 보존).
    /// .claude.json(온보딩/폴더 신뢰 상태)은 남겨 재프롬프트를 피한다. 활성 프로필이어도 ~/.claude(라이브
    /// 토큰)는 건드리지 않는다 — 격리 폴더 사본만 비우므로 현재 활성 세션은 그대로 유지된다.
    /// </summary>
    public void PrepareRelogin(Profile p)
    {
        Directory.CreateDirectory(p.ConfigDir);

        if (File.Exists(p.CredentialsPath))
        {
            BackupCredentials(p.CredentialsPath, $"credentials-{p.Id}");
            try { File.Delete(p.CredentialsPath); } catch { /* best effort */ }
        }

        // 자격증명뿐 아니라 .claude.json 의 oauthAccount 도 비운다 — 남겨 두면 claude 가 로그인된 것으로
        // 보고 로그인 화면 없이 REPL 로 들어간다. 화면 표시용 이메일은 oauthAccount.json 사본에서 계속 읽는다.
        ClaudeConfig.RemoveOAuthAccount(p.ClaudeJsonPath);
    }

    // ── 다시 로그인: 임시 폴더에서 치르고, 끝났을 때만 바꿔 넣는다 ──────────────────────────────
    // 예전에는 계정 폴더의 로그인을 먼저 지우고 로그인 화면을 띄웠다 — 브라우저를 닫거나 로그인에 실패하면 멀쩡하던 계정이
    // "로그인하기" 상태로 남았다. 이제 계정 폴더 옆의 임시 폴더(<id>.relogin)에서 로그인하고, 새 로그인이 다 적힌 뒤에 옮긴다.
    // 같은 폴더(profiles) 아래라 파일 감시가 로그인이 끝난 것을 알아챈다.

    private const string ReloginSuffix = ".relogin";

    /// <summary>이 계정의 다시 로그인을 치르는 임시 폴더.</summary>
    public static string ReloginDir(Profile p) => p.ConfigDir + ReloginSuffix;

    /// <summary>다시 로그인할 임시 폴더를 비워서 만든다(지난번에 하다 만 것은 버린다). 계정 폴더는 건드리지 않는다.</summary>
    public string BeginRelogin(Profile p)
    {
        DiscardRelogin(p);
        string dir = ReloginDir(p);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>임시 폴더의 로그인이 끝났으면(자격증명 + 계정 정보가 다 적혔으면) 그 계정 정보를, 아직이면 null.</summary>
    public static OAuthAccountInfo? FinishedRelogin(Profile p)
    {
        string dir = ReloginDir(p);
        if (!File.Exists(Path.Combine(dir, ".credentials.json"))) return null;
        if (CredentialsReader.Read(Path.Combine(dir, ".credentials.json")) is null) return null; // 적는 중
        return ClaudeConfig.FromClaudeJson(Path.Combine(dir, ".claude.json")) is { Email.Length: > 0 } account ? account : null;
    }

    /// <summary>
    /// 임시 폴더의 새 로그인을 계정 폴더로 옮긴다(지금 것은 백업). ~/.claude 가 이 계정의 것이면(기본 계정) 거기도 새 로그인으로
    /// 맞춘다 — 안 그러면 다른 계정으로 바꿀 때 ~/.claude 의 옛 로그인이 계정 폴더로 되돌려 저장돼 새 로그인을 덮는다.
    /// </summary>
    public void CommitRelogin(Profile p)
    {
        if (FinishedRelogin(p) is not { } account) return;
        string dir = ReloginDir(p);
        string credentials = Path.Combine(dir, ".credentials.json");
        bool home = Active?.Id == p.Id && File.Exists(AppPaths.ClaudeCredentials) && HomeBelongsTo(p);

        Directory.CreateDirectory(p.ConfigDir);
        if (File.Exists(p.CredentialsPath)) BackupCredentials(p.CredentialsPath, $"credentials-{p.Id}");
        ReplaceFile(credentials, p.CredentialsPath);

        // 계정 정보: 온보딩·폴더 신뢰 같은 나머지 상태는 계정 폴더의 것을 그대로 둔다.
        if (File.Exists(p.ClaudeJsonPath)) ClaudeConfig.PatchOAuthAccount(p.ClaudeJsonPath, account.Raw);
        else File.Copy(Path.Combine(dir, ".claude.json"), p.ClaudeJsonPath);

        if (home)
        {
            BackupCredentials(AppPaths.ClaudeCredentials, "credentials");
            ReplaceFile(credentials, AppPaths.ClaudeCredentials);
            ClaudeConfig.PatchHomeOAuthAccount(account.Raw);
        }

        // 서버에서 받아 둔 플랜은 옛 로그인의 것이다 — 새 로그인의 값으로 다시 받게 비운다.
        p.PlanType = p.PlanTier = p.PlanDisplayName = null;
        p.PlanCheckedAt = null;
        RefreshMetadata(p);
        Save();
        DiscardRelogin(p);
    }

    /// <summary>하다 만(또는 옮기기를 마친) 다시 로그인의 임시 폴더를 지운다.</summary>
    public static void DiscardRelogin(Profile p)
    {
        try
        {
            if (Directory.Exists(ReloginDir(p))) Junction.DeleteTree(ReloginDir(p));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 로그인 창이 아직 쥐고 있다 — 다음 시작 때 정리된다(PruneOrphanDirs).
        }
    }

    // 읽는 쪽(claude)이 반쯤 적힌 파일을 보지 않게 옆에 적은 뒤 바꿔치기한다.
    private static void ReplaceFile(string source, string destination)
    {
        string temp = destination + ".new";
        File.Copy(source, temp, overwrite: true);
        File.Move(temp, destination, overwrite: true);
    }

    /// <summary>
    /// ~/.claude 의 로그인이 계정 폴더의 것보다 나중에 갱신됐을 때만 계정 폴더로 가져온다(덮기 전 백업). 기본 계정을 새 창·탭으로 쓰면
    /// 계정 폴더 쪽이 갱신되고 ~/.claude 에는 옛 토큰이 남는다 — 그것으로 덮으면 멀쩡하던 계정이 "다시 로그인 필요"가 된다.
    /// </summary>
    private static void PullHomeLogin(Profile p)
    {
        if (!CredentialsReader.IsNewer(AppPaths.ClaudeCredentials, p.CredentialsPath)) return;
        if (File.Exists(p.CredentialsPath)) BackupCredentials(p.CredentialsPath, $"credentials-{p.Id}");
        ReplaceFile(AppPaths.ClaudeCredentials, p.CredentialsPath);
    }

    /// <summary>
    /// 이 계정으로 새 창·탭을 띄우기 직전: 기본 계정이고 터미널의 claude(~/.claude)가 그 사이 토큰을 갱신했으면 계정 폴더에도 옮긴다.
    /// 안 그러면 새 창이 이미 폐기된 옛 토큰으로 시작해 로그인 오류가 날 수 있다.
    /// </summary>
    public void RefreshLoginFromHome(Profile p)
    {
        if (p.IsApiKey || AppPaths.IsReadOnly || p.Id != Data.ActiveProfileId || !File.Exists(AppPaths.ClaudeCredentials) || !HomeBelongsTo(p)) return;
        try
        {
            // 어느 쪽이든 나중에 갱신된 로그인으로 둘을 맞춘다(같은 계정으로 확인될 때). 예전 로그인 파일은 계정을 알 수 없어 아래의 한 방향 길로 간다.
            CredentialsSync.Sync([AppPaths.ClaudeCredentials, p.CredentialsPath]);
            PullHomeLogin(p);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 쓰는 중 — 있던 것으로 띄운다 */ }
    }

    /// <summary>대상 프로필을 ~/.claude 활성 계정으로 전환한다.</summary>
    public void SwitchTo(Profile target)
    {
        // 1) 떠나는 활성 프로필에 갱신된 토큰을 되돌려 저장.
        //    단 ~/.claude 가 정말 그 프로필 계정일 때만 — 아니면 남의(또는 낡은) 토큰으로
        //    멀쩡한 보관본을 덮어써 계정이 망가진다.
        //    API 키 계정은 ~/.claude 의 로그인을 쓰지 않으니 되돌려 저장할 것이 없다(거기 남은 건 이전 구독 계정의 것이다).
        if (Active is { IsApiKey: false } active && active.Id != target.Id && File.Exists(AppPaths.ClaudeCredentials)
            && HomeBelongsTo(active))
        {
            try
            {
                Directory.CreateDirectory(active.ConfigDir);
                PullHomeLogin(active);
                // 떠나는 계정의 oauthAccount 도 최신으로 보관
                StoreAccount(active, ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath));
            }
            catch { /* best effort */ }
        }

        if (target.IsApiKey)
        {
            // API 키 계정: ~/.claude 의 구독 로그인은 그대로 두고 설정에 키·주소를 얹는다 — claude 는 키를 먼저 쓴다.
            // (로그인을 지우지 않으므로 구독 계정으로 돌아갈 때도, 이 전환을 되돌릴 때도 잃는 것이 없다.)
            var api = ApiKeyAccount.Read(target.ConfigDir)
                      ?? throw new InvalidOperationException(LocalizationManager.Instance.Tr("ErrNoSavedKey", target.Name));
            if (!ApiKeyAccount.ApplyToHome(api))
                throw new InvalidOperationException(LocalizationManager.Instance["ErrHomeSettings"]);
        }
        else
        {
            if (!File.Exists(target.CredentialsPath))
            {
                throw new InvalidOperationException(LocalizationManager.Instance.Tr(target.LoginOutOfReach ? "ErrLoginOutOfReach" : "ErrNoSavedLogin", target.Name));
            }

            // 앱이 얹어 둔 API 키가 남아 있으면 claude 가 로그인보다 그 키를 먼저 쓴다 → 구독 계정으로 갈 때는 걷어 낸다.
            ApiKeyAccount.ClearHome(ApiSettings());

            // 2) 현재 ~/.claude 자격증명 백업
            Directory.CreateDirectory(AppPaths.ClaudeHome);
            if (File.Exists(AppPaths.ClaudeCredentials)) BackupCredentials(AppPaths.ClaudeCredentials, "credentials");

            // 3) 대상 활성화: 토큰 교체 + ~/.claude.json 의 oauthAccount 교체
            File.Copy(target.CredentialsPath, AppPaths.ClaudeCredentials, overwrite: true);
            if (ClaudeConfig.FromObjectFile(target.OAuthAccountPath) is { } targetAcct)
                ClaudeConfig.PatchHomeOAuthAccount(targetAcct.Raw);
        }

        target.LastUsed = DateTime.Now;
        Data.ActiveProfileId = target.Id;
        RefreshMetadata(target);
        Save();
    }

    public void Rename(Profile p, string newName)
    {
        p.Name = newName;
        Save();
    }

    /// <summary>표시 순서(프로필 Id 순서)에 맞춰 저장된 프로필 목록을 재정렬하고 저장한다.</summary>
    public void Reorder(IEnumerable<string> idOrder)
    {
        var order = idOrder.ToList();
        var ordered = Data.Profiles
            .OrderBy(p => order.IndexOf(p.Id) is var i and >= 0 ? i : int.MaxValue)
            .ToList();
        Data.Profiles.Clear();
        Data.Profiles.AddRange(ordered);
        Save();
    }

    private const string DeletedFolder = "deleted";
    private static readonly TimeSpan DeletedKeep = TimeSpan.FromDays(30);

    /// <summary>
    /// 계정을 목록에서 빼고, 폴더(로그인 정보·대화 기록)는 지우지 않고 backups\deleted 로 옮긴다 — 토스트의 [되돌리기]로
    /// 그대로 되살릴 수 있고, 30일이 지나면 시작할 때 정리된다. 옮길 수 없으면(파일이 잠김 등) 예전처럼 지운다.
    /// </summary>
    public DeletedProfile Delete(Profile p)
    {
        int index = Data.Profiles.IndexOf(p);
        string? archived = null;
        DiscardRelogin(p);

        // 기본 계정이던 API 키 계정을 지우면 ~/.claude 에 얹어 둔 키도 걷어 낸다 — 목록에서 사라진 계정의 키로
        // 터미널의 claude 가 계속 도는 일이 없게(되돌리면 다시 얹는다). 폴더를 옮기기 전에 읽어 둔다.
        if (p.IsApiKey && Data.ActiveProfileId == p.Id && ApiKeyAccount.Read(p.ConfigDir) is { } api)
            ApiKeyAccount.ClearHome([api]);

        try
        {
            if (Directory.Exists(p.ConfigDir))
            {
                string dir = Path.Combine(AppPaths.BackupsDir, DeletedFolder);
                Directory.CreateDirectory(dir);
                archived = Path.Combine(dir, $"{p.Id}-{DateTime.Now:yyyyMMdd-HHmmss}");
                Directory.Move(p.ConfigDir, archived);
            }
        }
        catch
        {
            archived = null;
            try { if (Directory.Exists(p.ConfigDir)) Junction.DeleteTree(p.ConfigDir); }
            catch { /* best effort */ }
        }

        bool wasActive = Data.ActiveProfileId == p.Id;
        Data.Profiles.Remove(p);
        if (wasActive) Data.ActiveProfileId = null;
        Save();
        return new DeletedProfile(p, index, wasActive, archived);
    }

    /// <summary>지운 계정을 되살린다(폴더를 제자리로, 목록의 원래 자리로, 기본 계정이었으면 다시 기본으로).</summary>
    public void Restore(DeletedProfile d)
    {
        if (d.ArchivedDir is { } src && Directory.Exists(src) && !Directory.Exists(d.Profile.ConfigDir))
            Directory.Move(src, d.Profile.ConfigDir);
        if (!Data.Profiles.Contains(d.Profile))
            Data.Profiles.Insert(Math.Clamp(d.Index, 0, Data.Profiles.Count), d.Profile);
        if (d.WasActive && Data.ActiveProfileId is null)
        {
            Data.ActiveProfileId = d.Profile.Id;
            if (d.Profile.IsApiKey && ApiKeyAccount.Read(d.Profile.ConfigDir) is { } api) ApiKeyAccount.ApplyToHome(api);
        }
        Save();
    }

    /// <summary>30일이 지난 삭제 보관 폴더를 지운다(시작할 때).</summary>
    public static void PurgeDeleted()
    {
        try
        {
            string dir = Path.Combine(AppPaths.BackupsDir, DeletedFolder);
            if (!Directory.Exists(dir)) return;
            foreach (var d in new DirectoryInfo(dir).GetDirectories().Where(d => d.CreationTimeUtc < DateTime.UtcNow - DeletedKeep))
            {
                try { Junction.DeleteTree(d.FullName); } catch { /* 잠김 — 다음 시작 때 다시 */ }
            }
        }
        catch { /* best effort */ }
    }

    /// <summary>자격증명 파일을 backups\ 에 타임스탬프 사본으로 남기고 오래된 것은 정리한다(20개 보관).</summary>
    private static void BackupCredentials(string source, string prefix)
    {
        try
        {
            File.Copy(source, Path.Combine(AppPaths.BackupsDir, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
            foreach (var f in new DirectoryInfo(AppPaths.BackupsDir)
                         .GetFiles("credentials-*.json")
                         .OrderByDescending(f => f.CreationTimeUtc)
                         .Skip(20))
            {
                f.Delete();
            }
        }
        catch { /* best effort */ }
    }
}

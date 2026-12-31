using System.IO;
using System.Text.Json;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>지운 계정(되돌리기용): 목록 자리·기본 계정 여부와, 폴더를 옮겨 둔 곳(옮기지 못했으면 null).</summary>
public sealed record DeletedProfile(Profile Profile, int Index, bool WasActive, string? ArchivedDir);

/// <summary>기본 계정을 바꾸기 전의 ~/.claude(토스트의 [되돌리기]용): 기본 계정, 로그인 파일, 계정 정보, 연결 변수.</summary>
/// <param name="Listed">그 로그인이 목록에 있는 계정의 것이었는지. 아니면(목록에 없는 로그인) 파일을 그대로 되돌려 놓아야 돌아온다.</param>
public sealed record HomeState(string? ActiveId, byte[]? Credentials, string? Account, IReadOnlyDictionary<string, string>? Env, bool Listed)
{
    /// <summary>되돌릴 것이 있는지(처음부터 ~/.claude 가 비어 있었으면 없다).</summary>
    public bool CanRestore => ActiveId is not null || Credentials is not null || Env is not null;
}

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
        string path = AppPaths.DataFile;
        _unreadable = false;
        var data = TryRead(path, out bool locked);
        // 백신·동기화 프로그램이 잠깐 쥐고 있을 뿐인데 옛 목록으로 시작하면, 다음 저장이 진짜 목록을 덮는다 → 풀리기를 기다린다.
        for (int i = 0; data is null && locked && i < 20; i++)
        {
            Thread.Sleep(100);
            data = TryRead(path, out locked);
        }
        _unreadable = data is null && File.Exists(path);
        Data = data ?? TryRead(path + ".bak", out _) ?? new() { OpenInApp = true, ShareConfig = true, AutoInstallUpdates = true };

        // 이 값이 생기기 전에 얹어 둔 키도 앱의 것으로 알아본다.
        if (Data.HomeApiKeyFingerprint is null && Active is { IsApiKey: true } active && ApiKeyAccount.Read(active.ConfigDir) is { } api
            && ApiKeyAccount.Read(AppPaths.ClaudeHome)?.Key == api.Key)
            Data.HomeApiKeyFingerprint = ApiKeyAccount.Fingerprint(api.Key);

        static AppData? TryRead(string path, out bool locked)
        {
            locked = false;
            try { return File.Exists(path) ? JsonSerializer.Deserialize<AppData>(File.ReadAllText(path)) : null; }
            catch (Exception ex)
            {
                locked = ex is IOException or UnauthorizedAccessException;
                return null;
            }
        }
    }

    private bool _unreadable;
    private readonly Lock _saveGate = new();
    private string? _unsaved;
    private Timer? _saveAgain;

    /// <summary>
    /// 임시 파일에 쓴 뒤 교체하고, 직전 내용은 .bak 로 남긴다(쓰는 도중 꺼져도 둘 중 하나는 온전하다). 다른 프로그램이 파일을 쥐고 있어
    /// 쓰지 못하면 예외를 내지 않고 풀릴 때까지 뒤에서 다시 쓴다 — 이미 끝난 일(탭 열기·업데이트 받기)이 목록을 못 적었다고 실패로 보이지 않게.
    /// </summary>
    public void Save()
    {
        if (AppPaths.IsReadOnly) return;
        string text = JsonSerializer.Serialize(Data, JsonOpts);
        lock (_saveGate)
        {
            _unsaved = TryWrite(text, attempts: 4) ? null : text;
            if (_unsaved is null) { _saveAgain?.Dispose(); _saveAgain = null; }
            else _saveAgain ??= new Timer(_ => SaveAgain(1), null, 1000, 1000);
        }
    }

    /// <summary>아직 적지 못한 목록이 있으면 마지막으로 적어 본다(앱이 끝날 때).</summary>
    public void FlushSave() => SaveAgain(10);

    private void SaveAgain(int attempts)
    {
        lock (_saveGate)
        {
            if (_unsaved is null || !TryWrite(_unsaved, attempts)) return;
            _unsaved = null;
            _saveAgain?.Dispose();
            _saveAgain = null;
        }
    }

    private bool TryWrite(string text, int attempts)
    {
        string path = AppPaths.DataFile, tmp = path + ".tmp";
        for (int i = 0; ; i++)
        {
            try
            {
                AppPaths.EnsureDirs();
                if (_unreadable && File.Exists(path))
                {
                    // 읽지 못한 목록을 덮기 전에 사본을 남긴다(계정이 더 들어 있을 수 있다).
                    File.Copy(path, Path.Combine(AppPaths.BackupsDir, $"profiles-unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
                    _unreadable = false;
                }
                File.WriteAllText(tmp, text);
                if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
                else File.Move(tmp, path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i + 1 >= attempts) return false;
                Thread.Sleep(50);
            }
        }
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
                string marker = Path.Combine(dir, DeletedMarker);
                if (known.Contains(Path.GetFileName(dir)))
                {
                    // 지우다 목록을 고치기 전에 꺼졌다 — 계정은 그대로 있는 것이다.
                    if (File.Exists(marker)) File.Delete(marker);
                    continue;
                }
                if (File.Exists(marker))
                {
                    TryArchive(dir); // 지운 계정인데 파일이 쓰이는 중이라 못 옮겼다(또는 옮기기 전에 꺼졌다) — 이제 옮긴다
                    continue;
                }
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
    /// ~/.claude 에 지금 들어있는 자격증명이 이 프로필의 것인지. 전환 없이 오래 두거나 터미널에서 /login 하면 ActiveProfileId 와 ~/.claude 의
    /// 실제 계정이 어긋날 수 있어, 그 로그인을 계정 폴더로 옮기거나 그 토큰으로 조회하기 전에 확인한다.
    /// 로그인 파일에 적힌 계정·조직을 먼저 보고(로그인 자체의 것이라 가장 확실하다), 없으면 ~/.claude.json 의 계정 정보로 본다.
    /// 양쪽 다 모르면 true(예전 로그인), 계정 정보 파일이 있는데 읽지 못했으면 false — 모르는 로그인으로 보관본을 덮지 않는다.
    /// </summary>
    public static bool HomeBelongsTo(Profile p) => HomeMatches(p) != false;

    // 확실히 이 계정이면 true, 확실히 아니거나 확인할 수 없으면(계정 정보가 깨졌다) false, 알 길이 없으면 null.
    private static bool? HomeMatches(Profile p)
    {
        var saved = SavedAccount(p);
        if (TokenMatches(saved) is { } sure) return sure;

        if (!ClaudeConfig.IsReadable(ClaudeConfig.HomeConfigPath)) return false;
        return ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath) is { } home ? SameAccount(p, saved, home) : null;
    }

    // ~/.claude 의 로그인 파일에 적힌 계정·조직으로 가린다. 어느 한쪽에 계정이 적혀 있지 않으면 null. 조직은 양쪽 다 알 때만 견준다 —
    // 한쪽에 조직이 없다고 남의 로그인으로 보면 ~/.claude 에서 갱신된 새 토큰을 보관하지 않고 덮는다.
    private static bool? TokenMatches(OAuthAccountInfo? saved)
    {
        if (CredentialsSync.AccountOf(AppPaths.ClaudeCredentials) is not { } login || saved is not { AccountUuid: { Length: > 0 } uuid }) return null;
        string[] parts = login.Split('/');
        return parts[0] == uuid && (parts[1].Length == 0 || string.IsNullOrEmpty(saved.OrganizationUuid) || parts[1] == saved.OrganizationUuid);
    }

    /// <summary>다시 로그인한 계정이 이 계정이 맞는지(이메일을 모르면 맞는 것으로 본다).</summary>
    public static bool IsSameAccount(Profile p, OAuthAccountInfo account) => SameAccount(p, SavedAccount(p), account) != false;

    /// <summary>이 계정이 그 계정 정보의 계정인지: 같은 이메일이라도 조직(개인 · 팀)이 다르면 다른 로그인이다. 이메일을 모르면 null.</summary>
    private static bool? SameAccount(Profile p, OAuthAccountInfo? saved, OAuthAccountInfo other)
    {
        if (string.IsNullOrEmpty(other.Email) || string.IsNullOrEmpty(p.Email)) return null;
        if (!string.Equals(other.Email, p.Email, StringComparison.OrdinalIgnoreCase)) return false;
        return saved?.OrganizationUuid is not { } organization || other.OrganizationUuid is null || organization == other.OrganizationUuid;
    }

    /// <summary>목록에서 이 계정 정보의 계정(이메일과 조직이 같은 것). 없으면 null.</summary>
    public Profile? FindAccount(OAuthAccountInfo account, Profile? except = null) =>
        Data.Profiles.FirstOrDefault(p => p.Id != except?.Id && !p.IsApiKey && SameAccount(p, SavedAccount(p), account) == true);

    /// <summary>계정 폴더에 저장해 둔 계정 정보.</summary>
    public static OAuthAccountInfo? SavedAccount(Profile p) => ClaudeConfig.FromClaudeJson(p.ClaudeJsonPath) ?? ClaudeConfig.FromObjectFile(p.OAuthAccountPath);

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
        StoreAccount(p, SavedAccount(p));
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
            SafeFile.WriteAllText(p.OAuthAccountPath, info.Raw);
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

        // API 키 계정이 기본이었으면 얹어 둔 키를 걷어 낸다 — 남겨 두면 화면은 이 구독 계정인데 claude 는 계속 그 키로 돈다.
        if (!ClearHomeKey()) throw new InvalidOperationException(LocalizationManager.Instance["ErrHomeSettings"]);

        // 목록에 먼저 적는다: 폴더부터 만들다 꺼지면 로그인이 든 폴더가 아무 데도 보이지 않은 채 남는다.
        Profile p = new() { Name = name };
        Data.Profiles.Add(p);
        Save();
        try
        {
            Directory.CreateDirectory(p.ConfigDir);
            File.Copy(AppPaths.ClaudeCredentials, p.CredentialsPath, overwrite: true);
        }
        catch
        {
            Discard(p);
            throw;
        }
        RefreshMetadata(p);
        // 현재 전역 계정(~/.claude.json)의 oauthAccount 를 이 프로필에 저장
        StoreAccount(p, ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath));
        p.LastUsed = DateTime.Now;
        Data.ActiveProfileId = p.Id; // 현재 자격증명 == 이 프로필
        Save();
        return p;
    }

    /// <summary>만들다 만 계정을 목록과 디스크에서 없앤다.</summary>
    private void Discard(Profile p)
    {
        Data.Profiles.Remove(p);
        Save();
        try { if (Directory.Exists(p.ConfigDir)) Junction.DeleteTree(p.ConfigDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    /// <summary>앱이 ~/.claude 에 얹어 둔 API 키를 걷어 낸다. 앱의 키가 남았을 수 있으면 false.</summary>
    private bool ClearHomeKey()
    {
        var known = ApiSettings();
        bool cleared = ApiKeyAccount.ClearHome(home => home.Key is { } key
            && (Data.HomeApiKeyFingerprint == ApiKeyAccount.Fingerprint(key) || known.Any(k => k.Key == key)));
        // 설정 파일을 읽을 수 없어도, 앱이 얹은 적이 없으면 걷어 낼 것도 없다.
        if (!cleared && Data.HomeApiKeyFingerprint is null && Active is not { IsApiKey: true }) return true;
        if (cleared) Data.HomeApiKeyFingerprint = null;
        return cleared;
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
        StoreApi(p, settings);
        Data.Profiles.Add(p); // 목록에 먼저: 키를 쓰다 꺼져도 "키 입력하기" 로 보인다(보이지 않는 폴더에 키가 남지 않는다)
        Save();
        if (!ApiKeyAccount.Write(p.ConfigDir, settings))
        {
            Discard(p);
            throw new InvalidOperationException(LocalizationManager.Instance["ErrApiSave"]);
        }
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
        // 앱이 얹은 키인지는 지문으로 안다 — 지난번에 여기서 실패했으면 previous 는 이미 새 키라 그것만 보면 옛 키를 못 알아본다.
        if (ApiKeyAccount.Read(AppPaths.ClaudeHome) is { } home && home.Key != previous?.Key && home.Key != settings.Key
            && Data.HomeApiKeyFingerprint is { } applied && applied != ApiKeyAccount.Fingerprint(home.Key)) return;
        ApplyHomeKey(settings);
    }

    /// <summary>API 키를 ~/.claude 에 얹는다. 얹기 전에 지문부터 적어 둔다 — 얹고 나서 꺼져도 앱의 키인 줄 안다.</summary>
    private void ApplyHomeKey(ApiKeySettings settings)
    {
        string? before = Data.HomeApiKeyFingerprint;
        Data.HomeApiKeyFingerprint = ApiKeyAccount.Fingerprint(settings.Key);
        Save();
        if (ApiKeyAccount.ApplyToHome(settings)) return;
        Data.HomeApiKeyFingerprint = before;
        Save();
        throw new InvalidOperationException(LocalizationManager.Instance["ErrHomeSettings"]);
    }

    /// <summary>빈 프로필을 만든다. 이후 격리 로그인으로 자격증명을 채운다.</summary>
    public Profile CreateForLogin(string name)
    {
        Profile p = new() { Name = name, AwaitsName = true };
        Data.Profiles.Add(p);
        Save();
        Directory.CreateDirectory(p.ConfigDir);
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

        // 옮긴 뒤 임시 폴더를 지우기 전에 꺼졌다: 계정 폴더에는 이미 그 로그인(과 그 뒤에 갱신된 토큰)이 있다 — 옛 토큰으로 덮지 않는다.
        if (CredentialsSync.IsSameLogin(credentials, p.CredentialsPath) && !CredentialsSync.IsNewer(credentials, p.CredentialsPath))
        {
            DiscardRelogin(p);
            return;
        }

        lock (CredentialsSync.Gate)
        {
            Directory.CreateDirectory(p.ConfigDir);
            // 구독 로그인만 바꾼다 — 계정 폴더에 해 둔 MCP 서버의 로그인은 그대로 둔다.
            if (File.Exists(p.CredentialsPath)) BackupCredentials(p.CredentialsPath, $"credentials-{p.Id}");
            CredentialsSync.CopyLogin(credentials, p.CredentialsPath);

            // 계정 정보: 온보딩·폴더 신뢰 같은 나머지 상태는 계정 폴더의 것을 그대로 둔다. 그 파일이 깨져 있으면 새 로그인의 것으로 바꾼다
            // (claude 도 읽지 못하는 파일이다. 깨진 것은 옆에 남긴다).
            string staged = Path.Combine(dir, ".claude.json");
            if (!File.Exists(p.ClaudeJsonPath)) File.Copy(staged, p.ClaudeJsonPath);
            else if (!ClaudeConfig.PatchOAuthAccount(p.ClaudeJsonPath, account.Raw))
            {
                if (ClaudeConfig.IsReadable(p.ClaudeJsonPath)) throw new IOException($"Could not write {p.ClaudeJsonPath}.");
                File.Copy(p.ClaudeJsonPath, p.ClaudeJsonPath + ".broken", overwrite: true);
                SafeFile.CopyOver(staged, p.ClaudeJsonPath);
            }

            if (home)
            {
                BackupCredentials(AppPaths.ClaudeCredentials, "credentials");
                CredentialsSync.CopyLogin(credentials, AppPaths.ClaudeCredentials);
                ClaudeConfig.PatchHomeOAuthAccount(account.Raw);
            }
        }

        // 서버에서 받아 둔 플랜과 한도는 옛 로그인의 것이다 — 새 로그인의 값으로 다시 받게 비운다.
        p.PlanType = p.PlanTier = p.PlanDisplayName = null;
        p.PlanCheckedAt = null;
        p.LastUsage = null;
        p.NeedsRelogin = false;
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

    /// <summary>
    /// ~/.claude 의 로그인이 계정 폴더의 것보다 나중 것일 때만 계정 폴더로 가져온다(덮기 전 백업). 기본 계정을 새 창·탭으로 쓰면
    /// 계정 폴더 쪽이 갱신되고 ~/.claude 에는 옛 토큰이 남는다 — 그것으로 덮으면 멀쩡하던 계정이 "다시 로그인 필요"가 된다.
    /// 구독 로그인만 옮긴다: 파일을 통째로 바꾸면 그 계정의 탭에서 해 둔 MCP 서버 로그인이 지워진다.
    /// </summary>
    private static void PullHomeLogin(Profile p)
    {
        if (!CredentialsSync.IsNewer(AppPaths.ClaudeCredentials, p.CredentialsPath)) return;
        if (File.Exists(p.CredentialsPath)) BackupCredentials(p.CredentialsPath, $"credentials-{p.Id}");
        CredentialsSync.CopyLogin(AppPaths.ClaudeCredentials, p.CredentialsPath);
    }

    /// <summary>
    /// 이 계정으로 새 창·탭을 띄우기 직전: 기본 계정이고 터미널의 claude(~/.claude)가 그 사이 토큰을 갱신했으면 계정 폴더에도 옮긴다.
    /// 안 그러면 새 창이 이미 폐기된 옛 토큰으로 시작해 로그인 오류가 날 수 있다. 갱신해 놓고 적지 못한 토큰도 여기서 적는다.
    /// </summary>
    public void RefreshLoginFromHome(Profile p)
    {
        if (p.IsApiKey || AppPaths.IsReadOnly) return;
        CredentialsSync.FlushAllUnsaved();
        if (p.Id != Data.ActiveProfileId || !File.Exists(AppPaths.ClaudeCredentials) || !HomeBelongsTo(p)) return;
        try
        {
            lock (CredentialsSync.Gate)
            {
                // 어느 쪽이든 나중 로그인으로 둘을 맞춘다(같은 계정으로 확인될 때). 예전 로그인 파일은 계정을 알 수 없어 아래의 한 방향 길로 간다.
                CredentialsSync.Sync([AppPaths.ClaudeCredentials, p.CredentialsPath]);
                PullHomeLogin(p);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 쓰는 중 — 있던 것으로 띄운다 */ }
    }

    /// <summary>
    /// 대상 프로필을 ~/.claude 활성 계정으로 전환하고, 바꾸기 전의 ~/.claude 를 돌려준다(<see cref="RestoreHome"/> 으로 되돌린다).
    /// 중간에 실패하면 바꾸던 것을 되돌려 놓고 예외를 낸다 — 토큰은 새 계정, 계정 정보는 옛 계정인 채로 남으면 다음 전환이 두 계정을 섞는다.
    /// </summary>
    public HomeState SwitchTo(Profile target)
    {
        CredentialsSync.FlushAllUnsaved();
        lock (CredentialsSync.Gate)
        {
            KeepHomeLogin();
            var before = CaptureHome();
            string? fingerprint = Data.HomeApiKeyFingerprint;
            Data.SwitchingToId = target.Id; // 바꾸다 꺼지면 다음에 켜질 때 마저 바꾼다(FinishInterruptedSwitch)
            Save();
            try
            {
                ActivateInHome(target);
            }
            catch
            {
                PutHome(before);
                Data.HomeApiKeyFingerprint = fingerprint;
                Data.SwitchingToId = null;
                Save();
                throw;
            }

            target.LastUsed = DateTime.Now;
            Data.ActiveProfileId = target.Id;
            Data.SwitchingToId = null;
            RefreshMetadata(target);
            Save();
            return before;
        }
    }

    /// <summary>전환을 되돌린다: 기본 계정과 ~/.claude 를 바꾸기 전으로. 목록에 없던 로그인과 사용자가 직접 넣어 둔 연결 변수도 돌아온다.</summary>
    public void RestoreHome(HomeState before)
    {
        var previous = Data.Profiles.FirstOrDefault(p => p.Id == before.ActiveId);
        if (previous is not null && before.Listed && HasLogin(previous))
        {
            SwitchTo(previous); // 그 사이 갱신된 토큰을 쓰도록 계정 폴더의 로그인으로
        }
        else
        {
            lock (CredentialsSync.Gate)
            {
                KeepHomeLogin();
                PutHome(before);
                Data.ActiveProfileId = previous?.Id;
                Save();
            }
        }
        // 직접 넣어 둔 키·주소·모델. 앱이 얹었던 키면 위에서 이미 맞췄다.
        if (previous is not { IsApiKey: true } && before.Env is not null) ApiKeyAccount.SetHomeEnv(before.Env);
    }

    /// <summary>계정을 바꾸다 앱이 꺼졌으면 마저 바꾼다(켜질 때). 못 하면 다음 전환이 처음부터 다시 맞춘다.</summary>
    public void FinishInterruptedSwitch()
    {
        if (AppPaths.IsReadOnly || Data.SwitchingToId is not { } id) return;
        if (Data.Profiles.FirstOrDefault(p => p.Id == id) is { } target)
        {
            try
            {
                lock (CredentialsSync.Gate)
                {
                    // 앱이 꺼져 있는 동안 터미널의 claude 가 ~/.claude 의 옛 로그인을 갱신했을 수 있다 — 덮기 전에 주인의 폴더에 둔다.
                    // 계정 정보는 이미 새 계정의 것으로 바뀌었을 수 있으므로 로그인 파일에 적힌 계정으로만 주인을 가린다.
                    if (Data.Profiles.FirstOrDefault(p => !p.IsApiKey && TokenMatches(SavedAccount(p)) == true) is { } owner) KeepHomeLogin(owner);
                    ActivateInHome(target);
                }
                Data.ActiveProfileId = target.Id;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException) { /* 다음 전환에서 */ }
        }
        Data.SwitchingToId = null;
        Save();
    }

    // ~/.claude 를 바꾸기 전에 거기 든 로그인을 주인의 폴더에 보관한다. 주인은 대개 기본 계정이지만, 터미널에서 /login 으로 목록의 다른 계정에
    // 새로 로그인했을 수도 있다 — 그 새 로그인을 두지 않고 덮으면 그 계정에는 죽은 옛 로그인만 남는다.
    // 주인을 확실히 모르면 기본 계정의 것으로 친다(예전 로그인 파일). API 키 계정은 ~/.claude 의 로그인을 쓰지 않는다.
    private void KeepHomeLogin()
    {
        if (!File.Exists(AppPaths.ClaudeCredentials)) return;
        var owner = HomeOwner() ?? (Active is { IsApiKey: false } active && HomeBelongsTo(active) ? active : null);
        if (owner is not null) KeepHomeLogin(owner);
    }

    private static void KeepHomeLogin(Profile owner)
    {
        try
        {
            Directory.CreateDirectory(owner.ConfigDir);
            PullHomeLogin(owner);
            CredentialsSync.MergeOthers(AppPaths.ClaudeCredentials, owner.CredentialsPath); // 터미널에서 해 둔 MCP 서버 로그인
            // 로그인 파일과 계정 정보가 어긋나 있을 수 있다(전환이 중간에 끊김) — 다른 계정의 정보를 이 계정에 적지 않는다.
            if (ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath) is { } account && IsSameAccount(owner, account)) StoreAccount(owner, account);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    // ~/.claude 의 로그인이 확실히 이 계정의 것인 계정(기본 계정을 먼저 본다).
    private Profile? HomeOwner() =>
        Data.Profiles.Where(p => !p.IsApiKey).OrderByDescending(p => p.Id == Data.ActiveProfileId).FirstOrDefault(p => HomeMatches(p) == true);

    private HomeState CaptureHome() => new(
        Data.ActiveProfileId,
        File.Exists(AppPaths.ClaudeCredentials) ? File.ReadAllBytes(AppPaths.ClaudeCredentials) : null,
        ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath)?.Raw,
        ApiKeyAccount.HomeEnv(),
        !File.Exists(AppPaths.ClaudeCredentials) || HomeOwner() is not null || Active is { } a && HomeBelongsTo(a));

    private static void PutHome(HomeState state)
    {
        try
        {
            if (state.Credentials is { } bytes && !(File.Exists(AppPaths.ClaudeCredentials) && File.ReadAllBytes(AppPaths.ClaudeCredentials).AsSpan().SequenceEqual(bytes)))
                File.WriteAllBytes(AppPaths.ClaudeCredentials, bytes);
            // 바꾸기 전에는 로그인이 없었다: 새 계정의 로그인을 남겨 두지 않는다(그 계정 폴더에 있다).
            if (state.Credentials is null && File.Exists(AppPaths.ClaudeCredentials))
            {
                BackupCredentials(AppPaths.ClaudeCredentials, "credentials");
                File.Delete(AppPaths.ClaudeCredentials);
                if (state.Account is null) ClaudeConfig.RemoveOAuthAccount(ClaudeConfig.HomeConfigPath);
            }
            if (state.Account is { } account) ClaudeConfig.PatchHomeOAuthAccount(account);
            ApiKeyAccount.SetHomeEnv(state.Env);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 할 수 있는 데까지 — 로그인의 주인은 토큰의 계정으로 가린다 */ }
    }

    // ~/.claude 를 이 계정으로 맞춘다. 무엇 하나라도 못 하면 예외.
    private void ActivateInHome(Profile target)
    {
        if (target.IsApiKey)
        {
            // API 키 계정: ~/.claude 의 구독 로그인은 그대로 두고 설정에 키·주소를 얹는다 — claude 는 키를 먼저 쓴다.
            // (로그인을 지우지 않으므로 구독 계정으로 돌아갈 때도, 이 전환을 되돌릴 때도 잃는 것이 없다.)
            ApplyHomeKey(ApiKeyAccount.Read(target.ConfigDir)
                ?? throw new InvalidOperationException(LocalizationManager.Instance.Tr("ErrNoSavedKey", target.Name)));
            return;
        }

        if (!File.Exists(target.CredentialsPath))
            throw new InvalidOperationException(LocalizationManager.Instance.Tr(target.LoginOutOfReach ? "ErrLoginOutOfReach" : "ErrNoSavedLogin", target.Name));

        // 앱이 얹어 둔 API 키가 남아 있으면 claude 가 로그인보다 그 키를 먼저 쓴다 → 구독 계정으로 갈 때는 걷어 낸다.
        if (!ClearHomeKey()) throw new InvalidOperationException(LocalizationManager.Instance["ErrHomeSettings"]);

        Directory.CreateDirectory(AppPaths.ClaudeHome);
        if (File.Exists(AppPaths.ClaudeCredentials)) BackupCredentials(AppPaths.ClaudeCredentials, "credentials");

        // 계정 정보(~/.claude.json)를 먼저: 잠겨 있거나 깨져 있으면 토큰을 건드리기 전에 그만둔다.
        string? account = (SavedAccount(target) ?? ClaudeConfig.FromObjectFile(target.OAuthAccountPath))?.Raw ?? DescribeAccount(target);
        if (account is not null && !ClaudeConfig.PatchHomeOAuthAccount(account))
            throw new InvalidOperationException(LocalizationManager.Instance["ErrHomeConfig"]);
        SafeFile.CopyOver(target.CredentialsPath, AppPaths.ClaudeCredentials);
    }

    // 저장해 둔 계정 정보 파일이 비었거나 깨졌을 때: 아는 것만으로 만든다 — 앞 계정의 정보가 남아 있는 것보다 낫다(나머지는 claude 가 채운다).
    private static string? DescribeAccount(Profile p) => string.IsNullOrEmpty(p.Email) ? null
        : new System.Text.Json.Nodes.JsonObject { ["emailAddress"] = p.Email, ["displayName"] = p.DisplayName, ["organizationName"] = p.OrganizationName }.ToJsonString();

    public void Rename(Profile p, string newName)
    {
        p.Name = newName;
        p.AwaitsName = false;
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

    /// <summary>지운 계정의 폴더라는 표시. 목록에 없고 이 표시가 있는 폴더는 다음에 켜질 때 보관함으로 옮긴다.</summary>
    private const string DeletedMarker = ".cas-deleted";

    /// <summary>
    /// 계정을 목록에서 빼고, 폴더(로그인 정보·대화 기록)는 지우지 않고 backups\deleted 로 옮긴다 — 토스트의 [되돌리기]로
    /// 그대로 되살릴 수 있고, 30일이 지나면 시작할 때 정리된다. 그 계정의 claude 가 돌고 있어 옮길 수 없으면 제자리에 두고 표시만 해 둔다
    /// (되돌리기는 똑같이 되고, 다음에 켜질 때 옮긴다). 어느 순간에 꺼져도 로그인과 대화는 계정 폴더나 보관함에 온전히 남는다.
    /// </summary>
    public DeletedProfile Delete(Profile p)
    {
        int index = Data.Profiles.IndexOf(p);
        bool wasActive = Data.ActiveProfileId == p.Id;
        DiscardRelogin(p);

        // 기본 계정이던 API 키 계정을 지우면 ~/.claude 에 얹어 둔 키도 걷어 낸다 — 목록에서 사라진 계정의 키로
        // 터미널의 claude 가 계속 도는 일이 없게(되돌리면 다시 얹는다). 목록에서 빼기 전에 해야 앱의 키인 줄 안다.
        if (p.IsApiKey && wasActive) ClearHomeKey();

        MarkDeleted(p.ConfigDir);
        Data.Profiles.Remove(p);
        if (wasActive) Data.ActiveProfileId = null;
        Save();
        return new DeletedProfile(p, index, wasActive, TryArchive(p.ConfigDir));
    }

    private static void MarkDeleted(string dir)
    {
        try { if (Directory.Exists(dir)) File.WriteAllText(Path.Combine(dir, DeletedMarker), ""); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 표시가 없으면 폴더가 남을 뿐이다 */ }
    }

    // 지운 계정의 폴더를 보관함으로 옮긴다. 옮긴 곳, 못 옮겼으면(그 안의 파일이 쓰이는 중) null.
    private static string? TryArchive(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            string root = Path.Combine(AppPaths.BackupsDir, DeletedFolder);
            Directory.CreateDirectory(root);
            string archived = Path.Combine(root, $"{Path.GetFileName(dir)}-{DateTime.Now:yyyyMMdd-HHmmss}");
            for (int i = 2; Directory.Exists(archived); i++) archived = Path.Combine(root, $"{Path.GetFileName(dir)}-{i}-{DateTime.Now:yyyyMMdd-HHmmss}");
            Directory.Move(dir, archived);
            return archived;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>지운 계정을 되살린다(폴더를 제자리로, 목록의 원래 자리로, 기본 계정이었으면 다시 기본으로).</summary>
    public void Restore(DeletedProfile d)
    {
        string dir = d.Profile.ConfigDir;
        if (d.ArchivedDir is { } src && Directory.Exists(src))
        {
            // 지운 뒤에 그 계정의 claude 가 빈 폴더를 다시 만들었을 수 있다 — 그것은 옆으로 치우고 보관한 것을 되돌린다.
            // 치울 수 없으면(아직 돌고 있다) 보관한 것을 그 위에 복사한다.
            if (Directory.Exists(dir) && TryArchive(dir) is null) CopyTree(src, dir);
            else Directory.Move(src, dir);
        }
        if (!Data.Profiles.Contains(d.Profile))
            Data.Profiles.Insert(Math.Clamp(d.Index, 0, Data.Profiles.Count), d.Profile);
        if (d.WasActive && Data.ActiveProfileId is null)
        {
            Data.ActiveProfileId = d.Profile.Id;
            if (d.Profile.IsApiKey && ApiKeyAccount.Read(dir) is { } api) ApplyHomeKey(api);
        }
        Save();
        // 표시는 목록에 다시 적힌 뒤에 뗀다 — 그 전에 꺼지면 폴더는 다음에 켜질 때 다시 보관된다(사라지지 않는다).
        try { File.Delete(Path.Combine(dir, DeletedMarker)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 목록에 있는 계정의 표시는 켜질 때 뗀다 */ }
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (string child in Directory.GetDirectories(source))
        {
            if (!Junction.IsLink(child)) CopyTree(child, Path.Combine(destination, Path.GetFileName(child))); // 연결(나눈 설정)은 다음 실행 때 다시 잇는다
        }
    }

    /// <summary>
    /// 지운 지 30일이 지난 보관 폴더를 지운다(시작할 때). 지운 때는 폴더 이름에 적혀 있다 — 폴더의 만든 시각은 옮겨도 계정을 만든 때 그대로라,
    /// 그것으로 세면 오래 쓴 계정은 지운 다음 날 사라진다. API 키가 든 ~/.claude 설정의 백업도 30일이 지나면 치운다.
    /// </summary>
    public static void PurgeDeleted()
    {
        try
        {
            string dir = Path.Combine(AppPaths.BackupsDir, DeletedFolder);
            if (Directory.Exists(dir))
            {
                foreach (string folder in Directory.GetDirectories(dir).Where(d => DeletedAt(Path.GetFileName(d)) < DateTime.Now - DeletedKeep))
                {
                    try { Junction.DeleteTree(folder); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 잠김 — 다음 시작 때 다시 */ }
                }
            }
            if (!Directory.Exists(AppPaths.BackupsDir)) return;
            foreach (var file in new DirectoryInfo(AppPaths.BackupsDir).GetFiles("home-settings-*.json").Where(f => DeletedAt(Path.GetFileNameWithoutExtension(f.Name)) < DateTime.Now - DeletedKeep))
            {
                try { file.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에 */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }

        // 이름 끝의 yyyyMMdd-HHmmss. 읽을 수 없는 이름은 지우지 않는다.
        static DateTime? DeletedAt(string name) => name.Length > 15
            && DateTime.TryParseExact(name[^15..], "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) ? at : null;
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

using System.IO;
using System.Text.Json.Nodes;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// API 키 계정의 연결 정보. <paramref name="UseBearer"/> 면 키를 <c>Authorization: Bearer</c> 로(ANTHROPIC_AUTH_TOKEN),
/// 아니면 <c>x-api-key</c> 로(ANTHROPIC_API_KEY) 보낸다. <paramref name="BaseUrl"/> 이 null 이면 Anthropic,
/// <paramref name="Model"/> 이 null 이면 Claude Code 기본 모델.
/// </summary>
public sealed record ApiKeySettings(string Key, bool UseBearer = false, string? BaseUrl = null, string? Model = null);

/// <summary>
/// API 키(+연결 주소)로 쓰는 계정. 구독 로그인과 달리 자격증명 파일이 없고, 설정 폴더 <c>settings.json</c> 의 <c>env</c> 에
/// 넣은 환경 변수를 claude 가 세션마다 읽는다(격리 폴더에서도 그대로 — 가짜 서버로 요청 헤더·주소·모델까지 확인함).
/// 그래서 키는 그 파일 한 곳에만 두고(명령줄·profiles.json 에 싣지 않는다), 앱은 표시용 끝자리만 따로 기억한다.
/// <para>
/// 대화형 claude 는 처음 보는 ANTHROPIC_API_KEY 를 "이 키를 쓸까요?"(기본값 "아니요")로 되묻고, 거절하면 구독 로그인 화면으로
/// 넘어간다. 앱에서 이미 고른 키이므로 <c>.claude.json</c> 의 승인 목록에 미리 올려 그 질문을 없앤다
/// (<see cref="ClaudeConfig.ApproveApiKey"/>). ANTHROPIC_AUTH_TOKEN 은 묻지 않는다.
/// </para>
/// <para>
/// 기본 계정으로 바꿀 때는 같은 값을 <c>~/.claude/settings.json</c> 에 얹는다. 거기 구독 로그인이 남아 있어도 키가 우선한다
/// (확인함) — 그래서 구독 로그인은 건드리지 않고, 구독 계정으로 돌아갈 때 앱이 얹은 값만 걷어 낸다.
/// </para>
/// </summary>
public static class ApiKeyAccount
{
    public const string DefaultHost = "api.anthropic.com";

    private const string Env = "env";
    private const string VarApiKey = "ANTHROPIC_API_KEY";
    private const string VarAuthToken = "ANTHROPIC_AUTH_TOKEN";
    private const string VarBaseUrl = "ANTHROPIC_BASE_URL";
    private const string VarModel = "ANTHROPIC_MODEL";
    private static readonly string[] Managed = [VarApiKey, VarAuthToken, VarBaseUrl, VarModel];

    private const int BackupsToKeep = 20;

    /// <summary>설정 폴더에 든 연결 정보. 키가 없거나 설정 파일을 읽을 수 없으면 null.</summary>
    public static ApiKeySettings? Read(string configDir)
    {
        if (ClaudeSettingsJson.Read(ClaudeSettingsJson.PathIn(configDir))?[Env] is not JsonObject env) return null;

        // 둘 다 있으면 claude 는 토큰을 쓴다(우선순위가 더 높다).
        string? token = Str(env, VarAuthToken);
        return (token ?? Str(env, VarApiKey)) is { } secret
            ? new(secret, token is not null, Str(env, VarBaseUrl), Str(env, VarModel))
            : null;
    }

    /// <summary>
    /// 계정 폴더에 연결 정보를 쓴다(env 의 다른 변수·다른 설정은 그대로). 쓴 뒤 다시 읽어 같을 때만 true —
    /// 설정 파일이 깨져 있으면 덮어쓰지 않고 false 다.
    /// </summary>
    public static bool Write(string configDir, ApiKeySettings settings)
    {
        Directory.CreateDirectory(configDir);
        ClaudeSettingsJson.Update(ClaudeSettingsJson.PathIn(configDir), root => SetEnv(root, settings));
        if (Read(configDir) != settings) return false;

        if (!settings.UseBearer) ClaudeConfig.ApproveApiKey(Path.Combine(configDir, ".claude.json"), settings.Key);
        return true;
    }

    /// <summary>
    /// 기본 설정 폴더(~/.claude)에 이 연결 정보를 얹는다 — 터미널의 그냥 <c>claude</c> 가 이 키로 돈다.
    /// 인증 변수·주소·모델 네 가지는 통째로 이 계정 것으로 맞춘다(남의 주소가 남으면 키가 엉뚱한 서버로 간다).
    /// 바꾸기 전 파일은 backups 에 남긴다.
    /// </summary>
    public static bool ApplyToHome(ApiKeySettings settings)
    {
        string path = ClaudeSettingsJson.PathIn(AppPaths.ClaudeHome);
        if (Read(AppPaths.ClaudeHome) != settings)
        {
            Backup(path);
            ClaudeSettingsJson.Update(path, root => SetEnv(root, settings));
            if (Read(AppPaths.ClaudeHome) != settings) return false;
        }

        if (!settings.UseBearer) ClaudeConfig.ApproveApiKey(ClaudeConfig.HomeConfigPath, settings.Key);
        return true;
    }

    /// <summary>
    /// 기본 설정 폴더에서 앱이 얹은 연결 정보를 걷어 낸다(구독 계정으로 돌아가거나 기본이던 API 키 계정을 지울 때).
    /// 거기 있는 키가 앱이 얹은 것일 때만 지운다(<paramref name="isOurs"/>) — 사용자가 직접 넣어 둔 키는 그대로 둔다.
    /// 걷어 냈거나 걷어 낼 것이 없으면 true, 파일을 읽거나 쓸 수 없어 키가 남았을 수 있으면 false.
    /// </summary>
    public static bool ClearHome(Func<ApiKeySettings, bool> isOurs)
    {
        string path = ClaudeSettingsJson.PathIn(AppPaths.ClaudeHome);
        if (ClaudeSettingsJson.Read(path) is null) return false;
        if (Read(AppPaths.ClaudeHome) is not { } current || !isOurs(current)) return true;

        Backup(path);
        SetHomeEnv(null);
        return ClaudeSettingsJson.Read(path) is not null && (Read(AppPaths.ClaudeHome) is not { } left || !isOurs(left));
    }

    /// <summary>기본 설정 폴더에 지금 든 연결 변수 넷(전환을 되돌릴 때 그대로 되살린다). 하나도 없으면 null.</summary>
    public static IReadOnlyDictionary<string, string>? HomeEnv()
    {
        if (ClaudeSettingsJson.Read(ClaudeSettingsJson.PathIn(AppPaths.ClaudeHome))?[Env] is not JsonObject env) return null;
        var values = Managed.Where(n => Str(env, n) is not null).ToDictionary(n => n, n => Str(env, n)!);
        return values.Count > 0 ? values : null;
    }

    /// <summary>기본 설정 폴더의 연결 변수 넷을 통째로 맞춘다(null = 모두 걷어 낸다). 맞췄으면 true.</summary>
    public static bool SetHomeEnv(IReadOnlyDictionary<string, string>? values)
    {
        ClaudeSettingsJson.Update(ClaudeSettingsJson.PathIn(AppPaths.ClaudeHome), root =>
        {
            if (root[Env] is not JsonObject env)
            {
                if (values is null) return false;
                root[Env] = env = [];
            }
            bool changed = false;
            foreach (string name in Managed) changed |= Set(env, name, values?.GetValueOrDefault(name));
            if (env.Count == 0) root.Remove(Env);
            return changed;
        });
        var now = HomeEnv();
        return Managed.All(n => now?.GetValueOrDefault(n) == values?.GetValueOrDefault(n));
    }

    /// <summary>키를 드러내지 않고 "그 키인지"만 알아볼 수 있는 값(profiles.json 에 적는다).</summary>
    public static string Fingerprint(string key) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));

    /// <summary>목록에 보여 줄 키 끝자리("…ab12"). 짧은 키는 끝자리도 드러내지 않는다.</summary>
    public static string Hint(string key) => key.Length >= 12 ? "…" + key[^4..] : "…";

    /// <summary>연결 주소의 서버 이름(기본 포트가 아니면 포트까지). 주소가 없으면 Anthropic.</summary>
    public static string HostOf(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return DefaultHost;
        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}"
            : baseUrl.Trim();
    }

    /// <summary>Anthropic 에 바로 연결하는지(주소를 비웠거나 Anthropic 주소를 직접 적었거나).</summary>
    public static bool IsAnthropic(string? baseUrl) =>
        string.Equals(HostOf(baseUrl), DefaultHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 사용자가 적은 주소를 다듬는다: 비었으면 null(= Anthropic), 끝의 '/' 는 뗀다(claude 가 뒤에 /v1/… 을 붙인다).
    /// http(s) 절대 주소가 아니면 false.
    /// </summary>
    public static bool TryNormalizeBaseUrl(string? input, out string? baseUrl)
    {
        baseUrl = null;
        string text = input?.Trim() ?? "";
        if (text.Length == 0) return true;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;

        baseUrl = text.TrimEnd('/');
        return true;
    }

    private static bool SetEnv(JsonObject root, ApiKeySettings s)
    {
        if (root[Env] is not JsonObject env)
        {
            env = new JsonObject();
            root[Env] = env;
        }

        bool changed = Set(env, VarApiKey, s.UseBearer ? null : s.Key);
        changed |= Set(env, VarAuthToken, s.UseBearer ? s.Key : null);
        changed |= Set(env, VarBaseUrl, s.BaseUrl);
        changed |= Set(env, VarModel, s.Model);
        return changed;
    }

    private static bool Set(JsonObject env, string name, string? value)
    {
        if (value is null) return env.Remove(name);
        if (env[name] is JsonValue v && v.TryGetValue(out string? current) && current == value) return false;
        env[name] = value;
        return true;
    }

    private static string? Str(JsonObject env, string name) =>
        env[name] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    /// <summary>기본 설정 파일을 고치기 전 사본을 backups 에 남긴다(20개 보관). 키가 든 파일이라 계정 백업과 같은 곳에 둔다.</summary>
    private static void Backup(string settingsPath)
    {
        try
        {
            if (!File.Exists(settingsPath)) return;
            Directory.CreateDirectory(AppPaths.BackupsDir);
            File.Copy(settingsPath, Path.Combine(AppPaths.BackupsDir, $"home-settings-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
            foreach (var old in new DirectoryInfo(AppPaths.BackupsDir).GetFiles("home-settings-*.json")
                         .OrderByDescending(f => f.CreationTimeUtc).Skip(BackupsToKeep))
                old.Delete();
        }
        catch { /* best effort */ }
    }
}

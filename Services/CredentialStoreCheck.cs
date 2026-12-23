using System.IO;
using System.Text.Json;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 로그인이 앱이 읽을 수 없는 곳으로 옮겨 갔는지 알아본다. 이 앱의 전환·사용량은 모두 <c>.credentials.json</c> 에 기대는데, Claude Code 에는
/// 로그인을 Windows 자격 증명 관리자에 두는 코드가 이미 들어 있다(2026-12 기준 꺼져 있음). 켜지면 파일이 사라져 모든 계정이 "로그인하기"로
/// 보일 것이다 — 그때 다시 로그인하라고 잘못 안내하지 않고 무슨 일인지 말해 준다.
/// <para>
/// 어디에 어떤 이름으로 저장하는지에 기대지 않는다: 로그인 파일이 없는데 계정 정보(oauthAccount)는 남아 있으면 claude 자신에게
/// 물어본다(<c>claude auth status --json</c> 의 loggedIn, 네트워크를 쓰지 않는다). 평소에는 그런 폴더가 없어 아무것도 실행하지 않는다.
/// </para>
/// </summary>
public static class CredentialStoreCheck
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    // 같은 폴더를 창을 볼 때마다 다시 묻지 않는다: 계정 정보 파일이 바뀌었을 때만.
    private static readonly Dictionary<string, (long Stamp, bool Result)> Known = [];

    /// <summary>물어볼 만한 폴더인지: 로그인 파일은 없는데 계정 정보는 있다.</summary>
    public static bool IsSuspicious(string credentialsPath, string claudeJsonPath) =>
        !File.Exists(credentialsPath) && ClaudeConfig.FromClaudeJson(claudeJsonPath) is { Email.Length: > 0 };

    /// <summary>모든 구독 계정의 <see cref="Profile.LoginOutOfReach"/> 를 맞춘다. 하나라도 바뀌었으면 true. UI 스레드에서 부른다.</summary>
    public static async Task<bool> UpdateAsync(IReadOnlyList<Profile> profiles)
    {
        bool changed = false;
        foreach (var p in profiles.Where(p => !p.IsApiKey))
        {
            bool outOfReach = IsSuspicious(p.CredentialsPath, p.ClaudeJsonPath) && await IsLoggedInAsync(p.ConfigDir, p.ClaudeJsonPath);
            if (outOfReach == p.LoginOutOfReach) continue;
            p.LoginOutOfReach = outOfReach;
            changed = true;
        }
        return changed;
    }

    private static async Task<bool> IsLoggedInAsync(string configDir, string claudeJsonPath)
    {
        long stamp = File.GetLastWriteTimeUtc(claudeJsonPath).Ticks;
        if (Known.TryGetValue(configDir, out var known) && known.Stamp == stamp) return known.Result;
        if (await Task.Run(ClaudeCli.Locate) is not { } claude) return false;
        bool result;
        try { result = ParseLoggedIn((await ClaudeCli.RunAsync(claude, "auth status --json", Timeout, configDir: configDir)).Output); }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
        Known[configDir] = (stamp, result);
        return result;
    }

    /// <summary><c>claude auth status --json</c> 의 출력에서 claude.ai 로그인이 있는지. 읽을 수 없으면 false.</summary>
    public static bool ParseLoggedIn(string output)
    {
        int start = output.IndexOf('{'), end = output.LastIndexOf('}');
        if (start < 0 || end < start) return false;
        try
        {
            using var doc = JsonDocument.Parse(output[start..(end + 1)]);
            var root = doc.RootElement;
            return root.TryGetProperty("loggedIn", out var logged) && logged.ValueKind == JsonValueKind.True
                && root.TryGetProperty("authMethod", out var method) && method.ValueKind == JsonValueKind.String && method.GetString() == "claude.ai";
        }
        catch (JsonException) { return false; }
    }
}

using System.IO;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 화면 확인·README 스크린샷용 꾸민 계정(<c>--screenshot … --demo</c>). 임시 폴더에 예시 계정 다섯 개(구독 셋 + API 키 둘)를
/// 만들고 사용량도 꾸며서 준다 — 실제 계정·이메일이 그림에 들어가지 않고, 서버에 묻지 않으며, 누가 찍어도 같은 그림이 나온다.
/// 홈·데이터 폴더를 통째로 임시 폴더로 돌리므로(<see cref="AppPaths.HomeOverride"/>) 실제 목록과 로그인은 건드리지 않는다.
/// </summary>
internal static class DemoData
{
    /// <summary>홈·데이터 폴더를 임시 폴더로 돌린다(목록을 읽기 전에 부른다). 끝나고 지울 폴더를 돌려준다.</summary>
    public static string Redirect()
    {
        string root = Path.Combine(Path.GetTempPath(), "ClaudeAccountSwitcher-demo-" + Environment.ProcessId);
        AppPaths.HomeOverride = Path.Combine(root, "home");
        AppPaths.DataOverride = Path.Combine(root, "data");
        AppPaths.EnsureDirs();
        Directory.CreateDirectory(AppPaths.ClaudeHome);
        return root;
    }

    /// <summary>
    /// 예시 계정을 목록에 넣고, 사용량 조회가 꾸민 값을 돌려주게 한다. <paramref name="server"/>(<c>--demo-api</c>, 로컬 응답 서버의 주소)를 주면
    /// 구독 예시 계정의 탭에서 진짜 claude 가 그 서버와 대화한다(README 의 대화 창 그림·움직이는 그림을 찍을 때 — <c>ci\demo</c>):
    /// 계정 폴더에 그 주소와 가짜 키를 적고, 첫 실행 안내 · 키 확인 · <paramref name="folder"/> 의 폴더 신뢰 물음을 미리 답해 둔다.
    /// </summary>
    public static void Fill(ProfileStore store, UsageService usage, string? server = null, string? folder = null)
    {
        Api = server;
        Folder = folder;
        var now = DateTimeOffset.Now;
        Dictionary<string, UsageResult> samples = [];

        Profile personal = Subscription("Personal", "alex@example.com", "pro", null);
        samples[personal.Id] = Usage(new(68, now.AddHours(3.2)), new(74, now.AddDays(3)));

        Profile work = Subscription("Work", "alex@acme.example", "max", "default_claude_max_5x");
        work.KeepSessionAlive = true;
        work.KeepAliveSchedule = new() { FirstResetAt = new(11, 0, 0), WindowsPerDay = 3 };
        samples[work.Id] = Usage(new(81, now.AddHours(4.3)), new(62, now.AddDays(5)));

        // 5시간 한도가 없는 플랜: 주간 값이 주 표시가 된다.
        Profile research = Subscription("Research", "alex@lab.example", "max", "default_claude_max_20x");
        samples[research.Id] = new(new SessionUsage(null, new(85, now.AddDays(4)), []) { Resets = new(1, now.AddDays(20)) }, UsageState.Ok);

        Profile api = ApiKey("Anthropic API", new("sk-ant-api03-demo-0000000000000000000000ab12"));
        Profile gateway = ApiKey("Gateway", new("demo-token-000000000000000000x7Qk", UseBearer: true, "https://gateway.acme.example", "claude-sonnet-5-5"));

        store.Data.Profiles.AddRange([personal, work, research, api, gateway]);
        store.Data.ActiveProfileId = work.Id;
        store.Data.CloseToTrayHintShown = true;
        usage.SampleSource = id => samples.GetValueOrDefault(id);

        WriteHistory(work.Id, now);

        static UsageResult Usage(UsageWindow? session, UsageWindow weekly) => new(new SessionUsage(session, weekly, []), UsageState.Ok);
    }

    private static string? Api, Folder;

    // 사용량 추이 창에 그릴 한 달 치 기록: 평일 낮에 쓰고 5시간마다 다시 차는 모양.
    private static void WriteHistory(string id, DateTimeOffset now)
    {
        Random random = new(7);
        List<string> lines = [];
        double session = 100, weekly = 100;
        DateTimeOffset start = now.AddDays(-30), sessionReset = start, weeklyReset = start.AddDays(1);
        for (var t = start; t <= now; t = t.AddMinutes(20))
        {
            if (t >= weeklyReset) { weekly = 100; weeklyReset = weeklyReset.AddDays(7); }
            if (t >= sessionReset) { session = 100; sessionReset = t.AddHours(5); }
            bool working = t.LocalDateTime is { DayOfWeek: not (DayOfWeek.Saturday or DayOfWeek.Sunday), Hour: >= 9 and < 19 };
            if (working)
            {
                double used = random.NextDouble() * 12;
                session = Math.Max(0, session - used);
                weekly = Math.Max(0, weekly - used * 0.08);
            }
            lines.Add(System.Text.Json.JsonSerializer.Serialize(new UsageSample(t.ToUnixTimeSeconds(), id, Math.Round(session), Math.Round(weekly),
                sessionReset.ToUnixTimeSeconds(), weeklyReset.ToUnixTimeSeconds())));
        }
        File.WriteAllLines(Path.Combine(AppPaths.AppDataDir, "usage-history.jsonl"), lines);
    }

    private static Profile Subscription(string name, string email, string subscription, string? tier)
    {
        Profile p = new() { Name = name, LastUsed = DateTime.Now.AddHours(-2) };
        Directory.CreateDirectory(p.ConfigDir);
        JsonObject oauth = new() { ["subscriptionType"] = subscription, ["rateLimitTier"] = tier };
        File.WriteAllText(p.CredentialsPath, new JsonObject { ["claudeAiOauth"] = oauth }.ToJsonString());
        File.WriteAllText(p.OAuthAccountPath, new JsonObject { ["emailAddress"] = email }.ToJsonString());
        if (Api is null) return p;

        ApiKeySettings key = new("sk-ant-api03-demo-0000000000000000000000ab12", BaseUrl: Api);
        ApiKeyAccount.Write(p.ConfigDir, key);
        // 권한은 물어보는 방식으로: 그대로 두면 claude 가 첫 화면에 "자동 모드" 안내문을 길게 띄운다.
        ClaudeSettingsJson.Update(ClaudeSettingsJson.PathIn(p.ConfigDir), root =>
        {
            root["permissions"] = new JsonObject { ["defaultMode"] = "default" };
            return true;
        });
        JsonObject config = new() { ["hasCompletedOnboarding"] = true, ["theme"] = "dark" };
        if (Folder is not null) config["projects"] = new JsonObject { [Folder.Replace('\\', '/')] = new JsonObject { ["hasTrustDialogAccepted"] = true } };
        File.WriteAllText(p.ClaudeJsonPath, config.ToJsonString());
        ClaudeConfig.ApproveApiKey(p.ClaudeJsonPath, key.Key);
        return p;
    }

    private static Profile ApiKey(string name, ApiKeySettings settings)
    {
        Profile p = new() { Name = name, Kind = AccountKind.ApiKey, LastUsed = DateTime.Now.AddDays(-1) };
        ApiKeyAccount.Write(p.ConfigDir, settings);
        return p;
    }
}

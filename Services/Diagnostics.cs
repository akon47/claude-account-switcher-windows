using System.Runtime.InteropServices;
using System.Text;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 문제를 알릴 때 붙여 넣을 진단 정보(설정 > 정보의 [진단 정보 복사]). 어느 버전·어느 환경·어떤 설정인지를 한 번에 알 수 있게 하되,
/// <b>누구인지 알 수 있는 것은 넣지 않는다</b>: 이메일·계정 이름·키·작업 폴더는 빼고, 경로의 사용자 폴더는 %USERPROFILE% 로 바꾼다.
/// 받아 보는 사람이 읽는 글이라 화면 언어와 상관없이 영어로 적는다.
/// </summary>
public static class Diagnostics
{
    public static string Build(AppData data, string appVersion, string? cliVersion, string? cliPath, bool hasGitBash, int openTabs, bool hostAvailable)
    {
        StringBuilder text = new();
        text.AppendLine($"Claude Account Switcher {appVersion}");
        text.AppendLine($"Windows {Environment.OSVersion.Version} ({RuntimeInformation.OSArchitecture}) · .NET {Environment.Version}");
        text.AppendLine($"Language: {data.Language ?? "auto"}");
        text.AppendLine($"Claude Code: {cliVersion ?? (cliPath is null ? "not found" : "unknown version")}{(cliPath is null ? "" : " — " + HideUser(cliPath))}");
        text.AppendLine($"Git Bash: {OnOff(hasGitBash, "yes", "no")}");
        text.AppendLine($"Accounts: {data.Profiles.Count(p => !p.IsApiKey)} subscription, {data.Profiles.Count(p => p.IsApiKey)} API key");
        text.AppendLine($"Tabs in app: {(data.OpenInApp is { } tabs ? OnOff(tabs) : "not chosen")} (open: {openTabs}, host: {OnOff(hostAvailable, "available", "missing")})");
        text.AppendLine($"Shell: {data.Shell} · Run as admin: {OnOff(data.RunAsAdmin)} · Skip permissions: {(data.SkipPermissions is { } skip ? OnOff(skip) : "ask")}");
        text.AppendLine($"Status line: {OnOff(data.StatusLine)} · Explorer menu: {OnOff(data.ExplorerMenu == true)} · New context menu: {OnOff(data.ModernExplorerMenu)}");
        text.AppendLine($"Shared setup: {(data.ShareConfig is { } share ? OnOff(share) : "not chosen")} · Folder accounts: {data.FolderAccounts.Count} · Low usage alerts: {OnOff(data.LowUsageAlerts)} · Answer from popup: {OnOff(data.ApproveFromPopup)}");
        text.AppendLine($"Notifications: {OnOff(data.TerminalNotifications)} · Keep awake: {OnOff(data.KeepAwakeWhileWorking)} · Mini window: {OnOff(data.StatusPill)} · Reopen tabs: {OnOff(data.RestoreTabs)} · Update at startup: {OnOff(data.AutoInstallUpdates)} · Theme: {data.Theme} · Glass: {data.WindowGlass}");
        text.Append($"Update check: {OnOff(data.AutoUpdateCheck)} · Update Claude Code before launch: {OnOff(data.AutoUpdateCli)} · History: {(data.SessionRetentionDays is { } days ? days + " days" : "default")}");
        return text.ToString();
    }

    private static string OnOff(bool value, string on = "on", string off = "off") => value ? on : off;

    /// <summary>경로 앞의 사용자 폴더(계정 이름이 들어 있다)를 %USERPROFILE% 로 바꾼다.</summary>
    public static string HideUser(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 0 && path.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "%USERPROFILE%" + path[home.Length..] : path;
    }
}

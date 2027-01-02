using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeAccountSwitcher.Controls;
using Microsoft.Win32;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 이 PC 의 Claude Code CLI(claude)를 찾고, 버전을 읽고, PATH 를 보정한다.
/// 앱이 띄우는 claude(새 창·로그인·세션 유지)는 모두 여기서 찾은 경로를 기준으로 실행한다 — 앱이 켜진 뒤에 설치됐거나
/// PATH 에 들어가지 않은 네이티브 설치(~/.local/bin, 공식 설치기는 Windows 에서 PATH 를 건드리지 않는다)도 실행되게 하려고.
/// </summary>
public static partial class ClaudeCli
{
    private static readonly string[] FileNames = ["claude.exe", "claude.cmd", "claude.bat"];

    // 마지막으로 찾은 claude 경로(여러 스레드에서 읽고 쓴다 — 문자열 참조 하나라 volatile 로 충분).
    private static volatile string? s_located;

    /// <summary>화면 검증(--screenshot --no-cli) 전용: 설치돼 있어도 없는 것처럼 보이게 한다.</summary>
    internal static bool SimulateMissing { get; set; }

    /// <summary>화면 검증(--screenshot --claude)·시험 전용: 이 실행 파일이 설치된 claude 라고 본다.</summary>
    public static string? PathOverride { get; set; }

    /// <summary>네이티브 설치가 claude.exe 를 두는 폴더(%USERPROFILE%\.local\bin).</summary>
    public static string NativeBinDir => Path.Combine(AppPaths.UserHome, ".local", "bin");

    /// <summary>
    /// 설치된 claude 실행 파일의 전체 경로. 없으면 null.
    /// 지난번에 찾은 파일이 그대로 있으면 그 경로를 바로 쓰고(파일 하나 확인), 없을 때만 다시 찾는다 —
    /// 다시 찾을 때는 PATH 의 모든 폴더를 확인하므로(끊긴 네트워크 드라이브가 섞여 있으면 오래 걸릴 수 있다) 화면 갱신용 호출은
    /// <see cref="ClaudeCliService.RefreshAsync"/> 처럼 백그라운드에서 부른다.
    /// </summary>
    public static string? Locate()
    {
        if (SimulateMissing) return null;
        if (PathOverride is { } pretend) return pretend;
        if (s_located is { } known && File.Exists(known)) return known;
        return s_located = Scan();
    }

    /// <summary>
    /// 지금 레지스트리의 시스템·사용자 PATH(새로 여는 터미널이 보는 순서)를 먼저, 이 프로세스의 PATH, 알려진 설치 위치
    /// (네이티브·npm·winget) 순으로 claude 를 찾는다.
    /// </summary>
    private static string? Scan()
    {
        foreach (string dir in CandidateDirs())
        {
            foreach (string name in FileNames)
            {
                string path = Path.Combine(dir, name);
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }

    /// <summary>네이티브 설치(~/.local/bin\claude.exe)인지. npm·winget 설치는 각 패키지 관리자가 업데이트한다.</summary>
    public static bool IsNativeInstall(string path) =>
        string.Equals(Path.GetDirectoryName(path)?.TrimEnd('\\'), NativeBinDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 자동 업데이트 채널(~/.claude/settings.json 의 autoUpdatesChannel: "latest" 기본 / "stable").
    /// claude 의 자동 업데이트가 같은 값을 보므로, 우리가 비교할 원격 버전도 이 채널의 것이어야 한다.
    /// </summary>
    public static string UpdateChannel()
    {
        return HomeSetting("autoUpdatesChannel") is JsonValue v && v.TryGetValue(out string? channel) && channel == "stable" ? "stable" : "latest";
    }

    /// <summary>
    /// 사용자가 claude 의 자동 업데이트를 껐는지. 환경 변수로도, 공식 문서가 알려 주는 대로 <c>~/.claude/settings.json</c> 의 <c>env</c> 에도 적을 수 있다.
    /// </summary>
    public static bool IsAutoUpdateDisabled() => ((string[])["DISABLE_AUTOUPDATER", "DISABLE_UPDATES"]).Any(name =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))
        || (HomeSetting("env") as JsonObject)?[name]?.ToString() is { Length: > 0 });

    private static JsonNode? HomeSetting(string name)
    {
        try { return ClaudeSettingsJson.Read(ClaudeSettingsJson.PathIn(AppPaths.ClaudeHome))?[name]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>"2.1.340"(또는 "2.2.0-beta.1")을 비교 가능한 Version 으로. 실패하면 null.</summary>
    public static Version? ParseVersion(string? text) =>
        text is not null && Version.TryParse(text.Split('-')[0].Trim(), out var v) ? v : null;

    /// <summary>
    /// 실행 파일에 적힌 버전(띄우지 않고 읽는다 — 자주 불러도 된다). 셸 스크립트(npm)이거나, 업데이트가 파일을 바꾸는 중이라 없으면 null.
    /// </summary>
    public static Version? FileVersion(string path)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        var info = FileVersionInfo.GetVersionInfo(path);
        return info.FileMajorPart > 0 ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) : null;
    }

    /// <summary>claude --version 을 창 없이 실행해 버전(예: "2.1.340")을 읽는다. 실패하면 null.</summary>
    public static async Task<string?> GetVersionAsync(string path, CancellationToken ct = default)
    {
        try
        {
            var (exit, output) = await RunAsync(path, "--version", TimeSpan.FromSeconds(20), ct);
            return exit == 0 && VersionRegex().Match(output) is { Success: true } m ? m.Value : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    /// <summary>
    /// claude(또는 설치 중인 claude 바이너리)를 창 없이 실행하고 끝날 때까지 기다려 종료 코드와 출력(ANSI 제거)을 돌려준다.
    /// 입력은 바로 닫아 프롬프트를 기다리며 멈추지 않게 하고, 격리 폴더 지정(CLAUDE_CONFIG_DIR)은 물려주지 않는다.
    /// 시간을 넘기면 프로세스 트리를 끝내고 <see cref="TimeoutException"/>.
    /// </summary>
    public static async Task<(int ExitCode, string Output)> RunAsync(string path, string arguments, TimeSpan timeout, CancellationToken ct = default, string? configDir = null)
    {
        var psi = StartInfo(path, arguments);
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        if (configDir is null) psi.Environment.Remove("CLAUDE_CONFIG_DIR");
        else psi.Environment["CLAUDE_CONFIG_DIR"] = configDir;
        psi.Environment["NO_COLOR"] = "1";

        using var process = Process.Start(psi) ?? throw new InvalidOperationException(path);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* 이미 끝났으면 무시 */ }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException();
        }

        // 끝난 뒤의 출력 읽기에도 시간 제한을 둔다 — 자식 프로세스가 출력 파이프를 물려받아 살아 있으면 EOF 가 오지 않는다.
        string output;
        try
        {
            var both = await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            output = both[0] + both[1];
        }
        catch (TimeoutException)
        {
            output = "";
        }
        return (process.ExitCode, AnsiRegex().Replace(output, "").Trim());
    }

    /// <summary>
    /// claude 를 창 없이 실행하는 시작 정보. .exe 는 직접, npm 이 만드는 .cmd 셸은 cmd 로 감싼다.
    /// 작업 폴더는 사용자 홈(claude 가 이미 신뢰하는 폴더라 폴더 신뢰 프롬프트가 끼어들지 않는다).
    /// </summary>
    public static ProcessStartInfo StartInfo(string path, string arguments)
    {
        bool isScript = !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        return new ProcessStartInfo
        {
            FileName = isScript ? SystemTools.Cmd : path,
            Arguments = isScript ? $"/d /s /c \"\"{path}\" {arguments}\"" : arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppPaths.UserHome,
        };
    }

    /// <summary>
    /// 사용자 PATH(HKCU\Environment)에 폴더가 없으면 끝에 더하고 다른 프로그램에 알린다(이후 새로 여는 터미널부터 반영).
    /// 이 프로세스의 PATH 에도 넣어 앱이 띄우는 셸이 곧바로 찾게 한다. 실제로 바꿨으면 true.
    /// </summary>
    public static bool EnsureOnUserPath(string dir)
    {
        string current = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!SplitPath(current).Any(d => SamePath(d, dir)))
            Environment.SetEnvironmentVariable("PATH", current.Length == 0 ? dir : current.TrimEnd(';') + ";" + dir);

        using var key = Registry.CurrentUser.CreateSubKey("Environment", writable: true);
        string raw = key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        if (SplitPath(Environment.ExpandEnvironmentVariables(raw)).Any(d => SamePath(d, dir))) return false;

        // 기존 값의 종류(REG_EXPAND_SZ 가 보통)를 그대로 유지한다 — %USERPROFILE% 같은 참조가 풀려 버리지 않게.
        var kind = key.GetValueNames().Contains("Path", StringComparer.OrdinalIgnoreCase) ? key.GetValueKind("Path") : RegistryValueKind.ExpandString;
        if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString)) kind = RegistryValueKind.ExpandString;
        key.SetValue("Path", raw.Length == 0 ? dir : raw.TrimEnd(';') + ";" + dir, kind);

        NativeMethods.SendMessageTimeout(NativeMethods.HwndBroadcast, NativeMethods.WmSettingChange, 0, "Environment",
            NativeMethods.SmtoAbortIfHung, 3000, out _);
        return true;
    }

    /// <summary>git.exe 의 전체 경로(PATH → 기본 설치 위치). 없으면 null.</summary>
    public static string? LocateGit() =>
        CandidateDirs().Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd"))
            .Select(d => Path.Combine(d, "git.exe")).FirstOrDefault(File.Exists);

    /// <summary>
    /// Git for Windows 의 bash.exe. claude 는 없으면 PowerShell 도구로 동작하므로(선택 사항) 안내에만 쓴다.
    /// claude 와 같은 규칙으로 찾는다: CLAUDE_CODE_GIT_BASH_PATH → PATH 의 git.exe 에서 거슬러 올라간 bin\bash.exe → 기본 설치 위치.
    /// </summary>
    public static string? LocateGitBash()
    {
        if (Environment.GetEnvironmentVariable("CLAUDE_CODE_GIT_BASH_PATH") is { Length: > 0 } configured && File.Exists(configured))
            return configured;

        foreach (string dir in CandidateDirs())
        {
            if (!File.Exists(Path.Combine(dir, "git.exe"))) continue;
            // git.exe 는 <루트>\cmd, <루트>\bin, <루트>\mingw64\bin 중 하나에 있다.
            for (var root = new DirectoryInfo(dir); root is not null && root.FullName.Length > 3; root = root.Parent)
            {
                string bash = Path.Combine(root.FullName, "bin", "bash.exe");
                if (File.Exists(bash)) return bash;
            }
        }

        string[] defaults =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "bin", "bash.exe"),
        ];
        return defaults.FirstOrDefault(File.Exists);
    }

    /// <summary>winget(앱 설치 관리자)의 경로. 없으면 null — 그때는 내려받기 페이지로 안내한다.</summary>
    public static string? LocateWinget()
    {
        string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(alias) ? alias : CandidateDirs().Select(d => Path.Combine(d, "winget.exe")).FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> CandidateDirs()
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        string?[] pathLists =
        [
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH"),
        ];
        string[] knownLocations =
        [
            NativeBinDir,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"),
        ];

        foreach (string dir in pathLists.SelectMany(SplitPath).Concat(knownLocations))
        {
            string full;
            try { full = Path.GetFullPath(dir); }
            catch { continue; } // 잘못된 PATH 항목은 건너뛴다
            if (seen.Add(full.TrimEnd('\\'))) yield return full;
        }
    }

    private static IEnumerable<string> SplitPath(string? list) =>
        (list ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => Environment.ExpandEnvironmentVariables(d.Trim('"')))
            .Where(d => d.Length > 0);

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex AnsiRegex();
}

using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClaudeAccountSwitcher.Localization;

namespace ClaudeAccountSwitcher.Services;

/// <summary>설치 단계. 진행률 다이얼로그의 문구를 고르는 데 쓴다.</summary>
public enum CliInstallStage
{
    Resolving,
    Downloading,
    Installing,
    Finishing,
}

/// <summary>설치 진행 상황. 내려받는 동안에만 바이트 수가 의미 있다.</summary>
public sealed record CliInstallProgress(CliInstallStage Stage, string? Version = null, long Received = 0, long Total = 0);

/// <summary>사용자에게 그대로 보여 줄 수 있는(현지화된) 설치 실패.</summary>
public sealed class ClaudeInstallException(string message) : Exception(message);

/// <summary>
/// Claude Code 네이티브 설치. 공식 설치 스크립트(https://claude.ai/install.ps1)와 같은 절차를 앱 안에서 밟는다 —
/// 최신 버전 확인 → 매니페스트의 SHA-256 → 바이너리 내려받기(검증) → <c>claude install latest</c> → 임시 파일 정리.
/// 스크립트를 그대로 돌리지 않는 이유: 실행 정책·창 깜빡임 없이 진짜 진행률을 보여 주고 취소할 수 있게, 그리고
/// 스크립트가 하지 않는 PATH 등록(~/.local/bin)까지 마치기 위해서다.
/// </summary>
public static partial class ClaudeInstaller
{
    /// <summary>ë¦´ë¦¬ì¤ê° ëì¸ ì£¼ì. ìíë§ ë¡ì»¬ ìë²ë¡ ë°ê¾¼ë¤.</summary>
    public static string ReleasesUrl { get; set; } = "https://downloads.claude.ai/claude-code-releases";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(5);

    // 큰 파일(약 300MB)이라 전체 타임아웃은 두지 않고, 요청별·읽기별 시간 제한으로 멈춤을 잡는다.
    private static readonly HttpClient Http = CreateClient();

    private static LocalizationManager L => LocalizationManager.Instance;

    private static HttpClient CreateClient()
    {
        HttpClient c = new() { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Claude-Account-Switcher");
        return c;
    }

    /// <summary>
    /// 최신 Claude Code 를 설치하고 claude 실행 파일의 경로를 돌려준다.
    /// 내려받는 동안만 취소할 수 있다 — 설치 단계는 끊으면 반쯤 설치된 상태가 남으므로 끝까지 기다린다.
    /// </summary>
    public static async Task<string> InstallAsync(IProgress<CliInstallProgress> progress, CancellationToken ct)
    {
        if (!Environment.Is64BitOperatingSystem) throw new ClaudeInstallException(L["CliErr32Bit"]);
        string platform = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "win32-arm64" : "win32-x64";

        progress.Report(new(CliInstallStage.Resolving));
        // 사용자가 고른 채널(latest/stable)을 따른다 — `claude install <채널>` 은 그 채널을 설정으로도 저장한다.
        string channel = ClaudeCli.UpdateChannel();
        string version = (await GetStringAsync($"{ReleasesUrl}/{channel}", ct)).Trim();
        // 지역 제한 등으로 HTML 오류 페이지가 오면 버전 모양이 아니다.
        if (!VersionRegex().IsMatch(version)) throw new ClaudeInstallException(L["CliErrUnavailable"]);

        var (checksum, size) = ParseManifest(await GetStringAsync($"{ReleasesUrl}/{version}/manifest.json", ct), platform);

        string downloads = Path.Combine(AppPaths.ClaudeHome, "downloads");
        Directory.CreateDirectory(downloads);
        RemoveLeftovers(downloads);
        // 탐색기 메뉴로 뜬 별도 프로세스와 트레이 앱이 동시에 설치해도 같은 파일을 붙잡고 다투지 않게 프로세스 번호를 붙인다.
        string binary = Path.Combine(downloads, $"claude-{version}-{platform}-{Environment.ProcessId}.exe");
        try
        {
            await DownloadAsync($"{ReleasesUrl}/{version}/{platform}/claude.exe", binary, checksum, size, version, progress, ct);

            progress.Report(new(CliInstallStage.Installing, version));
            var (exit, output) = await ClaudeCli.RunAsync(binary, "install " + channel, InstallTimeout, CancellationToken.None);
            if (exit != 0) throw new ClaudeInstallException(L.Tr("CliErrInstall", exit) + Tail(output));
        }
        finally
        {
            await TryDeleteAsync(binary);
        }

        // 공식 설치기는 Windows 에서 ~/.local/bin 을 PATH 에 넣지 않는다("Setup notes: ... not in your PATH") → 대신 넣는다.
        progress.Report(new(CliInstallStage.Finishing, version));
        ClaudeCli.EnsureOnUserPath(ClaudeCli.NativeBinDir);

        return ClaudeCli.Locate() ?? throw new ClaudeInstallException(L["CliErrNotFound"]);
    }

    /// <summary>채널("latest"/"stable")의 현재 버전을 조회한다. 실패하거나 버전 모양이 아니면 null(업데이트 확인용, 예외를 던지지 않는다).</summary>
    public static async Task<string?> GetChannelVersionAsync(string channel, TimeSpan timeout)
    {
        try
        {
            using var limit = new CancellationTokenSource(timeout);
            string v = (await Http.GetStringAsync($"{ReleasesUrl}/{channel}", limit.Token)).Trim();
            return VersionRegex().IsMatch(v) ? v : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return null; }
    }

    private static (string Checksum, long Size) ParseManifest(string json, string platform)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var entry = doc.RootElement.GetProperty("platforms").GetProperty(platform);
            string checksum = entry.GetProperty("checksum").GetString() ?? "";
            long size = entry.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
            if (checksum.Length == 64) return (checksum, size);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { /* 아래 */ }
        throw new ClaudeInstallException(L.Tr("CliErrManifest", platform));
    }

    /// <summary>내려받으면서 SHA-256 을 함께 계산해 매니페스트 값과 맞춘다. 일정 시간 한 바이트도 안 오면 멈춘 것으로 본다.</summary>
    private static async Task DownloadAsync(string url, string path, string checksum, long size, string version,
        IProgress<CliInstallProgress> progress, CancellationToken ct)
    {
        const int ReportEvery = 1 << 20; // 1MB 마다(진행률 갱신이 UI 를 밀어내지 않게)
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            stall.CancelAfter(RequestTimeout);
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? size;

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var src = await resp.Content.ReadAsStreamAsync(stall.Token))
            await using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                byte[] buffer = new byte[1 << 16];
                long received = 0, reported = -ReportEvery;
                while (true)
                {
                    stall.CancelAfter(StallTimeout);
                    int n = await src.ReadAsync(buffer, stall.Token);
                    if (n == 0) break;
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    sha.AppendData(buffer, 0, n);
                    received += n;
                    if (received - reported >= ReportEvery)
                    {
                        reported = received;
                        progress.Report(new(CliInstallStage.Downloading, version, received, total));
                    }
                }
                progress.Report(new(CliInstallStage.Downloading, version, received, total));
            }

            if (!string.Equals(Convert.ToHexStringLower(sha.GetHashAndReset()), checksum, StringComparison.OrdinalIgnoreCase))
                throw new ClaudeInstallException(L["CliErrChecksum"]);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ClaudeInstallException(L["CliErrStalled"]);
        }
    }

    private static async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(RequestTimeout);
        try
        {
            return await Http.GetStringAsync(url, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ClaudeInstallException(L["CliErrStalled"]);
        }
    }

    /// <summary>
    /// 내려받는 도중에 앱이나 PC 가 꺼지면 남는 파일(300MB 쯤)을 치운다. 우리가 붙인 꼴의 이름(끝에 프로세스 번호)이고 하루가 지난 것만 —
    /// 다른 프로세스가 지금 받는 것과 claude 가 둔 파일은 건드리지 않는다.
    /// </summary>
    public static void RemoveLeftovers(string downloads)
    {
        foreach (string file in Directory.EnumerateFiles(downloads, "claude-*.exe"))
        {
            try
            {
                if (LeftoverRegex().IsMatch(Path.GetFileName(file)) && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음 설치 때 */ }
        }
    }

    [GeneratedRegex(@"^claude-\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?-win32-(x64|arm64)-\d+\.exe$")]
    private static partial Regex LeftoverRegex();

    /// <summary>방금 실행이 끝난 바이너리는 잠깐 잠겨 있을 수 있어 몇 번 다시 시도한다. 끝내 못 지우면 그대로 둔다.</summary>
    private static async Task TryDeleteAsync(string path)
    {
        for (int attempt = 0; attempt < 5 && File.Exists(path); attempt++)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(500); }
        }
    }

    /// <summary>오류 문구에 붙일 출력의 마지막 몇 줄.</summary>
    private static string Tail(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "" : "\n\n" + string.Join("\n", lines.TakeLast(6));
    }

    // 버전은 파일 이름에도 들어가므로 끝까지 맞춘다(경로 문자 등이 섞인 응답 거부). 예: 2.1.340, 2.2.0-beta.1
    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$")]
    private static partial Regex VersionRegex();
}

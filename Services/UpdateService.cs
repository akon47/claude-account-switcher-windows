using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 발견된 새 버전 정보. GitHub 가 알려 준 그대로라 아직 믿을 수 있는 값이 아니다 — 화면에 보여 주는 데만 쓰고,
/// 설치 파일에 대해서는 서명으로 확인한 설명서(<see cref="UpdateManifest"/>)의 값만 믿는다.
/// </summary>
/// <param name="Size">설치 파일 크기(바이트, 표시용)</param>
/// <param name="Notes">릴리스 노트 원문(마크다운)</param>
/// <param name="Assets">릴리스에 올라온 파일들: 이름 → 내려받는 주소</param>
public sealed record UpdateInfo(Version Version, string Tag, long Size, string Notes, IReadOnlyDictionary<string, string> Assets);

/// <summary>
/// 서명과 해시를 확인한 설치 파일. 확인한 뒤로 실행할 때까지 파일을 열어 쥐고 있어서(쓰기·지우기·이름 바꾸기를 막는다)
/// 그 사이에 바꿔치기할 수 없다. 설치 프로그램을 띄운 뒤에 놓는다.
/// </summary>
public sealed class VerifiedInstaller(string path, FileStream held) : IDisposable
{
    public string Path { get; } = path;

    public void Dispose() => held.Dispose();
}

/// <summary>내려받기 진행 상황(바이트).</summary>
public readonly record struct UpdateProgress(long Received, long Total);

/// <summary>
/// GitHub Releases 기반 자동 업데이트.
/// 최신 릴리스의 태그(vX.Y.Z)를 현재 어셈블리 버전과 비교하고, 새 버전이면 서명된 설명서(update.json)를 확인한 뒤 그 설명서가 말하는
/// 설치 파일을 내려받아 크기·해시를 맞춰 보고 실행한다(인스톨러가 실행 중인 앱을 종료·교체·재실행).
/// 서명이 없거나 맞지 않으면 실행하지 않는다 — <see cref="UpdateVerifier"/>.
/// </summary>
public static class UpdateService
{
    private const string Owner = "akon47";
    private const string Repo = "claude-account-switcher-windows";

    private static readonly HttpClient Http = CreateClient();

    /// <summary>
    /// 시험용: 최신 릴리스를 묻는 주소를 바꾼다(<c>--sandbox … --update-feed</c> 로만 정해진다). 서명 확인은 그대로다 —
    /// 주소를 바꿔도 앱에 든 공개키로 서명된 것만 설치된다.
    /// </summary>
    public static string? FeedOverride { get; set; }

    private static HttpClient CreateClient()
    {
        HttpClient c = new() { Timeout = TimeSpan.FromSeconds(20) };
        // GitHub API 는 User-Agent 가 없으면 403 을 준다.
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Claude-Account-Switcher");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>현재 실행 중인 빌드의 버전(Major.Minor.Build).</summary>
    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return Normalize(v);
        }
    }

    /// <summary>최신 릴리스를 조회한다. 새 버전이 없으면 null, 조회하지 못하면 예외("최신이에요"로 잘못 알리지 않게).</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        var url = FeedOverride ?? $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";
        using var resp = await Http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;

        // 초안/사전 릴리스는 건너뛴다.
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;

        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        var ver = ParseTag(tag);
        if (ver is null || ver <= CurrentVersion) return null;

        if (!root.TryGetProperty("assets", out var assets)) return null;
        Dictionary<string, string> files = new(StringComparer.Ordinal);
        long size = 0;
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
            var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dl)) continue;
            files[name] = dl;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.Contains("Setup", StringComparison.OrdinalIgnoreCase)
                && a.TryGetProperty("size", out var s) && s.TryGetInt64(out long bytes))
            {
                size = bytes;
            }
        }
        // 설치 파일이 아직 올라오지 않은 릴리스는 새 버전으로 알리지 않는다.
        if (size == 0) return null;

        string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new UpdateInfo(ver, tag!, size, notes, files);
    }

    /// <summary>
    /// 서명을 확인하고, 설명서가 말하는 설치 파일을 임시 폴더로 내려받아 크기·해시를 맞춰 본 뒤 돌려준다.
    /// 확인하지 못하면 <see cref="UpdateVerificationException"/> — 받은 파일은 지운다. progress 로 받은 바이트를 보고한다.
    /// </summary>
    public static async Task<VerifiedInstaller> DownloadAsync(UpdateInfo info, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        // ① 서명된 설명서부터. 이것이 확인되기 전에는 설치 파일을 받지도 않는다.
        byte[]? manifestBytes = await FetchSmallAsync(info, UpdateVerifier.ManifestName, ct);
        byte[]? signature = await FetchSmallAsync(info, UpdateVerifier.SignatureName, ct);
        UpdateManifest manifest = UpdateVerifier.Verify(manifestBytes, signature is null ? null : System.Text.Encoding.ASCII.GetString(signature),
            UpdateVerifier.TrustedKeys, info.Version, CurrentVersion);
        if (!info.Assets.TryGetValue(manifest.File, out string? url))
            throw new UpdateVerificationException(UpdateFailure.WrongContent, "The release does not contain the installer named in the signed manifest.");

        // ② 설명서가 말한 파일을 받는다. 말한 크기를 넘으면 그만 받는다.
        var path = Path.Combine(Path.GetTempPath(), $"Claude-Account-Switcher-Setup-{info.Tag}.exe");
        FileStream? held = null;
        try
        {
            await DownloadToAsync(url, path, manifest.Size, progress, ct);

            // ③ 쓰기·지우기를 막은 채로 열어 확인하고, 그 핸들을 쥔 채 돌려준다 — 확인한 파일이 곧 실행되는 파일이다.
            held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            await Task.Run(() => UpdateVerifier.VerifyFile(held, manifest), ct);
            return new VerifiedInstaller(path, held);
        }
        catch
        {
            // 취소했거나 실패했거나 확인하지 못했다: 설치 파일을 남기지 않는다.
            held?.Dispose();
            try { File.Delete(path); } catch { /* 다음에 덮어쓴다 */ }
            throw;
        }
    }

    /// <summary>설명서·서명처럼 작은 자산을 받는다. 릴리스에 없으면 null. 터무니없이 크면 받지 않는다.</summary>
    private static async Task<byte[]?> FetchSmallAsync(UpdateInfo info, string name, CancellationToken ct)
    {
        const int Limit = 64 * 1024;
        if (!info.Assets.TryGetValue(name, out string? url)) return null;

        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength > Limit) return null;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[8192];
        int n;
        while ((n = await src.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > Limit) return null;
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }

    private static async Task DownloadToAsync(string url, string path, long expected, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(path);

        byte[] buffer = new byte[81920];
        long read = 0;
        int n;
        while ((n = await src.ReadAsync(buffer, ct)) > 0)
        {
            read += n;
            if (read > expected) throw new UpdateVerificationException(UpdateFailure.FileMismatch, "The installer is larger than the signed manifest says.");
            await dst.WriteAsync(buffer.AsMemory(0, n), ct);
            progress?.Report(new UpdateProgress(read, expected));
        }
    }

    /// <summary>
    /// 내려받은 인스톨러를 업데이트 모드(<c>/UPDATE</c>)로 실행한다 — 시작·마침 페이지 없이 진행 막대만 보이고, 앱이 끝나기를
    /// 기다렸다가 설치한 뒤 스스로 닫고 앱을 다시 띄운다(사용자가 [다음]을 누를 일이 없다). <paramref name="reopenWindow"/> 면
    /// 다시 띄운 앱이 관리 창을 연다(<c>/SHOW</c>). 호출 후 앱을 종료해 교체가 가능하게 해야 한다.
    /// </summary>
    public static void RunInstaller(VerifiedInstaller installer, bool reopenWindow) =>
        Process.Start(new ProcessStartInfo(installer.Path, reopenWindow ? "/UPDATE /SHOW" : "/UPDATE") { UseShellExecute = true });

    /// <summary>"v0.2.0" / "0.2.0" → Version. 실패 시 null.</summary>
    private static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var s = tag.Trim().TrimStart('v', 'V');
        return Version.TryParse(s, out var v) ? Normalize(v) : null;
    }

    /// <summary>Revision/미지정 성분을 0으로 맞춰 비교를 안정화한다(Major.Minor.Build).</summary>
    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, v.Build < 0 ? 0 : v.Build);
}

using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeAccountSwitcher.Services;

/// <summary>서명으로 확인된 업데이트 설명서(update.json)의 내용. 설치 파일에 대해 믿을 수 있는 값은 이것뿐이다.</summary>
/// <param name="Sha256">설치 파일의 SHA-256(16진수)</param>
public sealed record UpdateManifest(string App, Version Version, string File, long Size, string Sha256);

/// <summary>업데이트를 믿을 수 없는 까닭.</summary>
public enum UpdateFailure
{
    /// <summary>설명서나 서명이 릴리스에 없다.</summary>
    MissingSignature,

    /// <summary>서명이 이 앱이 아는 어느 공개키와도 맞지 않는다(설명서가 바뀌었거나 다른 키로 서명됐다).</summary>
    BadSignature,

    /// <summary>서명은 맞지만 내용이 이 업데이트의 것이 아니다: 다른 앱의 것, 태그와 다른 버전, 지금보다 높지 않은 버전, 이상한 파일 이름.</summary>
    WrongContent,

    /// <summary>받은 설치 파일이 설명서의 크기·해시와 다르다.</summary>
    FileMismatch,
}

/// <summary>업데이트를 확인하지 못해 설치하지 않는다. 우회로는 없다 — 다시 받아 보는 것뿐이다.</summary>
public sealed class UpdateVerificationException(UpdateFailure reason, string detail) : Exception(detail)
{
    public UpdateFailure Reason { get; } = reason;
}

/// <summary>
/// 자동 업데이트가 받은 설치 파일을 실행해도 되는지 확인한다.
/// <para>
/// 릴리스에는 설치 파일과 함께 설명서(<c>update.json</c>: 앱 식별자·버전·파일 이름·크기·SHA-256)와 그 서명(<c>update.json.sig</c>)이
/// 올라온다. 서명은 릴리스 워크플로가 GitHub 시크릿에만 있는 개인키로 만든다(ECDSA P-256 / SHA-256). 앱에는 공개키만 들어 있다.
/// 릴리스의 자산이 바꿔치기돼도 — 계정이 털렸든 내려받는 길이 가로채였든 — 개인키 없이는 맞는 서명을 만들 수 없으므로 실행되지 않는다.
/// </para>
/// <para>
/// 순서가 중요하다: ① 서명부터 확인하고 ② 그때서야 설명서를 읽어 ③ 이 앱의 것인지·릴리스 태그와 같은 버전인지·지금보다 높은 버전인지·
/// 파일 이름이 설치 파일의 것인지 본 다음 ④ 받은 파일의 크기와 해시를 맞춰 본다. 서명을 확인하기 전의 값(GitHub 가 알려 준 크기·이름)은
/// 화면에 보여 주는 데만 쓴다.
/// </para>
/// </summary>
public static partial class UpdateVerifier
{
    /// <summary>이 앱의 식별자(winget 의 것과 같다). 같은 키로 서명한 다른 앱의 설명서를 받아들이지 않게 한다.</summary>
    public const string AppId = "akon47.ClaudeAccountSwitcher";

    public const string ManifestName = "update.json";
    public const string SignatureName = "update.json.sig";

    /// <summary>설명서가 말할 수 있는 설치 파일 이름: 릴리스가 늘 쓰는 이름꼴만(경로·다른 확장자를 끼워 넣지 못하게).</summary>
    [GeneratedRegex(@"^Claude-Account-Switcher-Setup_v(\d+\.\d+\.\d+)-x64\.exe$")]
    private static partial Regex InstallerName();

    private static readonly Lazy<IReadOnlyList<byte[]>> Embedded = new(LoadEmbeddedKeys);

    /// <summary>
    /// 앱에 들어 있는 공개키들(SubjectPublicKeyInfo). 여러 개를 둘 수 있다 — 키를 바꿀 때는 새 공개키를 더한 버전을 예전 키로 서명해 먼저
    /// 내보내고, 그 뒤부터 새 키로 서명한다(<c>Installer\update-keys\*.pub</c>).
    /// </summary>
    public static IReadOnlyList<byte[]> TrustedKeys => Embedded.Value;

    /// <summary>
    /// 설명서의 서명을 확인하고 내용을 돌려준다. 믿을 수 없으면 <see cref="UpdateVerificationException"/>.
    /// </summary>
    /// <param name="manifest">내려받은 update.json 의 바이트 그대로(서명은 이 바이트에 대한 것이다)</param>
    /// <param name="signature">update.json.sig 의 내용(Base64). 없으면 null</param>
    /// <param name="keys">믿는 공개키들</param>
    /// <param name="releaseVersion">이 릴리스의 태그가 말하는 버전</param>
    /// <param name="currentVersion">지금 돌고 있는 앱의 버전</param>
    public static UpdateManifest Verify(byte[]? manifest, string? signature, IEnumerable<byte[]> keys, Version releaseVersion, Version currentVersion)
    {
        if (manifest is not { Length: > 0 } || string.IsNullOrWhiteSpace(signature))
            throw new UpdateVerificationException(UpdateFailure.MissingSignature, "The release has no signed update manifest.");

        byte[] signatureBytes;
        try { signatureBytes = Convert.FromBase64String(signature.Trim().Trim('\uFEFF')); }
        catch (FormatException) { throw new UpdateVerificationException(UpdateFailure.BadSignature, "The update signature is not valid Base64."); }

        if (!keys.Any(key => IsSignedBy(manifest, signatureBytes, key)))
            throw new UpdateVerificationException(UpdateFailure.BadSignature, "The update manifest is not signed by a trusted key.");

        // 여기서부터 설명서의 내용을 믿는다.
        UpdateManifest parsed = Parse(manifest) ?? throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update manifest cannot be read.");
        if (!string.Equals(parsed.App, AppId, StringComparison.Ordinal))
            throw new UpdateVerificationException(UpdateFailure.WrongContent, $"The update manifest is for another app ({parsed.App}).");
        if (parsed.Version != releaseVersion)
            throw new UpdateVerificationException(UpdateFailure.WrongContent, $"The update manifest is for {parsed.Version}, not for release {releaseVersion}.");
        if (parsed.Version <= currentVersion)
            throw new UpdateVerificationException(UpdateFailure.WrongContent, $"The update manifest is for {parsed.Version}, which is not newer than {currentVersion}.");
        if (InstallerName().Match(parsed.File) is not { Success: true } name || name.Groups[1].Value != parsed.Version.ToString(3))
            throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update manifest names an unexpected file.");
        if (parsed.Size <= 0 || parsed.Sha256.Length != 64 || !parsed.Sha256.All(Uri.IsHexDigit))
            throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update manifest has no usable size or hash.");
        return parsed;
    }

    /// <summary>
    /// 받은 설치 파일이 설명서의 것인지(크기와 SHA-256) 확인한다. 아니면 <see cref="UpdateVerificationException"/>.
    /// 확인한 그 핸들을 쥔 채로 실행해야 한다 — 닫았다 다시 열면 그 사이에 파일이 바뀔 수 있다.
    /// </summary>
    public static void VerifyFile(Stream installer, UpdateManifest manifest)
    {
        if (installer.Length != manifest.Size)
            throw new UpdateVerificationException(UpdateFailure.FileMismatch, $"The installer is {installer.Length} bytes, the signed manifest says {manifest.Size}.");
        installer.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(installer));
        if (!string.Equals(hash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateVerificationException(UpdateFailure.FileMismatch, "The installer does not match the hash in the signed manifest.");
    }

    private static bool IsSignedBy(byte[] data, byte[] signature, byte[] publicKey)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKey, out _);
            // 서명은 r 과 s 를 이어 붙인 64바이트(IEEE P1363)다 — 서명 스크립트(Windows PowerShell 의 ECDsaCng)가 내는 꼴.
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false; // 읽을 수 없는 키·서명은 "맞지 않음"이다
        }
    }

    private static UpdateManifest? Parse(byte[] manifest)
    {
        try
        {
            using var doc = JsonDocument.Parse(manifest);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("app", out var app) && app.GetString() is { } appId
                && root.TryGetProperty("version", out var version) && Version.TryParse(version.GetString(), out var parsed) && parsed.Build >= 0
                && root.TryGetProperty("file", out var file) && file.GetString() is { } fileName
                && root.TryGetProperty("size", out var size) && size.TryGetInt64(out long bytes)
                && root.TryGetProperty("sha256", out var sha) && sha.GetString() is { } hash
                ? new UpdateManifest(appId, new Version(parsed.Major, parsed.Minor, parsed.Build), fileName, bytes, hash)
                : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>공개키 파일의 글(Base64 한 덩어리. <c>#</c> 로 시작하는 줄과 PEM 머리·꼬리 줄은 건너뛴다)을 키 바이트로.</summary>
    public static byte[]? ParseKey(string text)
    {
        string base64 = string.Concat(text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] is not ('#' or '-')));
        try { return base64.Length > 0 ? Convert.FromBase64String(base64) : null; }
        catch (FormatException) { return null; }
    }

    private static IReadOnlyList<byte[]> LoadEmbeddedKeys()
    {
        var assembly = Assembly.GetExecutingAssembly();
        List<byte[]> keys = [];
        foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("UpdateKey.", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null) continue;
            using StreamReader reader = new(stream, Encoding.UTF8);
            if (ParseKey(reader.ReadToEnd()) is { } key) keys.Add(key);
        }
        return keys;
    }
}

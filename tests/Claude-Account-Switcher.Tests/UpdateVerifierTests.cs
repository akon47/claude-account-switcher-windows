using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ClaudeAccountSwitcher.Services;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 자동 업데이트의 서명 확인: 앱이 아는 키로 서명된 설명서와 그 설명서가 말하는 설치 파일만 받아들이는지.
/// 시험마다 새 키를 만들어 쓴다(앱에 든 진짜 키의 개인키는 GitHub 시크릿에만 있다).
/// </summary>
public class UpdateVerifierTests
{
    private static readonly Version Current = new(0, 18, 2);
    private static readonly Version Release = new(0, 19, 0);
    private const string InstallerName = "Claude-Account-Switcher-Setup_v0.19.0-x64.exe";

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _installer = Encoding.UTF8.GetBytes("installer bytes — pretend this is a setup program");

    private byte[][] Keys => [_key.ExportSubjectPublicKeyInfo()];

    private byte[] Manifest(string app = UpdateVerifier.AppId, string version = "0.19.0", string file = InstallerName, byte[]? installer = null)
    {
        installer ??= _installer;
        return Encoding.UTF8.GetBytes(
            $$"""{"app":"{{app}}","version":"{{version}}","file":"{{file.Replace("\\", "\\\\")}}","size":{{installer.Length}},"sha256":"{{Convert.ToHexString(SHA256.HashData(installer)).ToLowerInvariant()}}"}""");
    }

    private static string Sign(ECDsa key, byte[] data) => Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256));

    private static UpdateFailure Refused(Action act) => Assert.Throws<UpdateVerificationException>(act).Reason;

    [Fact]
    public void A_signed_manifest_and_its_installer_are_accepted()
    {
        byte[] manifest = Manifest();
        UpdateManifest verified = UpdateVerifier.Verify(manifest, Sign(_key, manifest), Keys, Release, Current);

        Assert.Equal(Release, verified.Version);
        Assert.Equal(InstallerName, verified.File);
        using MemoryStream file = new(_installer);
        UpdateVerifier.VerifyFile(file, verified); // 던지지 않는다
    }

    [Fact]
    public void A_release_without_a_signature_is_refused()
    {
        byte[] manifest = Manifest();
        Assert.Equal(UpdateFailure.MissingSignature, Refused(() => UpdateVerifier.Verify(manifest, null, Keys, Release, Current)));
        Assert.Equal(UpdateFailure.MissingSignature, Refused(() => UpdateVerifier.Verify(manifest, "  ", Keys, Release, Current)));
        Assert.Equal(UpdateFailure.MissingSignature, Refused(() => UpdateVerifier.Verify(null, Sign(_key, manifest), Keys, Release, Current)));
    }

    [Fact]
    public void A_wrong_signature_is_refused()
    {
        byte[] manifest = Manifest();
        using ECDsa stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        // 다른 키로 서명했다.
        Assert.Equal(UpdateFailure.BadSignature, Refused(() => UpdateVerifier.Verify(manifest, Sign(stranger, manifest), Keys, Release, Current)));
        // 서명한 뒤에 설명서를 고쳤다(해시를 바꿔치기한 설치 파일의 것으로).
        byte[] edited = Manifest(installer: Encoding.UTF8.GetBytes("something else entirely, same idea"));
        Assert.Equal(UpdateFailure.BadSignature, Refused(() => UpdateVerifier.Verify(edited, Sign(_key, manifest), Keys, Release, Current)));
        // 서명이 서명이 아니다.
        Assert.Equal(UpdateFailure.BadSignature, Refused(() => UpdateVerifier.Verify(manifest, "not base64 !!", Keys, Release, Current)));
        Assert.Equal(UpdateFailure.BadSignature, Refused(() => UpdateVerifier.Verify(manifest, Convert.ToBase64String(new byte[64]), Keys, Release, Current)));
        // 믿는 키가 하나도 없다.
        Assert.Equal(UpdateFailure.BadSignature, Refused(() => UpdateVerifier.Verify(manifest, Sign(_key, manifest), [], Release, Current)));
    }

    [Fact]
    public void A_tampered_installer_is_refused()
    {
        byte[] manifest = Manifest();
        UpdateManifest verified = UpdateVerifier.Verify(manifest, Sign(_key, manifest), Keys, Release, Current);

        byte[] sameSize = (byte[])_installer.Clone();
        sameSize[^1] ^= 1;
        using MemoryStream flipped = new(sameSize);
        Assert.Equal(UpdateFailure.FileMismatch, Refused(() => UpdateVerifier.VerifyFile(flipped, verified)));

        using MemoryStream longer = new([.. _installer, 0]);
        Assert.Equal(UpdateFailure.FileMismatch, Refused(() => UpdateVerifier.VerifyFile(longer, verified)));
    }

    [Fact]
    public void Another_apps_signed_manifest_is_refused()
    {
        // 같은 키로 서명한 다른 앱의 설명서를 가져다 놓았다 — 서명은 맞지만 이 앱의 것이 아니다.
        byte[] manifest = Manifest(app: "akon47.SomethingElse");
        Assert.Equal(UpdateFailure.WrongContent, Refused(() => UpdateVerifier.Verify(manifest, Sign(_key, manifest), Keys, Release, Current)));
    }

    [Fact]
    public void An_older_or_same_version_is_refused()
    {
        // 예전 릴리스의 (제대로 서명된) 설명서와 설치 파일을 새 릴리스 자리에 놓아 낮은 버전으로 되돌리려 한다.
        byte[] old = Manifest(version: "0.18.0", file: "Claude-Account-Switcher-Setup_v0.18.0-x64.exe");
        Assert.Equal(UpdateFailure.WrongContent, Refused(() => UpdateVerifier.Verify(old, Sign(_key, old), Keys, new Version(0, 18, 0), Current)));

        byte[] same = Manifest(version: "0.18.2", file: "Claude-Account-Switcher-Setup_v0.18.2-x64.exe");
        Assert.Equal(UpdateFailure.WrongContent, Refused(() => UpdateVerifier.Verify(same, Sign(_key, same), Keys, Current, Current)));
    }

    [Fact]
    public void A_manifest_for_a_different_version_than_the_release_tag_is_refused()
    {
        // 태그는 0.19.0 이라는데 설명서는 0.20.0 의 것이다(다른 릴리스의 설명서를 옮겨 놓았다).
        byte[] manifest = Manifest(version: "0.20.0", file: "Claude-Account-Switcher-Setup_v0.20.0-x64.exe");
        Assert.Equal(UpdateFailure.WrongContent, Refused(() => UpdateVerifier.Verify(manifest, Sign(_key, manifest), Keys, Release, Current)));
    }

    [Theory]
    [InlineData("evil.exe")]
    [InlineData("..\\Claude-Account-Switcher-Setup_v0.19.0-x64.exe")]
    [InlineData("Claude-Account-Switcher-Setup_v0.19.1-x64.exe")] // 설명서의 버전과 다른 파일
    [InlineData("Claude-Account-Switcher-Setup_v0.19.0-x64.exe.bat")]
    public void A_manifest_naming_an_unexpected_file_is_refused(string file)
    {
        byte[] manifest = Manifest(file: file);
        Assert.Equal(UpdateFailure.WrongContent, Refused(() => UpdateVerifier.Verify(manifest, Sign(_key, manifest), Keys, Release, Current)));
    }

    [Fact]
    public void Any_one_of_several_trusted_keys_is_enough()
    {
        // 키를 바꾸는 동안에는 앱이 예전 키와 새 키를 함께 안다.
        using ECDsa next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[][] both = [_key.ExportSubjectPublicKeyInfo(), next.ExportSubjectPublicKeyInfo()];
        byte[] manifest = Manifest();

        Assert.Equal(Release, UpdateVerifier.Verify(manifest, Sign(next, manifest), both, Release, Current).Version);
        Assert.Equal(Release, UpdateVerifier.Verify(manifest, Sign(_key, manifest), both, Release, Current).Version);
    }

    [Fact]
    public void The_app_carries_usable_public_keys()
    {
        // 공개키가 하나도 들어 있지 않으면 앱은 어떤 업데이트도 받아들이지 못한다 — 그런 빌드가 나가지 않게 여기서 막는다.
        // 주 키와 예비 키(Installer\update-keys\*.pub), 둘 다 P-256 공개키로 읽혀야 하고 서로 달라야 한다.
        Assert.True(UpdateVerifier.TrustedKeys.Count >= 2, $"embedded update keys: {UpdateVerifier.TrustedKeys.Count}");
        foreach (byte[] key in UpdateVerifier.TrustedKeys)
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key, out int read);
            Assert.Equal(key.Length, read);
            Assert.Equal(256, ecdsa.KeySize);
        }
        Assert.Equal(UpdateVerifier.TrustedKeys.Count, UpdateVerifier.TrustedKeys.Select(Convert.ToBase64String).Distinct().Count());

        // 시험용 키로 서명한 것은 앱에 든 키로는 받아들여지지 않는다(시험 키가 배포본에 섞여 들지 않았다).
        byte[] manifest = Manifest();
        Assert.Equal(UpdateFailure.BadSignature, Refused(() => UpdateVerifier.Verify(manifest, Sign(_key, manifest), UpdateVerifier.TrustedKeys, Release, Current)));
    }

    [Fact]
    public void The_release_signing_script_produces_what_the_app_accepts()
    {
        // 릴리스 워크플로가 쓰는 스크립트(Windows PowerShell)와 앱(.NET)이 같은 서명 꼴을 쓰는지 — 실제로 돌려서 맞춰 본다.
        string script = FindInRepo(Path.Combine("Installer", "sign-update.ps1"));
        string work = Path.Combine(Path.GetTempPath(), "cas-update-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(work, "keys"));
        try
        {
            string installer = Path.Combine(work, InstallerName);
            File.WriteAllBytes(installer, _installer);
            File.WriteAllText(Path.Combine(work, "keys", "test.pub"), "# test key\n" + Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()) + "\n");

            // 키가 없으면 서명하지 않는다(서명 없는 릴리스를 내보내지 않는다).
            Assert.NotEqual(0, RunScript(script, installer, work, privateKey: null));
            Assert.False(File.Exists(Path.Combine(work, "update.json")));

            // 앱이 모르는 키로는 서명을 내놓지 않는다(그런 릴리스가 나가면 아무도 업데이트하지 못한다).
            using ECDsa stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.NotEqual(0, RunScript(script, installer, work, Convert.ToBase64String(stranger.ExportPkcs8PrivateKey())));
            Assert.False(File.Exists(Path.Combine(work, "update.json")));

            Assert.Equal(0, RunScript(script, installer, work, Convert.ToBase64String(_key.ExportPkcs8PrivateKey())));
            byte[] manifest = File.ReadAllBytes(Path.Combine(work, "update.json"));
            string signature = File.ReadAllText(Path.Combine(work, "update.json.sig"));

            UpdateManifest verified = UpdateVerifier.Verify(manifest, signature, Keys, Release, Current);
            Assert.Equal(InstallerName, verified.File);
            using FileStream file = File.OpenRead(installer);
            UpdateVerifier.VerifyFile(file, verified);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static int RunScript(string script, string installer, string work, string? privateKey)
    {
        ProcessStartInfo info = new("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Installer", installer, "-Version", "0.19.0",
                     "-OutDir", work, "-KeysDir", Path.Combine(work, "keys"), "-KeyVariable", "CAS_TEST_UPDATE_KEY" })
        {
            info.ArgumentList.Add(arg);
        }
        if (privateKey is null) info.Environment.Remove("CAS_TEST_UPDATE_KEY");
        else info.Environment["CAS_TEST_UPDATE_KEY"] = privateKey;

        using var process = Process.Start(info)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static string FindInRepo(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException(relative);
    }
}

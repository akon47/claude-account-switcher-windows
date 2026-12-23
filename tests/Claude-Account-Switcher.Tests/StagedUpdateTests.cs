using System.IO;
using System.Security.Cryptography;
using System.Text;
using ClaudeAccountSwitcher.Services;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 자동으로 업데이트: 미리 받아 둔 새 버전을 다음에 켜질 때 꺼내 쓰는 길. 받아 둔 뒤에 무슨 일이 있었든(파일이 바뀜 · 서명이 다름 ·
/// 이미 그 버전임) 내려받을 때와 똑같이 다시 확인해서, 확인된 것만 돌려주고 아니면 지운다.
/// </summary>
public sealed class StagedUpdateTests : IDisposable
{
    private const string InstallerName = "Claude-Account-Switcher-Setup_v0.19.0-x64.exe";
    private static readonly Version Current = new(0, 18, 2);

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _installer = Encoding.UTF8.GetBytes("installer bytes — pretend this is a setup program");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cas-staged-" + Guid.NewGuid().ToString("N"));

    private byte[][] Keys => [_key.ExportSubjectPublicKeyInfo()];

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // 받아 둔 폴더를 만든다: 설치 파일 + 서명된 설명서 + 그 릴리스의 버전.
    private void Stage(ECDsa? signer = null, string release = "0.19.0")
    {
        Directory.CreateDirectory(_folder);
        byte[] manifest = Encoding.UTF8.GetBytes(
            $$"""{"app":"{{UpdateVerifier.AppId}}","version":"0.19.0","file":"{{InstallerName}}","size":{{_installer.Length}},"sha256":"{{Convert.ToHexString(SHA256.HashData(_installer)).ToLowerInvariant()}}"}""");
        File.WriteAllBytes(Path.Combine(_folder, InstallerName), _installer);
        File.WriteAllBytes(Path.Combine(_folder, UpdateVerifier.ManifestName), manifest);
        File.WriteAllText(Path.Combine(_folder, UpdateVerifier.SignatureName), Convert.ToBase64String((signer ?? _key).SignData(manifest, HashAlgorithmName.SHA256)));
        File.WriteAllText(Path.Combine(_folder, "release.txt"), release);
    }

    [Fact]
    public void A_staged_update_is_verified_again_and_handed_over_locked()
    {
        Stage();
        Assert.Equal(new Version(0, 19, 0), UpdateService.StagedVersion(_folder));

        using var installer = UpdateService.TakeStaged(_folder, Keys, Current);
        Assert.NotNull(installer);
        Assert.Equal(Path.Combine(_folder, InstallerName), installer.Path);
        // 확인한 파일을 쥐고 있다 — 실행하기 전에 누가 바꿔 놓을 수 없다.
        Assert.Throws<IOException>(() => File.WriteAllText(installer.Path, "swapped"));
    }

    [Fact]
    public void A_staged_installer_changed_after_download_is_thrown_away()
    {
        Stage();
        byte[] changed = (byte[])_installer.Clone();
        changed[3] ^= 1;
        File.WriteAllBytes(Path.Combine(_folder, InstallerName), changed);

        Assert.Null(UpdateService.TakeStaged(_folder, Keys, Current));
        Assert.False(Directory.Exists(_folder)); // 남겨 두지 않는다 — 다음 확인 때 다시 받는다
    }

    [Fact]
    public void A_staged_update_signed_by_someone_else_is_thrown_away()
    {
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Stage(signer: other);
        Assert.Null(UpdateService.TakeStaged(_folder, Keys, Current));
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public void A_staged_update_that_is_not_newer_is_thrown_away()
    {
        Stage();
        Assert.Null(UpdateService.TakeStaged(_folder, Keys, new Version(0, 19, 0))); // 이미 그 버전으로 켜졌다(설치가 끝났다)
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public void Nothing_staged_is_simply_nothing()
    {
        Assert.Null(UpdateService.StagedVersion(_folder));
        Assert.Null(UpdateService.TakeStaged(_folder, Keys, Current));

        Stage(release: "0.20.0"); // 적어 둔 버전과 서명된 설명서의 버전이 다르다
        Assert.Null(UpdateService.TakeStaged(_folder, Keys, Current));
    }
}

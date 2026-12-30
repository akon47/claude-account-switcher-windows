using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 서명된 업데이트를 로컬 서버에서 받아 설치 직전까지: 막히거나 멎거나 그만둬도 앱이 켜지고, 다시 받을 수 있고, 계속 확인하는지.
/// 설치 파일은 실행 파일이 아닌 바이트이고, 실행 권한까지 막아 둔다 — 아무것도 실행되지 않는다.
/// </summary>
[Collection("AppPaths")]
public sealed class UpdateFlowTests : IDisposable
{
    private const string Ver = "99.0.1";
    private const string Setup = "Claude-Account-Switcher-Setup_v99.0.1-x64.exe";

    private readonly FakeHome _home = new();
    private readonly HttpListener _feed = new();
    private readonly string _address;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _publicKey;
    private readonly byte[] _installer = Encoding.ASCII.GetBytes(new string('x', 300_000));
    private readonly byte[] _manifest;
    private readonly ProfileStore _store = new();
    private readonly IDialogService _dialogs = DispatchProxy.Create<IDialogService, Dialogs>();
    private readonly UpdateCoordinator _updates;
    private readonly TaskCompletionSource _setupRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _sendRest = new(true);
    private volatile bool _stall;
    private int _feedHits;

    public UpdateFlowTests()
    {
        _manifest = Encoding.UTF8.GetBytes($$"""
            {"app":"{{UpdateVerifier.AppId}}","version":"{{Ver}}","file":"{{Setup}}","size":{{_installer.Length}},"sha256":"{{Convert.ToHexString(SHA256.HashData(_installer)).ToLowerInvariant()}}"}
            """);
        _publicKey = _key.ExportSubjectPublicKeyInfo();
        ((List<byte[]>)UpdateVerifier.TrustedKeys).Add(_publicKey);

        using (TcpListener probe = new(IPAddress.Loopback, 0))
        {
            probe.Start();
            _address = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }
        _feed.Prefixes.Add(_address);
        _feed.Start();
        _ = ServeAsync();
        UpdateService.FeedOverride = _address + "latest";
        _store.Load();
        _store.Data.AutoUpdateCheck = _store.Data.AutoInstallUpdates = true;
        _updates = new UpdateCoordinator(_store, _dialogs, new TerminalService());
    }

    public void Dispose()
    {
        ((List<byte[]>)UpdateVerifier.TrustedKeys).Remove(_publicKey);
        UpdateService.FeedOverride = null;
        UpdateService.StallTimeout = TimeSpan.FromSeconds(45);
        _sendRest.Set();
        _feed.Close();
        File.Delete(TempInstaller); // 쥐고 있는 곳이 남았으면 여기서 실패한다
        _home.Dispose();
    }

    private static string TempInstaller => Path.Combine(Path.GetTempPath(), $"Claude-Account-Switcher-Setup-v{Ver}.exe");

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try { context = await _feed.GetContextAsync(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { return; }
            _ = Task.Run(() =>
            {
                try { Answer(context); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { /* 받는 쪽이 끊었다 */ }
            });
        }
    }

    private void Answer(HttpListenerContext c)
    {
        string path = c.Request.Url!.AbsolutePath;
        byte[] body = path switch
        {
            "/latest" => Encoding.UTF8.GetBytes($$"""
                {"tag_name":"v{{Ver}}","body":"n","assets":[
                 {"name":"{{Setup}}","browser_download_url":"{{_address}}setup","size":{{_installer.Length}}},
                 {"name":"update.json","browser_download_url":"{{_address}}json","size":1},
                 {"name":"update.json.sig","browser_download_url":"{{_address}}sig","size":1}]}
                """),
            "/json" => _manifest,
            "/sig" => Encoding.ASCII.GetBytes(Convert.ToBase64String(_key.SignData(_manifest, HashAlgorithmName.SHA256))),
            _ => _installer,
        };
        if (path == "/latest") Interlocked.Increment(ref _feedHits);
        c.Response.ContentLength64 = body.Length;
        if (path == "/setup")
        {
            c.Response.OutputStream.Write(body, 0, 100_000);
            c.Response.OutputStream.Flush();
            _setupRequested.TrySetResult();
            if (_stall) return; // 연결은 살아 있는데 더 오지 않는다
            _sendRest.Wait();
            c.Response.OutputStream.Write(body, 100_000, body.Length - 100_000);
        }
        else c.Response.OutputStream.Write(body);
        c.Response.Close();
    }

    private Task Quietly() => (Task)typeof(UpdateCoordinator).GetMethod("CheckQuietlyAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_updates, null)!;

    // 백신·앱 제어 정책이 막는 것의 흉내: 읽기는 되고 실행만 거부.
    private static void DenyExecute(string exe)
    {
        FileInfo info = new(exe);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ExecuteFile, AccessControlType.Deny));
        info.SetAccessControl(acl);
    }

    private async Task StageBlockedAsync()
    {
        await UpdateService.StageAsync((await _updates.CheckAsync())!);
        DenyExecute(Path.Combine(AppPaths.StagedUpdateDir, Setup));
    }

    [Fact]
    public async Task A_staged_installer_that_cannot_start_does_not_break_startup()
    {
        await StageBlockedAsync();
        Assert.False(_updates.InstallStaged(startup: true));
        Assert.Equal(Ver, _store.Data.AutoInstallTriedVersion); // 켤 때마다 되풀이하지 않는다
    }

    [Fact]
    public async Task A_blocked_installer_is_still_announced()
    {
        await StageBlockedAsync();
        _updates.DismissNotice();
        UpdateCoordinator fresh = new(_store, _dialogs, new TerminalService());
        bool told = false;
        fresh.Found += _ => told = true;
        await (Task)typeof(UpdateCoordinator).GetMethod("CheckQuietlyAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(fresh, null)!;
        Assert.True(told);
    }

    [Fact]
    public async Task Nothing_is_installed_when_automatic_checks_are_off()
    {
        await StageBlockedAsync();
        _store.Data.AutoUpdateCheck = false;
        Assert.False(_updates.InstallStaged(startup: true));
        Assert.Null(_store.Data.AutoInstallTriedVersion); // 해 보지도 않았다
    }

    [Fact]
    public async Task A_stalled_download_gives_up_and_checks_go_on()
    {
        UpdateService.StallTimeout = TimeSpan.FromSeconds(1);
        _stall = true;
        bool told = false;
        _updates.Found += _ => told = true;
        await Quietly().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(told);
        int before = _feedHits;
        await Quietly().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(_feedHits > before);
    }

    [Fact]
    public async Task Updating_works_again_after_the_window_was_closed_or_the_installer_was_blocked()
    {
        UpdateWindowViewModel window = new(_updates, _dialogs);
        int applying = 0;
        window.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(window.Stage) || window.Stage != UpdateStage.Applying) return;
            if (++applying == 1) DenyExecute(TempInstaller); else window.OnClosing();
        };
        await _updates.CheckAsync();
        await window.StartAsync();
        await window.PrimaryCommand.ExecuteAsync(null);
        Assert.Equal(UpdateStage.Error, window.Stage); // 실행이 막혔다
        await window.PrimaryCommand.ExecuteAsync(null);
        Assert.Equal(2, applying); // 다시 받아졌다
        using (File.Open(TempInstaller, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } // 창을 닫으면 놓는다
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_update_waits_for_the_answer_to_stop_downloading(bool stop)
    {
        _sendRest.Reset();
        UpdateWindowViewModel window = new(_updates, _dialogs);
        bool applied = false;
        window.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(window.Stage) || window.Stage != UpdateStage.Applying) return;
            applied = true;
            window.OnClosing();
        };
        await _updates.CheckAsync();
        await window.StartAsync();
        Task download = window.PrimaryCommand.ExecuteAsync(null);
        await _setupRequested.Task;
        await Task.Delay(300);
        UpdateStage whileAsking = default;
        ((Dialogs)(object)_dialogs).OnConfirm = () =>
        {
            _sendRest.Set(); // 묻는 동안 나머지가 다 받아진다
            Thread.Sleep(1500);
            whileAsking = window.Stage;
            return stop;
        };
        await Task.Run(() => window.SecondaryCommand.Execute(null));
        await download.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(UpdateStage.Downloading, whileAsking);
        Assert.Equal(!stop, applied);
    }

    [Fact]
    public void A_staged_update_that_was_busy_is_removed_at_a_later_start()
    {
        string folder = AppPaths.StagedUpdateDir, exe = Path.Combine(folder, Setup);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(exe, _installer);
        File.WriteAllText(Path.Combine(folder, "release.txt"), "0.1.0"); // 이미 설치된 버전
        using (File.Open(exe, FileMode.Open, FileAccess.Read, FileShare.Read)) _updates.InstallStaged(startup: true); // 설치 프로그램이 아직 돌고 있다
        Assert.True(File.Exists(exe));
        _updates.InstallStaged(startup: true);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Used_installers_are_removed_from_the_temp_folder()
    {
        string folder = Path.Combine(_home.Root, "temp");
        Directory.CreateDirectory(folder);
        string used = Path.Combine(folder, "Claude-Account-Switcher-Setup-v0.27.1.exe"), busy = Path.Combine(folder, "Claude-Account-Switcher-Setup-v0.27.2.exe"),
            downloaded = Path.Combine(folder, "Claude-Account-Switcher-Setup_v0.27.1-x64.exe"); // 사용자가 직접 받은 것은 이름이 다르다
        foreach (string file in new[] { used, busy, downloaded }) File.WriteAllText(file, "x");
        using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.Read)) UpdateService.RemoveUsedInstallers(folder);
        Assert.False(File.Exists(used));
        Assert.True(File.Exists(busy) && File.Exists(downloaded));
    }

    public class Dialogs : DispatchProxy
    {
        public Func<bool>? OnConfirm { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(IDialogService.Confirm) && OnConfirm is { } answer ? answer() : throw new InvalidOperationException($"Unexpected dialog: {method?.Name}");
    }
}

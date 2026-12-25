using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 업데이트 창이 "찾아 둔 버전"이 아니라 "지금 가장 새 버전"을 받는지. 찾아 둔 뒤에 더 새 릴리스가 나오면 예전에는 한 단계 낮은 버전을
/// 받아서 업데이트를 두 번 해야 했다. 릴리스 목록은 로컬 서버가 흉내 낸다 — 서명된 설명서는 올리지 않으므로 받기는 늘 서명 확인에서
/// 멈추고(그래서 아무것도 실행되지 않는다), 어느 버전을 받으려 했는지만 본다.
/// </summary>
[Collection("AppPaths")]
public sealed class UpdateWindowTests : IDisposable
{
    private readonly FakeHome _home = new();
    private readonly HttpListener _feed = new();
    private readonly string _address;
    private readonly UpdateCoordinator _updates;

    /// <summary>지금 "가장 새 릴리스"의 버전. null 이면 릴리스 목록이 답하지 않는다(403).</summary>
    private volatile string? _latest = "99.0.1";

    public UpdateWindowTests()
    {
        using (TcpListener probe = new(IPAddress.Loopback, 0))
        {
            probe.Start();
            _address = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }

        _feed.Prefixes.Add(_address);
        _feed.Start();
        _ = ServeAsync();
        UpdateService.FeedOverride = _address + "latest";

        ProfileStore store = new();
        store.Load();
        _updates = new UpdateCoordinator(store, DispatchProxy.Create<IDialogService, NoDialogs>(), new TerminalService());
    }

    public void Dispose()
    {
        UpdateService.FeedOverride = null;
        _feed.Close();
        _home.Dispose();
    }

    private async Task ServeAsync()
    {
        while (_feed.IsListening)
        {
            HttpListenerContext context;
            try { context = await _feed.GetContextAsync(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { return; }

            string? version = context.Request.Url?.AbsolutePath == "/latest" ? _latest : null;
            if (version is null) context.Response.StatusCode = 403;
            else
            {
                byte[] body = Encoding.UTF8.GetBytes($$"""
                    {"tag_name":"v{{version}}","draft":false,"prerelease":false,"body":"notes for {{version}}",
                     "assets":[{"name":"Claude-Account-Switcher-Setup_v{{version}}-x64.exe","browser_download_url":"{{_address}}setup.exe","size":1024}]}
                    """);
                context.Response.OutputStream.Write(body);
            }
            context.Response.Close();
        }
    }

    private UpdateWindowViewModel Window() => new(_updates, DispatchProxy.Create<IDialogService, NoDialogs>());

    [Fact]
    public async Task Opening_the_window_shows_a_release_published_after_the_last_check()
    {
        await _updates.CheckAsync();
        Assert.Equal("v99.0.1", UpdateCoordinator.VersionText(_updates.Available!));

        _latest = "99.0.2"; // 찾아 둔 뒤에 더 새 버전이 나왔다
        var window = Window();
        await window.StartAsync();

        Assert.Equal(UpdateStage.Available, window.Stage);
        Assert.Equal("v99.0.2", window.NewVersionText);
        Assert.Equal("v99.0.2", UpdateCoordinator.VersionText(_updates.Available!)); // 안내 띠·배지도 같은 버전을 말한다
    }

    [Fact]
    public async Task Updating_downloads_a_release_published_while_the_window_was_open()
    {
        await _updates.CheckAsync();
        var window = Window();
        await window.StartAsync();
        Assert.Equal("v99.0.1", window.NewVersionText);

        _latest = "99.0.2"; // 창을 열어 둔 사이에 더 새 버전이 나왔다
        await window.PrimaryCommand.ExecuteAsync(null);

        Assert.Equal("v99.0.2", window.NewVersionText);
        // 받으러 갔다(서명된 설명서가 없어 거기서 멈춘다) — "확인하지 못했어요"가 아니다.
        Assert.Equal(UpdateStage.Error, window.Stage);
        Assert.Equal(LocalizationManager.Instance["UpdVerifyFailed"], window.Headline);
    }

    [Fact]
    public async Task Updating_still_downloads_the_known_release_when_the_check_fails()
    {
        await _updates.CheckAsync();
        var window = Window();
        await window.StartAsync();

        _latest = null; // 릴리스 목록이 답하지 않는다(요청 제한 등) — 받는 것까지 막지는 않는다
        await window.PrimaryCommand.ExecuteAsync(null);

        Assert.Equal("v99.0.1", window.NewVersionText);
        Assert.Equal(LocalizationManager.Instance["UpdVerifyFailed"], window.Headline);
    }

    [Fact]
    public async Task A_release_that_is_no_longer_there_is_not_downloaded()
    {
        await _updates.CheckAsync();
        var window = Window();
        await window.StartAsync();

        _latest = "0.0.1"; // 찾아 둔 릴리스가 내려갔다 — 가장 새 릴리스가 지금 버전보다 높지 않다
        await window.PrimaryCommand.ExecuteAsync(null);

        Assert.Equal(UpdateStage.UpToDate, window.Stage);
        Assert.Null(_updates.Available);
    }

    /// <summary>창을 띄우지 않는 대화 서비스: 이 시험들에서는 불릴 일이 없다.</summary>
    public class NoDialogs : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"Unexpected dialog: {targetMethod?.Name}");
    }
}

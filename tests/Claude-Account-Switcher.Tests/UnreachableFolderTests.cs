using System.Diagnostics;
using System.IO;
using ClaudeAccountSwitcher.Services;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>꺼진 NAS · 끊긴 VPN 의 네트워크 폴더가 앱을 멈추지 않는 것(그런 폴더는 "없다"는 답이 20초 넘게 걸린다).</summary>
[Collection("AppPaths")]
public sealed class UnreachableFolderTests : IDisposable
{
    private readonly ManualResetEventSlim _answered = new();
    private readonly string _share = @"\\cas-test-" + Guid.NewGuid().ToString("N") + @"\work";
    private int _asked;

    // 답이 늦는 서버: 풀어 줄 때까지 답하지 않는다.
    public UnreachableFolderTests() => FolderProbe.Ask = _ =>
    {
        Interlocked.Increment(ref _asked);
        _answered.Wait(TimeSpan.FromSeconds(30));
        return false;
    };

    public void Dispose()
    {
        _answered.Set();
        FolderProbe.Ask = Directory.Exists;
    }

    private static LaunchService Launch(ProfileStore store) => new(store, new SessionStore(), null!, null!, null!);

    [Fact]
    public void Listing_recent_folders_does_not_wait_and_the_folder_goes_away_once_the_answer_is_in()
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        store.Load();
        store.Data.RecentWorkingDirs = [h.Root, _share, Path.Combine(h.Root, "gone")];
        var launch = Launch(store);

        var w = Stopwatch.StartNew();
        for (int i = 0; i < 5; i++) Assert.Equal([h.Root, _share], launch.RecentFolders()); // 메뉴를 그릴 때마다
        Assert.True(w.Elapsed < TimeSpan.FromSeconds(3), $"{w.Elapsed}");

        _answered.Set();
        Assert.True(SpinWait.SpinUntil(() => launch.RecentFolders().Count == 1, TimeSpan.FromSeconds(10)));
        Assert.Equal(1, _asked); // 답을 기다리는 동안 겹쳐 묻지 않고, 답은 잠깐 기억한다
    }

    [Fact]
    public async Task Opening_a_folder_waits_only_so_long()
    {
        var w = Stopwatch.StartNew();
        Assert.False(await FolderProbe.ExistsAsync(_share));
        Assert.InRange(w.Elapsed.TotalSeconds, 1, 20);
        Assert.True(await FolderProbe.ExistsAsync(Path.GetTempPath()));
    }
}

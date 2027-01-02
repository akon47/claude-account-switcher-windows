using System.IO;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>탭에서 글 찾기 · 모든 계정의 대화 함께 보기 · 초기화권 읽기.</summary>
[Collection("AppPaths")]
public sealed class FindAndHistoryTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly SessionStore Sessions = new();

    private static async Task<FindViewModel> Find(string word, params ChatText[] texts)
    {
        FindViewModel vm = new("t", () => texts);
        await vm.Loaded;
        vm.SearchText = word;
        return vm;
    }

    [Fact]
    public async Task Every_place_is_found_newest_first_and_the_keys_go_round()
    {
        var vm = await Find("NEEDLE", new(true, DateTime.Now, "needle one needle"), new(false, DateTime.Now, "nothing"), new(false, DateTime.Now, "a Needle"));

        Assert.Equal([2, 11, 0], vm.Places.Select(p => p.Span.Start));
        Assert.Equal("1 / 3", vm.Position);
        vm.PreviousCommand.Execute(null);
        Assert.Equal("3 / 3", vm.Position);
        vm.NextCommand.Execute(null);
        Assert.Equal("1 / 3", vm.Position);
    }

    [Fact]
    public async Task The_same_words_said_twice_are_two_places()
    {
        var at = DateTime.Now;
        var vm = await Find("yes", new(true, at, "yes"), new(true, at, "yes"), new(true, at, "yes"));
        vm.NextCommand.Execute(null);
        vm.NextCommand.Execute(null);
        Assert.Equal("3 / 3", vm.Position);
    }

    [Fact]
    public async Task A_letter_that_is_everywhere_does_not_fill_the_list()
    {
        var vm = await Find("a", new ChatText(false, null, new string('a', 100_000)));
        Assert.Equal(500, vm.Places.Count);
        Assert.Equal("1 / 500+", vm.Position);
        vm.SearchText = "";
        Assert.Empty(vm.Places);
        Assert.Null(vm.Note);
        vm.SearchText = "zzz";
        Assert.NotNull(vm.Note);
    }

    [Fact]
    public void Only_what_people_and_Claude_wrote_is_read()
    {
        using var h = new FakeHome();
        string file = Path.Combine(h.Root, "c.jsonl");
        File.WriteAllLines(file,
        [
            """{"type":"user","timestamp":"2027-01-02T03:04:05Z","message":{"role":"user","content":"hello"}}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","content":"file text"}]}}""",
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"hi"},{"type":"tool_use","name":"Bash"}]}}""",
            """{"type":"assistant","isSidechain":true,"message":{"content":[{"type":"text","text":"side"}]}}""",
            """{"type":"user","message":{"content":"<system>x"}}""",
            """{"type":"assist""",
        ]);
        var all = SessionSearch.ReadAll(file)!;
        Assert.Equal([(true, "hello"), (false, "hi")], all.Select(t => (t.ByUser, t.Text)));
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero).LocalDateTime, all[0].At);
        Assert.Null(SessionSearch.ReadAll(Path.Combine(h.Root, "none.jsonl")));
    }

    private static async Task<(SessionBrowserViewModel Vm, ScriptedDialogs Dialogs, string Shared)> TwoAccounts()
    {
        ProfileStore store = new();
        Profile a = store.SignedIn("a"), b = store.SignedIn("b");
        store.Data.ActiveProfileId = "a";
        string shared = Chats.NewId();
        Older(Chats.Write(a.ConfigDir, shared, Chats.Folder, Chats.User("shared old")), 5);
        Older(Chats.Write(b.ConfigDir, shared, Chats.Folder, Chats.User("shared new")), 1);
        Older(Chats.Write(a.ConfigDir, Chats.NewId(), Chats.Folder, Chats.User("only a")), 3);
        var (service, dialogs) = ScriptedDialogs.Create();
        SessionBrowserViewModel vm = new(store, Sessions, service, null!);
        await Chats.Until(() => !vm.IsBusy);
        return (vm, dialogs, shared);

        static void Older(string file, int hours) => File.SetLastWriteTime(file, DateTime.Now.AddHours(-hours));
    }

    [Fact]
    public async Task All_accounts_are_listed_together_and_the_destination_follows_the_chat()
    {
        using var h = new FakeHome();
        var (vm, _, _) = await TwoAccounts();
        Assert.Equal("a", vm.SelectedSource!.Profile!.Id); // 처음에는 예전처럼 기본 계정
        Assert.All(vm.Sessions, s => Assert.False(s.ShowAccount));

        vm.SelectedSource = vm.SourceAccounts.Single(s => s.Profile is null);
        await Chats.Until(() => !vm.IsBusy);

        Assert.Equal(["b", "a", "a"], vm.Sessions.Select(s => s.ProfileName));
        Assert.All(vm.Sessions, s => Assert.True(s.ShowAccount));
        Assert.Equal("b", vm.SelectedDest!.Profile!.Id);
        vm.SelectedSession = vm.Sessions[1];
        Assert.Equal("a", vm.SelectedDest!.Profile!.Id);

        vm.SelectedDest = vm.DestAccounts.Single(d => d.Profile!.Id == "b"); // 직접 고르면 더 따라가지 않는다
        vm.SelectedSession = vm.Sessions[2];
        Assert.Equal("b", vm.SelectedDest!.Profile!.Id);
    }

    [Fact]
    public async Task Exporting_all_accounts_keeps_the_latest_copy_of_each_chat()
    {
        using var h = new FakeHome();
        var (vm, dialogs, shared) = await TwoAccounts();
        vm.SelectedSource = vm.SourceAccounts[0];
        await Chats.Until(() => !vm.IsBusy);
        dialogs.File = Path.Combine(h.Root, "out.claudesession");
        await vm.ExportAllCommand.ExecuteAsync(null);

        var read = SessionBundle.Read(dialogs.File);
        Assert.Equal(2, read.Count);
        Assert.Equal("shared new", read.Single(e => e.SessionId == shared).Preview);
    }

    [Fact]
    public async Task One_account_has_no_all_accounts_choice()
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        store.SignedIn("a");
        SessionBrowserViewModel vm = new(store, Sessions, null!, null!);
        await Chats.Until(() => !vm.IsBusy);
        Assert.Single(vm.SourceAccounts);
    }

    private const string Grants = """{"eligible":true,"grants":[{"resets_left":2,"ends_at":"2027-01-20T00:00:00Z"},{"resets_left":1,"ends_at":"2027-01-10T00:00:00Z"},{"resets_left":5,"paused":true},{"resets_left":7,"ends_at":"2027-01-01T00:00:00Z"},{"resets_left":0}]}""";

    private static LimitResets? Resets(string grants, string cachedFor = "u1", double daysAgo = 1, string owner = "u1")
    {
        using var h = new FakeHome();
        string dir = Path.Combine(h.Root, "p");
        Directory.CreateDirectory(dir);
        string credentials = Path.Combine(dir, ".credentials.json");
        File.WriteAllText(credentials, """{"claudeAiOauth":{"accessToken":"t","accountUuid":"u1","organizationUuid":"o1"}}""");
        long ms = Now.AddDays(-daysAgo).ToUnixTimeMilliseconds();
        File.WriteAllText(Path.Combine(dir, ".claude.json"),
            $$$"""{"oauthAccount":{"accountUuid":"{{{owner}}}","organizationUuid":"o1"},"cachedUsageUtilization":{"accountUuid":"{{{cachedFor}}}","fetchedAtMs":{{{ms}}},"utilization":{"cedar_ember": {{{grants}}} } } }""");
        return LimitResets.Read([Path.Combine(h.Root, "none", ".credentials.json"), credentials], Now);
    }

    [Fact]
    public void Usable_resets_are_counted_with_the_first_end() =>
        Assert.Equal(new LimitResets(3, new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero)), Resets(Grants));

    [Fact]
    public void Resets_that_may_not_be_this_accounts_or_are_old_are_not_shown()
    {
        Assert.Null(Resets(Grants, cachedFor: "u2"));
        Assert.Null(Resets(Grants, cachedFor: "u2", owner: "u2")); // 로그인 파일은 u1 이다
        Assert.Null(Resets(Grants, daysAgo: 8));
        Assert.Null(Resets(Grants, daysAgo: -1));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"eligible":false,"grants":[{"resets_left":1}]}""")]
    [InlineData("""{"grants":[1,null,{"resets_left":"x"},{"resets_left":-1}]}""")]
    public void No_or_odd_resets_are_nothing(string grants) => Assert.Null(Resets(grants));

    [Fact]
    public void Resets_survive_what_a_tab_reports_and_end_with_their_date()
    {
        LimitResets resets = new(1, Now.AddDays(1));
        SessionUsage known = new(new(50, Now.AddHours(1)), null, []) { Resets = resets };
        var merged = SessionUsage.Merge(known, new(10, Now.AddHours(1)), null, Now);
        Assert.Equal(resets, merged.Resets);
        Assert.NotNull(UsageFormatter.ResetsLeft(merged, Now));
        Assert.Null(UsageFormatter.ResetsLeft(merged, Now.AddDays(2)));
    }
}

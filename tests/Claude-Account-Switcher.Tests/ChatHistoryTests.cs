using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>대화 기록 시험들이 함께 쓰는 것: 계정 · 대화 파일 만들기, 답을 정해 둔 가짜 창.</summary>
internal static class Chats
{
    public const string Folder = "C--work-shop", Cwd = @"C:\work\shop";

    public static string NewId() => Guid.NewGuid().ToString();

    public static Profile Account(string id)
    {
        Profile p = new() { Id = id, Name = id };
        Directory.CreateDirectory(p.ConfigDir);
        return p;
    }

    public static Profile SignedIn(this ProfileStore store, string id)
    {
        Profile p = Account(id);
        File.WriteAllText(p.CredentialsPath, FakeHome.Credentials("t"));
        store.Data.Profiles.Add(p);
        return p;
    }

    /// <summary>사람이 한 말 한 줄. <paramref name="text"/> 는 JSON 안에 그대로 들어간다(이스케이프를 시험할 수 있게).</summary>
    public static string User(string text, string cwd = Cwd) =>
        "{\"type\":\"user\",\"cwd\":\"" + cwd.Replace(@"\", @"\\") + "\",\"message\":{\"role\":\"user\",\"content\":\"" + text + "\"}}\n";

    public static string Write(string configDir, string id, string folder, params string[] lines)
    {
        string file = Path.Combine(configDir, "projects", folder, id + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, string.Concat(lines));
        return file;
    }

    public static SessionEntry Entry(string file, string id, string folder = Folder, string cwd = Cwd) =>
        new() { SessionId = id, ProjectFolder = folder, Cwd = cwd, FilePath = file, ProfileId = "a", ProfileName = "a" };

    /// <summary>계정 a 에 그 폴더의 대화를 하나 만들고 목록의 항목으로 돌려준다.</summary>
    public static SessionEntry InFolder(Profile a, string cwd)
    {
        string id = NewId(), folder = ProjectFolderEncoder.Encode(cwd);
        return Entry(Write(a.ConfigDir, id, folder, User("x", cwd)), id, folder, cwd);
    }

    public static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 400 && !done(); i++) await Task.Delay(25);
        Assert.True(done(), "timed out");
    }
}

/// <summary>뜬 창을 적어 두고 정해 둔 답을 돌려주는 가짜 창.</summary>
public class ScriptedDialogs : DispatchProxy
{
    public List<string> Calls { get; } = [];
    public bool Confirm { get; set; }
    public string? File { get; set; }
    public string? Folder { get; set; }
    public string? SuggestedName { get; private set; }
    public bool CancelProgress { get; set; }

    internal static (IDialogService Service, ScriptedDialogs Script) Create()
    {
        var service = Create<IDialogService, ScriptedDialogs>();
        return (service, (ScriptedDialogs)(object)service);
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        lock (Calls) Calls.Add(method!.Name + ": " + string.Join(" | ", (args ?? []).OfType<string>()));
        switch (method.Name)
        {
            case "Confirm": return Confirm;
            case "PickFolder": return Folder;
            case "ShowOpenFile": return File;
            case "ShowSaveFile": SuggestedName = (string)args![2]!; return File;
            case "RunWithProgress": return Run((Func<IProgress<double>, CancellationToken, Task>)args![2]!);
            default: return method.ReturnType == typeof(void) || !method.ReturnType.IsValueType ? null : Activator.CreateInstance(method.ReturnType);
        }
    }

    private async Task<bool> Run(Func<IProgress<double>, CancellationToken, Task> work)
    {
        using CancellationTokenSource stop = new();
        try { await work(new Step(_ => { if (CancelProgress) stop.Cancel(); }), stop.Token); return true; }
        catch (OperationCanceledException) { return false; }
    }

    internal sealed class Step(Action<double> on) : IProgress<double> { public void Report(double value) => on(value); }
}

/// <summary>대화 목록 · 계정 사이 이어하기 · 보관 기간.</summary>
[Collection("AppPaths")]
public class ChatHistoryTests
{
    private static readonly SessionStore Sessions = new();
    private static LocalizationManager L => LocalizationManager.Instance;

    private static string CopyIn(Profile p, string id, string folder = Chats.Folder) => Path.Combine(p.ConfigDir, "projects", folder, id + ".jsonl");

    // ── 이어하기: 사본 고르기 ─────────────────────────────────────────────────────

    [Fact]
    public void Continuing_in_the_default_account_goes_on_from_the_copy_plain_claude_took_further()
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a"), b = Chats.Account("b");
        string id = Chats.NewId();
        // A 가 기본일 때 평소 claude 로 시작 → 앱에서 A 로 이어하기 → 기본을 B 로 바꾸고 평소 claude 로 더 진행
        string home = Chats.Write(AppPaths.ClaudeHome, id, Chats.Folder, Chats.User("base"));
        Sessions.ImportInto(Assert.Single(Sessions.ListForProfile(a, true)), a, destIsDefault: true);
        File.AppendAllText(home, Chats.User("PROGRESS"));
        string before = File.ReadAllText(home);

        Sessions.ImportInto(Assert.Single(Sessions.ListForProfile(a, false)), b, destIsDefault: true);

        Assert.Contains("PROGRESS", File.ReadAllText(CopyIn(b, id)));
        Assert.Contains("PROGRESS", File.ReadAllText(Assert.Single(Sessions.ListForProfile(b, true)).FilePath));
        Assert.Equal(before, File.ReadAllText(home));
    }

    [Theory]
    [InlineData(true, "A-SIDE")]
    [InlineData(false, "HOME-SIDE")]
    public void A_copy_in_the_default_login_that_went_another_way_is_asked_about(bool useSelected, string expected)
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a"), b = Chats.Account("b");
        string id = Chats.NewId();
        string source = Chats.Write(a.ConfigDir, id, Chats.Folder, Chats.User("base"), Chats.User("A-SIDE"));
        Chats.Write(AppPaths.ClaudeHome, id, Chats.Folder, Chats.User("base"), Chats.User("HOME-SIDE"));
        int asked = 0;

        Sessions.ImportInto(Chats.Entry(source, id), b, null, _ => { asked++; return useSelected; }, destIsDefault: true);

        Assert.Equal(1, asked);
        Assert.Contains(expected, File.ReadAllText(CopyIn(b, id)));
        Assert.Equal(useSelected, Directory.Exists(Path.Combine(AppPaths.BackupsDir, "sessions")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_copy_with_its_own_messages_is_not_replaced_when_it_cannot_be_backed_up(bool diverged)
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a"), b = Chats.Account("b");
        string id = Chats.NewId();
        string source = Chats.Write(a.ConfigDir, id, Chats.Folder, Chats.User("base"), Chats.User("A side"));
        string copy = Chats.Write(b.ConfigDir, id, Chats.Folder, [Chats.User("base"), .. diverged ? [Chats.User("ONLY-IN-B")] : Array.Empty<string>()]);
        Directory.CreateDirectory(AppPaths.BackupsDir);
        File.WriteAllText(Path.Combine(AppPaths.BackupsDir, "sessions"), "in the way");

        void Import() => Sessions.ImportInto(Chats.Entry(source, id), b, null, _ => true);

        if (diverged)
        {
            Assert.Throws<IOException>(Import);
            Assert.Contains("ONLY-IN-B", File.ReadAllText(copy));
        }
        else
        {
            Import(); // 새 사본이 옛것을 다 담고 있다 — 백업이 안 되어도 잃을 것이 없다
            Assert.Contains("A side", File.ReadAllText(copy));
        }
    }

    [Fact]
    public void Restoring_the_oldest_backup_works_when_the_backup_folder_is_full()
    {
        using var h = new FakeHome();
        Profile b = Chats.Account("b");
        string id = Chats.NewId(), backups = Path.Combine(AppPaths.BackupsDir, "sessions");
        Directory.CreateDirectory(backups);
        for (int i = 0; i < 299; i++) File.WriteAllText(Path.Combine(backups, $"{Chats.NewId()}-20260101-000000.jsonl"), "{}\n");
        string oldest = Path.Combine(backups, $"{id}-20250101-000000.jsonl");
        File.WriteAllText(oldest, Chats.User("base") + Chats.User("FROM-BACKUP"));
        File.SetCreationTime(oldest, DateTime.Now.AddDays(-400));
        Chats.Write(b.ConfigDir, id, Chats.Folder, Chats.User("base"), Chats.User("now"));

        Sessions.ImportInto(Chats.Entry(oldest, id), b, null, _ => true);

        Assert.Contains("FROM-BACKUP", File.ReadAllText(CopyIn(b, id)));
        Assert.True(Directory.GetFiles(backups).Length <= 300);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_old_conversation_counts_as_used_now_when_continued(bool sameAccount)
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a"), dest = sameAccount ? a : Chats.Account("b");
        string id = Chats.NewId(), file = Chats.Write(a.ConfigDir, id, Chats.Folder, Chats.User("x"));
        File.SetLastWriteTime(file, DateTime.Now.AddDays(-40));

        Sessions.ImportInto(Chats.Entry(file, id), dest);

        // 안 그러면 claude 가 이어하자마자 보관 기간이 지났다며 지운다.
        Assert.True(File.GetLastWriteTime(CopyIn(dest, id)) > DateTime.Now.AddDays(-1));
    }

    // ── 목록 ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_conversation_another_program_holds_open_for_writing_is_listed_and_copied()
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a"), b = Chats.Account("b");
        string id = Chats.NewId(), file = Chats.Write(a.ConfigDir, id, Chats.Folder, Chats.User("x"));
        using FileStream writer = new(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);

        Sessions.ImportInto(Assert.Single(Sessions.ListForProfile(a, false)), b);

        Assert.Equal(Chats.User("x"), File.ReadAllText(CopyIn(b, id)));
    }

    [Fact]
    public void A_copy_that_cannot_be_read_does_not_hide_the_other_copy()
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a");
        string id = Chats.NewId(), own = Chats.Write(a.ConfigDir, id, Chats.Folder, Chats.User("x"));
        string home = Chats.Write(AppPaths.ClaudeHome, id, Chats.Folder, Chats.User("x"));
        File.SetLastWriteTime(own, DateTime.Now.AddHours(-1));
        using FileStream locked = new(home, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal(own, Assert.Single(Sessions.ListForProfile(a, true)).FilePath);
    }

    [Theory]
    [InlineData(@"cut \ud83c", "cut \ufffd")]
    [InlineData(@"\ude00 cut", "\ufffd cut")]
    [InlineData(@"whole \ud83c\udf89", "whole \U0001F389")]
    [InlineData(@"C:\\ud83c \ud83c", "C:\\ud83c \ufffd")]
    public void Half_an_emoji_does_not_hide_the_conversation(string json, string shown)
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a");
        string file = Chats.Write(a.ConfigDir, Chats.NewId(), Chats.Folder, Chats.User(json));

        Assert.Equal(shown, Assert.Single(Sessions.ListForProfile(a, false)).Preview);
        Assert.NotNull(SessionSearch.FindSnippet(file, [shown.Split(' ').First(w => char.IsAsciiLetter(w[0]))], default));
    }

    [Fact]
    public async Task Half_an_emoji_does_not_stop_the_content_search()
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        Profile a = store.SignedIn("a");
        Chats.Write(a.ConfigDir, Chats.NewId(), Chats.Folder, Chats.User("first"), Chats.User(@"needle \ud83c"));
        string second = Chats.Write(a.ConfigDir, Chats.NewId(), Chats.Folder, Chats.User("second"), Chats.User("needle here"));
        File.SetLastWriteTime(second, DateTime.Now.AddDays(-1));
        SessionBrowserViewModel vm = new(store, Sessions, null!, null!);
        await Chats.Until(() => !vm.IsBusy);

        vm.SearchText = "needle";
        await Chats.Until(() => !vm.IsSearchingContent);

        Assert.Equal(2, vm.Sessions.Count);
    }

    [Theory]
    [InlineData("C--denied")]      // 프로젝트 폴더
    [InlineData(@"C--one\memory")] // 그 안의 폴더
    public void One_folder_that_cannot_be_opened_does_not_hide_the_others(string denied)
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a");
        foreach (string folder in (string[])["C--one", "C--two", "C--zed"]) Chats.Write(a.ConfigDir, Chats.NewId(), folder, Chats.User("x"));
        DirectoryInfo blocked = Directory.CreateDirectory(Path.Combine(a.ConfigDir, "projects", denied));
        FileSystemAccessRule rule = new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = blocked.GetAccessControl();
        acl.AddAccessRule(rule);
        blocked.SetAccessControl(acl);
        try
        {
            Assert.Equal(3, Sessions.ListForProfile(a, false).Count);
            Assert.Equal(3, SessionRetention.Measure([a]).Sessions);
        }
        finally
        {
            acl.RemoveAccessRule(rule);
            blocked.SetAccessControl(acl);
        }
    }

    // ── 이어할 폴더 ───────────────────────────────────────────────────────────────

    private static async Task<(string? Cwd, string? Folder, ScriptedDialogs Dialogs)> Resolve(SessionEntry entry, ProfileStore? store = null, Action<ScriptedDialogs>? script = null)
    {
        var (service, dialogs) = ScriptedDialogs.Create();
        script?.Invoke(dialogs);
        LaunchService launch = new(store ?? new ProfileStore(), Sessions, service, null!, null!);
        var resolve = typeof(LaunchService).GetMethod("ResolveTargetFolderAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var result = await (Task<(string Cwd, string ProjectFolder)?>)resolve.Invoke(launch, [entry])!;
        return (result?.Cwd, result?.ProjectFolder, dialogs);
    }

    [Theory]
    [InlineData(true)]  // 새 폴더에서 이어 적은 뒤
    [InlineData(false)] // 옮기기만 한 뒤: 그때 고른 폴더를 최근 폴더에서 알아본다
    public async Task A_conversation_moved_to_another_folder_does_not_ask_for_it_again(bool continued)
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a"), b = Chats.Account("b");
        string here = Path.Combine(h.Root, "here"), target = ProjectFolderEncoder.Encode(here);
        Directory.CreateDirectory(here);
        SessionEntry entry = Chats.InFolder(a, Path.Combine(h.Root, "other-pc"));
        Sessions.ImportInto(entry, b, target);
        if (continued) File.AppendAllText(CopyIn(b, entry.SessionId, target), Chats.User("more", here) + Chats.User("in a subfolder", Path.Combine(here, "src")));
        ProfileStore store = new();
        if (!continued) store.Data.RecentWorkingDirs = [here];

        SessionEntry moved = Assert.Single(Sessions.ListForProfile(b, false));
        if (continued) Assert.Equal(here, moved.Cwd);
        var (cwd, folder, dialogs) = await Resolve(moved, store);

        Assert.Equal((here, target), (cwd, folder));
        Assert.Empty(dialogs.Calls);
    }

    [Theory]
    [InlineData(@"\\localhost\{0}")]
    [InlineData("//localhost/{0}")]
    [InlineData(@"\\?\{1}")]
    public async Task A_network_folder_named_by_someone_elses_file_is_not_looked_for(string pattern)
    {
        using var h = new FakeHome();
        string real = Path.Combine(h.Root, "shared");
        Directory.CreateDirectory(real);
        string cwd = string.Format(pattern, $"{real[0]}${real[2..]}", real), id = Chats.NewId();
        SessionEntry Named(bool bundle, string folder) => new() { SessionId = id, ProjectFolder = folder, Cwd = cwd, FilePath = "x", ProfileId = "", ProfileName = "?", IsFromBundle = bundle };

        var fromBundle = await Resolve(Named(true, ProjectFolderEncoder.Encode(cwd)));
        var movedFromBundle = await Resolve(Named(false, "C--elsewhere")); // 다른 폴더로 가져온 뒤에도 앞부분에는 그 경로가 남아 있다

        Assert.All([fromBundle, movedFromBundle], r => { Assert.Null(r.Cwd); Assert.Single(r.Dialogs.Calls); });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancelled_unpacking_is_not_taken_for_the_real_folder(bool cancel)
    {
        using var h = new FakeHome();
        string bundled = Path.Combine(h.Root, "bundled"), parent = Path.Combine(h.Root, "work"), cwd = Path.Combine(parent, "shop");
        Directory.CreateDirectory(bundled);
        Directory.CreateDirectory(parent);
        for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(bundled, $"f{i}.txt"), "x");
        SessionEntry entry = new() { SessionId = Chats.NewId(), ProjectFolder = ProjectFolderEncoder.Encode(cwd), Cwd = cwd, FilePath = "", ProfileId = "", ProfileName = "a", BundleWorkdirPath = bundled, IsFromBundle = true };

        var first = await Resolve(entry, script: d => (d.Confirm, d.Folder, d.CancelProgress) = (true, parent, cancel));
        Assert.Equal(!cancel, first.Cwd is not null);
        if (cancel) Assert.Empty(Directory.GetFileSystemEntries(parent));

        var again = await Resolve(entry, script: d => (d.Confirm, d.Folder) = (true, parent));
        Assert.Equal(cwd, again.Cwd);
        Assert.Equal(5, Directory.GetFiles(cwd).Length);
    }

    // ── 보관 기간 ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("locked")]
    [InlineData("undone")] // 되돌릴 때 지워져 있던 계정(삭제 → 되돌리기)
    public void Going_back_to_the_default_is_retried_where_it_did_not_work(string how)
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a");
        string settings = Path.Combine(a.ConfigDir, "settings.json"), away = a.ConfigDir + "-deleted";
        AppData data = new() { Profiles = [a] };
        SessionRetention.Change(data, 90);
        Assert.Empty(SessionRetention.Apply([a], data));

        SessionRetention.Change(data, null);
        if (how == "locked")
        {
            using FileStream held = new(settings, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal([a.ConfigDir], SessionRetention.Apply([a], data));
        }
        else
        {
            Directory.Move(a.ConfigDir, away);
            SessionRetention.Apply([], data);
            Directory.Move(away, a.ConfigDir);
        }
        Assert.True(SessionRetention.Ensure(a.ConfigDir, data)); // 다음 실행 직전에 맞추는 길
        Assert.Equal(SessionRetention.ClaudeDefaultDays, SessionRetention.EffectiveDays(a.ConfigDir));

        // 걷어 낸 뒤에 사용자가 직접 적은 같은 값은 사용자의 것이다.
        File.WriteAllText(settings, """{"cleanupPeriodDays":90}""");
        SessionRetention.Ensure(a.ConfigDir, data);
        Assert.Equal(90, SessionRetention.EffectiveDays(a.ConfigDir));
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{ // mine\n \"model\": \"opus\" }", true)]
    [InlineData("{ \"model\": \"opus\" \"theme\": \"dark\" }", false)]
    [InlineData("readonly", false)]
    public void An_account_whose_settings_cannot_be_written_is_reported(string text, bool applied)
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a");
        string settings = Path.Combine(a.ConfigDir, "settings.json");
        File.WriteAllText(settings, text == "readonly" ? "{}" : text);
        if (text == "readonly") File.SetAttributes(settings, FileAttributes.ReadOnly);
        AppData data = new() { Profiles = [a] };
        SessionRetention.Change(data, 365);
        try
        {
            Assert.Equal(applied, SessionRetention.Apply([a], data).Count == 0);
            Assert.Equal(applied, SessionRetention.EffectiveDays(a.ConfigDir) == 365);
        }
        finally { File.SetAttributes(settings, FileAttributes.Normal); }
    }

    [Theory]
    [InlineData(3650)]
    [InlineData(99999999)]
    [InlineData(int.MaxValue)]
    public void A_huge_retention_value_still_shows_the_row(int days)
    {
        SessionItemViewModel row = new() { Entry = new() { SessionId = Chats.NewId(), ProjectFolder = "p", Cwd = "", FilePath = "x", ProfileId = "a", ProfileName = "a", LastModified = DateTime.Now }, RetentionDays = days };

        Assert.False(row.IsExpiringSoon);
        Assert.Contains(row.Entry.LastModified.ToString("g"), row.WhenTip);
    }

    // ── 대화 기록 창 ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(90, 90, true)]
    [InlineData(null, 200, true)]
    [InlineData(null, 365, false)]
    [InlineData(null, null, true)]
    public async Task The_hint_tells_the_period_that_really_applies(int? chosen, int? written, bool shown)
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        Profile a = store.SignedIn("a");
        store.Data.SessionRetentionDays = chosen;
        if (written is not null) File.WriteAllText(Path.Combine(a.ConfigDir, "settings.json"), $"{{\"cleanupPeriodDays\": {written}}}");
        Chats.Write(a.ConfigDir, Chats.NewId(), Chats.Folder, Chats.User("x"));
        SessionBrowserViewModel vm = new(store, Sessions, null!, null!);
        await Chats.Until(() => !vm.IsBusy);

        Assert.Equal(shown, vm.ShowRetentionHint);
        Assert.Equal(L.Tr("SessRetentionHint", Assert.Single(vm.Sessions).RetentionDays!), vm.RetentionHint);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Buttons_that_can_do_nothing_without_an_account_are_off(bool hasAccount)
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        if (hasAccount) store.SignedIn("a");
        Profile other = Chats.Account("other");
        string id = Chats.NewId(), bundle = Path.Combine(h.Root, "x.claudesession");
        SessionBundle.Export([Chats.Entry(Chats.Write(other.ConfigDir, id, Chats.Folder, Chats.User("x")), id)], bundle, null, false);
        var (service, dialogs) = ScriptedDialogs.Create();
        dialogs.File = bundle;
        SessionBrowserViewModel vm = new(store, Sessions, service, null!);

        await vm.ImportFromFileCommand.ExecuteAsync(null);

        Assert.Single(vm.Sessions);
        Assert.Equal(hasAccount, vm.ResumeCommand.CanExecute(null));
        Assert.Equal(hasAccount, vm.BackToAccountCommand.CanExecute(null));
        vm.ClosedCommand.Execute(null);
    }

    [Theory]
    [InlineData("backup")]
    [InlineData("file")]
    public async Task A_leftover_search_does_not_make_a_full_list_look_empty(string what)
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        Profile a = store.SignedIn("a");
        string id = Chats.NewId(), file = Chats.Write(a.ConfigDir, id, Chats.Folder, Chats.User("x")), bundle = Path.Combine(h.Root, "x.claudesession");
        SessionBundle.Export([Chats.Entry(file, id)], bundle, null, false);
        Directory.CreateDirectory(Path.Combine(AppPaths.BackupsDir, "sessions"));
        File.Copy(file, Path.Combine(AppPaths.BackupsDir, "sessions", id + "-20260101-000000.jsonl"));
        var (service, dialogs) = ScriptedDialogs.Create();
        dialogs.File = bundle;
        SessionBrowserViewModel vm = new(store, Sessions, service, null!);
        await Chats.Until(() => !vm.IsBusy);
        vm.SearchText = "coupon";

        await (what == "file" ? vm.ImportFromFileCommand : vm.ShowBackupsCommand).ExecuteAsync(null);

        Assert.True(vm.IsFileSource);
        Assert.DoesNotContain(dialogs.Calls, c => c.StartsWith("ShowInfo"));
        vm.ClosedCommand.Execute(null);
    }

    [Fact]
    public async Task Backups_that_cannot_be_read_are_not_called_missing()
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        Profile a = store.SignedIn("a");
        Chats.Write(a.ConfigDir, Chats.NewId(), Chats.Folder, Chats.User("x"));
        DirectoryInfo backups = Directory.CreateDirectory(Path.Combine(AppPaths.BackupsDir, "sessions"));
        FileSystemAccessRule rule = new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = backups.GetAccessControl();
        acl.AddAccessRule(rule);
        backups.SetAccessControl(acl);
        try
        {
            var (service, dialogs) = ScriptedDialogs.Create();
            SessionBrowserViewModel vm = new(store, Sessions, service, null!);
            await Chats.Until(() => !vm.IsBusy);

            await vm.ShowBackupsCommand.ExecuteAsync(null);

            Assert.StartsWith("ShowError", Assert.Single(dialogs.Calls));
            Assert.Single(vm.Sessions);
            Assert.False(vm.IsFileSource || vm.IsBusy);
        }
        finally
        {
            acl.RemoveAccessRule(rule);
            backups.SetAccessControl(acl);
        }
    }

    [Fact]
    public async Task The_suggested_file_name_is_the_account_the_conversations_came_from()
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        Profile a = store.SignedIn("first");
        store.SignedIn("second");
        Chats.Write(a.ConfigDir, Chats.NewId(), Chats.Folder, Chats.User("x"));
        var (service, dialogs) = ScriptedDialogs.Create();
        SessionBrowserViewModel vm = new(store, Sessions, service, null!);
        await Chats.Until(() => !vm.IsBusy);

        Task export = vm.ExportAllCommand.ExecuteAsync(null);
        vm.SelectedSource = vm.SourceAccounts[1]; // 폴더 크기를 재는 사이에 다른 계정을 골랐다
        await export;

        Assert.StartsWith("first-1sessions-", dialogs.SuggestedName);
    }
}

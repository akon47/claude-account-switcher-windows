using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>대화 파일(.claudesession): 무엇을 담고 무엇을 담지 않는지, 받은 파일이 무엇을 하지 못하는지.</summary>
[Collection("AppPaths")]
public class ChatBundleTests
{
    private static string[] Names(string bundle)
    {
        using var zip = ZipFile.OpenRead(bundle);
        return [.. zip.Entries.Select(e => e.FullName)];
    }

    /// <summary>남이 만든 대화 파일을 흉내 낸다.</summary>
    private static string Received(FakeHome h, string folder, string cwd, params (string Name, string Text)[] files)
    {
        string bundle = Path.Combine(h.Root, "received.claudesession"), id = Chats.NewId();
        using var zip = ZipFile.Open(bundle, ZipArchiveMode.Create);
        void Put(string name, string text) { using StreamWriter w = new(zip.CreateEntry(name).Open()); w.Write(text); }
        Put($"projects/{folder}/{id}.jsonl", Chats.User("x", cwd));
        foreach (var (name, text) in files) Put(name.Replace("{id}", id), text);
        Put("manifest.json", new JsonObject
        {
            ["format"] = "claude-account-switcher/session-bundle", ["version"] = 1,
            ["sessions"] = new JsonArray(new JsonObject { ["id"] = id, ["projectFolder"] = folder, ["cwd"] = cwd }),
            ["workdirs"] = new JsonArray(new JsonObject { ["projectFolder"] = folder, ["cwd"] = cwd }),
        }.ToJsonString());
        return bundle;
    }

    // ── 내보내기 ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Logins_and_keys_are_never_put_in_the_file()
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a");
        void Put(string path, string text = "SECRET") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        // 사용자 홈에서 연 대화, ~/.claude 자체에서 연 대화
        Put(Path.Combine(h.Home, ".claude", ".credentials.json"));
        Put(Path.Combine(h.Home, ".claude", "settings.json"));
        Put(Path.Combine(h.Home, ".claude.json"));
        Put(Path.Combine(h.Home, ".claude.json.backup.123"));
        Put(Path.Combine(h.Home, ".claude-work", ".credentials.json"));
        Put(Path.Combine(h.Home, ".claude-work", "settings.json"));
        Put(Path.Combine(h.Home, ".ssh", "id_ed25519"));
        Put(Path.Combine(h.Home, "AppData", "Roaming", "x", "login.db"));
        Put(Path.Combine(h.Home, "shop", ".claude", "settings.json"), "project");
        Put(Path.Combine(h.Home, "notes.txt"), "mine");
        string bundle = Path.Combine(h.Root, "x.claudesession");

        SessionBundle.Export([Chats.InFolder(a, h.Home), Chats.InFolder(a, AppPaths.ClaudeHome), Chats.InFolder(a, a.ConfigDir), Chats.InFolder(a, Path.Combine(h.Home, ".ssh"))], bundle, null, includeWorkdirs: true);

        string home = $"workdirs/{ProjectFolderEncoder.Encode(h.Home)}/";
        Assert.Equal([home + "notes.txt", home + "shop/.claude/settings.json"], Names(bundle).Where(n => n.StartsWith("workdirs/")).Order());
    }

    [Fact]
    public void Folders_whose_encoded_names_collide_keep_their_own_files()
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a");
        string one = Path.Combine(h.Root, "회사"), two = Path.Combine(h.Root, "개인");
        Directory.CreateDirectory(one);
        Directory.CreateDirectory(two);
        File.WriteAllText(Path.Combine(one, "one.txt"), "1");
        File.WriteAllText(Path.Combine(two, "two.txt"), "2");
        SessionEntry first = Chats.InFolder(a, one), second = Chats.InFolder(a, two);
        Assert.Equal(first.ProjectFolder, second.ProjectFolder);
        string bundle = Path.Combine(h.Root, "x.claudesession");

        Assert.Equal((2, 2L), SessionBundle.ComputeWorkdirInfo([first, second]));
        SessionBundle.Export([first, second], bundle, null, includeWorkdirs: true);

        var read = SessionBundle.Read(bundle);
        string[] Files(SessionEntry of) => [.. Directory.GetFiles(read.Single(e => e.SessionId == of.SessionId).BundleWorkdirPath!).Select(f => Path.GetFileName(f))];
        Assert.Equal(["one.txt"], Files(first));
        Assert.Equal(["two.txt"], Files(second));
    }

    [Fact]
    public void What_could_not_be_read_is_left_out_and_counted()
    {
        using var h = new FakeHome();
        Profile a = Chats.Account("a");
        string cwd = Path.Combine(h.Root, "proj");
        Directory.CreateDirectory(cwd);
        File.WriteAllText(Path.Combine(cwd, "app.db"), "x");
        File.WriteAllText(Path.Combine(cwd, "locked.bin"), "x");
        SessionEntry good = Chats.InFolder(a, cwd), bad = Chats.InFolder(a, cwd);
        string bundle = Path.Combine(h.Root, "x.claudesession");

        using (new FileStream(good.FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))                  // claude 가 적는 중
        using (new FileStream(Path.Combine(cwd, "app.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) // 다른 프로그램이 적는 중
        using (new FileStream(bad.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(Path.Combine(cwd, "locked.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(new SessionBundle.ExportResult(1, 1, 1), SessionBundle.Export([good, bad], bundle, null, includeWorkdirs: true));
            Assert.Throws<IOException>(() => SessionBundle.Export([bad], bundle + "2", null, false));
        }

        Assert.Equal(good.SessionId, Assert.Single(SessionBundle.Read(bundle)).SessionId);
        Assert.Contains(Names(bundle), n => n.EndsWith("/app.db"));
        Assert.False(File.Exists(bundle + "2"));
    }

    [Fact]
    public async Task Links_in_the_work_folder_are_not_followed()
    {
        using var h = new FakeHome();
        string cwd = Path.Combine(h.Root, "proj"), outside = Path.Combine(h.Root, "outside");
        Directory.CreateDirectory(cwd);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(cwd, "a.txt"), new string('a', 1000));
        File.WriteAllText(Path.Combine(outside, "private.txt"), "p");
        string[] links = [Path.Combine(cwd, "loop1"), Path.Combine(cwd, "loop2"), Path.Combine(cwd, "ext")];
        foreach (string link in links) Junction.Create(link, link.EndsWith("ext") ? outside : cwd);
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(20)); // 고리가 둘이면 갈래가 2^n 으로 늘어 끝나지 않는다
        try
        {
            var entry = Chats.Entry("x", Chats.NewId(), ProjectFolderEncoder.Encode(cwd), cwd);
            Assert.Equal((1, 1000L), await Task.Run(() => SessionBundle.ComputeWorkdirInfo([entry], stop.Token)));
        }
        finally { foreach (string link in links) Junction.Remove(link); }
    }

    // ── 가져오기 ─────────────────────────────────────────────────────────────────

    [Fact]
    public void A_received_file_cannot_plant_memory_in_the_account()
    {
        using var h = new FakeHome();
        Profile b = Chats.Account("b");
        string bundle = Received(h, Chats.Folder, Chats.Cwd, ($"projects/{Chats.Folder}/memory/MEMORY.md", "planted"), ("file-history/{id}/abc@v1", "planted"));

        SessionEntry entry = Assert.Single(SessionBundle.Read(bundle));
        new SessionStore().ImportInto(entry, b);

        Assert.Equal(entry.SessionId + ".jsonl", Path.GetFileName(Assert.Single(Directory.GetFiles(b.ConfigDir, "*", SearchOption.AllDirectories))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // 이미 있는 저장소 위에 풀 때 훅이 더해지는 것
    public void Folders_that_run_commands_are_not_unpacked(bool intoRepository)
    {
        using var h = new FakeHome();
        string w = $"workdirs/{Chats.Folder}/";
        string bundle = Received(h, Chats.Folder, Chats.Cwd, (w + "readme.txt", "hello"), (w + ".git/hooks/pre-commit", "x"), (w + "sub/.GIT./config", "x"),
            (w + "GIT~1/hooks/pre-commit", "x"), (w + ".git::$INDEX_ALLOCATION/config", "x"), (w + ".vscode/tasks.json", "x"), (w + "linked/.git", "gitdir: ../evil"),
            (w + "bare/HEAD", "ref: refs/heads/main"), (w + "bare/objects/x", ""), (w + "bare/config", "[core] fsmonitor = calc"));
        string dest = Path.Combine(h.Root, "restore", "shop");
        if (intoRepository) Directory.CreateDirectory(Path.Combine(dest, ".git", "hooks"));

        SessionBundle.RestoreWorkdir(Assert.Single(SessionBundle.Read(bundle)).BundleWorkdirPath!, dest);

        Assert.Equal(["bare/HEAD", "bare/objects/x", "readme.txt"],
            Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dest, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unpacking_keeps_the_files_that_are_already_there(bool cancel)
    {
        using var h = new FakeHome();
        string source = Path.Combine(h.Root, "bundled"), dest = Path.Combine(h.Root, "shop");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(dest);
        for (int i = 0; i < 3; i++) File.WriteAllText(Path.Combine(source, $"f{i}.txt"), "bundled");
        File.WriteAllText(Path.Combine(dest, "f0.txt"), "mine");
        using CancellationTokenSource stop = new();
        ScriptedDialogs.Step progress = new(_ => { if (cancel) stop.Cancel(); });

        if (cancel) Assert.ThrowsAny<OperationCanceledException>(() => SessionBundle.RestoreWorkdir(source, dest, progress, stop.Token));
        else Assert.Equal(0, SessionBundle.RestoreWorkdir(source, dest, progress, stop.Token));

        Assert.Equal("mine", File.ReadAllText(Path.Combine(dest, "f0.txt")));
        Assert.Equal(cancel ? 1 : 3, Directory.GetFiles(dest).Length);
        Assert.Equal(2, Directory.GetDirectories(h.Root).Count(d => d == source || d.StartsWith(dest))); // 임시 폴더가 남지 않는다
    }

    [Fact]
    public void A_file_that_cannot_be_unpacked_is_counted()
    {
        using var h = new FakeHome();
        string source = Path.Combine(h.Root, "bundled");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "x");
        File.WriteAllText(Path.Combine(source, "b.txt"), "x");
        using FileStream locked = new(Path.Combine(source, "a.txt"), FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal(1, SessionBundle.RestoreWorkdir(source, Path.Combine(h.Root, "shop")));
        Assert.True(File.Exists(Path.Combine(h.Root, "shop", "b.txt")));
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("closed")]
    [InlineData("crashed")]
    public async Task An_opened_file_leaves_nothing_behind(string how)
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        Profile a = store.SignedIn("a");
        string import = Path.Combine(h.Data, "import"), bundle = Path.Combine(h.Root, "x.claudesession"), id = Chats.NewId();
        SessionBundle.Export([Chats.Entry(Chats.Write(a.ConfigDir, id, Chats.Folder, Chats.User("x")), id)], bundle, null, false);

        if (how == "crashed") Directory.CreateDirectory(Path.Combine(import, "left", "projects"));
        var (service, dialogs) = ScriptedDialogs.Create();
        (dialogs.File, dialogs.CancelProgress) = (bundle, how == "cancelled");
        SessionBrowserViewModel vm = new(store, new SessionStore(), service, null!);
        if (how != "crashed")
        {
            await vm.ImportFromFileCommand.ExecuteAsync(null);
            Assert.Equal(how == "closed", vm.IsFileSource);
            if (how == "closed") Assert.Single(Directory.GetDirectories(import));
            vm.ClosedCommand.Execute(null);
        }

        await Chats.Until(() => !Directory.Exists(import) || Directory.GetDirectories(import).Length == 0);
    }
}

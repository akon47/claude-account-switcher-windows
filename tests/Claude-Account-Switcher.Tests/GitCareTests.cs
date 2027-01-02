using System.Diagnostics;
using System.IO;
using System.Text;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Git;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>잃으면 되찾을 수 없는 것들: 하던 합치기 · 브랜치에 없는 커밋 · 고르지 않은 변경. 남의 설정이 어떻든 지켜야 한다.</summary>
[Collection("AppPaths")]
public sealed class GitCareTests
{
    private static Task With(Func<TabRig, GitRig, WorkPanelViewModel, Task> act) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        using GitRig git = new();
        await act(rig, git, rig.Main.Panel);
    });

    private static async Task<WorkTaskRow> TaskRowAsync(TabRig rig, GitRig git, WorkPanelViewModel panel, string branch)
    {
        rig.Chat(git.Work);
        panel.Page = WorkPage.Tasks;
        panel.IsOpen = true;
        await panel.RefreshAsync();
        return panel.Tasks.Rows.Single(r => r.Worktree?.Branch == branch || r.Worktree is { IsMain: false });
    }

    [Fact]
    public Task A_merge_the_user_is_in_the_middle_of_is_left_alone() => With(async (rig, git, panel) =>
    {
        var main = await git.Open();
        var tree = await main.AddWorktreeAsync("task");
        git.Git("-C", tree.Folder, "commit", "--allow-empty", "-m", "work");
        git.Git("switch", "-c", "other");
        git.Write("a.txt", "other\n");
        git.Git("commit", "-am", "other");
        git.Git("switch", "main");
        git.Write("a.txt", "ours\n");
        git.Git("commit", "-am", "ours");
        Assert.ThrowsAny<Exception>(() => git.Git("merge", "other"));
        git.Write("a.txt", "resolved by hand\n");
        git.Git("add", "-A");

        await Assert.ThrowsAsync<GitException>(() => main.MergeAsync("task"));
        Assert.Equal("resolved by hand\n", git.Read("a.txt"));
        Assert.True(await main.IsMergingAsync());

        await panel.Tasks.MergeCommand.ExecuteAsync(await TaskRowAsync(rig, git, panel, "task"));
        Assert.StartsWith("INFO", Assert.Single(rig.Script.Asked)); // 묻지도 않고 까닭을 말한다
        Assert.Equal("resolved by hand\n", git.Read("a.txt"));
    });

    [Fact]
    public async Task A_branch_is_merged_even_when_a_tag_has_its_name()
    {
        using GitRig rig = new();
        rig.Git("tag", "v2");
        rig.Git("switch", "-c", "v2");
        rig.Write("new.txt", "x\n");
        rig.Git("add", "-A");
        rig.Git("commit", "-m", "work");
        rig.Git("switch", "main");
        var r = await rig.Open();
        Assert.Contains("v2", await r.BranchesAsync());
        await r.MergeAsync("v2");
        Assert.True(File.Exists(Path.Combine(rig.Work, "new.txt")));
        await r.SwitchAsync("v2");
        Assert.Equal("v2", (await r.StatusAsync()).Branch);
    }

    [Fact]
    public Task A_folder_whose_commits_are_on_no_branch_is_not_deleted() => With(async (rig, git, panel) =>
    {
        var tree = await (await git.Open()).AddWorktreeAsync("task");
        git.Git("-C", tree.Folder, "checkout", "-q", "--detach");
        git.Git("-C", tree.Folder, "commit", "--allow-empty", "-m", "loose");
        var row = await TaskRowAsync(rig, git, panel, "task");
        await panel.Tasks.RemoveCommand.ExecuteAsync(row);
        Assert.True(Directory.Exists(tree.Folder));
        Assert.StartsWith("INFO", Assert.Single(rig.Script.Asked));

        git.Git("-C", tree.Folder, "switch", "-q", "-c", "kept");
        await panel.Tasks.RemoveCommand.ExecuteAsync(row);
        Assert.False(Directory.Exists(tree.Folder));
        Assert.Contains("kept", git.Git("branch")); // 합쳐지지 않은 브랜치는 남는다
    });

    /// <summary>같은 블록이 되풀이되는 파일에서 덩어리 하나만 넣거나 되돌려도 고른 그 자리에 적용된다.</summary>
    [Fact]
    public async Task A_hunk_lands_where_it_was_shown()
    {
        using GitRig rig = new();
        const string block = "{\n  a\n  b\n  c\n  d\n  e\n  f\n},\n", head = "top\n", middle = "1\n2\n3\n4\n5\n6\n7\n8\n";
        string added = string.Concat(Enumerable.Range(1, 16).Select(i => $"new {i}\n"));
        string All(params int[] changed) => string.Concat(Enumerable.Range(0, 8).Select(i => changed.Contains(i) ? block.Replace("  c\n", "  c\n  NEW\n") : block));
        rig.Write("j.txt", head + middle + All());
        rig.Git("add", "-A");
        rig.Git("commit", "-m", "j");
        var r = await rig.Open();
        rig.Write("j.txt", head + added + middle + All(1, 4));
        async Task<FileDiff> Diff(bool staged) => await r.DiffAsync((await r.StatusAsync()).Changes.Single(c => c.Staged == staged));

        await r.ApplyAsync((await Diff(false)).Patch(2, false), toIndex: true, reverse: false);
        Assert.Equal(head + middle + All(4), rig.Git("show", ":j.txt"));
        rig.Git("reset", "-q");
        await r.ApplyAsync((await Diff(false)).Patch(2, true), toIndex: false, reverse: true);
        Assert.Equal(head + added + middle + All(1), rig.Read("j.txt"));
        await r.StageAllAsync();
        await r.ApplyAsync((await Diff(true)).Patch(1, true), toIndex: true, reverse: true);
        Assert.Equal(head + added + middle + All(), rig.Git("show", ":j.txt"));
    }

    [Fact]
    public async Task Hunks_work_when_one_side_is_empty()
    {
        using GitRig rig = new();
        rig.Write("empty.txt", "");
        rig.Git("add", "-A");
        rig.Git("commit", "-m", "e");
        var r = await rig.Open();
        rig.Write("empty.txt", "1\n2\n");
        var change = (await r.StatusAsync()).Changes.Single();
        await r.ApplyAsync((await r.DiffAsync(change)).Patch(0, false), toIndex: true, reverse: false);
        Assert.Equal("1\n2\n", rig.Git("show", ":empty.txt"));
        rig.Git("commit", "-m", "two");
        rig.Write("empty.txt", "");
        change = (await r.StatusAsync()).Changes.Single();
        await r.ApplyAsync((await r.DiffAsync(change)).Patch(0, true), toIndex: false, reverse: true);
        Assert.Equal("1\n2\n", rig.Read("empty.txt"));
    }

    [Theory]
    [InlineData("diff.noprefix", "true")]
    [InlineData("diff.context", "0")]
    [InlineData("diff.srcPrefix", "x/y/")]
    [InlineData("diff.mnemonicPrefix", "true")]
    [InlineData("apply.ignoreWhitespace", "change")]
    public async Task Hunks_do_not_depend_on_the_users_settings(string key, string value)
    {
        using GitRig rig = new();
        rig.Write("dir/a.txt", rig.Read("a.txt"));
        rig.Git("add", "-A");
        rig.Git("commit", "-m", "dir");
        rig.Git("config", key, value);
        string before = rig.Read("dir/a.txt"), after = before.Replace("line 10\n", "line ten\n");
        rig.Write("dir/a.txt", after);
        var r = await rig.Open();
        await r.ApplyAsync((await r.DiffAsync((await r.StatusAsync()).Changes.Single())).Patch(0, false), toIndex: true, reverse: false);
        Assert.Equal(after, rig.Git("show", ":dir/a.txt"));
        rig.Git("reset", "-q");
        await r.ApplyAsync((await r.DiffAsync((await r.StatusAsync()).Changes.Single())).Patch(0, true), toIndex: false, reverse: true);
        Assert.Equal(before, rig.Read("dir/a.txt"));
    }

    [Fact]
    public Task A_hunk_is_not_applied_once_the_file_has_moved_on() => With(async (rig, git, panel) =>
    {
        git.Write("a.txt", git.Read("a.txt").Replace("line 3\n", "line three\n"));
        rig.Chat(git.Work);
        await panel.RefreshAsync();
        var hunk = panel.Changes.Lines.First(l => l.Kind == DiffLineKind.Hunk);
        string now = "claude was here\n" + git.Read("a.txt");
        git.Write("a.txt", now);
        await panel.Changes.DiscardHunkCommand.ExecuteAsync(hunk);
        Assert.Equal(now, git.Read("a.txt"));
        Assert.Equal(2, rig.Script.Asked.Count); // 물음과 까닭
    });

    /// <summary>탭을 바꾼 직후, 아직 앞 탭의 것이 보이는 동안 누른 일.</summary>
    [Fact]
    public Task Buttons_act_on_what_is_shown() => With(async (rig, git, panel) =>
    {
        string plain = rig.Dir("plain");
        rig.Chat(plain);
        await panel.RefreshAsync();
        Assert.True(panel.Changes.CanCreate);
        Directory.CreateDirectory(Path.Combine(git.Work, "sub"));
        panel.Changes.LookAt(null, Path.Combine(git.Work, "sub"));
        await panel.Changes.CreateRepositoryCommand.ExecuteAsync(null);
        Assert.True(Directory.Exists(Path.Combine(plain, ".git")));
        Assert.False(Directory.Exists(Path.Combine(git.Work, "sub", ".git")));
    });

    [Fact]
    public Task Thousands_of_files_do_not_freeze_the_window() => With(async (rig, git, panel) =>
    {
        for (int i = 0; i < 5000; i++) File.WriteAllText(Path.Combine(git.Work, $"f{i}.txt"), "x");
        rig.Chat(git.Work);
        var longest = TimeSpan.Zero;
        long last = Stopwatch.GetTimestamp();
        System.Windows.Threading.DispatcherTimer timer = new(System.Windows.Threading.DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            var gap = Stopwatch.GetElapsedTime(last);
            if (gap > longest) longest = gap;
            last = Stopwatch.GetTimestamp();
        };
        timer.Start();
        await panel.RefreshAsync();
        Assert.Equal(5000, panel.Changes.Files.Count);
        await Task.Delay(50);
        timer.Stop();
        Assert.True(longest < TimeSpan.FromSeconds(1.5), $"{longest}"); // 하나씩 더하던 때는 4초
    });

    [Fact]
    public async Task Other_repositories_inside_are_left_out()
    {
        using GitRig rig = new();
        string inner = Directory.CreateDirectory(Path.Combine(rig.Work, "inner")).FullName;
        rig.Git("-C", inner, "init", "-q");
        rig.Git("-C", inner, "commit", "--allow-empty", "-m", "in");
        rig.Write("옛 이름.txt", "x\n");
        File.Delete(Path.Combine(rig.Work, "a.txt"));
        var r = await rig.Open();
        Assert.Equal(["a.txt", "옛 이름.txt"], (await r.StatusAsync()).Changes.Select(c => c.Path).Order(StringComparer.Ordinal));
        await r.StageAllAsync();
        await r.CommitAsync("all");
        Assert.Equal("옛 이름.txt", rig.Git("-c", "core.quotepath=false", "ls-files").Trim());
        await r.StageAllAsync(); // 넣을 것이 없어도 된다
    }

    [Fact]
    public async Task Files_staged_before_the_first_commit_can_be_taken_out_after_an_edit()
    {
        using GitRig rig = new(commit: false);
        rig.Write("a.txt", "1\n");
        rig.Git("add", "-A");
        rig.Write("a.txt", "2\n");
        var r = await rig.Open();
        await r.UnstageAsync((await r.StatusAsync()).Changes.First(c => c.Staged), hasCommits: false);
        Assert.Equal(GitChangeKind.Untracked, Assert.Single((await r.StatusAsync()).Changes).Kind);
        Assert.Equal("2\n", rig.Read("a.txt"));
    }

    [Fact]
    public async Task A_commit_does_not_wait_for_what_its_hook_left_running()
    {
        using GitRig rig = new();
        rig.Write(".git/hooks/post-commit", "#!/bin/sh\nsleep 12 &\n");
        rig.Write("a.txt", "x\n");
        var r = await rig.Open();
        await r.StageAllAsync();
        var took = Stopwatch.StartNew();
        await r.CommitAsync("hooked");
        Assert.True(took.Elapsed < TimeSpan.FromSeconds(9), $"{took.Elapsed}");
        Assert.Equal("hooked", (await r.LogAsync(1)).Single().Subject);
        await Task.Delay(Math.Max(0, 13_000 - (int)took.ElapsedMilliseconds)); // 남은 프로그램이 폴더를 놓을 때까지
    }

    [Fact]
    public async Task A_folder_that_lost_its_link_does_not_become_the_repository_above()
    {
        using GitRig rig = new();
        var tree = await (await rig.Open()).AddWorktreeAsync("task");
        var own = (await GitRepository.OpenAsync(tree.Folder))!;
        File.Delete(Path.Combine(tree.Folder, ".git"));
        await Assert.ThrowsAsync<GitException>(() => own.StatusAsync());
        await Assert.ThrowsAsync<GitException>(() => own.CommitAsync("into main"));
    }

    [Fact]
    public async Task Odd_commits_are_still_listed()
    {
        using GitRig rig = new();
        string tree = rig.Git("rev-parse", "HEAD^{tree}").Trim(), file = Path.Combine(rig.Root, "commit");
        File.WriteAllText(file, $"tree {tree}\nauthor T <t@example.com> 999999999999999 +0000\ncommitter T <t@example.com> 999999999999999 +0000\n"
            + "gpgsig -----BEGIN PGP SIGNATURE-----\n \n abc\n -----END PGP SIGNATURE-----\n\nsigned\n");
        string id = rig.Git("hash-object", "-t", "commit", "-w", "--literally", file).Trim();
        rig.Git("update-ref", "refs/heads/main", id);
        // 서명을 보여 달라고 해 둔 사용자: 그 프로그램은 탭을 보기만 해도 돌면 안 된다
        string ran = Path.Combine(rig.Root, "ran"), program = Path.Combine(rig.Root, "gpg.sh");
        File.WriteAllText(program, $"#!/bin/sh\ntouch '{ran.Replace('\\', '/')}'\n");
        rig.Git("config", "log.showSignature", "true");
        rig.Git("config", "gpg.program", program.Replace('\\', '/'));
        Assert.Equal(id, Assert.Single(await (await rig.Open()).LogAsync(5)).Id);
        Assert.False(File.Exists(ran));
    }

    [Fact]
    public async Task Submodules_are_not_reverted_from_outside()
    {
        using GitRig rig = new(), library = new();
        rig.Git("-c", "protocol.file.allow=always", "submodule", "add", "-q", library.Work, "lib");
        rig.Git("commit", "-m", "lib");
        rig.Write("lib/a.txt", "changed\n");
        var change = Assert.Single((await (await rig.Open()).StatusAsync()).Changes);
        Assert.True(change.IsSubmodule);
        Assert.False(new ChangeRow(change, "", true).CanDiscard);
    }

    [Fact]
    public async Task What_is_discarded_where_there_is_no_recycle_bin_is_copied_first()
    {
        using FakeHome home = new();
        using GitRig rig = new();
        Assert.True(GitRepository.HasRecycleBin(rig.Work));
        string share = @"\\localhost\" + rig.Work[0] + "$" + rig.Work[2..];
        Assert.False(GitRepository.HasRecycleBin(share));
        if (!Directory.Exists(share)) return; // 관리 공유가 꺼진 PC
        rig.Git("config", "--global", "safe.directory", "*");
        rig.Write("a.txt", "mine\n");
        var r = (await GitRepository.OpenAsync(share))!;
        await r.DiscardAsync((await r.StatusAsync()).Changes.Single());
        Assert.StartsWith("line 1", rig.Read("a.txt"));
        Assert.Empty(rig.Recycled);
        Assert.Equal("mine\n", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(AppPaths.BackupsDir, "discarded")))));
    }

    [Fact]
    public async Task A_task_folder_of_a_bare_repository_can_be_deleted()
    {
        using GitRig rig = new();
        string bare = Path.Combine(rig.Root, "bare"), folder = Path.Combine(rig.Root, "tree");
        rig.Git("clone", "-q", "--bare", ".", bare);
        rig.Git("-C", bare, "worktree", "add", "-q", "-b", "task", folder);
        Assert.Null(await GitRepository.OpenAsync(bare));
        await GitRepository.Bare(bare).RemoveWorktreeAsync(new(folder, "task", false), force: false);
        Assert.False(Directory.Exists(folder));
    }

    private static void SetStatus(TerminalSession s, string folder) =>
        typeof(TerminalSession).GetProperty("Status")!.SetValue(s, new TerminalStatus(null, null, null, null, null, null, null, folder));

    /// <summary>목록에 보이지 않는 저장소(git 이 모르는 것 · 서브모듈)에만 있는 커밋을 잃지 않는다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    public Task A_task_folder_with_another_repository_inside_is_not_deleted(bool dirty, bool ignored = false) => With(async (rig, git, panel) =>
    {
        var tree = await (await git.Open()).AddWorktreeAsync("task");
        string nested = Path.Combine(tree.Folder, "nested");
        git.Git("init", "-q", nested);
        git.Git("-C", nested, "commit", "-q", "--allow-empty", "-m", "only here");
        if (ignored) File.AppendAllText(Path.Combine(git.Work, ".git", "info", "exclude"), "nested/\n");
        if (dirty) File.WriteAllText(Path.Combine(tree.Folder, "scratch.txt"), "x");
        await panel.Tasks.RemoveCommand.ExecuteAsync(await TaskRowAsync(rig, git, panel, "task"));
        Assert.StartsWith("INFO", Assert.Single(rig.Script.Asked));
        Assert.True(Directory.Exists(nested));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_tab_opened_through_a_junction_keeps_its_folder(bool shell) => With(async (rig, git, panel) =>
    {
        var tree = await (await git.Open()).AddWorktreeAsync("task");
        string link = Path.Combine(git.Root, "link");
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{tree.Folder}\"") { CreateNoWindow = true })!) p.WaitForExit();
        if (shell)
        {
            rig.Chat(git.Work);
            rig.Open(TerminalKind.Shell, link);
        }
        else rig.Chat(link);
        panel.Page = WorkPage.Tasks;
        await panel.RefreshAsync();
        await panel.Tasks.RemoveCommand.ExecuteAsync(panel.Tasks.Rows.First(r => r.IsWorktree));
        Assert.StartsWith("INFO", Assert.Single(rig.Script.Asked));
        Assert.True(Directory.Exists(tree.Folder));
        Directory.Delete(link);
    });

    [Fact]
    public Task A_tab_may_change_folders_while_the_list_is_read() => With(async (rig, git, panel) =>
    {
        string sub = Directory.CreateDirectory(Path.Combine(git.Work, "src")).FullName;
        var tab = rig.Chat(git.Work);
        panel.Page = WorkPage.Tasks;
        var reading = panel.RefreshAsync();
        SetStatus(tab, sub);
        await reading;
        Assert.Single(panel.Tasks.Rows);
    });

    /// <summary>.git 이 다른 곳에 있는 저장소에서도 새 일은 git 의 내부 폴더가 아니라 작업 폴더에서 시작한다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(false, ".git")]
    [InlineData(false, ".bare", true)]
    public Task A_task_never_starts_inside_gits_own_folder(bool submodule, string bare = ".bare", bool strict = false) => With(async (rig, git, panel) =>
    {
        using GitRig lib = new();
        string work, home;
        if (submodule)
        {
            git.Git("-c", "protocol.file.allow=always", "submodule", "add", "-q", lib.Work, "lib");
            work = home = Path.Combine(git.Work, "lib");
        }
        else
        {
            home = Path.Combine(git.Root, "proj");
            work = Path.Combine(home, "main");
            git.Git("clone", "-q", "--bare", ".", Path.Combine(home, bare));
            git.Git("-C", Path.Combine(home, bare), "worktree", "add", "-q", work, "main");
            if (strict) git.Git("config", "--global", "safe.bareRepository", "explicit");
        }
        rig.Chat(work);
        panel.Page = WorkPage.Tasks;
        await panel.RefreshAsync();
        var tasks = panel.Tasks;
        ClaudeCli.PathOverride = GitRunner.Locate(); // npm 설치(.cmd)면 시킬 말을 이 PC 의 클립보드에 복사한다
        Assert.Equal(submodule ? "lib" : "proj", tasks.Rows.Single().Project);
        tasks.ComposeCommand.Execute(null);
        Assert.Equal(work, tasks.Project!.Folder, ignoreCase: true);
        await UiThread.Until(() => tasks.CanIsolate);
        tasks.Prompt = "fix it";
        await tasks.StartCommand.ExecuteAsync(null);
        Assert.Empty(rig.Script.Asked);
        TabRig.NoStart(rig.Main.Selected!);
        Assert.Equal(Path.Combine(home, ".claude", "worktrees", "fix-it"), rig.Main.Selected!.WorkingDirectory, ignoreCase: true);
    });

    [Fact]
    public async Task Two_branches_may_ask_for_the_same_folder_name()
    {
        using GitRig git = new();
        var r = await git.Open();
        string a = (await r.AddWorktreeAsync("feat/x")).Folder, b = (await r.AddWorktreeAsync("feat-x")).Folder;
        Assert.NotEqual(a, b);
        Assert.Equal(3, (await r.WorktreesAsync()).Count);
    }

    /// <summary>겹친 파일까지 함께 빼면 겹쳤다는 표시가 사라져 표식이 든 채로 커밋된다.</summary>
    [Fact]
    public async Task Taking_everything_out_keeps_conflicts_marked()
    {
        using GitRig git = new();
        git.Git("switch", "-qc", "x");
        git.Write("a.txt", "X\n");
        git.Write("n.txt", "n\n");
        git.Git("add", "-A");
        git.Git("commit", "-qm", "x");
        git.Git("switch", "-q", "main");
        git.Write("a.txt", "M\n");
        git.Git("commit", "-qam", "m");
        Assert.ThrowsAny<Exception>(() => git.Git("merge", "x"));
        var r = await git.Open();
        await r.UnstageAllAsync(hasCommits: true);
        var changes = (await r.StatusAsync()).Changes;
        Assert.Contains(changes, c => c is { Path: "a.txt", Kind: GitChangeKind.Conflicted });
        Assert.DoesNotContain(changes, c => c.Staged);
    }

    [Fact]
    public Task The_next_message_is_kept_while_a_commit_runs() => With(async (rig, git, panel) =>
    {
        File.WriteAllText(Path.Combine(git.Work, ".git", "hooks", "pre-commit"), "#!/bin/sh\nsleep 2\n");
        git.Write("a.txt", "x\n");
        rig.Chat(git.Work);
        await panel.RefreshAsync();
        panel.Changes.Message = "one";
        var commit = panel.Changes.CommitCommand.ExecuteAsync(null);
        await Task.Delay(700);
        panel.Changes.Message = "two";
        await commit;
        Assert.Equal(("one", "two"), (git.Git("log", "-1", "--format=%s").Trim(), panel.Changes.Message));
    });
}

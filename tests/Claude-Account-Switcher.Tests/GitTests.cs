using System.Diagnostics;
using System.IO;
using System.Text;
using ClaudeAccountSwitcher.Services.Git;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>진짜 git 저장소를 임시 폴더에 만들어 본다. 사용자의 git 설정은 읽지 않는다.</summary>
internal sealed class GitRig : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("cas-git-").FullName;
    public string Work => Path.Combine(Root, "work");
    public List<string> Recycled { get; } = [];

    public GitRig(bool autoCrlf = false, bool commit = true)
    {
        string config = Path.Combine(Root, "gitconfig");
        File.WriteAllText(config, $"[user]\n\tname = T\n\temail = t@example.com\n[init]\n\tdefaultBranch = main\n[core]\n\tautocrlf = {(autoCrlf ? "true" : "false")}\n");
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
        GitRepository.Recycle = path => { Recycled.Add(path); File.Move(path, Path.Combine(Root, "bin-" + Guid.NewGuid().ToString("N"))); };
        Directory.CreateDirectory(Work);
        Git("init");
        if (!commit) return;
        Write("a.txt", string.Concat(Enumerable.Range(1, 30).Select(i => $"line {i}{(autoCrlf ? "\r\n" : "\n")}")));
        Git("add", "-A");
        Git("commit", "-m", "first");
    }

    public string Git(params string[] args)
    {
        ProcessStartInfo psi = new(GitRunner.Locate()!) { WorkingDirectory = Work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, string.Join(' ', args) + ": " + error.Result);
        return text;
    }

    public void Write(string path, string text)
    {
        string full = Path.Combine(Work, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    public string Read(string path) => File.ReadAllText(Path.Combine(Work, path));

    public async Task<GitRepository> Open() => (await GitRepository.OpenAsync(Work))!;

    public void Dispose()
    {
        for (int i = 0; ; i++)
        {
            try
            {
                foreach (string f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // git 의 객체는 읽기 전용이다
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 50) { Thread.Sleep(100); } // 패널이 방금 부른 git 이 아직 끝나지 않았다
        }
    }
}

[Collection("AppPaths")]
public sealed class GitTests
{
    private static async Task<GitChange> Only(GitRepository r) => Assert.Single((await r.StatusAsync()).Changes);

    [Fact]
    public async Task Status_tells_every_kind_of_change_with_odd_names()
    {
        using GitRig rig = new();
        rig.Write("옛 이름.txt", "1\n2\n3\n4\n5\n");
        rig.Write("gone.txt", "x\n");
        rig.Git("add", "-A");
        rig.Git("commit", "-m", "two");
        rig.Git("mv", "옛 이름.txt", "새 이름.txt");
        File.Delete(Path.Combine(rig.Work, "gone.txt"));
        rig.Write("a.txt", rig.Read("a.txt").Replace("line 3\n", "line three\nmore\n"));
        rig.Write("dir/[x] new.txt", "n\n");
        var status = await (await rig.Open()).StatusAsync();
        Assert.Equal("main", status.Branch);
        Assert.Null(status.Upstream);
        Assert.Equal(
            [
                new GitChange("a.txt", GitChangeKind.Modified, false, null, 2, 1),
                new GitChange("dir/[x] new.txt", GitChangeKind.Untracked, false),
                new GitChange("gone.txt", GitChangeKind.Deleted, false, null, 0, 1),
                new GitChange("새 이름.txt", GitChangeKind.Renamed, true, "옛 이름.txt", 0, 0),
            ], status.Changes.OrderBy(c => c.Path, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_folder_outside_git_is_not_a_repository_until_created()
    {
        using GitRig rig = new(commit: false);
        string plain = Directory.CreateDirectory(Path.Combine(rig.Root, "plain")).FullName;
        Assert.Null(await GitRepository.OpenAsync(plain));
        Assert.Equal(plain, (await GitRepository.CreateAsync(plain))!.Root, ignoreCase: true);
    }

    [Fact]
    public async Task The_diff_numbers_lines_and_marks_what_changed_inside_them()
    {
        using GitRig rig = new();
        rig.Write("a.txt", rig.Read("a.txt").Replace("line 3\n", "line 33\n"));
        var r = await rig.Open();
        var diff = await r.DiffAsync(await Only(r));
        var removed = diff.Lines.Single(l => l.Kind == DiffLineKind.Removed);
        var added = diff.Lines.Single(l => l.Kind == DiffLineKind.Added);
        Assert.Equal((3, null, "line 3"), (removed.Old, removed.New, removed.Text));
        Assert.Equal((null, 3, "line 33"), (added.Old, added.New, added.Text));
        Assert.Equal(("line 3", "3", ""), (added.Before, added.Changed, added.After));
        Assert.Equal(DiffLineKind.Hunk, diff.Lines[0].Kind);
    }

    [Fact]
    public void Lines_that_look_like_headers_stay_lines()
    {
        var diff = new FileDiff(Encoding.UTF8.GetBytes("--- a/x\n+++ b/x\n@@ -1,2 +1,2 @@ f()\n--- old\n+++ new\n @@ -1 +1 @@\n\\ No newline at end of file\n"), truncated: false);
        Assert.Equal([DiffLineKind.Hunk, DiffLineKind.Removed, DiffLineKind.Added, DiffLineKind.Context, DiffLineKind.Note], diff.Lines.Select(l => l.Kind));
        Assert.Equal("-- old", diff.Lines[1].Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_hunk_can_be_staged_unstaged_and_discarded(bool autoCrlf)
    {
        using GitRig rig = new(autoCrlf);
        string original = rig.Read("a.txt"), changed = original.Replace("line 2\r\n", "둘\r\n").Replace("line 2\n", "둘\n").Replace("line 28", "스물여덟");
        rig.Write("a.txt", changed);
        var r = await rig.Open();
        var diff = await r.DiffAsync(await Only(r));
        Assert.Equal(2, diff.Lines.Count(l => l.Kind == DiffLineKind.Hunk));

        await r.ApplyAsync(diff.Patch(1, false), toIndex: true, reverse: false);
        Assert.Contains("+스물여덟", rig.Git("diff", "--cached"));
        Assert.DoesNotContain("+둘", rig.Git("diff", "--cached"));
        Assert.Equal(changed, rig.Read("a.txt"));

        var staged = await r.DiffAsync((await r.StatusAsync()).Changes.Single(c => c.Staged));
        await r.ApplyAsync(staged.Patch(0, true), toIndex: true, reverse: true);
        Assert.Equal("", rig.Git("diff", "--cached"));

        await r.ApplyAsync(diff.Patch(0, true), toIndex: false, reverse: true);
        Assert.Equal(original.Replace("line 28", "스물여덟"), rig.Read("a.txt"));
    }

    [Fact]
    public async Task Stage_unstage_and_commit()
    {
        using GitRig rig = new();
        rig.Write("b.txt", "b\n");
        var r = await rig.Open();
        await r.StageAsync(await Only(r));
        Assert.Equal((GitChangeKind.Added, true), ((await Only(r)).Kind, (await Only(r)).Staged));
        await r.UnstageAsync(await Only(r), hasCommits: true);
        Assert.Equal(GitChangeKind.Untracked, (await Only(r)).Kind);
        await r.StageAllAsync();
        await r.CommitAsync("제목 \"따옴표\"\n\n본문");
        Assert.Empty((await r.StatusAsync()).Changes);
        Assert.Equal("제목 \"따옴표\"\n\n본문", rig.Git("log", "-1", "--format=%B").Trim());
        var commit = (await r.LogAsync(5))[0];
        Assert.Equal("b.txt", Assert.Single(await r.ChangesAsync(GitRepository.Before(commit), commit.Id)).Path);
    }

    [Fact]
    public async Task The_first_commit_can_be_prepared_undone_and_read()
    {
        using GitRig rig = new(commit: false);
        rig.Write("b.txt", "b\n");
        var r = await rig.Open();
        Assert.Empty(await r.LogAsync(5));
        await r.StageAllAsync();
        Assert.Null((await r.StatusAsync()).Head);
        await r.UnstageAllAsync(hasCommits: false);
        Assert.Equal(GitChangeKind.Untracked, (await Only(r)).Kind);
        await r.StageAllAsync();
        await r.CommitAsync("first");
        var commit = Assert.Single(await r.LogAsync(5));
        var change = Assert.Single(await r.ChangesAsync(GitRepository.Before(commit), commit.Id));
        Assert.Equal("b", (await r.DiffAsync(change, GitRepository.Before(commit), commit.Id)).Lines.Single(l => l.Kind == DiffLineKind.Added).Text);
    }

    [Fact]
    public async Task Discarding_keeps_the_lost_text_in_the_recycle_bin()
    {
        using GitRig rig = new();
        string original = rig.Read("a.txt");
        rig.Write("a.txt", "mine\n");
        rig.Write("new.txt", "n\n");
        var r = await rig.Open();
        foreach (var c in (await r.StatusAsync()).Changes) await r.DiscardAsync(c);
        Assert.Equal(original, rig.Read("a.txt"));
        Assert.Empty((await r.StatusAsync()).Changes);
        Assert.Equal(["a.txt", "new.txt"], rig.Recycled.Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Old_korean_files_binary_files_and_huge_files_are_shown()
    {
        using GitRig rig = new();
        File.WriteAllBytes(Path.Combine(rig.Work, "bin"), [0, 1, 2, 0]);
        rig.Write("big.txt", string.Concat(Enumerable.Repeat("0123456789abcdef\n", 200_000)));
        var r = await rig.Open();
        var changes = (await r.StatusAsync()).Changes;
        Assert.True((await r.DiffAsync(changes.Single(c => c.Path == "bin"))).IsBinary);
        Assert.True((await r.DiffAsync(changes.Single(c => c.Path == "big.txt"))).Truncated);

        var korean = CodePagesEncodingProvider.Instance.GetEncoding(949)!;
        if (System.Globalization.CultureInfo.InstalledUICulture.TextInfo.ANSICodePage != 949) return; // 한국어 Windows 에서만
        File.WriteAllBytes(Path.Combine(rig.Work, "ks.txt"), korean.GetBytes("안녕\n"));
        Assert.Equal("안녕", (await r.DiffAsync((await r.StatusAsync()).Changes.Single(c => c.Path == "ks.txt"))).Lines[1].Text);
    }

    [Fact]
    public async Task Worktrees_live_out_of_sight_and_ask_before_losing_work()
    {
        using GitRig rig = new();
        var r = await rig.Open();
        var tree = await r.AddWorktreeAsync("feature/로그인");
        Assert.True(File.Exists(Path.Combine(tree.Folder, "a.txt")));
        Assert.Empty((await r.StatusAsync()).Changes);
        Assert.Equal([(true, "main"), (false, "feature/로그인")], (await r.WorktreesAsync()).Select(w => (w.IsMain, w.Branch!)));

        var inside = (await GitRepository.OpenAsync(tree.Folder))!;
        Assert.Equal("main", (await inside.BaseAsync("feature/로그인"))!.Value.Name);
        Assert.Null(await r.BaseAsync("main"));
        File.WriteAllText(Path.Combine(tree.Folder, "w.txt"), "w\n");
        Assert.Equal("w.txt", Assert.Single(await inside.ChangesAsync((await inside.BaseAsync("feature/로그인"))!.Value.Commit, null)).Path);

        // 안에서 하나 더 만들어도 원래 저장소 옆에 나란히 놓인다
        Assert.Equal(Path.GetDirectoryName(tree.Folder), Path.GetDirectoryName((await inside.AddWorktreeAsync("two")).Folder), ignoreCase: true);

        await Assert.ThrowsAsync<GitException>(() => r.RemoveWorktreeAsync(tree, force: false));
        Assert.True(Directory.Exists(tree.Folder));
        await r.RemoveWorktreeAsync(tree, force: true);
        Assert.False(Directory.Exists(tree.Folder));
        Assert.Contains("feature/로그인", await r.BranchesAsync());
    }

    [Fact]
    public async Task Push_makes_the_remote_branch_and_pull_only_goes_forward()
    {
        using GitRig rig = new();
        string remote = Path.Combine(rig.Root, "remote.git"), other = Path.Combine(rig.Root, "other");
        rig.Git("init", "--bare", remote);
        rig.Git("remote", "add", "origin", remote);
        var r = await rig.Open();
        await r.PushAsync(hasUpstream: false);
        Assert.Equal("origin/main", (await r.StatusAsync()).Upstream);

        rig.Git("clone", remote, other);
        var o = (await GitRepository.OpenAsync(other))!;
        File.WriteAllText(Path.Combine(other, "o.txt"), "o\n");
        await o.StageAllAsync();
        await o.CommitAsync("other");
        await o.PushAsync(hasUpstream: true);
        await r.FetchAsync();
        Assert.Equal((0, 1), ((await r.StatusAsync()).Ahead, (await r.StatusAsync()).Behind));

        rig.Write("mine.txt", "m\n");
        await r.StageAllAsync();
        await r.CommitAsync("mine");
        await Assert.ThrowsAsync<GitException>(r.PullAsync); // 갈라졌다 — 합치지 않는다
        Assert.Equal("mine", rig.Git("log", "-1", "--format=%s").Trim());
    }

    [Fact]
    public async Task Reading_works_while_another_git_holds_the_lock()
    {
        using GitRig rig = new();
        rig.Write("a.txt", "x\n");
        File.WriteAllText(Path.Combine(rig.Work, ".git", "index.lock"), "");
        var r = await rig.Open();
        Assert.NotEmpty((await r.DiffAsync(await Only(r))).Lines);
        Assert.Contains("index.lock", (await Assert.ThrowsAsync<GitException>(r.StageAllAsync)).Message);
    }
}

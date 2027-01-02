using System.Diagnostics;
using System.IO;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Git;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>작업 패널: 바뀐 것 보기 · 커밋 · 메모 · 여러 일 시키기. 진짜 git 저장소 위에서 모델을 돌린다(claude 는 띄우지 않는다).</summary>
[Collection("AppPaths")]
public sealed class WorkPanelTests
{
    private static Task With(Func<TabRig, GitRig, WorkPanelViewModel, Task> act) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        using GitRig git = new();
        await act(rig, git, rig.Main.Panel);
    });

    [Fact]
    public Task Changes_are_shown_staged_by_hunk_and_committed() => With(async (rig, git, panel) =>
    {
        git.Write("a.txt", git.Read("a.txt").Replace("line 3\n", "line three\n").Replace("line 27\n", "line 27!\n"));
        git.Write("new.txt", "n\n");
        rig.Chat(git.Work);
        var changes = panel.Changes;
        await panel.RefreshAsync();
        Assert.True(changes.HasRepository);
        Assert.Equal("main", changes.Branch);
        Assert.Equal(["a.txt", "new.txt"], changes.Files.Select(f => f.Name));
        var heads = changes.Lines.Where(l => l.Kind == DiffLineKind.Hunk).ToList();
        Assert.Equal(2, heads.Count);
        Assert.True(changes.CanStageHunk);

        await changes.StageHunkCommand.ExecuteAsync(heads[1]);
        await panel.RefreshAsync();
        Assert.Equal([true, false, false], changes.Files.Select(f => f.Change.Staged));
        Assert.Contains("line 27!", git.Git("diff", "--cached"));
        Assert.DoesNotContain("line three", git.Git("diff", "--cached"));
        Assert.False(changes.Selected!.Change.Staged); // 보던 쪽(아직 넣지 않은 것)을 그대로 본다

        Assert.False(changes.CommitCommand.CanExecute(null));
        changes.Message = "두 번째";
        Assert.True(changes.CommitCommand.CanExecute(null));
        await changes.CommitCommand.ExecuteAsync(null);
        await panel.RefreshAsync();
        Assert.Empty(rig.Script.Asked); // 넣은 것이 있으면 묻지 않고 그것만 커밋한다
        Assert.Equal("", changes.Message);
        Assert.Equal(["a.txt", "new.txt"], changes.Files.Select(f => f.Name));

        // 커밋 하나를 골라 보면 그때 바뀐 것이 보이고, 넣기 · 커밋은 없다
        changes.Scope = changes.Scopes.Single(s => s.Name == "두 번째");
        await panel.RefreshAsync();
        Assert.Equal("a.txt", Assert.Single(changes.Files).Name);
        Assert.False(changes.CanCommit || changes.CanStageHunk || changes.Files[0].CanStage);
        Assert.Contains(changes.Lines, l => l.Text == "line 27!");
    });

    [Fact]
    public Task Committing_without_staging_asks_and_takes_everything() => With(async (rig, git, panel) =>
    {
        git.Write("a.txt", "x\n");
        git.Write("new.txt", "n\n");
        rig.Chat(git.Work);
        await panel.RefreshAsync();
        panel.Changes.Message = "all";
        rig.Script.Answer = _ => false;
        await panel.Changes.CommitCommand.ExecuteAsync(null);
        Assert.Single(rig.Script.Asked);
        Assert.Equal("all", panel.Changes.Message);
        rig.Script.Answer = _ => true;
        await panel.Changes.CommitCommand.ExecuteAsync(null);
        await panel.RefreshAsync();
        Assert.Empty(panel.Changes.Files);
        Assert.NotNull(panel.Changes.EmptyText);
        Assert.Equal("all", git.Git("log", "-1", "--format=%s").Trim());
    });

    [Fact]
    public Task What_was_being_written_stays_with_its_repository() => With(async (rig, git, panel) =>
    {
        using GitRig other = new();
        git.Write("a.txt", git.Read("a.txt").Replace("line 3\n", "line three\n"));
        var first = rig.Chat(git.Work);
        await panel.RefreshAsync();
        var changes = panel.Changes;
        changes.Message = "draft";
        foreach (var line in changes.Lines.Where(l => l.Kind is DiffLineKind.Added or DiffLineKind.Removed)) changes.SelectedLines.Add(line);
        changes.NoteText = "왜 바꿨나요?";
        changes.AddNoteCommand.Execute(null);
        Assert.Equal(new ReviewNote("a.txt:3", "- line 3\n+ line three", "왜 바꿨나요?"), Assert.Single(changes.Notes));

        rig.Chat(other.Work); // 새 탭을 보게 된다
        await panel.RefreshAsync();
        Assert.Equal(("", false), (changes.Message, changes.HasNotes));

        rig.Main.SelectCommand.Execute(first);
        await panel.RefreshAsync();
        Assert.Equal(("draft", true), (changes.Message, changes.HasNotes));
        Assert.Equal("봐 주세요\n\na.txt:3\n```diff\n- line 3\n+ line three\n```\n왜 바꿨나요?", ChangesViewModel.Compose("봐 주세요", changes.Notes));

        // 물음이 떠 있는 탭에 붙이면 그 물음의 답이 된다 — 보내지 않고 메모를 남겨 둔다
        first.ReportWaiting(new(Services.Terminal.ProgramState.Blocked, null, null));
        await changes.SendNotesCommand.ExecuteAsync(null);
        Assert.True(changes.HasNotes);
        Assert.StartsWith("INFO", Assert.Single(rig.Script.Asked));
    });

    [Fact]
    public Task Discarding_stays_with_the_repository_that_was_asked_about() => With(async (rig, git, panel) =>
    {
        using GitRig other = new();
        other.Write("a.txt", "other\n");
        git.Write("a.txt", "mine\n");
        rig.Chat(git.Work);
        await panel.RefreshAsync();
        // 묻는 창이 떠 있는 동안 보던 탭이 닫혀 다른 저장소를 보게 됐다
        rig.Script.Answer = asked =>
        {
            panel.Changes.LookAt(null, other.Work);
            System.Windows.Threading.DispatcherFrame open = new();
            _ = panel.RefreshAsync().ContinueWith(_ => open.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(open);
            return true;
        };
        await panel.Changes.DiscardCommand.ExecuteAsync(panel.Changes.Files[0]);
        Assert.Equal("other\n", other.Read("a.txt"));
        Assert.NotEqual("mine\n", git.Read("a.txt"));
    });

    [Fact]
    public Task A_folder_outside_git_offers_to_start_one() => With(async (rig, _, panel) =>
    {
        rig.Chat("plain");
        await panel.RefreshAsync();
        Assert.True(panel.Changes is { HasRepository: false, CanCreate: true });
        await panel.Changes.CreateRepositoryCommand.ExecuteAsync(null);
        Assert.True(panel.Changes.HasRepository);
    });

    [Fact]
    public Task A_task_gets_its_own_folder_and_comes_back_by_merging() => With(async (rig, git, panel) =>
    {
        ClaudeCli.PathOverride = GitRunner.Locate(); // 배치가 아닌 프로그램이면 된다 — 창이 없어 띄우지는 않는다
        rig.Chat(git.Work);
        panel.Page = WorkPage.Tasks;
        var tasks = panel.Tasks;
        await panel.RefreshAsync();
        Assert.Single(tasks.Rows);

        tasks.ComposeCommand.Execute(null);
        Assert.Equal(Path.GetFullPath(git.Work), Path.GetFullPath(tasks.Project!.Folder));
        await UiThread.Until(() => tasks.CanIsolate);
        tasks.Prompt = "로그인 오류를 \"꼭\" 고쳐 줘\n둘째 줄";
        await tasks.StartCommand.ExecuteAsync(null);
        TabRig.NoStart(rig.Main.Selected!);
        await panel.RefreshAsync();
        Assert.Empty(rig.Script.Asked);
        Assert.False(tasks.IsComposing);
        var row = tasks.Rows.Single(r => r.IsWorktree);
        Assert.Equal("로그인-오류를-꼭-고쳐-줘", row.Name);
        Assert.Equal(row.Name, row.Worktree!.Branch);
        Assert.Same(row.Session, rig.Main.Selected);
        Assert.Equal(row.Folder, row.Session!.WorkingDirectory);
        Assert.Equal("", git.Git("status", "--porcelain")); // 원래 폴더에는 아무것도 보이지 않는다

        // 일이 끝났다: 커밋하지 않은 것이 있으면 합치지 않는다
        File.WriteAllText(Path.Combine(row.Folder, "done.txt"), "d\n");
        await tasks.MergeCommand.ExecuteAsync(row);
        Assert.StartsWith("INFO", Assert.Single(rig.Script.Asked));
        tasks.ReviewCommand.Execute(row);
        await panel.RefreshAsync();
        Assert.Equal("done.txt", Assert.Single(panel.Changes.Files).Name);
        panel.Changes.Message = "done";
        await panel.Changes.CommitCommand.ExecuteAsync(null);

        rig.Script.Asked.Clear();
        await tasks.MergeCommand.ExecuteAsync(row);
        Assert.Equal("d\n", git.Read("done.txt"));

        // 탭이 열려 있는 폴더는 지우지 않는다
        rig.Script.Asked.Clear();
        await tasks.RemoveCommand.ExecuteAsync(row);
        Assert.True(Directory.Exists(row.Folder));
        rig.Terminals.Close(row.Session);
        await tasks.RemoveCommand.ExecuteAsync(row);
        Assert.False(Directory.Exists(row.Folder));
        Assert.Equal("* main", git.Git("branch").Trim());
    });

    [Fact]
    public Task A_merge_that_conflicts_leaves_everything_as_it_was() => With(async (_, git, _) =>
    {
        var main = await git.Open();
        var tree = await main.AddWorktreeAsync("fix");
        File.WriteAllText(Path.Combine(tree.Folder, "a.txt"), "theirs\n");
        var own = (await GitRepository.OpenAsync(tree.Folder))!;
        await own.StageAllAsync();
        await own.CommitAsync("theirs");
        git.Write("a.txt", "ours\n");
        git.Git("commit", "-am", "ours");
        await Assert.ThrowsAsync<GitException>(() => main.MergeAsync("fix"));
        Assert.Equal("ours\n", git.Read("a.txt"));
        Assert.Equal("", git.Git("status", "--porcelain"));
        await main.RemoveWorktreeAsync(tree, force: false);
        await main.DeleteMergedBranchAsync("fix");
        Assert.Contains("fix", await main.BranchesAsync()); // 합치지 않은 일의 커밋은 잃지 않는다
    });

    [Theory]
    [InlineData("say \"hi there\" & del $x; 'q' %PATH%\nsecond line")]
    [InlineData("\"quoted first\" then text")]
    [InlineData(@"ends with a slash C:\dir\")]
    [InlineData(@"a \""b\"" c")]
    [InlineData("--dangerously-skip-permissions")]
    [InlineData("한글 「따옴표」 ‘x’ “y” `z` @{a=1}")]
    public Task The_task_reaches_the_program_as_one_untouched_argument(string prompt) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        ClaudeCli.PathOverride = GitRunner.Locate(); // "git: '<받은 값>' is not a git command" 로 받은 그대로를 되돌려준다
        var command = Launcher.PrepareInProfile(rig.P, rig.Dir("work"), ShellKind.Cmd, false, false, closeOnExit: true, prompt: prompt);
        ProcessStartInfo psi = new(command.FileName, command.Arguments.Replace("-NoExit", "-NoProfile")) { WorkingDirectory = command.WorkingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardErrorEncoding = new System.Text.UTF8Encoding(false), CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        string said = await p.StandardError.ReadToEndAsync();
        await output;
        Assert.Contains($"' {prompt}'", said.ReplaceLineEndings("\n"));
        Assert.Empty(Directory.GetFiles(Path.Combine(AppPaths.AppDataDir, "terminal", "tasks"))); // 읽은 파일은 남지 않는다
    });

    [Theory]
    [InlineData("Fix the login redirect!", "fix-the-login-redirect")]
    [InlineData("  ...  ", "task")]
    [InlineData("a/b: c..d\nnext", "a-b-c-d")]
    public void A_task_is_named_after_its_first_words(string prompt, string name) => Assert.Equal(name, WorkTasksViewModel.NameFrom(prompt));
}

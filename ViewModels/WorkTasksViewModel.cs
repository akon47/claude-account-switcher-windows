using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Git;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>일 하나: 열려 있는 대화 탭이거나, 탭 없이 남아 있는 작업 폴더(git worktree).</summary>
public sealed partial class WorkTaskRow : ObservableObject
{
    public TerminalSession? Session { get; init; }

    /// <summary>일하는 폴더(저장소면 그 맨 위).</summary>
    public required string Folder { get; init; }

    /// <summary>묶음의 이름(저장소의 폴더 이름).</summary>
    public required string Project { get; init; }

    /// <summary>원래 저장소의 폴더. 저장소가 아니면 null.</summary>
    public string? MainFolder { get; init; }

    /// <summary>여기에 새 일을 시킬 때의 폴더. 원래 저장소이고, 거기에 작업 폴더가 없으면(bare) 이 줄의 폴더다.</summary>
    public string? StartFolder { get; init; }

    /// <summary>따로 떨어진 작업 폴더면 그것. 원래 저장소에서 바로 일하면 null.</summary>
    public GitWorktree? Worktree { get; init; }

    public bool IsWorktree => Worktree is not null;

    public bool HasRepository => MainFolder is not null;

    public bool HasSession => Session is not null;

    [ObservableProperty] private string _name = "";

    /// <summary>브랜치 · 계정.</summary>
    [ObservableProperty] private string _detail = "";

    [ObservableProperty] private PillState _state;

    /// <summary>목록을 보는 사이 새로 생긴 줄(눈에 띄게 밀려 들어온다).</summary>
    [ObservableProperty] private bool _isNew;

    /// <summary>"3분 · " — 바로 뒤에 <see cref="Detail"/> 이 이어진다.</summary>
    [ObservableProperty] private string _stateText = "";

    /// <summary>이 일이 바꾼 것: "파일 3개" · "+40" · "−2".</summary>
    [ObservableProperty] private string? _filesText;

    [ObservableProperty] private string? _addedText;

    [ObservableProperty] private string? _removedText;

    public bool IsSameTask(WorkTaskRow other) =>
        ReferenceEquals(Session, other.Session) && Folder == other.Folder && Project == other.Project && MainFolder == other.MainFolder && Worktree == other.Worktree;
}

/// <summary>일을 시킬 수 있는 폴더 하나.</summary>
public sealed record TaskProject(string Folder)
{
    public string Name => Path.GetFileName(Folder.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : Folder;
}

/// <summary>
/// 작업 패널의 "작업": 모든 창의 대화와 작업 폴더를 저장소별로 모아 누가 일하는 중인지 · 답을 기다리는지 · 무엇을 바꿨는지 보이고, 새 일을 시킨다.
/// 일마다 따로 떨어진 작업 폴더에서 시작하면 여러 claude 가 서로의 파일을 덮지 않는다.
/// </summary>
public sealed partial class WorkTasksViewModel : ObservableObject
{
    private const int MaxPrompt = 20_000;

    /// <summary>한꺼번에 들여다보는 저장소의 수. 탭이 많아도 PC 를 git 으로 바쁘게 두지 않는다.</summary>
    private const int Parallel = 2;

    private static LocalizationManager L => LocalizationManager.Instance;

    private readonly TerminalWindowViewModel _window;
    private readonly WorkPanelViewModel _panel;
    private readonly Dictionary<string, GitRepository> _repositories = new(StringComparer.OrdinalIgnoreCase);

    public WorkTasksViewModel(TerminalWindowViewModel window, WorkPanelViewModel panel)
    {
        (_window, _panel) = (window, panel);
        RowsView = new ListCollectionView(Rows);
        RowsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(WorkTaskRow.Project)));
    }

    private TerminalWorkspace Workspace => _window.Workspace;

    private IDialogService Dialogs => Workspace.Dialogs;

    public ObservableCollection<WorkTaskRow> Rows { get; } = [];

    public ListCollectionView RowsView { get; }

    public bool HasRows => Rows.Count > 0;

    /// <summary>보일 줄이 없을 때의 말. 처음 읽는 동안에는 "없다"고 하지 않는다 — 저장소가 크면 몇 초 걸린다.</summary>
    [ObservableProperty] private string _emptyText = L["CtxLoading"];

    // ---------------------------------------------------------------- 목록

    /// <summary>저장소 하나에서 알아낸 것.</summary>
    private sealed record Look(GitRepository? Repository, GitWorktree? Main, GitWorktree? Worktree, string? Branch, IReadOnlyList<GitWorktree> Worktrees, IReadOnlyList<GitChange> Changes);

    public async Task RefreshAsync()
    {
        // 폴더는 한 번만 묻는다 — 기다리는 사이 claude 가 다른 폴더로 옮겨 갈 수 있다.
        var sessions = Workspace.Terminals.Sessions.Where(s => s.Kind == TerminalKind.Chat).Select(s => (Session: s, Folder: WorkPanelViewModel.FolderOf(s))).ToList();
        Dictionary<string, Task<Look>> looks = new(StringComparer.OrdinalIgnoreCase);
        using SemaphoreSlim turn = new(Parallel);
        foreach (var (_, folder) in sessions) Ask(folder);
        await Task.WhenAll(looks.Values);

        // 탭 없이 남아 있는 작업 폴더들도 보인다 — 끝낸 일을 합치거나 지우고, 멈춘 일을 다시 잇게.
        var opened = looks.Values.Select(l => l.Result.Repository?.Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var idle = looks.Values.SelectMany(l => l.Result.Worktrees).Where(w => !w.IsMain && !opened.Contains(w.Folder)).DistinctBy(w => w.Folder, StringComparer.OrdinalIgnoreCase).ToList();
        idle = await Task.Run(() => idle.Where(w => Directory.Exists(w.Folder)).ToList()); // 폴더를 손으로 지운 것은 git 의 목록에만 남아 있다
        foreach (var w in idle) Ask(w.Folder);
        await Task.WhenAll(looks.Values);

        List<WorkTaskRow> rows = [];
        foreach (var (s, folder) in sessions) rows.Add(RowOf(s, folder, looks[folder].Result));
        foreach (var w in idle) rows.Add(RowOf(null, w.Folder, looks[w.Folder].Result));
        Replace([.. rows.GroupBy(r => r.Project).SelectMany(g => g)]);
        RefreshStates();

        void Ask(string folder)
        {
            if (!looks.ContainsKey(folder)) looks[folder] = LookAsync(folder, turn);
        }
    }

    private async Task<Look> LookAsync(string folder, SemaphoreSlim turn)
    {
        await turn.WaitAsync();
        try
        {
            if (!_repositories.TryGetValue(folder, out var repository))
            {
                if (await GitRepository.OpenAsync(folder) is not { } found) return new(null, null, null, null, [], []);
                _repositories[folder] = repository = found;
            }
            var trees = await repository.WorktreesAsync();
            var status = await repository.StatusAsync();
            // 이 브랜치에서 한 일 전부(커밋한 것까지). 기본 브랜치에서 바로 일하고 있으면 아직 커밋하지 않은 것.
            var start = status.Head is null ? null : await repository.BaseAsync(status.Branch);
            var changes = start is var (_, commit) ? await repository.ChangesAsync(commit, null) : status.Changes;
            var own = trees.FirstOrDefault(t => !t.IsMain && string.Equals(t.Folder, repository.Root, StringComparison.OrdinalIgnoreCase));
            return new(repository, trees[0], own, status.Branch, trees, changes);
        }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex))
        {
            _repositories.Remove(folder);
            return new(null, null, null, null, [], []); // 그 줄은 저장소 없이 탭의 상태만 보인다
        }
        finally { turn.Release(); }
    }

    // bare 저장소를 ".bare" 로 숨겨 두는 사람은 그 위 폴더를 저장소의 이름으로 부른다.
    private static string ProjectOf(GitWorktree? main, string folder)
    {
        string name = new TaskProject(main?.Folder ?? folder).Name;
        return main is { IsBare: true } && name.StartsWith('.') && Path.GetDirectoryName(main.Folder) is { } above ? new TaskProject(above).Name : name;
    }

    private static WorkTaskRow RowOf(TerminalSession? session, string folder, Look look)
    {
        int files = look.Changes.Select(c => c.Path).Distinct().Count(), added = look.Changes.Sum(c => c.Added ?? 0), removed = look.Changes.Sum(c => c.Removed ?? 0);
        string? branch = look.Branch ?? (look.Repository is null ? null : L["WorkDetached"]);
        string name = session?.TabDetail ?? branch ?? new TaskProject(folder).Name;
        return new()
        {
            Session = session,
            Folder = look.Repository?.Root ?? folder,
            Project = ProjectOf(look.Main, folder),
            MainFolder = look.Main?.Folder,
            StartFolder = look.Main is { IsBare: false } main ? main.Folder : look.Repository?.Root,
            Worktree = look.Worktree,
            Name = name,
            // 새 작업은 이름이 곧 브랜치라 같은 말을 두 번 적지 않는다.
            Detail = string.Join(" · ", new[] { branch == name ? null : branch, session?.Profile.Name ?? L["WorkNoTabHere"] }.Where(t => t is not null)),
            FilesText = files > 0 ? L.Tr("WorkFilesCount", files) : null,
            AddedText = added > 0 ? $"+{added}" : null,
            RemovedText = removed > 0 ? $"−{removed}" : null,
        };
    }

    // 같은 일의 줄은 그대로 두고 값만 바꾼다 — 누르려던 줄이나 열어 둔 메뉴가 사라지지 않게.
    private void Replace(List<WorkTaskRow> rows)
    {
        bool first = Rows.Count == 0;
        for (int i = Rows.Count - 1; i >= 0; i--) if (!rows.Any(Rows[i].IsSameTask)) Rows.RemoveAt(i); // 없어진 것부터 뺀다 — 남은 줄을 옮기지 않아도 되게
        for (int i = 0; i < rows.Count; i++)
        {
            var fresh = rows[i];
            int at = -1;
            for (int j = i; j < Rows.Count && at < 0; j++) if (Rows[j].IsSameTask(fresh)) at = j;
            if (at < 0)
            {
                fresh.IsNew = !first;
                Rows.Insert(i, fresh);
                continue;
            }
            if (at != i) Rows.Move(at, i);
            var row = Rows[i];
            row.IsNew = false;
            (row.Name, row.Detail, row.FilesText, row.AddedText, row.RemovedText) = (fresh.Name, fresh.Detail, fresh.FilesText, fresh.AddedText, fresh.RemovedText);
        }
        EmptyText = L["WorkNoTasks"];
        OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>탭들의 상태만 다시 본다(git 을 부르지 않는다). 1초마다.</summary>
    public void RefreshStates()
    {
        var now = DateTimeOffset.Now;
        foreach (var row in Rows)
        {
            row.State = row.Session is { } s ? StatusPillViewModel.StateOf(s, now) : PillState.Idle;
            row.StateText = row.Session is { } t ? StatusPillViewModel.TextOf(t, row.State, now) + " · " : "";
        }
    }

    // ---------------------------------------------------------------- 줄의 동작

    /// <summary>그 일의 탭으로 간다. 탭이 없으면 그 폴더에서 연다.</summary>
    [RelayCommand]
    private async Task Go(WorkTaskRow row)
    {
        if (row.Session is { } s)
        {
            Show(s);
            return;
        }
        if (Workspace.Launch.Suggest(row.Folder) is not { } p)
        {
            Dialogs.ShowInfo(L["WorkNewTask"], L["TrayNoProfiles"]);
            return;
        }
        await LaunchAsync(p, row.Folder, row.Worktree?.Branch is { } branch ? new(branch, null) : null);
        await _panel.RefreshAsync();
    }

    private void Show(TerminalSession s)
    {
        if (Workspace.Find(s) is not { } group) return;
        group.Selected = s;
        Workspace.Activate(group);
        Workspace.Show(s); // 다른 창에 있는 탭일 수 있다
    }

    /// <summary>그 일이 바꾼 것을 본다.</summary>
    [RelayCommand]
    private void Review(WorkTaskRow row)
    {
        if (row.Session is { } s && Workspace.Find(s) is { } group && ReferenceEquals(group.Window, _window)) Show(s);
        _panel.Changes.LookAt(row.Session, row.Folder);
        _panel.Page = WorkPage.Changes;
        _ = _panel.RefreshAsync();
    }

    [RelayCommand]
    private static void Reveal(WorkTaskRow row) => TerminalPaths.Reveal(new TerminalPath(row.Folder, true));

    /// <summary>그 일의 브랜치를 원래 저장소가 있는 브랜치에 합친다. 겹쳐서 안 되면 되돌리고 까닭을 말한다.</summary>
    [RelayCommand]
    private async Task Merge(WorkTaskRow row)
    {
        if (row is not { Worktree.Branch: { } branch, MainFolder: { } mainFolder }) return;
        try
        {
            if (await GitRepository.OpenAsync(row.Folder) is not { } own) return;
            if (await GitRepository.OpenAsync(mainFolder) is not { } main || (await main.StatusAsync()).Branch is not { } target)
            {
                Dialogs.ShowInfo(L["WorkMerge"], L["WorkMergeNowhere"]);
                return;
            }
            if (await main.IsMergingAsync())
            {
                Dialogs.ShowInfo(L["WorkMerge"], L["WorkMergeBusy"]);
                return;
            }
            if ((await own.StatusAsync()).Changes.Count > 0)
            {
                Dialogs.ShowInfo(L["WorkMerge"], L["WorkMergeUncommitted"]);
                return;
            }
            if (!Dialogs.Confirm(L["WorkMerge"], L.Tr("WorkMergeAsk", branch, target), L["WorkMergeOk"])) return;
            if ((await main.StatusAsync()).Branch != target) // 묻는 사이에 원래 폴더의 브랜치가 바뀌었다
            {
                await Merge(row);
                return;
            }
            await main.MergeAsync(branch);
            Dialogs.ShowInfo(L["WorkMerge"], L.Tr("WorkMerged", branch, target));
        }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex)) { Dialogs.ShowError(L.Tr("WorkMergeFailed", WorkPanelViewModel.Explain(ex))); }
        await _panel.RefreshAsync();
    }

    /// <summary>작업 폴더를 지운다. 브랜치는 합쳐졌을 때만 함께 지운다 — 커밋해 둔 것은 잃지 않는다.</summary>
    [RelayCommand]
    private async Task Remove(WorkTaskRow row)
    {
        if (row is not { Worktree: { } tree, MainFolder: { } mainFolder }) return;
        if (await HasOpenTabAsync(row.Folder))
        {
            Dialogs.ShowInfo(L["WorkRemove"], L["WorkRemoveOpen"]);
            return;
        }
        try
        {
            if (await GitRepository.OpenAsync(row.Folder) is not { } own) return;
            var main = await GitRepository.OpenAsync(mainFolder) ?? GitRepository.Bare(mainFolder);
            var status = await own.StatusAsync();
            if (status is { Branch: null, Head: not null } && await own.IsHeadLooseAsync())
            {
                Dialogs.ShowInfo(L["WorkRemove"], L["WorkRemoveLoose"]);
                return;
            }
            if (await own.HasInnerRepositoriesAsync())
            {
                Dialogs.ShowInfo(L["WorkRemove"], L["WorkRemoveInner"]);
                return;
            }
            int pending = status.Changes.Count;
            string ask = pending > 0 ? L.Tr("WorkRemoveDirtyAsk", row.Name, pending) : L.Tr("WorkRemoveAsk", row.Name);
            if (!Dialogs.Confirm(L["WorkRemove"], ask, L["WorkRemove"], danger: pending > 0)) return;
            await main.RemoveWorktreeAsync(tree, force: pending > 0);
            if (status.Branch is { } branch) await main.DeleteMergedBranchAsync(branch);
            _repositories.Remove(row.Folder);
        }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex)) { Dialogs.ShowError(WorkPanelViewModel.Explain(ex)); }
        await _panel.RefreshAsync();
    }

    private async Task<bool> HasOpenTabAsync(string folder)
    {
        var tabs = Workspace.Terminals.Sessions.Where(s => !s.IsExited).SelectMany(s => new[] { s.WorkingDirectory, WorkPanelViewModel.FolderOf(s) }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (tabs.Any(t => IsInside(t, folder))) return true;
        foreach (string tab in tabs) // 정션으로 연 탭은 경로가 다르다 — git 은 진짜 폴더를 안다
        {
            try { if (await GitRepository.OpenAsync(tab) is { } g && string.Equals(g.Root, folder, StringComparison.OrdinalIgnoreCase)) return true; }
            catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex)) { /* 저장소가 아니거나 없는 폴더 */ }
        }
        return false;
    }

    internal static bool IsInside(string folder, string parent) =>
        (Path.GetFullPath(folder).TrimEnd('\\') + "\\").StartsWith(Path.GetFullPath(parent).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- 새 작업

    /// <summary>새 일을 적는 칸이 펴져 있는지.</summary>
    [NotifyPropertyChangedFor(nameof(IsNotComposing))]
    [ObservableProperty] private bool _isComposing;

    public bool IsNotComposing => !IsComposing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _prompt = "";

    /// <summary>일의 이름(브랜치 이름이 된다). 비워 두면 시킨 말에서 짓는다.</summary>
    [ObservableProperty] private string _taskName = "";

    /// <summary>따로 떨어진 작업 폴더에서 시작할지.</summary>
    [ObservableProperty] private bool _isolated = true;

    /// <summary>고른 폴더가 git 저장소라 따로 떨어진 폴더를 만들 수 있는지.</summary>
    [ObservableProperty] private bool _canIsolate;

    public ObservableCollection<TaskProject> Projects { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private TaskProject? _project;

    public ObservableCollection<Profile> Accounts { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private Profile? _account;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isStarting;

    /// <summary>새 일을 적는 칸을 편다: 보고 있는 탭의 저장소와, 한도가 가장 여유 있는 계정을 골라 둔다.</summary>
    [RelayCommand]
    private void Compose()
    {
        var keep = Project;
        Projects.Clear();
        List<string> folders = [];
        if (_window.Selected is { Kind: TerminalKind.Chat or TerminalKind.Shell } current)
            folders.Add(Rows.FirstOrDefault(r => ReferenceEquals(r.Session, current))?.StartFolder ?? WorkPanelViewModel.FolderOf(current));
        folders.AddRange(Rows.Select(r => r.StartFolder).OfType<string>());
        folders.AddRange(Workspace.Launch.RecentFolders());
        foreach (string f in folders.Distinct(StringComparer.OrdinalIgnoreCase)) Projects.Add(new(f));
        if (keep is not null && !Projects.Contains(keep)) Projects.Add(keep);
        Accounts.Clear();
        foreach (var p in Workspace.Store.Data.Profiles.Where(Workspace.Store.HasCredentials)) Accounts.Add(p);
        Project = Projects.FirstOrDefault();
        _panel.Page = WorkPage.Tasks;
        _panel.IsOpen = true;
        IsComposing = false; // 이미 펴져 있어도 다시 펴서 입력칸이 포커스를 받게 한다 — 안 그러면 쓰는 글이 돌고 있는 대화로 들어간다
        IsComposing = true;
    }

    [RelayCommand]
    private void CancelCompose()
    {
        IsComposing = false;
        _window.Selected?.RequestFocus();
    }

    [RelayCommand]
    private void PickProject()
    {
        if (Dialogs.PickFolder(L["WorkPickProject"], Project?.Folder) is not { } folder) return;
        TaskProject picked = new(folder);
        if (!Projects.Contains(picked)) Projects.Insert(0, picked);
        Project = picked;
    }

    partial void OnProjectChanged(TaskProject? value)
    {
        if (value is null) return;
        // 일을 나눠 시키면 한 계정의 한도로 몰리지 않게, 고를 때마다 여유 있는 계정을 권한다.
        Account = Workspace.Launch.Suggest(value.Folder) is { } best && Accounts.Contains(best) ? best : Accounts.FirstOrDefault();
        _ = CheckProjectAsync(value);
    }

    private async Task CheckProjectAsync(TaskProject project)
    {
        bool can = false;
        try { can = await GitRepository.OpenAsync(project.Folder) is { } g && (await g.StatusAsync()).Head is not null; }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex)) { /* git 이 없으면 그 폴더에서 바로 시작한다 */ }
        if (project == Project) CanIsolate = can;
    }

    private bool CanStart() => Prompt.Trim().Length > 0 && Project is not null && Account is not null && !IsStarting;

    /// <summary>적은 일을 시킨다: (고르면) 작업 폴더를 새로 만들고, 거기서 claude 를 이 말로 시작한다.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        if (Project is not { } project || Account is not { } account) return;
        string prompt = Prompt.Trim();
        if (prompt.Length > MaxPrompt || !Launcher.FitsPrompt(prompt))
        {
            Dialogs.ShowInfo(L["WorkNewTask"], L.Tr("WorkPromptTooLong", MaxPrompt));
            return;
        }
        IsStarting = true;
        try
        {
            string typed = TaskName.Trim(), name = typed.Length > 0 ? typed : NameFrom(prompt);
            if (!(Isolated && CanIsolate))
            {
                if (!await LaunchAsync(account, project.Folder, new(name, prompt))) return;
            }
            else
            {
                if (await GitRepository.OpenAsync(project.Folder) is not { } repository) return;
                string branch = typed.Length > 0 ? string.Join('-', typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)) : name;
                if (!await repository.IsBranchNameAsync(branch)) throw new GitException(L.Tr("WorkBadBranch", branch));
                branch = Unused(branch, await repository.BranchesAsync());
                var tree = await repository.AddWorktreeAsync(branch);
                if (!await LaunchAsync(account, tree.Folder, new(name, prompt)))
                {
                    // 묻는 창에서 그만뒀다 — 방금 만든 빈 작업 폴더와 브랜치를 남기지 않는다.
                    await repository.RemoveWorktreeAsync(tree, force: false);
                    await repository.DeleteMergedBranchAsync(branch);
                    return;
                }
            }
            (Prompt, TaskName, IsComposing) = ("", "", false);
        }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex)) { Dialogs.ShowError(WorkPanelViewModel.Explain(ex)); }
        finally
        {
            IsStarting = false;
            _ = _panel.RefreshAsync();
        }
    }

    private async Task<bool> LaunchAsync(Profile p, string folder, TaskStart? task)
    {
        var group = _window.ActiveGroup;
        Workspace.PlaceNextIn(() => group);
        try { return await Workspace.Launch.LaunchNewWindowAsync(p, folder, inApp: true, askFolderAccount: false, task: task); }
        catch (Exception ex)
        {
            Dialogs.ShowError(ex.Message);
            return false;
        }
        finally { Workspace.ClearNextPlacement(); }
    }

    /// <summary>시킨 말의 앞 몇 낱말로 브랜치 이름을 짓는다("로그인 오류를 고쳐 줘" → "로그인-오류를-고쳐-줘").</summary>
    public static string NameFrom(string prompt)
    {
        string words = string.Concat(prompt.Split('\n')[0].Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' '));
        string name = "";
        foreach (string word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.Length > 0 && name.Length + word.Length >= 32) break;
            name += (name.Length > 0 ? "-" : "") + (word.Length > 32 ? word[..32] : word);
        }
        return name.Length > 0 ? name : "task";
    }

    private static string Unused(string name, IReadOnlyList<string> taken)
    {
        string free = name;
        for (int i = 2; taken.Contains(free, StringComparer.OrdinalIgnoreCase); i++) free = $"{name}-{i}";
        return free;
    }
}

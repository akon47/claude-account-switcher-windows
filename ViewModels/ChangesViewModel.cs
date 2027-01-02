using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using System.Windows.Data;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Git;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>무엇을 볼지: 커밋하지 않은 것(<paramref name="From"/> 이 null) · 이 브랜치에서 한 일 전부 · 커밋 하나.</summary>
public sealed record DiffScope(string Name, string? From = null, string? To = null, string? Detail = null);

/// <summary>바뀐 파일 목록의 한 줄.</summary>
public sealed record ChangeRow(GitChange Change, string Group, bool CanEdit)
{
    public string Name => Change.Path[(Change.Path.TrimEnd('/').LastIndexOf('/') + 1)..];

    public string Folder => Change.Path[..^Name.Length].TrimEnd('/');

    public string Letter => Change.Kind switch
    {
        GitChangeKind.Added or GitChangeKind.Untracked => "A", GitChangeKind.Deleted => "D", GitChangeKind.Renamed => "R", GitChangeKind.Conflicted => "!", _ => "M",
    };

    public string Tip => Change.OldPath is { } old ? $"{old}\n→ {Change.Path}" : Change.Path;

    public string? AddedText => Change.Added is > 0 and var n ? $"+{n}" : null;

    public string? RemovedText => Change.Removed is > 0 and var n ? $"−{n}" : null;

    public bool CanStage => CanEdit && !Change.Staged;

    public bool CanDiscard => CanStage && Change is { Kind: not GitChangeKind.Conflicted, IsSubmodule: false };

    public bool CanUnstage => CanEdit && Change.Staged;

    public bool IsSameFile(ChangeRow other) => Change.Path == other.Change.Path && Change.Staged == other.Change.Staged;
}

/// <summary>검토하며 적은 말 하나: 어느 파일의 몇째 줄에 대한 것인지와 그 줄들.</summary>
public sealed record ReviewNote(string Place, string Quote, string Text);

/// <summary>
/// 작업 패널의 "변경": 보고 있는 탭의 저장소에서 바뀐 파일과 내용. 줄을 골라 말을 적어 그 탭의 claude 에게 한꺼번에 보내고, 커밋에 넣고 · 커밋하고 ·
/// 올린다. 적던 커밋 메시지와 메모는 저장소마다 따로 남는다 — 여러 일을 오가며 본다.
/// </summary>
public sealed partial class ChangesViewModel : ObservableObject
{
    private const int MaxCommits = 30;
    private const int MaxQuotedLines = 12;

    private sealed class Draft
    {
        public string Message { get; set; } = "";
        public ObservableCollection<ReviewNote> Notes { get; } = [];
    }

    private static LocalizationManager L => LocalizationManager.Instance;

    private readonly TerminalWindowViewModel _window;
    private readonly WorkPanelViewModel _panel;
    private readonly Dictionary<string, Draft> _drafts = new(StringComparer.OrdinalIgnoreCase);
    private TerminalSession? _session;
    private string? _folder;
    private GitRepository? _repository;
    private string? _openedFolder;
    private string? _creatable;
    private GitStatus? _status;
    private string? _scopesKey;
    private bool _settingScopes;
    private bool _settingFiles;
    private Draft _draft = new();

    public ChangesViewModel(TerminalWindowViewModel window, WorkPanelViewModel panel)
    {
        (_window, _panel) = (window, panel);
        FilesView = new ListCollectionView(Files);
        FilesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ChangeRow.Group)));
        SelectedLines.CollectionChanged += (_, _) => AddNoteCommand.NotifyCanExecuteChanged();
    }

    private IDialogService Dialogs => _window.Workspace.Dialogs;

    // ---------------------------------------------------------------- 저장소

    /// <summary>저장소를 보일 수 없는 까닭(탭이 없음 · 저장소가 아님 · git 이 없음). 보일 수 있으면 null.</summary>
    [NotifyPropertyChangedFor(nameof(HasRepository), nameof(HasProblem))]
    [ObservableProperty] private string? _problem = "";

    public bool HasRepository => Problem is null;

    public bool HasProblem => Problem is not null;

    /// <summary>저장소가 아닌 폴더라 여기서 만들 수 있다.</summary>
    [ObservableProperty] private bool _canCreate;

    [ObservableProperty] private string _branch = "";

    [ObservableProperty] private string? _rootTip;

    /// <summary>"올리기 2" · "받기 3".</summary>
    [ObservableProperty] private string _pushText = "";

    [ObservableProperty] private string _pullText = "";

    /// <summary>git 이 사용자가 시킨 일을 하는 중이다.</summary>
    [ObservableProperty] private bool _isWorking;

    public ObservableCollection<DiffScope> Scopes { get; } = [];

    [ObservableProperty] private DiffScope? _scope;

    public ChangeRows Files { get; } = [];

    public ListCollectionView FilesView { get; }

    [ObservableProperty] private ChangeRow? _selected;

    /// <summary>파일이 하나도 없을 때의 말.</summary>
    [ObservableProperty] private string? _emptyText;

    [ObservableProperty] private string _filesText = "";

    [ObservableProperty] private bool _hasStaged;

    [ObservableProperty] private bool _hasUnstaged;

    /// <summary>커밋하지 않은 것을 보는 중이라 넣고 빼고 커밋할 수 있다.</summary>
    [ObservableProperty] private bool _canCommit;

    public ObservableCollection<TerminalMenuEntry> BranchMenu { get; } = [];

    // ---------------------------------------------------------------- 내용

    [ObservableProperty] private IReadOnlyList<DiffLine> _lines = [];

    /// <summary>내용 대신 보일 말(글이 아닌 파일 · 내용은 같고 이름만 바뀜).</summary>
    [ObservableProperty] private string? _diffNote;

    /// <summary>화면에서 고른 줄들(화면이 채워 준다).</summary>
    public ObservableCollection<object> SelectedLines { get; } = [];

    private FileDiff _diff = FileDiff.Empty;
    private ChangeRow? _diffRow;

    /// <summary>덩어리를 따로 넣거나 되돌릴 수 있는 내용인지.</summary>
    [ObservableProperty] private bool _canStageHunk;

    [ObservableProperty] private bool _canUnstageHunk;

    // ---------------------------------------------------------------- 메모 · 커밋 메시지

    [NotifyCanExecuteChangedFor(nameof(AddNoteCommand))]
    [ObservableProperty] private string _noteText = "";

    public ObservableCollection<ReviewNote> Notes => _draft.Notes;

    public bool HasNotes => Notes.Count > 0;

    public string SendText => L.Tr("WorkSendNotes", Notes.Count);

    public string Message
    {
        get => _draft.Message;
        set
        {
            if (_draft.Message == value) return;
            _draft.Message = value;
            OnPropertyChanged();
            CommitCommand.NotifyCanExecuteChanged();
        }
    }

    private void UseDraft(string root)
    {
        if (!_drafts.TryGetValue(root, out var draft)) _drafts[root] = draft = new();
        if (ReferenceEquals(draft, _draft)) return;
        _draft = draft;
        NoteText = "";
        OnPropertyChanged(nameof(Message));
        NotesChanged();
        CommitCommand.NotifyCanExecuteChanged();
    }

    private void NotesChanged()
    {
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(SendText));
    }

    // ---------------------------------------------------------------- 새로 읽기

    public void Follow(TerminalSession? session) => (_session, _folder) = (session, null);

    /// <summary>탭이 없는 작업 폴더도 본다(작업 목록에서 고른 것). 다른 탭을 고르면 다시 그 탭을 따라간다.</summary>
    public void LookAt(TerminalSession? session, string folder) => (_session, _folder) = (session, folder);

    private string? Folder => _folder ?? (_session is { } s ? WorkPanelViewModel.FolderOf(s) : null);

    public async Task RefreshAsync()
    {
        if (Folder is not { } folder)
        {
            Show(L["WorkNoTab"]);
            return;
        }
        try
        {
            if (_repository is null || !string.Equals(_openedFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                var opened = await GitRepository.OpenAsync(folder);
                if (folder != Folder) return; // 그사이 다른 탭으로 갔다 — 그 탭의 것을 곧 다시 묻는다
                if (opened is null)
                {
                    Show(L["WorkNoRepository"], canCreate: folder);
                    return;
                }
                bool other = _repository is null || !string.Equals(_repository.Root, opened.Root, StringComparison.OrdinalIgnoreCase);
                (_repository, _openedFolder) = (opened, folder);
                if (other)
                {
                    _scopesKey = null;
                    Files.Clear();
                    Selected = null;
                    ShowDiff(FileDiff.Empty);
                    UseDraft(opened.Root);
                }
            }
            var repository = _repository;
            var status = await repository.StatusAsync();
            if (!ReferenceEquals(repository, _repository) || folder != Folder) return;
            _status = status;
            Problem = null;
            CanCreate = false;
            Branch = status.Branch ?? L["WorkDetached"];
            RootTip = repository.Root;
            PushText = status.Ahead > 0 ? L.Tr("WorkPushCount", status.Ahead) : status.Upstream is null ? L["WorkPublish"] : L["WorkPush"];
            PullText = status.Behind > 0 ? L.Tr("WorkPullCount", status.Behind) : L["WorkPull"];
            await RefreshScopesAsync(repository, status);
            await RefreshFilesAsync(repository, status);
        }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex))
        {
            if (folder == Folder) Show(WorkPanelViewModel.Explain(ex));
        }
    }

    private void Show(string problem, string? canCreate = null)
    {
        (_repository, _openedFolder, _status, _scopesKey) = (null, null, null, null);
        _creatable = canCreate; // 탭을 바꾼 직후에 눌러도 이 말을 한 그 폴더에 만든다
        (Problem, CanCreate) = (problem, canCreate is not null);
        Files.Clear();
        Selected = null;
    }

    private async Task RefreshScopesAsync(GitRepository repository, GitStatus status)
    {
        string key = $"{status.Branch}\n{status.Head}";
        if (key == _scopesKey) return;
        var commits = await repository.LogAsync(MaxCommits);
        var start = await repository.BaseAsync(status.Branch);
        if (!ReferenceEquals(repository, _repository)) return;

        // 커밋하면 그 커밋이 목록에 더해진다 — 보던 것은 그대로 둔다.
        var (from, to, pending) = (Scope?.From, Scope?.To, Scope is null or { From: null });
        bool wasBranch = !pending && to is null;
        _settingScopes = true;
        Scopes.Clear();
        Scopes.Add(new(L["WorkUncommitted"]));
        if (start is var (name, commit)) Scopes.Add(new(L.Tr("WorkSinceBase", name), commit));
        foreach (var c in commits) Scopes.Add(new(c.Subject, GitRepository.Before(c), c.Id, $"{c.Author} · {c.At.LocalDateTime:g} · {c.Id[..8]}"));
        Scope = Scopes.FirstOrDefault(s => pending ? s.From is null : wasBranch ? s is { From: not null, To: null } : s.From == from && s.To == to) ?? Scopes[0];
        _settingScopes = false;
        _scopesKey = key;
    }

    partial void OnScopeChanged(DiffScope? value)
    {
        CanCommit = value is { From: null };
        if (!_settingScopes && value is not null) _ = _panel.RefreshAsync();
    }

    private async Task RefreshFilesAsync(GitRepository repository, GitStatus status)
    {
        if (Scope is not { } scope) return;
        var changes = scope.From is { } from ? await repository.ChangesAsync(from, scope.To) : status.Changes;
        if (!ReferenceEquals(repository, _repository) || !ReferenceEquals(scope, Scope)) return;

        bool editable = scope.From is null;
        List<ChangeRow> rows = [.. changes.OrderBy(c => c.Kind != GitChangeKind.Conflicted).ThenBy(c => !c.Staged).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
            .Select(c => new ChangeRow(c, !editable ? "" : c.Staged ? L["WorkStaged"] : c.Kind == GitChangeKind.Conflicted ? L["WorkConflicted"] : L["WorkUnstaged"], editable))];
        var selected = Selected;
        if (!rows.SequenceEqual(Files))
        {
            int at = selected is null ? 0 : Math.Max(0, Files.IndexOf(selected));
            _settingFiles = true; // 목록을 비우는 순간 고른 줄이 없어진다 — 보던 내용을 지우지 않는다
            Files.ReplaceAll(rows);
            // 보던 파일을 그대로 본다. 그 줄이 없어졌으면(커밋에 넣음 · 되돌림) 그 자리에 온 다음 파일을.
            Selected = selected is null ? Files.FirstOrDefault() : Files.FirstOrDefault(r => r.IsSameFile(selected)) ?? Files.ElementAtOrDefault(Math.Min(at, Files.Count - 1));
            _settingFiles = false;
        }
        int added = changes.Sum(c => c.Added ?? 0), removed = changes.Sum(c => c.Removed ?? 0);
        FilesText = changes.Count == 0 ? "" : L.Tr("WorkFilesCount", changes.Count) + (added + removed > 0 ? $"  +{added} −{removed}" : "");
        EmptyText = changes.Count > 0 ? null : editable ? L["WorkClean"] : L["WorkNoChanges"];
        (HasStaged, HasUnstaged) = (rows.Any(r => r.CanUnstage), rows.Any(r => r.CanStage));
        CommitCommand.NotifyCanExecuteChanged();
        await LoadDiffAsync();
    }

    partial void OnSelectedChanged(ChangeRow? value)
    {
        AddNoteCommand.NotifyCanExecuteChanged();
        if (!_settingFiles) _ = LoadDiffAsync();
    }

    private int _diffGeneration;

    private async Task LoadDiffAsync()
    {
        int generation = ++_diffGeneration;
        if (_repository is not { } repository || Selected is not { } row || Scope is not { } scope)
        {
            ShowDiff(FileDiff.Empty);
            return;
        }
        try
        {
            var diff = await repository.DiffAsync(row.Change, scope.From, scope.To);
            if (generation == _diffGeneration) ShowDiff(diff, row);
        }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex))
        {
            if (generation != _diffGeneration) return;
            ShowDiff(FileDiff.Empty);
            DiffNote = WorkPanelViewModel.Explain(ex);
        }
    }

    private void ShowDiff(FileDiff diff, ChangeRow? row = null)
    {
        (_diff, _diffRow) = (diff, row);
        // 이름이 바뀐 파일의 덩어리를 따로 빼면 이름 바꾸기까지 풀린다 — 파일째로만 다룬다.
        bool hunks = row is { CanEdit: true, Change.Kind: GitChangeKind.Modified } && !diff.Truncated && !row.Change.IsSubmodule;
        (CanStageHunk, CanUnstageHunk) = (hunks && !row!.Change.Staged, hunks && row!.Change.Staged);
        DiffNote = row is null ? null : diff.IsBinary ? L["WorkBinary"] : diff.Lines.Count == 0 ? L["WorkSameText"] : diff.Truncated ? L["WorkTruncated"] : null;
        if (!diff.Lines.SequenceEqual(Lines)) Lines = diff.Lines; // 그대로면 굴려 둔 자리와 고른 줄을 건드리지 않는다
    }

    // ---------------------------------------------------------------- git 에게 시키기

    /// <summary>저장소를 바꾸는 일 하나. 하는 동안 다른 일을 겹쳐 시키지 않고, 하지 못하면 git 의 말을 보인다. 했으면 true.</summary>
    /// <param name="asked">사용자에게 물어본 일이면 묻기 전에 보던 저장소 — 묻는 동안 탭이 스스로 닫혀 다른 저장소를 보게 됐어도 물어본 그곳에 한다.</param>
    private async Task<bool> DoAsync(Func<GitRepository, Task> act, GitRepository? asked = null)
    {
        if ((asked ?? _repository) is not { } repository || IsWorking) return false;
        IsWorking = true;
        try
        {
            await act(repository);
            return true;
        }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex))
        {
            Dialogs.ShowError(WorkPanelViewModel.Explain(ex));
            return false;
        }
        finally
        {
            IsWorking = false;
            _ = _panel.RefreshAsync();
        }
    }

    [RelayCommand]
    private Task Stage(ChangeRow? row) => (row ?? Selected) is { CanStage: true } r ? DoAsync(g => g.StageAsync(r.Change)) : Task.CompletedTask;

    [RelayCommand]
    private Task Unstage(ChangeRow? row) => (row ?? Selected) is { CanUnstage: true } r ? DoAsync(g => g.UnstageAsync(r.Change, _status?.Head is not null)) : Task.CompletedTask;

    [RelayCommand]
    private Task StageAll() => DoAsync(g => g.StageAllAsync());

    [RelayCommand]
    private Task UnstageAll() => DoAsync(g => g.UnstageAllAsync(_status?.Head is not null));

    [RelayCommand]
    private async Task Discard(ChangeRow? row)
    {
        if ((row ?? Selected) is not { CanDiscard: true } r || _repository is not { } asked) return;
        string ask = GitRepository.HasRecycleBin(asked.Root) ? "WorkDiscardAsk" : "WorkDiscardCopyAsk";
        if (Dialogs.Confirm(L["WorkDiscard"], L.Tr(ask, r.Change.Path), L["WorkDiscard"], danger: true)) await DoAsync(g => g.DiscardAsync(r.Change), asked);
    }

    [RelayCommand]
    private Task StageHunk(DiffLine? line)
    {
        var (diff, row, reverse) = (_diff, _diffRow, CanUnstageHunk);
        return line is null || row is null || !(CanStageHunk || reverse) ? Task.CompletedTask : DoAsync(g => ApplyAsync(g, row, diff, line, toIndex: true, reverse));
    }

    // 보이는 것이 지금 파일과 다르면(claude 가 그사이 고쳤다) 하지 않는다 — 같은 글이 되풀이되는 파일에서는 다른 자리에 맞을 수 있다.
    private static async Task ApplyAsync(GitRepository g, ChangeRow row, FileDiff diff, DiffLine line, bool toIndex, bool reverse)
    {
        if (!(await g.DiffAsync(row.Change)).IsSame(diff)) throw new GitException(L["WorkDiffChanged"]);
        await g.ApplyAsync(diff.Patch(line.Hunk, reverse), toIndex, reverse);
    }

    [RelayCommand]
    private async Task DiscardHunk(DiffLine? line)
    {
        var (diff, row, asked) = (_diff, _diffRow, _repository);
        if (line is null || row is null || !CanStageHunk) return;
        if (Dialogs.Confirm(L["WorkDiscard"], L["WorkDiscardHunkAsk"], L["WorkDiscard"], danger: true)) await DoAsync(g => ApplyAsync(g, row, diff, line, toIndex: false, reverse: true), asked);
    }

    private bool CanMakeCommit() => CanCommit && Message.Trim().Length > 0 && Files.Count > 0;

    /// <summary>커밋한다. 골라 넣은 것이 없으면 바뀐 것을 모두 넣는다(물어보고).</summary>
    [RelayCommand(CanExecute = nameof(CanMakeCommit))]
    private async Task Commit()
    {
        bool all = !Files.Any(f => f.Change.Staged);
        string message = Message.Trim();
        var (draft, asked) = (_draft, _repository);
        if (Files.Any(f => f.Change.Kind == GitChangeKind.Conflicted))
        {
            Dialogs.ShowInfo(L["WorkCommit"], L["WorkCommitConflicted"]);
            return;
        }
        if (all && !Dialogs.Confirm(L["WorkCommit"], L.Tr("WorkCommitAllAsk", Files.Count), L["WorkCommitAll"])) return;
        if (!await DoAsync(async g =>
        {
            if (all) await g.StageAllAsync();
            await g.CommitAsync(message);
        }, asked)) return;
        if (draft.Message.Trim() == message) draft.Message = ""; // 커밋하는 동안 다음 것을 적기 시작했으면 둔다
        OnPropertyChanged(nameof(Message));
        CommitCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private Task Push() => DoAsync(g => g.PushAsync(_status?.Upstream is not null));

    [RelayCommand]
    private Task Pull() => DoAsync(g => g.PullAsync());

    [RelayCommand]
    private Task Fetch() => DoAsync(g => g.FetchAsync());

    [RelayCommand]
    private async Task CreateRepository()
    {
        if (_creatable is not { } folder || !CanCreate) return;
        try { await GitRepository.CreateAsync(folder); }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex)) { Dialogs.ShowError(WorkPanelViewModel.Explain(ex)); }
        await _panel.RefreshAsync();
    }

    // ---------------------------------------------------------------- 브랜치

    [RelayCommand]
    private async Task LoadBranchMenu()
    {
        BranchMenu.Clear();
        BranchMenu.Add(new TerminalMenuEntry { Header = L["WorkNewBranch"], IsAccent = true, Command = new AsyncRelayCommand(NewBranchAsync) });
        BranchMenu.Add(new TerminalMenuEntry { Header = L["WorkFetch"], Command = FetchCommand });
        if (_repository is not { } repository) return;
        try
        {
            var branches = await repository.BranchesAsync();
            if (!ReferenceEquals(repository, _repository) || BranchMenu.Count > 2) return;
            foreach (string b in branches.Where(b => b != _status?.Branch).Take(25))
                BranchMenu.Add(new TerminalMenuEntry { Header = b.Replace("_", "__"), Command = new AsyncRelayCommand(() => SwitchAsync(b)) });
        }
        catch (Exception ex) when (WorkPanelViewModel.IsExpected(ex)) { /* 새 브랜치는 여전히 만들 수 있다 */ }
    }

    // 브랜치를 바꾸면 일하고 있는 claude 발밑의 파일이 바뀐다.
    private bool MayMoveFiles() => _repository is not { } g
        || !_window.Workspace.Terminals.Sessions.Any(s => s is { IsBusy: true, IsExited: false } && WorkTasksViewModel.IsInside(WorkPanelViewModel.FolderOf(s), g.Root))
        || Dialogs.Confirm(L["WorkSwitchTitle"], L["WorkSwitchBusy"], L["WorkSwitchOk"], danger: true);

    private async Task SwitchAsync(string branch)
    {
        var asked = _repository;
        if (MayMoveFiles()) await DoAsync(g => g.SwitchAsync(branch), asked);
    }

    private async Task NewBranchAsync()
    {
        var asked = _repository;
        if (Dialogs.ShowInput(L["WorkNewBranch"], L["WorkNewBranchMessage"]) is not { Length: > 0 } name) return;
        await DoAsync(async g =>
        {
            if (!await g.IsBranchNameAsync(name)) throw new GitException(L.Tr("WorkBadBranch", name));
            await g.CreateBranchAsync(name);
        }, asked);
    }

    // ---------------------------------------------------------------- 메모

    private bool CanAddNote() => NoteText.Trim().Length > 0 && Selected is not null;

    /// <summary>고른 줄(없으면 파일 전체)에 대한 말을 적어 둔다. 모아서 한꺼번에 보낸다.</summary>
    [RelayCommand(CanExecute = nameof(CanAddNote))]
    private void AddNote()
    {
        if (Selected is not { } row) return;
        var lines = Chosen();
        string place = row.Change.Path;
        int?[] numbers = [.. lines.Select(l => l.New ?? l.Old).Where(n => n is not null)];
        if (numbers.Length > 0) place += numbers.Min() == numbers.Max() ? $":{numbers.Min()}" : $":{numbers.Min()}-{numbers.Max()}";
        string quote = string.Join('\n', lines.Take(MaxQuotedLines).Select(Marked)) + (lines.Count > MaxQuotedLines ? "\n…" : "");
        Notes.Add(new(place, quote, NoteText.Trim()));
        NoteText = "";
        NotesChanged();
    }

    private List<DiffLine> Chosen() => [.. SelectedLines.OfType<DiffLine>().Where(l => l.Kind is not (DiffLineKind.Hunk or DiffLineKind.Note)).OrderBy(l => Lines.IndexOfReference(l))];

    private static string Marked(DiffLine l) => (l.Kind switch { DiffLineKind.Added => "+ ", DiffLineKind.Removed => "- ", _ => "  " }) + l.Text;

    [RelayCommand]
    private void RemoveNote(ReviewNote note)
    {
        Notes.Remove(note);
        NotesChanged();
    }

    /// <summary>
    /// 적어 둔 말들을 그 탭의 입력칸에 넣는다. 보내지는 않는다 — 읽어 보고 덧붙여 Enter 를 누르게.
    /// claude 가 입력을 받고 있을 때만 넣는다(<see cref="TerminalSession.ClaudeTakesTextAsync"/>). 아니면 적어 둔 말을 그대로 둔다.
    /// </summary>
    [RelayCommand]
    private async Task SendNotes()
    {
        // 방금 다른 탭으로 바꿨으면 보이는 말은 아직 앞 저장소의 것이다 — 곧 바뀐다.
        if (Notes.Count == 0 || _openedFolder is null || !string.Equals(_openedFolder, Folder, StringComparison.OrdinalIgnoreCase)) return;
        var (asked, repository) = (_session, _repository);
        bool ready = asked is not null && await asked.ClaudeTakesTextAsync();
        if (!ReferenceEquals(asked, _session) || !ReferenceEquals(repository, _repository)) return;
        if (!ready || asked is not { } s)
        {
            Dialogs.ShowInfo(L["WorkSendTitle"], asked is { Kind: TerminalKind.Chat, IsExited: false } ? L["WorkSendWaiting"] : L["WorkSendNoChat"]);
            return;
        }
        s.Paste(Compose(L["WorkNotesIntro"], Notes));
        Notes.Clear();
        NotesChanged();
        _window.SelectCommand.Execute(s);
        s.RequestFocus();
    }

    public static string Compose(string intro, IEnumerable<ReviewNote> notes)
    {
        StringBuilder text = new(intro);
        foreach (var note in notes)
        {
            text.Append("\n\n").Append(note.Place);
            if (note.Quote.Length > 0) text.Append("\n```diff\n").Append(note.Quote).Append("\n```");
            text.Append('\n').Append(note.Text);
        }
        return text.ToString();
    }

    [RelayCommand]
    private void CopyLines()
    {
        string text = string.Join(Environment.NewLine, Chosen().Select(l => l.Text));
        if (text.Length > 0) ClipboardHelper.TrySetText(text);
    }

    // ---------------------------------------------------------------- 파일

    private TerminalPath? PathOf(ChangeRow? row) => (row ?? Selected) is { } r && _repository is { } g ? new TerminalPath(g.FullPath(r.Change.Path), false) : null;

    [RelayCommand]
    private void OpenFile(ChangeRow? row)
    {
        if (PathOf(row) is { } path) TerminalPaths.Open(path);
    }

    [RelayCommand]
    private void RevealFile(ChangeRow? row)
    {
        if (PathOf(row) is { } path) TerminalPaths.Reveal(path);
    }

    [RelayCommand]
    private void CopyPath(ChangeRow? row)
    {
        if (PathOf(row) is { } path) ClipboardHelper.TrySetText(path.FullPath);
    }
}

/// <summary>한꺼번에 바꾸는 목록. 묶어 보이는 목록에 하나씩 더하면 수의 제곱만큼 느려진다(파일 2만 개에 1분).</summary>
public sealed class ChangeRows : ObservableCollection<ChangeRow>
{
    public void ReplaceAll(IEnumerable<ChangeRow> rows)
    {
        Items.Clear();
        foreach (var row in rows) Items.Add(row);
        OnPropertyChanged(new(nameof(Count)));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}

internal static class DiffLineOrder
{
    public static int IndexOfReference(this IReadOnlyList<DiffLine> lines, DiffLine line)
    {
        for (int i = 0; i < lines.Count; i++) if (ReferenceEquals(lines[i], line)) return i;
        return int.MaxValue;
    }
}

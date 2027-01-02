using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>대화 창 메뉴의 한 줄. 계정 줄은 <see cref="Children"/>(최근 폴더)을 가진다.</summary>
public sealed class TerminalMenuEntry
{
    public required string Header { get; init; }

    /// <summary>오른쪽 보조 글(이메일·상위 경로·남은 한도).</summary>
    public string? Gesture { get; init; }

    public string? Tip { get; init; }

    public IRelayCommand? Command { get; init; }

    /// <summary>강조색으로 보일 동작 줄("다른 폴더 선택…").</summary>
    public bool IsAccent { get; init; }

    public IReadOnlyList<TerminalMenuEntry>? Children { get; init; }
}

/// <summary>상태 막대의 한도 표시 하나(5시간 또는 주간): 이름 · 막대 · 남은 비율 · 초기화까지 남은 시간.</summary>
public sealed record UsageMeter(string Label, double Percent, string Text, SessionLevel Level, string Reset, string? Tip);

/// <summary>
/// 창 하나(대화 창 또는 떼어 낸 창): 칸의 나무(<see cref="Root"/>)와 쓰는 칸, 그리고 아래 상태 막대
/// (쓰는 칸에서 보이는 탭의 계정 · 플랜 · 폴더 · 모델 · 컨텍스트 · 남은 한도). 탭이 어느 칸에 있는지는
/// <see cref="TerminalWorkspace"/> 가 옮기고, 여기는 사용자 동작(새 탭·닫기·나누기·떼기)을 그 호출로 바꾼다.
/// 상태 막대의 한도는 계정의 값이다: 앱이 조회한 값과 그 계정의 탭들이 claude 에게 들은 값(실시간) 가운데 가장 새것.
/// </summary>
public sealed partial class TerminalWindowViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan UsagePollInterval = TimeSpan.FromSeconds(60);
    private const int MaxPathLength = 48;

    private static LocalizationManager L => LocalizationManager.Instance;

    private readonly DispatcherTimer _usageTimer;
    private TerminalSession? _watched;

    public TerminalWindowViewModel(TerminalWorkspace workspace, bool isMain)
    {
        Workspace = workspace;
        IsMain = isMain;
        _activeGroup = new PaneGroup(this) { IsActive = true };
        _root = _activeGroup;
        _activeGroup.PropertyChanged += OnActiveGroupPropertyChanged;
        // 초기화까지 남은 시간이 흐르므로 주기적으로 다시 그리고, 앱이 조회하는 한도도 그때 새로 받는다.
        _usageTimer = new DispatcherTimer(UsagePollInterval, DispatcherPriority.Background, (_, _) => _ = PollUsageAsync(), Dispatcher.CurrentDispatcher);
        _usageTimer.Stop();
        workspace.UsageReported += OnUsageReported;
        Panel = new WorkPanelViewModel(this);
    }

    // 같은 계정의 다른 탭이 새 한도를 들었다 — 보고 있는 탭의 막대도 따라 바꾼다.
    private void OnUsageReported(Profile p)
    {
        if (Selected?.Profile.Id == p.Id) RefreshFooter();
    }

    public TerminalWorkspace Workspace { get; }

    /// <summary>오른쪽의 작업 패널(작업 목록 · 변경 내용).</summary>
    public WorkPanelViewModel Panel { get; }

    /// <summary>대화 창인지(아니면 떼어 낸 창). 대화 창은 비어도 남고, X 로 닫으면 숨는다.</summary>
    public bool IsMain { get; }

    /// <summary>칸의 나무. 나누지 않았으면 탭 묶음 하나.</summary>
    [ObservableProperty]
    private PaneNode _root;

    /// <summary>
    /// 크게 보는 칸. 있으면 창에 이 칸만 보인다 — 다른 칸의 대화는 그대로 돌고, 배치도 그대로다(다시 누르면 돌아온다).
    /// 다른 칸을 쓰게 되거나(새 탭이 다른 칸에 열림 · 칸 옮기기) 칸이 하나만 남으면 저절로 풀린다.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(View))]
    private PaneGroup? _zoomed;

    /// <summary>창에 그릴 것: 크게 보는 칸이 있으면 그 칸, 아니면 칸의 나무 전체.</summary>
    public PaneNode View => Zoomed ?? Root;

    partial void OnZoomedChanged(PaneGroup? oldValue, PaneGroup? newValue)
    {
        if (oldValue is not null) oldValue.IsZoomed = false;
        if (newValue is not null) newValue.IsZoomed = true;
    }

    partial void OnRootChanged(PaneNode value)
    {
        if (Zoomed is { } zoomed && (value is not PaneSplit || !value.Groups.Contains(zoomed))) Zoomed = null;
        OnPropertyChanged(nameof(View));
        ToggleZoomCommand.NotifyCanExecuteChanged();
        EqualizePanesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>칸이 둘 이상인지(크게 보기 · 크기 맞추기가 뜻이 있는지).</summary>
    private bool HasPanes => Root is PaneSplit;

    /// <summary>이 탭의 칸(없으면 쓰는 칸)만 크게 보거나, 크게 보는 중이면 원래 배치로 돌아간다.</summary>
    [RelayCommand(CanExecute = nameof(HasPanes))]
    private void ToggleZoom(TerminalSession? session)
    {
        if (Zoomed is not null)
        {
            Zoomed = null;
            return;
        }
        if (!HasPanes) return;
        var group = session is not null ? Workspace.Find(session) : ActiveGroup;
        if (group is null || !ReferenceEquals(group.Window, this)) return;
        Workspace.Activate(group);
        Zoomed = group;
    }

    /// <summary>칸들의 크기를 같게 맞춘다.</summary>
    [RelayCommand(CanExecute = nameof(HasPanes))]
    private void EqualizePanes()
    {
        Workspace.Equalize(Root);
        Workspace.NotifyLayoutChanged();
    }

    /// <summary>지금 쓰는 칸. 새 탭이 여기에 열리고, 상태 막대는 이 칸에서 보이는 탭을 따른다.</summary>
    [ObservableProperty]
    private PaneGroup _activeGroup;

    /// <summary>상태 막대가 보여 주는 탭(쓰는 칸에서 보이는 탭).</summary>
    public TerminalSession? Selected => ActiveGroup.Selected;

    public bool HasSelection => Selected is not null;

    public bool HasSessions => Root.Groups.Any(g => g.Tabs.Count > 0);

    /// <summary>창의 기억된 자리. 대화 창의 것은 설정에, 떼어 낸 창의 것은 배치(<see cref="PaneLayout.Window"/>)에 적힌다.</summary>
    public WindowPlacement WindowPlacement => IsMain ? Workspace.Store.Data.TerminalWindowPlacement ??= new() : _placement;

    private WindowPlacement _placement = new();

    /// <summary>적어 둔 자리를 돌려준다(앱을 다시 켜고 떼어 낸 창을 되살릴 때 — 창을 만들기 전에).</summary>
    internal void RestorePlacement(WindowPlacement placement) => _placement = placement;

    /// <summary>대화 창에 탭이 하나도 남지 않았다 → 창을 숨긴다.</summary>
    public event Action? Emptied;

    internal void NotifyEmptied()
    {
        OnPropertyChanged(nameof(HasSessions));
        Emptied?.Invoke();
    }

    /// <summary>나무의 뿌리를 바꾼다(칸을 나누거나 접을 때 <see cref="TerminalWorkspace"/> 가 부른다).</summary>
    internal void SetRoot(PaneNode node)
    {
        node.Parent = null;
        Root = node;
    }

    partial void OnActiveGroupChanged(PaneGroup? oldValue, PaneGroup newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnActiveGroupPropertyChanged;
            oldValue.IsActive = false;
        }
        newValue.IsActive = true;
        newValue.PropertyChanged += OnActiveGroupPropertyChanged;
        if (Zoomed is not null && !ReferenceEquals(Zoomed, newValue)) Zoomed = null; // 다른 칸을 쓰게 됐다 — 그 칸이 보여야 한다
        OnSelectedChanged();
    }

    private void OnActiveGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaneGroup.Selected)) OnSelectedChanged();
    }

    private void OnSelectedChanged()
    {
        if (_watched is not null) _watched.PropertyChanged -= OnSelectedPropertyChanged;
        _watched = Selected;
        if (_watched is not null) _watched.PropertyChanged += OnSelectedPropertyChanged;

        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasSessions));
        DuplicateCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        foreach (var command in (IRelayCommand[])[FindCommand, SplitRightCommand, SplitDownCommand, MoveRightCommand, MoveDownCommand, DetachCommand]) command.NotifyCanExecuteChanged();
        _usageTimer.IsEnabled = _watched is not null;
        RefreshFooter();
        Panel.Follow(Selected);
        _ = RefreshCommandsAsync();
        _ = PollUsageAsync();
    }

    private void OnSelectedPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TerminalSession.Status) or nameof(TerminalSession.IsExited))
        {
            RefreshFooter();
            _ = RefreshCommandsAsync();
        }
        else if (e.PropertyName is nameof(TerminalSession.Update) or nameof(TerminalSession.McpChanged)) RefreshUpdate();
        // 일이 끝난 순간: 마지막 답이 다 적혔다.
        else if (e.PropertyName == nameof(TerminalSession.IsBusy) && _watched is { IsBusy: false }) _ = RefreshCommandsAsync();
    }

    // ---------------------------------------------------------------- 탭 동작

    /// <summary>명령의 대상: 넘겨받은 탭, 없으면 쓰는 칸에서 보이는 탭.</summary>
    private TerminalSession? Target(TerminalSession? session) => session ?? Selected;

    [RelayCommand]
    private void Select(TerminalSession? session)
    {
        if (session is null || Workspace.Find(session) is not { } group) return;
        group.Selected = session;
        Workspace.Activate(group);
    }

    /// <summary>
    /// 탭을 닫는다. 대화는 기록에 남아 "최근 대화"에서 이어할 수 있으므로 보통은 묻지 않는다 — claude 가 한창 일하는 중일 때만
    /// 확인한다(하던 작업이 멈춘다).
    /// </summary>
    [RelayCommand]
    private void Close(TerminalSession? session)
    {
        if (Target(session) is not { } s) return;
        if (s is { IsBusy: true, IsExited: false, Kind: TerminalKind.Chat }
            && !Workspace.Dialogs.Confirm(L["TermCloseTitle"], L.Tr("TermCloseBusy", s.Profile.Name), L["TermCloseOk"], L["TermCloseKeep"], danger: true))
            return;
        Workspace.Terminals.Close(s);
    }

    /// <summary>
    /// 가장 최근에 닫은 탭의 대화를 같은 계정·같은 폴더에서 다시 연다(지금 쓰는 칸에). 대화 기록이 남아 있으면 그 대화를 잇고,
    /// 한 마디도 주고받지 않아 기록이 없으면 같은 곳에 새 탭을 연다.
    /// </summary>
    [RelayCommand]
    private async Task ReopenClosed()
    {
        if (Workspace.TakeClosed() is not { } closed) return;

        var group = ActiveGroup;
        Workspace.PlaceNextIn(() => group);
        bool opened = false;
        try
        {
            bool isActive = closed.Profile.Id == Workspace.Store.Data.ActiveProfileId;
            var entry = await Task.Run(() => Workspace.Sessions.ListForProfile(closed.Profile, isActive).FirstOrDefault(e => e.SessionId == closed.SessionId));
            opened = entry is not null
                ? await Workspace.Launch.ResumeAsync(entry, closed.Profile, inApp: true)
                : await Workspace.Launch.LaunchNewWindowAsync(closed.Profile, closed.WorkingDirectory, inApp: true, askFolderAccount: false);
        }
        catch (Exception ex) { Workspace.Dialogs.ShowError(ex.Message); }
        finally
        {
            Workspace.ClearNextPlacement();
            if (!opened) Workspace.ReturnClosed(closed); // 권한 확인 등에서 그만뒀다 — 다음에 다시 열 수 있게
        }
    }

    /// <summary>켜져 있는 채로 새 MCP 서버를 불러오는 claude 의 명령과, 그렇게 되는 것을 확인한 버전(문서에는 플러그인 이야기만 있다).</summary>
    private const string ReloadCommandText = "/reload-plugins";
    private static readonly Version ReloadMinVersion = new(2, 1, 358);

    /// <summary>
    /// 바뀐 MCP 서버를 이 탭의 claude 가 쓰게 한다: 새 서버가 더해지기만 했으면 끄지 않고 명령 하나로, 아니면 대화를 이은 채 다시 시작해서(버튼에 그렇게 적혀 있다).
    /// </summary>
    [RelayCommand]
    private async Task ReloadMcp()
    {
        if (Selected is not { Kind: TerminalKind.Chat } s) return;
        if (s.IsExited || s.McpNeedsRestart)
        {
            await Restart(s);
            return;
        }
        if (s.IsBusy || s.NeedsAttention)
        {
            Workspace.Dialogs.ShowInfo(L["TermMcpTitle"], L["TermMcpBusy"]);
            return;
        }
        string configDir = s.Profile.ConfigDir;
        string? id = Workspace.Terminals.Describe(s).SessionId;
        string? running = await Task.Run(() => ClaudeSessions.LiveSessions(configDir).FirstOrDefault(live => live.SessionId == id)?.Version);
        if (!IsOpen(s)) return; // 기다리는 사이에 탭을 닫았다 — 할 말이 없다
        if (ClaudeCli.ParseVersion(running) is not { } version || version < ReloadMinVersion)
        {
            s.McpNeedsRestart = true; // 그 명령으로 되는지 모르는 버전이다 — 버튼도 그렇게 바꾸고 묻는다
            if (Workspace.Dialogs.Confirm(L["TermRestart"], L["TermRestartTip"], L["TermRestartOk"])) await Restart(s);
            return;
        }
        if (await s.RunClaudeCommandAsync(ReloadCommandText)) s.MarkMcpLoaded();
        else if (IsOpen(s)) Workspace.Dialogs.ShowInfo(L["TermMcpTitle"], L["TermMcpDraft"]);
    }

    private bool IsOpen(TerminalSession s) => Workspace.Terminals.Sessions.Contains(s);

    /// <summary>옛 claude 가 대화 기록을 마저 적고 끝나기를 기다리는 시간. 넘으면 그냥 연다.</summary>
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Claude 를 다시 시작한다: 같은 자리에서 같은 대화를 잇는다. 켜질 때만 읽는 설정을 바꿨거나 claude 가 이상할 때 쓴다.
    /// 일하는 중이거나 답을 기다리는 중이거나 뒤에서 명령이 돌고 있으면 그 일이 멈추므로 먼저 묻는다.
    /// </summary>
    [RelayCommand]
    private async Task Restart(TerminalSession? session)
    {
        if (Target(session) is not { Kind: TerminalKind.Chat } s) return;
        bool stopsWork = await StopsWorkAsync(s);
        if (!IsOpen(s) || (stopsWork && !ConfirmStop())) return;
        try
        {
            if (await Workspace.Launch.PrepareRestartAsync(s) is not var (command, tab)) return;
            // 준비(claude 업데이트 등)하는 사이에 닫혔거나, 쉬고 있던 claude 가 일을 시작했을 수 있다.
            if (!IsOpen(s) || (!stopsWork && await StopsWorkAsync(s) && !ConfirmStop()) || !IsOpen(s)) return;
            var fresh = Workspace.Replace(s, command, tab);
            string configDir = s.Profile.ConfigDir;
            long deadline = Environment.TickCount64 + (long)ExitWait.TotalMilliseconds;
            while (Environment.TickCount64 < deadline
                && await Task.Run(() => ClaudeSessions.LiveSessions(configDir).Any(live => live.SessionId == tab.SessionId))) await Task.Delay(100);
            fresh.Start();
        }
        catch (Exception ex) { Workspace.Dialogs.ShowError(ex.Message); }
        finally { Workspace.ClearNextPlacement(); }

        bool ConfirmStop() => Workspace.Dialogs.Confirm(L["TermRestart"], L["TermRestartBusy"], L["TermRestartOk"], L["TermCloseKeep"], danger: true);
    }

    // 지금 다시 시작하면 멈추는 일이 있는지.
    private async Task<bool> StopsWorkAsync(TerminalSession s)
    {
        if (s.IsExited) return false;
        if (s.IsBusy || s.NeedsAttention) return true;
        var tab = Workspace.Terminals.Describe(s);
        string configDir = s.Profile.ConfigDir;
        return await Task.Run(() => ClaudeSessions.Find(ClaudeSessions.LiveSessions(configDir), tab.SessionId, tab.WorkingDirectory)) is { RunsShell: true };
    }

    /// <summary>
    /// 탭에 이름을 붙인다(같은 폴더의 탭 여럿을 내 말로 구분). 폴더·주제로 된 원래 이름을 그대로 두고 확인하면 붙인 이름을 떼고
    /// 다시 자동으로 돌아간다.
    /// </summary>
    [RelayCommand]
    private void Rename(TerminalSession? session)
    {
        if (Target(session) is not { Kind: TerminalKind.Chat } s) return;
        if (Workspace.Dialogs.ShowInput(L["TermRenameTitle"], L.Tr("TermRenameMessage", s.Profile.Name), s.TabDetail, L.Tr("TermRenameHint", s.AutoDetail)) is not { } name) return;
        while (s.Successor is { } next) s = next; // 이름을 적는 사이에 다시 시작됐다 — 이어받은 탭의 이름이다
        s.CustomName = name.Length == 0 || name == s.AutoDetail ? null : name;
    }

    [RelayCommand]
    private void NextTab() => StepTab(+1);

    [RelayCommand]
    private void PreviousTab() => StepTab(-1);

    /// <summary>쓰는 칸의 몇째 탭으로(Ctrl+1~8). 9 는 몇 개든 마지막 탭이다(브라우저와 같게).</summary>
    [RelayCommand]
    private void GoToTab(string number)
    {
        var tabs = ActiveGroup.Tabs;
        int index = number == "9" ? tabs.Count - 1 : int.Parse(number, System.Globalization.CultureInfo.InvariantCulture) - 1;
        if (index >= 0 && index < tabs.Count) ActiveGroup.Selected = tabs[index];
    }

    /// <summary>이 탭에서 글 찾기(Ctrl+Shift+F · 탭 메뉴): 대화 탭은 대화 기록에서, 명령 탭은 화면과 지나간 출력에서.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Find(TerminalSession? session)
    {
        if ((session ?? Selected) is { } tab) Workspace.Dialogs.ShowFind(tab);
    }

    /// <summary>단축키 목록을 보인다(F1 · [+] 메뉴).</summary>
    [RelayCommand]
    private void ShowShortcuts() => Workspace.Dialogs.ShowShortcuts();

    [RelayCommand]
    private void ShowSettings() => Workspace.Dialogs.ShowSettings();

    /// <summary>지난 대화를 훑어보고 이어하는 창.</summary>
    [RelayCommand]
    private void ShowHistory() => Workspace.Dialogs.ShowSessionBrowser();

    private void StepTab(int delta)
    {
        var tabs = ActiveGroup.Tabs;
        if (tabs.Count < 2 || Selected is not { } current) return;
        ActiveGroup.Selected = tabs[(tabs.IndexOf(current) + delta + tabs.Count) % tabs.Count];
    }

    /// <summary>다음 칸으로(끝에서는 처음으로 돌아간다).</summary>
    [RelayCommand]
    private void NextPane() => StepPane(+1);

    [RelayCommand]
    private void PreviousPane() => StepPane(-1);

    private void StepPane(int delta)
    {
        var groups = Root.Groups.ToList();
        if (groups.Count < 2) return;
        Workspace.Activate(groups[(groups.IndexOf(ActiveGroup) + delta + groups.Count) % groups.Count]);
    }

    /// <summary>
    /// 답을 기다리는 다음 탭으로(칸 · 떼어 낸 창을 가리지 않고 차례로). 기다리는 탭이 없으면 안 보는 사이 끝난 다음 탭으로, 그것도 없으면 그대로 있는다.
    /// </summary>
    [RelayCommand]
    private void NextWaiting()
    {
        if (Workspace.NextWaiting(Selected) is not { } next) return;
        Select(next);
        Workspace.Show(next); // 다른 창에 있는 탭일 수 있다
    }

    /// <summary>같은 계정·같은 폴더로 같은 칸에 탭을 하나 더 연다.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task Duplicate(TerminalSession? session) =>
        Target(session) is { } s && Workspace.Find(s) is { } group ? OpenAsync(s.Profile, s.WorkingDirectory, () => group, sameAsTab: true) : Task.CompletedTask;

    /// <summary>같은 저장소의 따로 떨어진 작업 폴더(git worktree)에서 새 탭을 연다 — 이 탭과 서로 파일을 덮지 않고 나란히 일하게.</summary>
    [RelayCommand]
    private Task OpenWorktree(TerminalSession? session) =>
        Target(session) is { } s && Workspace.Find(s) is { } group
            ? OpenAsync(s.Profile, s.WorkingDirectory, () => group, sameAsTab: true, worktree: true) : Task.CompletedTask;

    // ---------------------------------------------------------------- 탭 메뉴를 열 때 정해지는 것

    /// <summary>탭 메뉴의 "이 폴더는 항상 '회사' 계정으로".</summary>
    [ObservableProperty] private string _folderAccountText = "";

    /// <summary>메뉴를 연 탭의 폴더에 바로 그 계정이 정해져 있는지(✓).</summary>
    [ObservableProperty] private bool _isFolderAccountSet;

    /// <summary>메뉴를 연 탭의 폴더가 git 저장소인지(worktree 는 저장소에서만 된다).</summary>
    [ObservableProperty] private bool _canOpenWorktree;

    /// <summary>메뉴를 연 탭이 대화 탭인지(다시 시작할 claude 가 있다).</summary>
    [ObservableProperty] private bool _canRestart;

    [RelayCommand]
    private async Task TabMenuOpenedAsync(TerminalSession? session)
    {
        if (Target(session) is not { } s) return;
        FolderAccountText = L.Tr("TermFolderAccount", s.Profile.Name);
        IsFolderAccountSet = FolderAccounts.Exact(Workspace.Store.Data, s.WorkingDirectory)?.ProfileId == s.Profile.Id;
        CanOpenWorktree = false;
        CanRestart = s.Kind == TerminalKind.Chat;
        LoadContinueMenu(s); // 하위 메뉴가 열릴 때 채우면 늦다 — 빈 항목은 하위 메뉴로 치지 않아 열리지 않는다

        // 끊긴 네트워크 폴더는 답이 20초 넘게 걸린다 — 메뉴를 붙잡아 두지 않고 뒤에서 묻는다. 그사이 다른 탭의 메뉴를 열었으면 버린다.
        _menuTab = s;
        bool repository = s.Kind == TerminalKind.Chat && await Task.Run(() => GitFolder.IsRepository(s.WorkingDirectory));
        if (_menuTab == s) CanOpenWorktree = repository;
    }

    private TerminalSession? _menuTab;

    /// <summary>이 탭의 폴더에 이 탭의 계정을 정해 둔다(이미 그렇게 돼 있으면 푼다).</summary>
    [RelayCommand]
    private void ToggleFolderAccount(TerminalSession? session)
    {
        if (Target(session) is not { Kind: TerminalKind.Chat } s) return;
        var data = Workspace.Store.Data;
        if (FolderAccounts.Exact(data, s.WorkingDirectory)?.ProfileId == s.Profile.Id) FolderAccounts.Remove(data, s.WorkingDirectory);
        else FolderAccounts.Set(data, s.WorkingDirectory, s.Profile.Id);
        Workspace.Store.Save();
    }

    /// <summary>같은 계정·같은 폴더의 새 탭을 오른쪽 칸에 연다(칸을 나눈다).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task SplitRight(TerminalSession? session) => SplitNewAsync(session, SplitSide.Right);

    /// <summary>같은 계정·같은 폴더의 새 탭을 아래 칸에 연다.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task SplitDown(TerminalSession? session) => SplitNewAsync(session, SplitSide.Bottom);

    // 칸은 탭이 실제로 열리는 순간에 만든다 — 폴더 선택이나 권한 확인에서 취소하면 빈 칸이 남지 않는다.
    private Task SplitNewAsync(TerminalSession? session, SplitSide side) =>
        Target(session) is { } s && Workspace.Find(s) is { } group
            ? OpenAsync(s.Profile, s.WorkingDirectory, () => Workspace.IsPlaced(group) ? Workspace.AddGroupBeside(group, side) : null, sameAsTab: true)
            : Task.CompletedTask;

    /// <summary>이 탭을 오른쪽에 새 칸을 만들어 옮긴다.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void MoveRight(TerminalSession? session) => MoveToSplit(session, SplitSide.Right);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void MoveDown(TerminalSession? session) => MoveToSplit(session, SplitSide.Bottom);

    private void MoveToSplit(TerminalSession? session, SplitSide side)
    {
        if (Target(session) is { } s && Workspace.Find(s) is { } group) Workspace.Split(s, group, side);
    }

    /// <summary>이 탭을 새 창으로 떼어 낸다.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Detach(TerminalSession? session)
    {
        if (Target(session) is { } s) Workspace.Detach(s);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void OpenFolder(TerminalSession? session)
    {
        if (Target(session) is not { } s || !FolderProbe.MayExist(s.WorkingDirectory)) return;
        try { Process.Start(new ProcessStartInfo(SystemTools.Explorer, $"\"{s.WorkingDirectory}\"") { UseShellExecute = true }); }
        catch { /* 탐색기를 못 열어도 탭은 그대로 */ }
    }

    // ---------------------------------------------------------------- 글자 크기

    [RelayCommand]
    private void ZoomIn() => SetFontSize((short)(TerminalAppearance.FontSize + 1));

    [RelayCommand]
    private void ZoomOut() => SetFontSize((short)(TerminalAppearance.FontSize - 1));

    [RelayCommand]
    private void ZoomReset() => SetFontSize(TerminalAppearance.DefaultFontSize);

    // 값을 설정에 남기는 것은 앱이 한다(Ctrl + 휠로 바꾼 것도 같은 길로 저장된다).
    private static void SetFontSize(short size) => TerminalAppearance.FontSize = size;

    // ---------------------------------------------------------------- 새 탭 메뉴

    /// <summary>칸의 [+] 메뉴를 채운다: (보고 있는 탭과 같은 곳) + 계정 ▸ 최근 폴더 · 다른 폴더 선택…. 새 탭은 그 칸에 열린다.</summary>
    internal void FillNewTabMenu(PaneGroup group)
    {
        Workspace.Activate(group);
        var menu = group.NewTabMenu;
        menu.Clear();
        menu.Add(new TerminalMenuEntry { Header = L["WorkNewTaskMenu"], Tip = L["WorkNewTaskTip"], IsAccent = true, Gesture = "Ctrl+Shift+N", Command = Panel.Tasks.ComposeCommand });
        if (group.Selected is { Kind: TerminalKind.Chat } current)
        {
            menu.Add(new TerminalMenuEntry
            {
                Header = L.Tr("TermNewSame", current.Profile.Name, current.FolderName),
                Tip = current.WorkingDirectory,
                Command = new AsyncRelayCommand(() => OpenAsync(current.Profile, current.WorkingDirectory, () => group, sameAsTab: true)),
            });
        }

        if (group.Selected is { Kind: TerminalKind.Chat or TerminalKind.Shell } here)
        {
            menu.Add(new TerminalMenuEntry
            {
                Header = L.Tr("TermNewShell", here.Profile.Name, here.FolderName),
                Tip = here.WorkingDirectory + "\n" + L["TermNewShellTip"],
                Command = new AsyncRelayCommand(() => OpenShellAsync(here.Profile, here.WorkingDirectory, () => group)),
            });
        }

        if (Workspace.LastClosed is { } closed)
        {
            menu.Add(new TerminalMenuEntry
            {
                Header = L.Tr("TermReopenClosed", closed.Profile.Name, closed.Label),
                Gesture = "Ctrl+Shift+Z",
                Tip = closed.WorkingDirectory,
                Command = ReopenClosedCommand,
            });
        }

        var folders = Workspace.Launch.RecentFolders();
        if (folders.Count > 0 && Workspace.Store.Data.Profiles.Count(Workspace.Store.HasCredentials) > 1)
        {
            // 폴더만 고르면 계정은 앱이 고른다(정해 둔 계정 → 가장 여유 있는 계정). 어느 계정으로 열릴지는 오른쪽에 미리 보인다.
            List<TerminalMenuEntry> suggested = [];
            foreach (string dir in folders)
            {
                if (Workspace.Launch.Suggest(dir) is not { } best) continue;
                var row = SessionMenuEntry.ForFolder(dir, new AsyncRelayCommand(() => OpenAsync(best, dir, () => group)));
                suggested.Add(new TerminalMenuEntry { Header = row.Header, Gesture = "→ " + best.Name, Tip = row.Tip, Command = row.Command });
            }
            menu.Add(new TerminalMenuEntry { Header = L["LaunchSuggested"], Tip = L["LaunchSuggestedTip"], Children = suggested });
        }
        foreach (var p in Workspace.Store.Data.Profiles.Where(Workspace.Store.HasCredentials))
        {
            List<TerminalMenuEntry> children = [];
            foreach (string dir in folders)
            {
                var row = SessionMenuEntry.ForFolder(dir, new AsyncRelayCommand(() => OpenAsync(p, dir, () => group)));
                children.Add(new TerminalMenuEntry { Header = row.Header, Gesture = row.Gesture, Tip = row.Tip, Command = row.Command });
            }
            children.Add(new TerminalMenuEntry { Header = L["CtxLaunchPick"], IsAccent = true, Command = new AsyncRelayCommand(() => OpenAsync(p, null, () => group)) });
            menu.Add(new TerminalMenuEntry { Header = p.Name, Gesture = p.Identity, Children = children });
        }

        if (menu.Count == 0) menu.Add(new TerminalMenuEntry { Header = L["TrayNoProfiles"] });
        menu.Add(new TerminalMenuEntry { Header = L["KeysTitle"], Gesture = "F1", Command = ShowShortcutsCommand });
    }

    private async Task OpenShellAsync(Profile p, string folder, Func<PaneGroup?> placement)
    {
        Workspace.PlaceNextIn(placement);
        try { await Workspace.Launch.OpenShellAsync(p, folder); }
        catch (Exception ex) { Workspace.Dialogs.ShowError(ex.Message); }
        finally { Workspace.ClearNextPlacement(); }
    }

    /// <summary>이 계정으로 탭을 열어 <paramref name="placement"/> 가 가리키는 칸에 놓는다. 폴더가 null 이면 묻는다.</summary>
    /// <param name="sameAsTab">열려 있는 탭과 같은 계정·폴더다(폴더에 정해 둔 계정을 다시 묻지 않는다).</param>
    private async Task OpenAsync(Profile p, string? folder, Func<PaneGroup?> placement, bool sameAsTab = false, bool worktree = false)
    {
        Workspace.PlaceNextIn(placement);
        try
        {
            if (folder is null) await Workspace.Launch.LaunchNewWindowAsync(p, inApp: true);
            else await Workspace.Launch.LaunchNewWindowAsync(p, folder, inApp: true, askFolderAccount: !sameAsTab, worktree: worktree);
        }
        catch (Exception ex) { Workspace.Dialogs.ShowError(ex.Message); }
        finally { Workspace.ClearNextPlacement(); }
    }

    // ---------------------------------------------------------------- 다른 계정으로 이어하기

    /// <summary>"다른 계정으로 이어하기" 메뉴: 이 탭의 대화를 넘겨받을 수 있는 다른 계정들(남은 한도와 함께). 열릴 때 채운다.</summary>
    public ObservableCollection<TerminalMenuEntry> ContinueMenu { get; } = [];

    [RelayCommand]
    private void LoadContinueMenu(TerminalSession? session)
    {
        ContinueMenu.Clear();
        if (Target(session) is not { } s) return;
        var store = Workspace.Store;
        foreach (var p in store.Data.Profiles.Where(p => p.Id != s.Profile.Id && store.HasCredentials(p)))
        {
            ContinueMenu.Add(new TerminalMenuEntry
            {
                Header = p.Name,
                Gesture = p.LastUsage is { } usage ? UsageFormatter.InlineWithAge(usage) : p.Identity,
                Tip = p.Identity,
                Command = new AsyncRelayCommand(() => ContinueAsAsync(s, p)),
            });
        }
        if (ContinueMenu.Count == 0) ContinueMenu.Add(new TerminalMenuEntry { Header = L["TermContinueNone"] });
    }

    /// <summary>
    /// 이 탭의 대화를 다른 계정으로 이어한다(한도를 다 썼을 때): 대화 기록을 그 계정으로 복사해 같은 칸에 새 탭으로 연다.
    /// 어느 대화인지는 claude 가 알려 준 대화 ID 로 안다 — 아직 한 마디도 주고받지 않은 탭은 이어할 대화가 없다.
    /// </summary>
    private async Task ContinueAsAsync(TerminalSession session, Profile dest)
    {
        var dialogs = Workspace.Dialogs;
        if (session.Status?.SessionId is not { Length: > 0 } id)
        {
            dialogs.ShowInfo(L["TermContinueTitle"], L["TermContinueNoSession"]);
            return;
        }

        var source = session.Profile;
        bool isActive = source.Id == Workspace.Store.Data.ActiveProfileId;
        var entry = await Task.Run(() => Workspace.Sessions.ListForProfile(source, isActive).FirstOrDefault(e => e.SessionId == id));
        if (entry is null)
        {
            dialogs.ShowInfo(L["TermContinueTitle"], L["TermContinueNoSession"]);
            return;
        }

        var group = Workspace.Find(session);
        Workspace.PlaceNextIn(() => group is { Tabs.Count: > 0 } ? group : null);
        try { await Workspace.Launch.ResumeAsync(entry, dest, inApp: true); }
        catch (Exception ex) { dialogs.ShowError(ex.Message); }
        finally { Workspace.ClearNextPlacement(); }
    }

    // ---------------------------------------------------------------- Claude 가 적어 준 명령

    /// <summary>보고 있는 탭의 마지막 답에 적힌 명령들(<see cref="CommandBlocks"/>). 고르면 내용을 보여 주고 아래 칸의 셸에서 돌린다.</summary>
    public ObservableCollection<TerminalMenuEntry> CommandMenu { get; } = [];

    /// <summary>상태 막대의 [명령 실행 ▾] 글자. 명령이 없으면 null — 버튼도 보이지 않는다.</summary>
    [ObservableProperty] private string? _commandsText;

    private int _commandsGen;

    /// <summary>메뉴의 명령들이 어느 탭의 어느 대화 것인지.</summary>
    private TerminalSession? _commandsSource;
    private string? _commandsTranscript;

    private async Task RefreshCommandsAsync()
    {
        int gen = ++_commandsGen;
        // 명령 탭을 보고 있을 때는 그 명령을 적어 준 대화의 것 — 다음 명령도 거기서 바로 고르게.
        var session = Selected switch
        {
            { Kind: TerminalKind.Chat, IsExited: false } chat => chat,
            { Kind: TerminalKind.Shell } shell => Root.Groups.SelectMany(g => g.Tabs).FirstOrDefault(t => t is { Kind: TerminalKind.Chat, IsExited: false }
                && t.Profile.Id == shell.Profile.Id && t.WorkingDirectory == shell.WorkingDirectory),
            _ => null,
        };
        string? transcript = session?.Status?.TranscriptPath;
        if (!ReferenceEquals(session, _commandsSource) || transcript != _commandsTranscript)
        {
            // 다른 대화의 명령을 새 명령을 읽는 동안 남겨 두면, 그 사이에 눌러 엉뚱한 대화의 명령을 돌리게 된다.
            (_commandsSource, _commandsTranscript) = (session, transcript);
            CommandMenu.Clear();
            CommandsText = null;
        }
        IReadOnlyList<CommandBlock> blocks = [];
        if (transcript is not null)
        {
            await Task.Delay(400); // claude 는 상태를 알린 뒤에 기록을 적을 수 있다
            if (gen != _commandsGen) return;
            blocks = await Task.Run(() => CommandBlocks.FromTranscript(transcript));
        }
        if (gen != _commandsGen) return;

        CommandMenu.Clear();
        foreach (var block in blocks)
        {
            CommandMenu.Add(new TerminalMenuEntry
            {
                Header = block.FirstLine.Length > 70 ? block.FirstLine[..70] + "…" : block.FirstLine,
                Gesture = block.LineCount > 1 ? L.Tr("TermRunLines", block.LineCount) : null,
                Tip = block.Text,
                Command = new RelayCommand(() => RunCommandBlock(session!, block)),
            });
        }
        CommandsText = blocks.Count > 0 ? L.Tr("TermRunCommands", blocks.Count) : null;
    }

    // 메뉴에는 첫 줄만 보이므로, 돌리기 전에 전체를 보여 주고 확인받는다.
    private void RunCommandBlock(TerminalSession session, CommandBlock block)
    {
        // 쓰던 명령 탭에서 이어 돌리면 그 탭에서 cd 한 폴더에서 돈다 — 대화의 폴더라고 말하지 않는다.
        string ask = Workspace.Launch.FindReusableShell(session, block) is { } shell
            ? L.Tr("TermRunAskReuse", L.Tr("TermRunAdminNote", session.WorkingDirectory) + "\n\n" + block.Text, shell.TabDetail)
            : L.Tr("TermRunAsk", block.Text, session.WorkingDirectory);
        var admin = LaunchService.PrepareAdminCommand(session, block);
        switch (Workspace.Dialogs.Choose(L["TermRunTitle"], ask, L["TermRunOk"], admin is null ? null : L["TermRunAdmin"]))
        {
            case DialogChoice.Cancel: return;
            case DialogChoice.Other:
                try { Launcher.Start(admin!, runAsAdmin: true); }
                catch (Exception ex) { Workspace.Dialogs.ShowError(ex.Message); }
                return;
        }
        if (Workspace.Find(session) is not { } group) return;
        // 명령 탭이 이미 어느 칸에 있으면 그 칸에, 없으면 아래에 칸을 나눠 대화와 결과를 함께 본다.
        Workspace.PlaceNextIn(() => Root.Groups.FirstOrDefault(g => g.Tabs.Any(t => t.Kind == TerminalKind.Shell)) ?? Workspace.AddGroupBeside(group, SplitSide.Bottom));
        try
        {
            if (Workspace.Launch.RunCommand(session, block) is { } reused)
            {
                Select(reused);
                Workspace.Show(reused); // 다른 창에 있는 탭일 수 있다
            }
        }
        catch (Exception ex) { Workspace.Dialogs.ShowError(ex.Message); }
        finally { Workspace.ClearNextPlacement(); }
    }

    [RelayCommand]
    private void SavePlacement() => Workspace.Store.Save();

    // ---------------------------------------------------------------- 상태 막대

    [ObservableProperty] private string _footerName = "";
    [ObservableProperty] private string? _footerIdentity;
    [ObservableProperty] private string _planLabel = "";
    [ObservableProperty] private PlanKind _planKind;
    [ObservableProperty] private string _folderText = "";
    [ObservableProperty] private string? _folderTip;

    /// <summary>모델 이름(+ 생각 깊이). claude 가 알려 주기 전에는 null — 자리도 차지하지 않는다.</summary>
    [ObservableProperty] private string? _modelText;

    /// <summary>대화가 컨텍스트를 얼마나 채웠는지. 첫 답이 오기 전에는 null.</summary>
    [ObservableProperty] private UsageMeter? _context;

    /// <summary>주 한도(5시간, 그 한도가 없는 플랜이면 주간).</summary>
    [ObservableProperty] private UsageMeter? _primaryUsage;

    /// <summary>5시간 한도가 있을 때 함께 보이는 주간 한도.</summary>
    [ObservableProperty] private UsageMeter? _secondaryUsage;

    /// <summary>한도 막대 대신 보일 글: API 키 계정의 "종량제"/"서버 정책", 로그인이 끝난 계정의 "다시 로그인 필요".</summary>
    [ObservableProperty] private string? _usageNote;

    [ObservableProperty] private string? _usageNoteTip;

    [ObservableProperty] private bool _usageNoteIsWarning;

    /// <summary>이 계정의 한도를 다 썼다 → 상태 막대에 [다른 계정으로 이어하기]를 보인다.</summary>
    [ObservableProperty] private bool _isLimitReached;

    /// <summary>도는 claude 보다 새 버전이 설치됐을 때의 버튼 글(누르면 대화를 이은 채 다시 시작). 없으면 null — 버튼도 보이지 않는다.</summary>
    [ObservableProperty] private string? _updateText;

    [ObservableProperty] private string? _updateTip;

    // MCP 버튼이 떠 있는 동안에는 미룬다 — 다시 시작 버튼 둘을 나란히 두지 않는다(그 버튼으로 다시 시작해도 새 버전이 된다).
    private void RefreshUpdate() =>
        (UpdateText, UpdateTip) = Selected is { IsExited: false, McpChanged: false, Update: { } update }
            ? (L.Tr("TermUpdateReady", update.Installed), L.Tr("TermUpdateTip", update.Running, update.Installed)) : (null, null);

    internal void RefreshFooter()
    {
        RefreshUpdate();
        (ModelText, Context, PrimaryUsage, SecondaryUsage, UsageNote, UsageNoteTip, UsageNoteIsWarning, IsLimitReached) = (null, null, null, null, null, null, false, false);
        if (Selected is not { } s)
        {
            (FooterName, FooterIdentity, PlanLabel, PlanKind, FolderText, FolderTip) = ("", null, "", PlanKind.None, "", null);
            return;
        }

        var p = s.Profile;
        FooterName = p.Name;
        FooterIdentity = p.Identity;
        PlanLabel = p.PlanLabel;
        PlanKind = PlanFormatter.KindOf(p.PlanLabel);
        FolderText = s.Kind == TerminalKind.Login ? L["TermLoginTab"] : ShortPath(s.WorkingDirectory);
        FolderTip = s.Kind == TerminalKind.Login ? null : s.WorkingDirectory + "\n" + L["TermOpenFolderTip"];

        var status = s.Status;
        ModelText = status?.Model is { Length: > 0 } model ? (status.Effort is { Length: > 0 } effort ? $"{model} · {effort}" : model) : null;
        Context = status?.ContextUsedPercent is { } used
            ? new UsageMeter(L["TermContext"], used, $"{used:0}%", used switch { >= 90 => SessionLevel.Low, >= 70 => SessionLevel.Medium, _ => SessionLevel.High }, "", L["TermContextTip"])
            : null;

        if (p.IsApiKey)
        {
            bool anthropic = ApiKeyAccount.IsAnthropic(p.ApiBaseUrl);
            UsageNote = L[anthropic ? "UsagePayg" : "UsageCustom"];
            UsageNoteTip = anthropic ? L["UsagePaygTip"] : L.Tr("UsageCustomTip", p.ApiHost);
            return;
        }

        // 로그인이 풀렸으면 남아 있는 한도는 옛 값이다 — 그것을 보이면 왜 안 되는지 알 수 없다.
        if (p.NeedsRelogin)
        {
            (UsageNote, UsageNoteIsWarning) = (L["StatusExpired"], true);
            return;
        }

        // 한도는 계정의 것이다: 앱이 조회한 값과 이 계정의 탭들이 claude 에게 들은 값 가운데 가장 새것(TerminalWorkspace 가 계정에 모아 둔다).
        // 이 탭이 들은 값을 한 번 더 합쳐도 결과는 같다 — 모으기 전에 그려지는 순간을 위한 것이다.
        var usage = SessionUsage.Merge(p.LastUsage, status?.Session, status?.Weekly, DateTimeOffset.Now);
        var (session, weekly) = (usage.Session, usage.Weekly);
        if (session is null && weekly is null) return;

        string tip = UsageFormatter.Detail(usage);
        if (session is not null && !usage.WeeklyExhausted)
        {
            PrimaryUsage = Meter(L["TermUsageSession"], session, usage, tip);
            if (weekly is not null) SecondaryUsage = Meter(L["SessionWeeklyLabel"], weekly, usage, tip);
        }
        else if (weekly is not null)
        {
            PrimaryUsage = Meter(L["SessionWeeklyLabel"], weekly, usage, tip);
        }
        IsLimitReached = s.Kind == TerminalKind.Chat && AccountAdvisor.Headroom(usage, DateTimeOffset.Now) <= 0;
        if (IsLimitReached && UsageFormatter.ResetsLeft(usage, DateTimeOffset.Now) is { } resets)
            (UsageNote, UsageNoteTip) = (L.Tr("TermResetsNote", resets.Left), tip);
    }

    /// <summary>긴 경로는 끝(지금 있는 폴더) 쪽을 남기고 앞을 줄인다.</summary>
    private static string ShortPath(string path) => path.Length <= MaxPathLength ? path : "…" + path[^(MaxPathLength - 1)..];

    private static UsageMeter Meter(string label, UsageWindow window, SessionUsage usage, string tip)
    {
        double percent = window.RemainingPercent;
        var level = percent switch { _ when usage.IsOutdated(window, DateTimeOffset.Now) => SessionLevel.Unknown, >= 50 => SessionLevel.High, >= 20 => SessionLevel.Medium, _ => SessionLevel.Low };
        string reset = window.ResetsAt is { } at && at > DateTimeOffset.Now ? "↻ " + UsageFormatter.Remaining(at - DateTimeOffset.Now) : "";
        return new UsageMeter(label, percent, $"{percent:0}%", level, reset, tip);
    }

    /// <summary>보고 있는 탭의 계정 한도를 조회한다(서비스가 5분 캐시). claude 가 알려 주기 전·알려 주지 않는 값(모델별 한도)을 메운다.</summary>
    private async Task PollUsageAsync()
    {
        var store = Workspace.Store;
        if (Selected?.Profile is not { IsApiKey: false } p || !ProfileStore.HasLogin(p)) { RefreshFooter(); return; }
        try
        {
            var result = await Workspace.Usage.GetSessionUsageAsync(store.CredentialSources(p), p.Id);
            if (result.Usage is { } usage) p.LastUsage = usage;
            if (result.State != UsageState.Unavailable) p.NeedsRelogin = result.NeedsRelogin;
            Workspace.ShareUsage(p);
        }
        catch { /* 조회 실패 — 직전 값으로 둔다 */ }
        RefreshFooter();
    }

    public void Dispose()
    {
        _usageTimer.Stop();
        Panel.Dispose();
        Workspace.UsageReported -= OnUsageReported;
        if (_watched is not null) _watched.PropertyChanged -= OnSelectedPropertyChanged;
        ActiveGroup.PropertyChanged -= OnActiveGroupPropertyChanged;
    }
}

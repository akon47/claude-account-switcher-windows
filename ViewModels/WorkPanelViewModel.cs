using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Git;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

public enum WorkPage { Tasks, Changes }

/// <summary>
/// 대화 창 오른쪽의 작업 패널: 동시에 돌고 있는 일 전부(<see cref="Tasks"/>)와, 보고 있는 탭의 저장소에서 바뀐 것(<see cref="Changes"/>).
/// 닫혀 있거나 창이 보이지 않으면 git 을 부르지 않는다.
/// </summary>
public sealed partial class WorkPanelViewModel : ObservableObject, IDisposable
{
    public const double MinWidth = 340, DefaultWidth = 460;

    private readonly TerminalWindowViewModel _window;
    private readonly DispatcherTimer _timer;
    private TimeSpan _rest = TimeSpan.Zero;
    private long _restingSince;
    private Task _refreshing = Task.CompletedTask;
    private bool _again;

    public WorkPanelViewModel(TerminalWindowViewModel window)
    {
        _window = window;
        Tasks = new WorkTasksViewModel(window, this);
        Changes = new ChangesViewModel(window, this);
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
        _timer.Stop();
        _isOpen = window.IsMain && Data?.WorkPanelOpen == true;
        window.Workspace.Terminals.Changed += CountWaiting;
        CountWaiting();
    }

    private Models.AppData? Data => _window.Workspace.Store?.Data;

    public WorkTasksViewModel Tasks { get; }

    public ChangesViewModel Changes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Width), nameof(LeastWidth), nameof(SplitterWidth), nameof(LeastWindowWidth), nameof(OpenPage))]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTasksPage), nameof(IsChangesPage), nameof(OpenPage))]
    private WorkPage _page = WorkPage.Changes;

    /// <summary>도구 줄에서 펴져 있다고 표시할 쪽(닫혀 있으면 -1).</summary>
    public int OpenPage => IsOpen ? (int)Page : -1;

    /// <summary>답을 기다리는 탭의 수(모든 창). 패널이 닫혀 있어도 도구 줄의 배지로 보인다.</summary>
    [ObservableProperty] private int _waitingCount;

    public bool IsTasksPage { get => Page == WorkPage.Tasks; set { if (value) Page = WorkPage.Tasks; } }

    public bool IsChangesPage { get => Page == WorkPage.Changes; set { if (value) Page = WorkPage.Changes; } }

    /// <summary>패널이 놓인 열의 너비. 경계를 끌면 화면이 바꿔 준다.</summary>
    public GridLength Width
    {
        get => new(IsOpen ? Math.Max(MinWidth, Data?.WorkPanelWidth ?? DefaultWidth) : 0);
        set { if (IsOpen && value.IsAbsolute && Data is { } data) data.WorkPanelWidth = value.Value; }
    }

    public double LeastWidth => IsOpen ? MinWidth : 0;

    /// <summary>창을 줄일 수 있는 끝. 패널을 펴 두면 그 옆의 대화에 탭 하나는 보일 만큼 남긴다.</summary>
    public double LeastWindowWidth => IsOpen ? 656 : 560;

    public GridLength SplitterWidth => new(IsOpen ? 5 : 0);

    /// <summary>패널이 실제로 화면에 보이는지(창을 닫아 두었거나 최소화했으면 아니다). 화면이 알려 준다.</summary>
    [ObservableProperty] private bool _isShown;

    partial void OnIsShownChanged(bool value) => Wake();

    partial void OnPageChanged(WorkPage value) => Wake();

    partial void OnIsOpenChanged(bool value)
    {
        if (Data is { } data && _window.IsMain)
        {
            data.WorkPanelOpen = value;
            _window.Workspace.Store.Save();
        }
        Wake();
    }

    private void Wake()
    {
        _timer.IsEnabled = IsOpen && IsShown;
        if (_timer.IsEnabled) _ = RefreshAsync();
    }

    /// <summary>그 쪽을 편다. 이미 그 쪽이 펴져 있으면 닫는다(단축키 · 도구 줄의 버튼).</summary>
    [RelayCommand]
    private void Toggle(WorkPage page)
    {
        if (IsOpen && Page == page) Close();
        else (Page, IsOpen) = (page, true);
    }

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        _window.Selected?.RequestFocus(); // 사라진 칸에 포커스가 남으면 치는 글이 어디에도 안 들어간다
    }

    /// <summary>창에서 다른 탭을 보게 됐다.</summary>
    public void Follow(TerminalSession? session)
    {
        Changes.Follow(session);
        if (_timer.IsEnabled) _ = RefreshAsync();
    }

    private void Tick()
    {
        Tasks.RefreshStates();
        // 저장소가 커서 한 번 보는 데 오래 걸리면 그만큼 드물게 본다 — PC 를 git 으로 바쁘게 두지 않는다.
        if (Stopwatch.GetElapsedTime(_restingSince) >= _rest) _ = RefreshAsync();
    }

    /// <summary>git 에게 지금 모습을 다시 묻는다. 묻는 중에 또 부르면 끝난 뒤 한 번 더 묻고, 부른 쪽은 그것까지 기다린다.</summary>
    public Task RefreshAsync()
    {
        _again = true;
        return _refreshing.IsCompleted ? _refreshing = AskAsync() : _refreshing;
    }

    private async Task AskAsync()
    {
        while (_again)
        {
            _again = false;
            long started = Stopwatch.GetTimestamp();
            if (Page == WorkPage.Tasks) await Tasks.RefreshAsync();
            else await Changes.RefreshAsync();
            _rest = TimeSpan.FromMilliseconds(Math.Clamp(Stopwatch.GetElapsedTime(started).TotalMilliseconds * 8, 2000, 60_000));
            _restingSince = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>그 탭이 지금 일하는 폴더. claude 가 worktree 에 들어가면 탭을 연 폴더와 다르다.</summary>
    public static string FolderOf(TerminalSession session) => session.Status?.Folder is { Length: > 0 } folder ? folder : session.WorkingDirectory;

    /// <summary>git 이 하지 못한 까닭을 사용자에게 보일 말로.</summary>
    public static string Explain(Exception ex) => ex switch
    {
        FileNotFoundException => LocalizationManager.Instance["WorkNoGit"],
        TimeoutException => LocalizationManager.Instance["WorkTimeout"],
        _ => ex.Message,
    };

    public static bool IsExpected(Exception ex) => ex is GitException or FileNotFoundException or TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException;

    private void CountWaiting() => WaitingCount = _window.Workspace.Terminals.Sessions.Count(s => s.NeedsAttention);

    public void Dispose()
    {
        _timer.Stop();
        _window.Workspace.Terminals.Changed -= CountWaiting;
    }
}

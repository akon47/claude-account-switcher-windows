using System.Diagnostics;
using System.Net.Http;
using System.Windows.Shell;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>업데이트 창이 지금 보여 주는 단계.</summary>
public enum UpdateStage
{
    /// <summary>새 버전이 있는지 묻는 중</summary>
    Checking,

    /// <summary>지금 버전이 최신</summary>
    UpToDate,

    /// <summary>새 버전이 있다. 받을지 묻는다.</summary>
    Available,

    /// <summary>받는 중(진행률·속도·남은 시간)</summary>
    Downloading,

    /// <summary>받은 것을 적용하려고 앱을 다시 시작하는 중</summary>
    Applying,

    /// <summary>확인하거나 받는 데 실패했다.</summary>
    Error,
}

/// <summary>
/// 업데이트 창 하나로 확인 → 안내 → 내려받기 → 적용까지 이어 간다. 이 앱은 다시 시작해도 끊기는 일이 없으므로(띄워 둔 claude 창은
/// 그대로 남는다) 다 받으면 더 묻지 않고 바로 적용한다.
/// <para>화면 구성과 흐름은 Simple Remote Desktop·SimpleVPN 의 업데이트 창과 같다. 한쪽을 고치면 나머지도 맞춘다.</para>
/// </summary>
public sealed partial class UpdateWindowViewModel(UpdateCoordinator updates, IDialogService dialogs) : ObservableObject, IProgress<UpdateProgress>
{
    private static readonly TimeSpan ProgressUiInterval = TimeSpan.FromMilliseconds(150);

    private static LocalizationManager L => LocalizationManager.Instance;

    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private CancellationTokenSource? _cancellation;
    private UpdateInfo? _release;

    // "그만 받을까요?"를 묻는 동안 — 답을 듣기 전에는 다 받아도 설치로 넘어가지 않는다.
    private TaskCompletionSource? _cancelQuestion;
    private bool _isDownloadFailed;
    private readonly DownloadRateEstimator _rate = new();
    private long _reportedAt;
    private long _received;

    /// <summary>창을 닫아 달라는 요청.</summary>
    public event Action? CloseRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDone), nameof(IsError), nameof(ShowsProgress), nameof(ShowsVersions), nameof(ShowsNotes),
        nameof(HasPrimary), nameof(HasSecondary), nameof(HasSkip), nameof(PrimaryText), nameof(SecondaryText))]
    [NotifyCanExecuteChangedFor(nameof(PrimaryCommand), nameof(SecondaryCommand), nameof(SkipCommand))]
    private UpdateStage _stage = UpdateStage.Checking;

    // 글이 아니라 글을 만드는 방법을 들고 있는다 — 창이 열린 채 언어를 바꾸면 다시 만든다(RefreshTexts).
    private Func<string> _headline = () => L["UpdChecking"];
    private Func<string> _detail = () => L["UpdWait"];

    public string Headline { get => _headline(); set { _headline = () => value; OnPropertyChanged(); } }

    public string Detail { get => _detail(); set { _detail = () => value; OnPropertyChanged(); } }

    [ObservableProperty] private string _newVersionText = "";
    [ObservableProperty] private string _sizeText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNotes))]
    private string _releaseNotes = "";

    /// <summary>0~1</summary>
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _percentText = "";

    /// <summary>막대 아래 글: "31.2 MB / 55.7 MB  ·  12.4 MB/s  ·  남은 시간 약 4초"</summary>
    [ObservableProperty] private string _progressDetail = "";
    [ObservableProperty] private bool _isIndeterminate = true;
    [ObservableProperty] private TaskbarItemProgressState _taskbarState;

    public string CurrentVersionText => updates.CurrentVersionText;

    /// <summary>앱 그림에 초록 확인 표시를 붙일 단계인지.</summary>
    public bool IsDone => Stage is UpdateStage.UpToDate or UpdateStage.Applying;

    /// <summary>앱 그림에 빨간 느낌표를 붙일 단계인지.</summary>
    public bool IsError => Stage == UpdateStage.Error;

    public bool ShowsProgress => Stage is UpdateStage.Checking or UpdateStage.Downloading or UpdateStage.Applying;

    public bool ShowsVersions => Stage is UpdateStage.Available or UpdateStage.Downloading or UpdateStage.Applying;

    public bool ShowsNotes => ShowsVersions && ReleaseNotes.Length > 0;

    public bool HasPrimary => Stage is UpdateStage.Available or UpdateStage.Error;

    public bool HasSecondary => Stage != UpdateStage.Applying;

    public bool HasSkip => Stage == UpdateStage.Available;

    public string PrimaryText => Stage == UpdateStage.Error ? L["UpdRetry"] : L["UpdNowFull"];

    public string SecondaryText => Stage switch
    {
        UpdateStage.Checking or UpdateStage.Downloading => L["DlgCancel"],
        UpdateStage.Available => L["UpdLater"],
        _ => L["SetClose"],
    };

    /// <summary>
    /// 창이 열린 뒤 부른다. 찾아 둔 새 버전이 있으면 그 안내에서 시작하고, 아니면 새로 확인한다.
    /// 찾아 둔 것을 보여 주는 동안에도 조용히 다시 확인해서, 그 뒤에 더 새 버전이 나왔으면 그것으로 바꾼다.
    /// </summary>
    public async Task StartAsync()
    {
        if (updates.Available is not { } known)
        {
            await CheckAsync();
            return;
        }

        ShowAvailable(known);
        var latest = await updates.LatestAsync(known);
        if (Stage != UpdateStage.Available || !ReferenceEquals(_release, known)) return; // 기다리는 사이 사용자가 받기 시작했다 — 받기 직전에 다시 확인한다
        if (latest is null) ShowUpToDate();
        else if (latest.Tag != known.Tag) ShowAvailable(latest);
    }

    /// <summary>창이 닫힐 때 부른다. 받는 중이면 취소하고, 관리 창의 안내 띠는 배지로 접는다.</summary>
    public void OnClosing()
    {
        _cancellation?.Cancel();
        updates.DismissNotice();
    }

    public void Report(UpdateProgress value)
    {
        // 내려받기 스레드에서 조각마다 불린다 → 화면은 간격을 두고 갱신한다.
        _received = value.Received;
        _rate.Update(value.Received);
        long now = Stopwatch.GetTimestamp();
        if (value.Received < value.Total && Stopwatch.GetElapsedTime(_reportedAt, now) < ProgressUiInterval) return;
        _reportedAt = now;

        List<string> parts = [value.Total > 0 ? $"{ByteFormatter.FormatBytes(value.Received)} / {ByteFormatter.FormatBytes(value.Total)}" : ByteFormatter.FormatBytes(value.Received)];
        if (_rate.BytesPerSecond is { } speed) parts.Add(ByteFormatter.FormatSpeed(speed));
        if (value.Total > 0 && _rate.EstimateRemaining(value.Total - value.Received) is { } left) parts.Add(ByteFormatter.FormatRemainingTime(left));
        string detail = string.Join("  ·  ", parts);
        _ui?.Post(_ => ShowProgress(value, detail), null);
    }

    private void ShowProgress(UpdateProgress value, string detail)
    {
        if (Stage != UpdateStage.Downloading) return; // 늦게 도착한 보고가 다음 단계의 글을 덮지 않게

        ProgressDetail = detail;
        if (value.Total <= 0) return;
        Progress = (double)value.Received / value.Total;
        PercentText = $"{Progress * 100:0}%";
        IsIndeterminate = false;
        TaskbarState = TaskbarItemProgressState.Normal;
    }

    private async Task CheckAsync()
    {
        Show(UpdateStage.Checking, () => L["UpdChecking"], () => L["UpdWait"]);
        IsIndeterminate = true;
        TaskbarState = TaskbarItemProgressState.Indeterminate;
        _cancellation = new CancellationTokenSource();
        try
        {
            var info = await updates.CheckAsync(_cancellation.Token);
            await Task.Delay(300, _cancellation.Token); // 창이 깜빡이지 않게 아주 짧게는 보여 둔다
            if (info is not null) ShowAvailable(info);
            else ShowUpToDate();
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { CloseRequested?.Invoke(); }
        catch (Exception ex) { ShowError(() => L["UpdCheckFailed"], ex); }
    }

    private void ShowUpToDate()
    {
        TaskbarState = TaskbarItemProgressState.None;
        Show(UpdateStage.UpToDate, () => L["UpdNone"], () => $"{CurrentVersionText}  ·  {L["UpdLatestBody"]}");
    }

    private void ShowAvailable(UpdateInfo info)
    {
        SetRelease(info);
        TaskbarState = TaskbarItemProgressState.None;
        Show(UpdateStage.Available, () => L["UpdNewTitle"], () => L["UpdBannerBody"]);
    }

    private void SetRelease(UpdateInfo info)
    {
        _release = info;
        NewVersionText = UpdateCoordinator.VersionText(info);
        SizeText = info.Size > 0 ? ByteFormatter.FormatBytes(info.Size) : "";
        ReleaseNotes = Services.ReleaseNotes.Format(info.Notes);
    }

    [RelayCommand(CanExecute = nameof(HasPrimary))]
    private async Task Primary()
    {
        if (Stage == UpdateStage.Error && !_isDownloadFailed)
        {
            await CheckAsync(); // 확인하지 못했던 것 — 다시 확인한다
            return;
        }

        // 받다가 실패했으면 이어서 받는다. 어느 쪽이든 받기 직전에 최신 버전을 다시 확인한다.
        _isDownloadFailed = false;
        if (_release is { } info && updates.ConfirmStart()) await DownloadAsync(info);
    }

    private async Task DownloadAsync(UpdateInfo info)
    {
        ProgressDetail = L["UpdWait"];
        Show(UpdateStage.Downloading, () => L["UpdDownloadingTitle"], () => L["UpdBannerBody"]);
        Progress = 0;
        PercentText = "";
        IsIndeterminate = true;
        TaskbarState = TaskbarItemProgressState.Indeterminate;
        _received = 0;
        _rate.Reset();
        _cancellation = new CancellationTokenSource();
        VerifiedInstaller? installer = null;
        try
        {
            // 찾아 둔 뒤에 더 새 버전이 나왔으면 그것을 받는다 — 안 그러면 한 단계 낮은 버전이 깔려 업데이트를 또 해야 한다.
            if (await updates.LatestAsync(info, _cancellation.Token) is not { } latest)
            {
                ShowUpToDate();
                return;
            }

            if (latest.Tag != info.Tag) SetRelease(info = latest);
            installer = await updates.DownloadAsync(info, this, _cancellation.Token);
            if (_cancelQuestion is { } question) await question.Task;
            _cancellation.Token.ThrowIfCancellationRequested();

            ProgressDetail = "";
            Show(UpdateStage.Applying, () => L["UpdApplying"], () => L["UpdApplyingBody"]);
            IsIndeterminate = true;
            TaskbarState = TaskbarItemProgressState.Indeterminate;
            await Task.Delay(900, _cancellation.Token); // 창이 왜 꺼지는지 읽을 시간
            updates.Install(installer);
            installer = null; // 설치 프로그램이 돌고 있다 — 앱이 끝날 때까지 쥐고 있는다
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { CloseRequested?.Invoke(); }
        catch (UpdateVerificationException ex)
        {
            // 서명이 없거나 맞지 않는다 — 설치하지 않는다. "그래도 설치"는 없다: 다시 시도하면 처음부터 다시 받아 확인한다.
            _isDownloadFailed = true;
            ShowError(() => L["UpdVerifyFailed"], ex);
        }
        catch (Exception ex)
        {
            _isDownloadFailed = true;
            ShowError(() => L["UpdDownloadFailed"], ex);
        }
        finally { installer?.Dispose(); } // 창을 닫았거나 실행이 막혔다 — 쥐고 있으면 다시 받을 때 그 파일을 바꾸지 못한다
    }

    [RelayCommand(CanExecute = nameof(HasSecondary))]
    private void Secondary()
    {
        if (Stage is UpdateStage.Checking or UpdateStage.Downloading)
        {
            // 아직 받은 것이 없으면 잃을 것도 없으니 묻지 않는다.
            if (Stage == UpdateStage.Downloading && _received > 0 && !ConfirmCancel()) return;
            _cancellation?.Cancel();
            _cancelQuestion?.SetResult();
            _cancelQuestion = null;
            return;
        }
        CloseRequested?.Invoke();
    }

    // 그만두겠다고 하면 true — 기다리던 쪽은 부른 쪽이 취소를 걸고 나서 깨운다(먼저 깨우면 설치로 넘어간다).
    private bool ConfirmCancel()
    {
        TaskCompletionSource question = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _cancelQuestion = question;
        bool stop = false;
        try { return stop = dialogs.Confirm(L["UpdTitle"], L["UpdCancelAsk"]); }
        finally
        {
            if (!stop)
            {
                _cancelQuestion = null;
                question.SetResult();
            }
        }
    }

    /// <summary>이 버전 건너뛰기</summary>
    [RelayCommand(CanExecute = nameof(HasSkip))]
    private void Skip()
    {
        if (_release is { } info) updates.Skip(info);
        CloseRequested?.Invoke();
    }

    private void ShowError(Func<string> headline, Exception ex)
    {
        IsIndeterminate = false;
        TaskbarState = TaskbarItemProgressState.Error;
        // 연결이 안 되거나 시간이 초과된 경우의 영어 예외 문구는 쓰는 사람에게 도움이 되지 않는다.
        Show(UpdateStage.Error, headline, () => ex switch
        {
            UpdateVerificationException { Reason: UpdateFailure.FileMismatch } => L["UpdErrFileMismatch"],
            UpdateVerificationException => L["UpdErrSignature"],
            HttpRequestException or OperationCanceledException => L["UpdErrNetwork"],
            _ => ex.Message,
        });
    }

    private void Show(UpdateStage stage, Func<string> headline, Func<string> detail)
    {
        _headline = headline;
        _detail = detail;
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(Detail));
        Stage = stage;
    }

    /// <summary>언어가 바뀌었다: 지금 보이는 글을 다시 만든다(막대 아래 글은 다음 진행 보고가 바꾼다).</summary>
    public void RefreshTexts()
    {
        if (_release is { } info) NewVersionText = UpdateCoordinator.VersionText(info);
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(CurrentVersionText));
        OnPropertyChanged(nameof(PrimaryText));
        OnPropertyChanged(nameof(SecondaryText));
    }
}

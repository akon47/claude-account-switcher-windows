using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>계정 선택 콤보용 항목(프로필 + 표시 라벨). 프로필이 null 이면 "모든 계정"(대화를 볼 계정에만 있다).</summary>
public sealed record AccountChoice(Profile? Profile, string Display);

/// <summary>
/// 계정별 대화 세션을 훑어보고, 선택한 세션을 다른 계정으로 이어하기(resume)하는 창의 VM.
/// 세션을 단일 파일로 내보내거나, 다른 PC 에서 만든 번들 파일을 열어(가져오기) 이 PC 계정으로 이어할 수 있다.
/// </summary>
public sealed partial class SessionBrowserViewModel : ObservableObject
{
    private readonly ProfileStore _store;
    private readonly SessionStore _sessions;
    private readonly IDialogService _dialogs;
    private readonly LaunchService _launch;

    private static LocalizationManager L => LocalizationManager.Instance;

    /// <summary>세션을 훑어볼 소스 계정 목록(자격증명 있는 프로필).</summary>
    public ObservableCollection<AccountChoice> SourceAccounts { get; } = [];

    /// <summary>이어하기를 실행할 대상 계정 목록.</summary>
    public ObservableCollection<AccountChoice> DestAccounts { get; } = [];

    /// <summary>읽어 온 전체 목록(검색 전). 화면에는 검색어로 거른 <see cref="Sessions"/> 가 보인다.</summary>
    private List<SessionItemViewModel> _all = [];

    public ObservableCollection<SessionItemViewModel> Sessions { get; } = [];

    /// <summary>검색어: 이름·프로젝트·미리보기·작업 폴더에서 찾는다(대소문자 무시, 공백으로 나눈 낱말을 모두 포함).</summary>
    [ObservableProperty] private string _searchText = "";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    /// <summary>검색어 지우기(Esc).</summary>
    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    // 사용자가 "이어서 열 계정"을 직접 골랐는지. 안 골랐으면 보는 계정을 바꿀 때 같이 따라간다
    // (개인 계정의 대화를 보다가 [이어하기]를 눌렀는데 회사 계정으로 복사되는 일이 없게).
    private bool _destChosenByUser;
    private bool _settingDest;

    partial void OnSelectedDestChanged(AccountChoice? value)
    {
        if (!_settingDest) _destChosenByUser = true;
    }

    private void SetDest(AccountChoice? value)
    {
        _settingDest = true;
        SelectedDest = value;
        _settingDest = false;
    }

    /// <summary>[내보내기 ▾] 메뉴의 두 줄: "고른 3개 내보내기" / "전체 내보내기 (42)".</summary>
    public string ExportSelectedText => L.Tr("SessExportSelected", LatestCopies(SelectedSessions.OfType<SessionItemViewModel>().Select(vm => vm.Entry)).Count);

    public string ExportAllText => L.Tr("SessExportAll", LatestCopies(Sessions.Select(vm => vm.Entry)).Count);

    /// <summary>목록이 비었을 때의 안내(검색 결과 없음 / 대화 없음).</summary>
    public string EmptyText => IsSearchingContent ? L["SessSearchingContent"]
        : _all.Count > 0 ? L["SessNoMatch"] : IsFileSource ? L["SessImportEmpty"] : L["SessEmpty"];

    /// <summary>이름·미리보기에 없는 낱말을 대화 내용에서 찾는 중인지(백그라운드 — 찾는 대로 목록에 더해진다).</summary>
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    [ObservableProperty] private bool _isSearchingContent;

    private CancellationTokenSource? _contentSearch;

    /// <summary>내용 검색을 시작하기 전에 기다리는 시간(글자를 치는 동안에는 파일을 읽지 않는다).</summary>
    private static readonly TimeSpan ContentSearchDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 이름·프로젝트·미리보기로 걸러지지 않은 대화를 파일에서 찾는다: 빠진 낱말이 모두 대화의 글에 있으면 목록에 더한다(순서는 원래
    /// 목록 그대로, 미리보기 칸에는 찾은 자리의 글). 검색어가 바뀌면 그만둔다.
    /// </summary>
    private async Task SearchContentAsync(string[] words)
    {
        _contentSearch?.Cancel();
        if (words.Length == 0 || words.All(w => w.Length < 2))
        {
            IsSearchingContent = false;
            return;
        }

        CancellationTokenSource search = _contentSearch = new();
        HashSet<SessionItemViewModel> shown = [.. Sessions];
        var candidates = _all.Where(item => !shown.Contains(item)).ToList();
        IsSearchingContent = candidates.Count > 0;
        try
        {
            await Task.Delay(ContentSearchDelay, search.Token);
            foreach (var item in candidates)
            {
                string[] missing = words.Where(w => !item.Matches(w)).ToArray();
                string? snippet = await Task.Run(() => SessionSearch.FindSnippet(item.Entry.FilePath, missing, search.Token), search.Token);
                if (search.IsCancellationRequested) return;
                if (snippet is null) continue;

                item.Snippet = snippet;
                shown.Add(item);
                // 원래 목록의 순서(최근 대화가 위)를 지킨다.
                int at = 0, position = _all.IndexOf(item);
                while (at < Sessions.Count && _all.IndexOf(Sessions[at]) < position) at++;
                Sessions.Insert(at, item);
                SelectedSession ??= item;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(ExportAllText));
                ExportAllCommand.NotifyCanExecuteChanged();
            }
        }
        catch (OperationCanceledException)
        {
            // 검색어가 바뀌었다
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 찾는 사이에 대화 파일이 사라졌다 — 지금까지 찾은 것만 보인다
        }
        finally
        {
            if (ReferenceEquals(_contentSearch, search)) IsSearchingContent = false;
        }
    }

    /// <summary>목록에서 다중 선택된 항목(내보내기 대상). ListView 의 SelectedItems 를 첨부 동작이 밀어넣는다.</summary>
    public ObservableCollection<object> SelectedSessions { get; } = [];

    [ObservableProperty] private AccountChoice? _selectedSource;
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    [ObservableProperty] private AccountChoice? _selectedDest;

    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    [ObservableProperty] private SessionItemViewModel? _selectedSession;

    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [ObservableProperty] private bool _isBusy;

    /// <summary>목록이 계정이 아니라 열어둔 번들 파일에서 온 상태인지(가져오기 모드).</summary>
    [NotifyCanExecuteChangedFor(nameof(ExportSelectedCommand), nameof(ExportAllCommand))]
    [ObservableProperty] private bool _isFileSource;

    /// <summary>가져오기 모드일 때 표시할 번들 파일명(없으면 null).</summary>
    [ObservableProperty] private string? _fileSourceName;

    /// <summary>목록이 비었을 때(로딩 끝) 안내를 보여줄지.</summary>
    public bool IsEmpty => !IsBusy && Sessions.Count == 0;

    public SessionBrowserViewModel(ProfileStore store, SessionStore sessions, IDialogService dialogs, LaunchService launch)
    {
        _store = store;
        _sessions = sessions;
        _dialogs = dialogs;
        _launch = launch;

        string? activeId = _store.Data.ActiveProfileId;
        foreach (var p in _store.Data.Profiles.Where(_store.HasCredentials))
        {
            SourceAccounts.Add(new AccountChoice(p, Label(p)));
            DestAccounts.Add(new AccountChoice(p, Label(p)));
        }
        if (SourceAccounts.Count > 1) SourceAccounts.Insert(0, new AccountChoice(null, L["SessAllAccounts"]));

        SetDest(DestAccounts.FirstOrDefault(a => a.Profile?.Id == activeId) ?? DestAccounts.FirstOrDefault());
        SelectedSource = SourceAccounts.FirstOrDefault(a => a.Profile is { } p && p.Id == activeId) ?? SourceAccounts.FirstOrDefault(a => a.Profile is not null);
        SelectedSessions.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ExportSelectedText));
            ExportSelectedCommand.NotifyCanExecuteChanged();
        };
        SessionBundle.PruneImports(); // 지난번에 다 치우지 못한, 가져오기로 풀어 둔 것
    }

    private static string Label(Profile p) =>
        p.Identity is { } identity ? $"{p.Name}  ({identity})" : p.Name;

    partial void OnSelectedSourceChanged(AccountChoice? value)
    {
        if (value is null) return; // 파일 모드로 들어가며 선택 해제한 경우엔 재로딩하지 않음
        _lastSource = value;
        if (value.Profile is { } p) FollowDest(p.Id);
        _ = LoadAsync(value);
    }

    // 모든 계정을 볼 때는 고른 대화의 계정을 따라간다.
    partial void OnSelectedSessionChanged(SessionItemViewModel? value)
    {
        if (value is { ShowAccount: true }) FollowDest(value.Entry.ProfileId);
    }

    private void FollowDest(string profileId)
    {
        if (!_destChosenByUser) SetDest(DestAccounts.FirstOrDefault(a => a.Profile?.Id == profileId) ?? SelectedDest);
    }

    private AccountChoice? _lastSource;

    private bool HasAccounts() => SourceAccounts.Count > 0;

    /// <summary>파일·백업 목록에서 계정 목록으로 돌아간다.</summary>
    [RelayCommand(CanExecute = nameof(HasAccounts))]
    private void BackToAccount()
    {
        if ((_lastSource ?? SourceAccounts.FirstOrDefault()) is not { } src) return;
        SelectedSource = null;
        SelectedSource = src;
    }

    // 목록을 채우기 시작한 횟수. 읽는 동안 다른 계정·파일·백업으로 넘어갔으면 늦게 끝난 앞의 결과를 버린다
    // (안 그러면 대화가 많은 계정의 목록이 나중에 도착해 지금 고른 계정의 것처럼 보인다).
    private int _loads;

    /// <summary>선택한 소스 계정의 세션을 백그라운드에서 훑어 목록을 채운다.</summary>
    private async Task LoadAsync(AccountChoice source)
    {
        IsFileSource = false;
        FileSourceName = null;
        ReplaceSessions([]);

        int load = ++_loads;
        IsBusy = true;
        List<Profile> accounts = source.Profile is { } one ? [one] : [.. SourceAccounts.Select(a => a.Profile).OfType<Profile>()];
        string? activeId = _store.Data.ActiveProfileId;
        try
        {
            var (list, days) = await Task.Run(() => (
                accounts.SelectMany(p => _sessions.ListForProfile(p, p.Id == activeId)).OrderByDescending(e => e.LastModified).ToList(),
                accounts.Min(p => RetentionOf(p, p.Id == activeId))));
            if (load != _loads) return;
            _retentionDays = days;
            OnPropertyChanged(nameof(ShowRetentionHint));
            OnPropertyChanged(nameof(RetentionHint));
            ReplaceSessions(list, fromAccount: true, showAccount: source.Profile is null);
        }
        catch (Exception ex)
        {
            if (load == _loads) _dialogs.ShowError(ex.Message);
        }
        finally
        {
            if (load == _loads) IsBusy = false;
        }
    }

    private void ReplaceSessions(IEnumerable<SessionEntry> list, bool fromAccount = false, bool showAccount = false)
    {
        foreach (var shown in _all.Take(1)) _finished.Add(shown.Entry);
        List<SessionItemViewModel> items = [];
        // 계정에서 읽은 세션은 그 폴더의 보관 기간으로 "N일 후 삭제" 를 계산한다(번들·백업은 Claude Code 가 지우지 않는다).
        Dictionary<string, int> retention = new(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list)
        {
            int? days = null;
            if (fromAccount && SessionRetention.ConfigDirOf(e.FilePath) is { } dir)
            {
                if (!retention.TryGetValue(dir, out int d)) retention[dir] = d = SessionRetention.EffectiveDays(dir);
                days = d;
            }
            items.Add(new SessionItemViewModel { Entry = e, RetentionDays = days, ShowAccount = showAccount });
        }
        _all = items;
        ApplyFilter();
        DiscardFinished();
    }

    // 목록에서 내려온 번들(한 번들의 대화들은 한 폴더에 풀려 있으므로 하나만 적는다). 이어하는 중이면 끝난 뒤에 지운다.
    private readonly List<SessionEntry> _finished = [];
    private int _resuming;

    private void DiscardFinished()
    {
        if (_resuming > 0 || _finished.Count == 0) return;
        List<SessionEntry> finished = [.. _finished];
        _finished.Clear();
        _ = Task.Run(() => finished.ForEach(SessionBundle.Discard));
    }

    /// <summary>창이 닫힐 때: 내용 검색을 멈추고, 가져오기로 풀어 둔 것을 지운다.</summary>
    [RelayCommand]
    private void Closed()
    {
        _contentSearch?.Cancel();
        foreach (var shown in _all.Take(1)) _finished.Add(shown.Entry);
        DiscardFinished();
    }

    /// <summary>검색어로 거른 목록을 화면에 올리고, 첫 줄을 골라 둔다([이어하기]가 열자마자 눌리게).</summary>
    private void ApplyFilter()
    {
        string[] words = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Sessions.Clear();
        foreach (var item in _all)
        {
            item.Snippet = null;
            if (words.Length == 0 || words.All(w => item.Matches(w))) Sessions.Add(item);
        }
        _ = SearchContentAsync(words);
        SelectedSession = Sessions.FirstOrDefault();
        ExportSelectedCommand.NotifyCanExecuteChanged();
        ExportAllCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ExportSelectedText));
        OnPropertyChanged(nameof(ExportAllText));
    }

    private bool CanExportAll() => !IsFileSource && Sessions.Count > 0;

    private bool CanExportSelected() => !IsFileSource && SelectedSessions.Count > 0;

    /// <summary>고른 대화만 내보낸다.</summary>
    [RelayCommand(CanExecute = nameof(CanExportSelected))]
    private Task ExportSelected() => ExportAsync(LatestCopies(SelectedSessions.OfType<SessionItemViewModel>().Select(vm => vm.Entry)));

    /// <summary>지금 목록(검색 중이면 걸러진 목록)을 모두 내보낸다.</summary>
    [RelayCommand(CanExecute = nameof(CanExportAll))]
    private Task ExportAll() => ExportAsync(LatestCopies(Sessions.Select(vm => vm.Entry)));

    // 계정을 오가며 이어한 대화는 계정마다 사본이 있다. 파일 하나에는 대화마다 하나만 들어가므로 가장 최근 것을 담는다.
    private static List<SessionEntry> LatestCopies(IEnumerable<SessionEntry> entries) =>
        [.. entries.GroupBy(e => (e.SessionId.ToLowerInvariant(), e.ProjectFolder.ToLowerInvariant())).Select(copies => copies.MaxBy(e => e.LastModified)!)];

    /// <summary>대화들을 단일 번들 파일로 내보낸다. 작업 폴더 포함 여부를 물어본다.</summary>
    private async Task ExportAsync(List<SessionEntry> toExport)
    {
        if (toExport.Count == 0) return;

        // 이 PC 에 존재하는 작업 폴더가 있으면, 크기와 함께 포함 여부를 물어본다(무거운 폴더 제외 기준).
        // 버튼에 실제 결과를 적는다: [폴더도 넣기 (120 MB)] / [대화만].
        bool includeWorkdirs = false;
        string suggested = SuggestFileName(toExport.Count); // 기다리는 사이에 다른 계정을 고를 수 있다 — 지금 정해 둔다
        if (await MeasureWorkdirsAsync(toExport) is not var (folders, bytes)) return;
        if (folders > 0)
            includeWorkdirs = _dialogs.Confirm(L["SessExportTitle"], L.Tr("SessIncludeFolderAsk", folders, SizeFormatter.Format(bytes)),
                L.Tr("SessIncludeFolderYes", SizeFormatter.Format(bytes)), L["SessIncludeFolderNo"]);

        string filter = $"{L["SessBundleFilter"]}|*{SessionBundle.FileExtension}";
        if (_dialogs.ShowSaveFile(L["SessExportTitle"], filter, suggested) is not { } dest) return;

        try
        {
            SessionBundle.ExportResult result = default;
            bool ok = await _dialogs.RunWithProgress(L["SessExportTitle"], L["SessExporting"],
                (progress, ct) => Task.Run(() => { result = SessionBundle.Export(toExport, dest, AppVersion(), includeWorkdirs, progress, ct); }, ct));
            if (ok && _dialogs.Confirm(L["SessExportTitle"], ExportDoneText(result, dest), L["SessExportOpenFolder"], L["SessClose"]))
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SystemTools.Explorer, $"/select,\"{dest}\"") { UseShellExecute = true }); }
                catch { /* best effort */ }
            }
        }
        catch (Exception ex)
        {
            _dialogs.ShowError(ex.Message);
        }
    }

    // 저장한 대화 수와 자리. 읽지 못해 빠진 것이 있으면 그것도 말한다.
    private static string ExportDoneText(SessionBundle.ExportResult result, string dest)
    {
        string text = L.Tr("SessExportDone", result.Sessions, dest);
        if (result.SkippedSessions > 0) text += "\n\n" + L.Tr("SessExportSkippedChats", result.SkippedSessions);
        if (result.SkippedFiles > 0) text += "\n\n" + L.Tr("SessExportSkippedFiles", result.SkippedFiles);
        return text;
    }

    /// <summary>담길 작업 폴더의 수와 크기를 잰다. 폴더가 커서 오래 걸리면 그만둘 수 있는 진행률 창을 띄운다 — 그만뒀으면 null.</summary>
    private async Task<(int Folders, long Bytes)?> MeasureWorkdirsAsync(List<SessionEntry> toExport)
    {
        using CancellationTokenSource stop = new();
        var measure = Task.Run(() => SessionBundle.ComputeWorkdirInfo(toExport, stop.Token));
        try
        {
            if (await Task.WhenAny(measure, Task.Delay(MeasureQuietly)) != measure
                && !await _dialogs.RunWithProgress(L["SessExportTitle"], L["SessMeasuring"], async (_, ct) =>
                {
                    using var link = ct.Register(stop.Cancel);
                    await measure;
                })) return null;
            return await measure;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(ex.Message);
            return null;
        }
    }

    /// <summary>이만큼은 진행률 창 없이 기다린다(대개는 그 안에 끝난다).</summary>
    private static readonly TimeSpan MeasureQuietly = TimeSpan.FromMilliseconds(500);

    // 계정 선택을 풀고(파일·백업 목록으로 넘어간다) 아직 읽고 있던 계정의 목록은 버린다.
    private void LeaveAccount()
    {
        _loads++;
        IsBusy = false;
        SelectedSource = null;
    }

    /// <summary>번들 파일(.claudesession)을 열어 안의 세션들을 목록에 채운다(가져오기 모드).</summary>
    [RelayCommand]
    private async Task ImportFromFile()
    {
        string filter = $"{L["SessBundleFilter"]}|*{SessionBundle.FileExtension}|{L["SessAllFiles"]}|*.*";
        if (_dialogs.ShowOpenFile(L["SessImportTitle"], filter) is not { } path) return;

        try
        {
            IReadOnlyList<SessionEntry>? list = null;
            bool ok = await _dialogs.RunWithProgress(L["SessImportTitle"], L["SessImportingFile"],
                (progress, ct) => Task.Run(() => { list = SessionBundle.Read(path, progress, ct); }, ct));
            if (!ok || list is null) return;

            LeaveAccount();
            IsFileSource = true;
            FileSourceName = Path.GetFileName(path);
            ReplaceSessions(list);

            if (_all.Count == 0) _dialogs.ShowInfo(L["SessImportTitle"], L["SessImportEmpty"]);
        }
        catch (Exception ex)
        {
            _dialogs.ShowError(L.Tr("SessImportBad", ex.Message));
        }
    }

    /// <summary>
    /// 앱 백업 폴더에 남은 이전 사본을 목록에 띄운다(되살리기 모드). Claude Code 가 보관 기간이 지나 지운 대화도
    /// 앱이 교체 전에 남겨 둔 사본이 있으면 여기서 다시 이어할 수 있다.
    /// </summary>
    [RelayCommand]
    private async Task ShowBackups()
    {
        IReadOnlyList<SessionEntry> list = [];
        int load = ++_loads;
        IsBusy = true;
        try { list = await Task.Run(() => _sessions.ListBackups(L["SessBackupSource"])); }
        catch (Exception ex)
        {
            if (load != _loads) return;
            IsBusy = false;
            _dialogs.ShowError(ex.Message); // 보던 목록은 그대로 둔다
            return;
        }
        if (load != _loads) return; // 그 사이에 계정을 골랐다

        LeaveAccount();
        IsFileSource = true;
        FileSourceName = L["SessBackupSource"];
        ReplaceSessions(list);
        if (_all.Count == 0) _dialogs.ShowInfo(L["SessBackupTitle"], L["SessBackupEmpty"]);
    }

    /// <summary>보관 기간이 짧을 때(1년 미만) 목록 아래에 "N일 지난 대화는 지워져요 · 보관 기간 변경" 안내를 띄운다.</summary>
    public bool ShowRetentionHint => !IsFileSource && _retentionDays < 365;

    public string RetentionHint => L.Tr("SessRetentionHint", _retentionDays);

    // 보고 있는 계정에 실제로 적용되는 보관 기간(앱에서 고르지 않았어도 사용자가 설정 파일에 직접 적었을 수 있다).
    private int _retentionDays = SessionRetention.ClaudeDefaultDays;

    // 기본 계정의 목록에는 ~/.claude 의 대화도 있다 — 먼저 지워지는 쪽을 말한다.
    private static int RetentionOf(Profile p, bool isActive)
    {
        int own = SessionRetention.EffectiveDays(p.ConfigDir);
        return isActive ? Math.Min(own, SessionRetention.EffectiveDays(AppPaths.ClaudeHome)) : own;
    }

    partial void OnIsFileSourceChanged(bool value) => OnPropertyChanged(nameof(ShowRetentionHint));

    /// <summary>설정 창을 열어 보관 기간을 바꾸게 하고, 돌아오면 안내와 "N일 후 삭제" 표시를 새 값으로 다시 계산한다.</summary>
    [RelayCommand]
    private async Task OpenRetentionSettings()
    {
        _dialogs.ShowSettings();
        // 설정 창이 시작한 적용이 끝난 뒤에 다시 읽는다(적용은 차례로 돌므로, 한 번 더 부르면 앞의 것이 끝나기를 기다리는 셈이다).
        var profiles = _store.Data.Profiles.ToList();
        await Task.Run(() => SessionRetention.Apply(profiles, _store.Data));
        if (SelectedSource is { } src) await LoadAsync(src);
    }

    private bool CanResume() => SelectedSession is not null && SelectedDest is not null;

    /// <summary>선택한 세션을 대상 계정으로 이어한다(폴더 결정·복사·실행은 LaunchService).</summary>
    [RelayCommand(CanExecute = nameof(CanResume))]
    private async Task Resume()
    {
        if (SelectedSession is not { } item || SelectedDest?.Profile is not { } dest) return;
        _resuming++;
        try { await _launch.ResumeAsync(item.Entry, dest); }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
        finally
        {
            _resuming--;
            DiscardFinished();
        }
    }

    /// <summary>내보내기 기본 파일명(계정명 + 날짜 + 세션 수).</summary>
    private string SuggestFileName(int count)
    {
        string acct = SelectedSource?.Profile?.Name ?? "sessions";
        string safe = string.Concat(acct.Split(Path.GetInvalidFileNameChars()));
        return $"{safe}-{count}sessions-{DateTime.Now:yyyyMMdd}{SessionBundle.FileExtension}";
    }

    private static string? AppVersion() => Assembly.GetExecutingAssembly().GetName().Version?.ToString();
}

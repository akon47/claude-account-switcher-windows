using System.Collections.ObjectModel;
using ClaudeAccountSwitcher.Behaviors;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>찾은 자리 하나: 몇째(같은 말이 같은 때에 두 번 나와도 서로 다른 자리다) · 누가 언제 쓴 글인지(화면의 글이면 비어 있다) · 앞뒤 글 · 글 전체에서의 자리.</summary>
public sealed record FoundPlace(int Number, string Who, string When, string Excerpt, TextSpan Span)
{
    public bool HasWho => Who.Length > 0;
}

/// <summary>
/// 탭에서 글 찾기(Ctrl+Shift+F). claude 는 전체 화면으로 그려서 지나간 글이 터미널에 남지 않는다 — 그래서 대화 탭은 화면이 아니라
/// <b>대화 기록</b>에서 찾는다(사람과 Claude 가 쓴 글). 명령 탭과 아직 대화가 없는 탭은 화면과 지나간 출력에서 찾는다.
/// </summary>
public sealed partial class FindViewModel : ObservableObject
{
    /// <summary>한 번에 보이는 찾은 자리의 수(가까운 것부터). 한 글자를 쳤을 때 수만 줄을 그리지 않게.</summary>
    private const int MaxPlaces = 500;

    private static LocalizationManager L => LocalizationManager.Instance;

    private IReadOnlyList<ChatText>? _texts;

    public FindViewModel(TerminalSession session) : this($"{session.Profile.Name} · {session.TabDetail}", () => Read(session.Status?.TranscriptPath, session.ScreenWindow)) { }

    public FindViewModel(string tab, Func<IReadOnlyList<ChatText>?> read)
    {
        Tab = tab;
        Loaded = LoadAsync(read);
    }

    /// <summary>글을 다 읽었을 때 끝난다.</summary>
    public Task Loaded { get; }

    /// <summary>어느 탭에서 찾는지.</summary>
    public string Tab { get; }

    [ObservableProperty] private string _searchText = "";

    /// <summary>찾은 자리들. 최근 것이 위.</summary>
    public ObservableCollection<FoundPlace> Places { get; } = [];

    [NotifyPropertyChangedFor(nameof(Position))]
    [ObservableProperty] private FoundPlace? _selected;

    [NotifyPropertyChangedFor(nameof(Note))]
    [ObservableProperty] private bool _isBusy = true;

    private int _total;

    /// <summary>"3 / 17". 찾은 것이 없으면 빈 글.</summary>
    public string Position => Selected is null ? "" : $"{Selected.Number} / {(_total > MaxPlaces ? MaxPlaces + "+" : _total)}";

    /// <summary>목록이 비었을 때의 안내.</summary>
    public string? Note => Places.Count > 0 ? null : IsBusy ? L["SessLoading"] : _texts is null ? L["FindUnreadable"] : SearchText.Length > 0 ? L["FindNone"] : null;

    partial void OnSearchTextChanged(string value) => Search();

    [RelayCommand]
    private void Next() => Step(+1);

    [RelayCommand]
    private void Previous() => Step(-1);

    private void Step(int by)
    {
        if (Places.Count > 0) Selected = Places[((Selected?.Number ?? 0) - 1 + by + Places.Count) % Places.Count];
    }

    private async Task LoadAsync(Func<IReadOnlyList<ChatText>?> read)
    {
        _texts = await Task.Run(read);
        IsBusy = false;
        Search();
    }

    private void Search()
    {
        Places.Clear();
        _total = 0;
        string word = SearchText;
        // 같은 글 안에서도, 글들 사이에서도 뒤에 나온 것이 먼저다.
        for (int i = (_texts?.Count ?? 0) - 1; i >= 0 && word.Trim().Length > 0 && _total <= MaxPlaces; i--)
        {
            var (byUser, at, text) = _texts![i];
            for (int from = text.Length; from > 0 && _total <= MaxPlaces;)
            {
                int found = text.LastIndexOf(word, from - 1, from, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                from = found;
                if (++_total > MaxPlaces) break;
                Places.Add(new(_total, at is null ? "" : byUser ? L["FindYou"] : "Claude", at?.ToString("g") ?? "", SessionSearch.Excerpt(text, found, word.Length), new(text, found, word.Length)));
            }
        }
        Selected = Places.FirstOrDefault();
        OnPropertyChanged(nameof(Position));
        OnPropertyChanged(nameof(Note));
    }

    private static IReadOnlyList<ChatText>? Read(string? transcript, nint terminal)
    {
        if (transcript is not null && SessionSearch.ReadAll(transcript) is { Count: > 0 } chat) return chat;
        return terminal != 0 && TerminalScreenReader.AllText(terminal) is { } screen ? [new ChatText(false, null, screen)] : null;
    }
}

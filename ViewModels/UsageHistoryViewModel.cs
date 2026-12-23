using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>그래프 하나: 5시간 한도 또는 주간 한도의 남은 비율.</summary>
public sealed record UsageChartModel(string Title, string Note, IReadOnlyList<UsageSample> Samples, bool IsWeekly, DateTimeOffset From, DateTimeOffset To);

/// <summary>사용량 추이 창: 계정과 기간을 고르면 5시간 한도와 주간 한도의 남은 비율을 위아래 두 그래프로 보여 준다.</summary>
public sealed partial class UsageHistoryViewModel : ObservableObject
{
    private readonly UsageHistory _history;

    private static LocalizationManager L => LocalizationManager.Instance;

    public UsageHistoryViewModel(ProfileStore store, UsageHistory history)
    {
        _history = history;
        Accounts = store.Data.Profiles.Where(p => !p.IsApiKey).ToList();
        _account = store.Active is { IsApiKey: false } active ? active : Accounts.FirstOrDefault();
        Reload();
    }

    /// <summary>구독 계정만(API 키 계정에는 남은 한도가 없다).</summary>
    public IReadOnlyList<Profile> Accounts { get; }

    [ObservableProperty] private Profile? _account;

    /// <summary>며칠 치를 볼지(7 또는 30).</summary>
    [ObservableProperty] private int _days = 7;

    public bool IsWeek { get => Days == 7; set { if (value) Days = 7; } }

    public bool IsMonth { get => Days == 30; set { if (value) Days = 30; } }

    [ObservableProperty] private IReadOnlyList<UsageChartModel> _charts = [];

    [ObservableProperty] private bool _isEmpty;

    public void Select(Profile profile)
    {
        if (Accounts.Contains(profile)) Account = profile;
    }

    partial void OnAccountChanged(Profile? value) => Reload();

    partial void OnDaysChanged(int value) => Reload();

    private void Reload()
    {
        var now = DateTimeOffset.Now;
        var from = now.AddDays(-Days);
        IReadOnlyList<UsageSample> samples = Account is { } p ? _history.For(p.Id, from) : [];
        List<UsageChartModel> charts = [];
        // 5시간 한도가 없는 플랜은 주간 그래프만.
        if (samples.Any(s => s.Session is not null)) charts.Add(Chart("UsageHistorySession", samples, weekly: false));
        if (samples.Any(s => s.Weekly is not null)) charts.Add(Chart("UsageHistoryWeekly", samples, weekly: true));
        Charts = charts;
        IsEmpty = charts.Count == 0;

        UsageChartModel Chart(string title, IReadOnlyList<UsageSample> list, bool weekly) =>
            new(L[title], UsageHistory.CountRunOuts(list, weekly) is > 0 and var n ? L.Tr("UsageHistoryRanOut", n) : L["UsageHistoryNeverOut"], list, weekly, from, now);
    }
}

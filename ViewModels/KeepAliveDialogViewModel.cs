using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>세션 자동 유지 방식.</summary>
public enum KeepAliveMode { Off, Always, Schedule }

/// <summary>24시간 띠의 한 칸(띠 안에서의 픽셀 위치·폭).</summary>
public sealed record TimelineBlock(double Left, double Width);

/// <summary>
/// 세션 자동 유지 방식 설정 다이얼로그 VM: "항상"(리셋 즉시 재시작) 또는 "시간표"(원하는 첫 리셋 시각 + 하루 창 개수).
/// 시간표를 고르면 창 시작 시각과 하루의 리셋 시각들을 미리보기로 보여준다.
/// </summary>
public sealed partial class KeepAliveDialogViewModel : ObservableObject
{
    private static LocalizationManager L => LocalizationManager.Instance;

    /// <summary>콤보 항목(값 + 표시 라벨). 시/분은 두 자리("06"), 개수는 그대로.</summary>
    public sealed record Option(int Value, string Label);

    public string ProfileName { get; init; } = "";

    public string Title => L.Tr("KaDlgTitle", ProfileName);

    public Option[] Hours { get; } = Enumerable.Range(0, 24).Select(h => new Option(h, h.ToString("00"))).ToArray();

    public Option[] Minutes { get; } = Enumerable.Range(0, 12).Select(i => new Option(i * 5, (i * 5).ToString("00"))).ToArray();

    public Option[] Counts { get; } = Enumerable
        .Range(KeepAliveSchedule.MinWindowsPerDay, KeepAliveSchedule.MaxWindowsPerDay - KeepAliveSchedule.MinWindowsPerDay + 1)
        .Select(n => new Option(n, n.ToString()))
        .ToArray();

    /// <summary>방식: 끄기 / 항상 / 시간표. 위쪽 세그먼트(라디오 세 개)가 각 IsXxx 에 바인딩된다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOff), nameof(IsAlways), nameof(IsSchedule), nameof(ModeDescription))]
    private KeepAliveMode _mode = KeepAliveMode.Always;

    public bool IsOff
    {
        get => Mode == KeepAliveMode.Off;
        set { if (value) Mode = KeepAliveMode.Off; }
    }

    public bool IsAlways
    {
        get => Mode == KeepAliveMode.Always;
        set { if (value) Mode = KeepAliveMode.Always; }
    }

    public bool IsSchedule
    {
        get => Mode == KeepAliveMode.Schedule;
        set { if (value) Mode = KeepAliveMode.Schedule; }
    }

    /// <summary>고른 방식의 한 줄 설명.</summary>
    public string ModeDescription => Mode switch
    {
        KeepAliveMode.Off => L["KaModeOffDesc"],
        KeepAliveMode.Always => L["KaModeAlwaysDesc"],
        _ => L["KaModeScheduleDesc"],
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview), nameof(Timeline))]
    private Option _selectedHour;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview), nameof(Timeline))]
    private Option _selectedMinute;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview), nameof(Timeline))]
    private Option _selectedCount;

    /// <summary>창의 DialogResult로 흘려보낼 값(DialogResultBehavior). 확인 시 true.</summary>
    [ObservableProperty]
    private bool? _dialogResult;

    public KeepAliveDialogViewModel()
    {
        _selectedHour = Hours[11];
        _selectedMinute = Minutes[0];
        _selectedCount = Counts[^1];
    }

    /// <summary>현재 입력값으로 만든 시간표.</summary>
    public KeepAliveSchedule Schedule => new()
    {
        FirstResetAt = new TimeSpan(SelectedHour.Value, SelectedMinute.Value, 0),
        WindowsPerDay = SelectedCount.Value,
    };

    /// <summary>미리보기: "창 시작 06:00 → 리셋 11:00 · 16:00 · 21:00 · 02:00".</summary>
    public string Preview => L.Tr("KaPreviewFmt",
        KeepAliveScheduler.FormatTime(KeepAliveScheduler.FirstStartOf(Schedule)),
        KeepAliveScheduler.FormatResetTimes(Schedule));

    /// <summary>24시간 띠의 폭(DIP). 뷰의 띠와 같은 값이어야 한다.</summary>
    public const double TimelineWidth = 488;

    /// <summary>24시간 띠에 그릴 5시간 칸들. 자정을 넘는 칸은 둘로 나눈다.</summary>
    public IReadOnlyList<TimelineBlock> Timeline
    {
        get
        {
            List<TimelineBlock> blocks = [];
            double start = KeepAliveScheduler.FirstStartOf(Schedule).TotalHours;
            for (int i = 0; i < Schedule.WindowsPerDay; i++)
            {
                double s0 = (start + i * 5) % 24;
                double e0 = s0 + 5;
                if (e0 <= 24) blocks.Add(Block(s0, 5));
                else
                {
                    blocks.Add(Block(s0, 24 - s0));
                    blocks.Add(Block(0, e0 - 24));
                }
            }
            return blocks;

            static TimelineBlock Block(double fromHour, double hours) =>
                new(fromHour / 24 * TimelineWidth, hours / 24 * TimelineWidth);
        }
    }

    /// <summary>확정 결과: 켜짐 여부 + 시간표(항상이면 null). 끄면 시간표는 바꾸지 않는다(다시 켤 때 그대로).</summary>
    public (bool Enabled, KeepAliveSchedule? Schedule) Result => Mode switch
    {
        KeepAliveMode.Off => (false, null),
        KeepAliveMode.Always => (true, null),
        _ => (true, Schedule),
    };

    /// <summary>프로필의 현재 설정으로 입력값을 채운다. 꺼져 있어도 저장된 시간표는 입력칸에 미리 채운다.</summary>
    public void LoadFrom(bool enabled, KeepAliveSchedule? schedule)
    {
        Mode = !enabled ? KeepAliveMode.Off : schedule is null ? KeepAliveMode.Always : KeepAliveMode.Schedule;
        if (schedule is null) return;

        var n = schedule.Normalized();
        int hour = (int)n.FirstResetAt.TotalHours;
        int minute = (int)Math.Round(n.FirstResetAt.Minutes / 5.0) * 5; // 5분 단위로 반올림(손으로 고친 값 대비)
        if (minute >= 60) { minute = 0; hour = (hour + 1) % 24; }
        SelectedHour = Hours[hour];
        SelectedMinute = Minutes[minute / 5];
        SelectedCount = Counts[n.WindowsPerDay - KeepAliveSchedule.MinWindowsPerDay];
    }

    [RelayCommand]
    private void Accept() => DialogResult = true;
}

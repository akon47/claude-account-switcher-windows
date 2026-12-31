using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeAccountSwitcher.Services;

/// <summary>한 계정의 어느 때 남은 한도(%). 그 한도가 없는 플랜이면 null. Resets 는 그 한도가 풀리는 시각(유닉스 초).</summary>
public sealed record UsageSample(
    [property: JsonPropertyName("t")] long Time,
    [property: JsonPropertyName("a")] string AccountId,
    [property: JsonPropertyName("s")] double? Session,
    [property: JsonPropertyName("w")] double? Weekly,
    [property: JsonPropertyName("sr")] long? SessionResets = null,
    [property: JsonPropertyName("wr")] long? WeeklyResets = null);

/// <summary>
/// 남은 한도의 기록(사용량 추이). 서버에서 새 값을 받을 때마다 한 줄씩 덧붙인다 — 값이 그대로면 30분에 한 번만. 35일이 지난 것은 앱을 켤 때
/// 정리한다. 이 PC 에만 두고 어디에도 보내지 않는다(계정은 앱 안의 Id 로만 적는다).
/// </summary>
public sealed class UsageHistory
{
    public static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Keep = TimeSpan.FromDays(35);
    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _lock = new();
    private readonly Dictionary<string, UsageSample> _last = [];
    private List<UsageSample>? _samples;

    private static string FilePath => Path.Combine(AppPaths.AppDataDir, "usage-history.jsonl");

    /// <summary>새 값을 적는다. 직전과 같고 30분이 지나지 않았으면 적지 않는다.</summary>
    public void Add(string accountId, SessionUsage usage, DateTimeOffset now)
    {
        UsageSample sample = new(now.ToUnixTimeSeconds(), accountId, Round(usage.Session), Round(usage.Weekly),
            usage.Session?.ResetsAt?.ToUnixTimeSeconds(), usage.Weekly?.ResetsAt?.ToUnixTimeSeconds());
        lock (_lock)
        {
            var samples = Load(now);
            if (_last.TryGetValue(accountId, out var last) && last.Session == sample.Session && last.Weekly == sample.Weekly
                && sample.Time - last.Time is >= 0 and var age && age < Heartbeat.TotalSeconds) return; // 음수 = 시계를 되돌렸다
            samples.Add(sample);
            _last[accountId] = sample;
            if (AppPaths.IsReadOnly) return;
            try { File.AppendAllText(FilePath, JsonSerializer.Serialize(sample, Options) + "\n"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 한 점이 빠질 뿐이다 */ }
        }
    }

    /// <summary>한 계정의 기록(시간 순).</summary>
    public IReadOnlyList<UsageSample> For(string accountId, DateTimeOffset since)
    {
        // 시계가 앞서 있던 동안 적힌 것(지금보다 뒤)은 그리지 않는다 — 언제의 값인지 알 수 없다. 1분은 어긋날 수 있다.
        long from = since.ToUnixTimeSeconds(), to = DateTimeOffset.Now.AddMinutes(1).ToUnixTimeSeconds();
        lock (_lock) return Load(DateTimeOffset.Now).Where(s => s.AccountId == accountId && s.Time >= from && s.Time <= to).OrderBy(s => s.Time).ToList();
    }

    private List<UsageSample> Load(DateTimeOffset now)
    {
        if (_samples is not null) return _samples;
        List<UsageSample> list = [];
        long from = (now - Keep).ToUnixTimeSeconds();
        int dropped = 0;
        try
        {
            if (File.Exists(FilePath))
            {
                foreach (string line in File.ReadLines(FilePath))
                {
                    UsageSample? sample = null;
                    try { sample = JsonSerializer.Deserialize<UsageSample>(line); }
                    catch (JsonException) { /* 적다 만 줄 */ }
                    if (sample is { AccountId.Length: > 0 } && sample.Time >= from) list.Add(sample);
                    else dropped++;
                }
            }
            if (dropped > 0 && !AppPaths.IsReadOnly)
            {
                string temp = FilePath + ".tmp";
                File.WriteAllLines(temp, list.Select(s => JsonSerializer.Serialize(s, Options)));
                File.Move(temp, FilePath, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 읽은 만큼만 */ }
        foreach (var s in list) _last[s.AccountId] = s;
        return _samples = list;
    }

    /// <summary>이 기간에 한도를 다 쓴 횟수(0% 에 닿은 횟수 — 풀릴 때까지는 한 번으로 센다).</summary>
    public static int CountRunOuts(IReadOnlyList<UsageSample> samples, bool weekly)
    {
        int count = 0;
        double before = 100;
        foreach (double value in samples.Select(s => weekly ? s.Weekly : s.Session).OfType<double>())
        {
            if (value <= 0 && before > 0) count++;
            before = value;
        }
        return count;
    }

    private static double? Round(UsageWindow? window) => window is null ? null : Math.Round(window.RemainingPercent, 1);

    /// <summary>그래프의 선 하나를 이루는 점들(시각, 남은 %). 끊긴 구간마다 따로.</summary>
    /// <remarks>
    /// 앱이 꺼져 있던 사이(기록이 90분 넘게 빈 곳)는 잇지 않는다 — 모르는 것을 아는 것처럼 그리지 않는다. 두 기록 사이에 한도가 풀렸으면
    /// 그 시각에 100% 로 뛰게 그린다(비스듬히 차오르는 것처럼 보이지 않게).
    /// </remarks>
    public static List<List<(DateTimeOffset At, double Percent)>> Lines(IReadOnlyList<UsageSample> samples, bool weekly)
    {
        List<List<(DateTimeOffset, double)>> lines = [];
        List<(DateTimeOffset, double)>? line = null;
        UsageSample? previous = null;
        foreach (var s in samples)
        {
            if ((weekly ? s.Weekly : s.Session) is not { } value) { (line, previous) = (null, null); continue; }
            if (previous is not null && s.Time - previous.Time > Heartbeat.TotalSeconds * 3) line = null;
            if (line is null) lines.Add(line = []);
            else if ((weekly ? previous!.WeeklyResets : previous!.SessionResets) is { } reset && reset > previous.Time && reset <= s.Time)
            {
                var at = DateTimeOffset.FromUnixTimeSeconds(reset);
                line.Add((at, (weekly ? previous.Weekly : previous.Session)!.Value));
                line.Add((at, 100));
            }
            line.Add((DateTimeOffset.FromUnixTimeSeconds(s.Time), value));
            previous = s;
        }
        return lines;
    }
}

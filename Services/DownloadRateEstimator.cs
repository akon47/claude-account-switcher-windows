using System.Globalization;
using ClaudeAccountSwitcher.Localization;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 내려받기 속도와 남은 시간을 추정합니다. 짧은 구간의 순간 속도를 지수 이동 평균으로 매끄럽게 만들어 화면의 숫자가 튀지 않게 합니다.
/// (Aurora 의 업데이트 창과 같은 계산입니다)
/// </summary>
public sealed class DownloadRateEstimator
{
    /// <summary>새 표본이 평균에 끼치는 비중. 작을수록 안정적이지만 속도 변화에 늦게 따라갑니다.</summary>
    private const double Smoothing = 0.3;

    /// <summary>이보다 짧은 간격의 표본은 쓰지 않습니다. 조각마다 들어오는 보고를 그대로 쓰면 잡음만 커집니다.</summary>
    private static readonly TimeSpan MinimumSampleInterval = TimeSpan.FromMilliseconds(500);

    private readonly TimeProvider _timeProvider;
    private long? _lastTimestamp;
    private long _lastBytes;

    /// <param name="timeProvider">시각 공급자. null 이면 시스템 시계</param>
    public DownloadRateEstimator(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>추정 속도(바이트/초). 표본이 모자라면 null.</summary>
    public double? BytesPerSecond { get; private set; }

    /// <summary>처음부터 다시 잽니다.</summary>
    public void Reset()
    {
        _lastTimestamp = null;
        _lastBytes = 0;
        BytesPerSecond = null;
    }

    /// <summary>지금까지 받은 누적 바이트 수를 알립니다.</summary>
    public void Update(long bytesReceived)
    {
        var now = _timeProvider.GetTimestamp();
        if (_lastTimestamp is not { } last)
        {
            _lastTimestamp = now;
            _lastBytes = bytesReceived;
            return;
        }

        var elapsed = _timeProvider.GetElapsedTime(last, now);
        if (elapsed < MinimumSampleInterval)
        {
            return;
        }

        var delta = bytesReceived - _lastBytes;
        _lastTimestamp = now;
        _lastBytes = bytesReceived;
        if (delta < 0)
        {
            // 누적치가 줄었다: 처음부터 다시 받는 경우라 이전 속도는 의미가 없다.
            BytesPerSecond = null;
            return;
        }

        var instant = delta / elapsed.TotalSeconds;
        BytesPerSecond = BytesPerSecond is { } previous ? previous + ((instant - previous) * Smoothing) : instant;
    }

    /// <summary>남은 바이트를 받는 데 걸릴 시간을 추정합니다. 속도를 아직 모르면 null.</summary>
    public TimeSpan? EstimateRemaining(long remainingBytes)
    {
        if (BytesPerSecond is not > 0)
        {
            return null;
        }

        return remainingBytes <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(remainingBytes / BytesPerSecond.Value);
    }
}

/// <summary>바이트·속도·시간을 사람이 읽기 좋은 문구로 만듭니다.</summary>
public static class ByteFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>예: 63.2 MB, 912 KB. MB 이상은 소수 첫째 자리까지 보입니다.</summary>
    public static string FormatBytes(long bytes)
    {
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var decimals = unit >= 2 ? 1 : 0;
        var rounded = Math.Round(value, decimals);
        if (rounded >= 1024 && unit < Units.Length - 1)
        {
            // 1023.96 MB 를 "1024.0 MB" 로 보이지 않고 다음 단위로 올린다.
            rounded = Math.Round(value / 1024, 1);
            unit++;
            decimals = 1;
        }

        return rounded.ToString(decimals == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + Units[unit];
    }

    /// <summary>예: 8.4 MB/s</summary>
    public static string FormatSpeed(double bytesPerSecond) => FormatBytes((long)Math.Max(0, bytesPerSecond)) + "/s";

    /// <summary>
    /// 예: 남은 시간 약 20초, 남은 시간 약 3분 10초. 3초 이하는 "곧 완료". 1분을 넘으면 자투리 초는 10초 단위로 올려 숫자가 덜 튀게 하고,
    /// 10분 넘게 남으면 분까지만 보입니다.
    /// </summary>
    public static string FormatRemainingTime(TimeSpan remaining)
    {
        var seconds = (long)Math.Ceiling(Math.Max(0, remaining.TotalSeconds));
        if (seconds <= 3)
        {
            return LocalizationManager.Instance.Tr("UpdAlmostDone");
        }

        if (seconds < 60)
        {
            return LocalizationManager.Instance.Tr("UpdSecLeft", seconds);
        }

        var minutes = seconds / 60;
        var rest = ((seconds % 60) + 9) / 10 * 10;
        if (rest == 60)
        {
            minutes++;
            rest = 0;
        }

        return minutes >= 10 || rest == 0
            ? LocalizationManager.Instance.Tr("UpdMinLeft", minutes)
            : LocalizationManager.Instance.Tr("UpdMinSecLeft", minutes, rest);
    }
}

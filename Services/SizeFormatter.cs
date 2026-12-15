namespace ClaudeAccountSwitcher.Services;

/// <summary>바이트 크기를 사람이 읽기 좋은 단위로("1.3 GB"). 세션 내보내기·대화 기록 안내가 함께 쓴다.</summary>
public static class SizeFormatter
{
    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {units[i]}";
    }
}

using System.Buffers.Binary;
using System.IO;
using System.Text.Json.Serialization;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 앱과 터미널 호스트(<c>TerminalHost\</c> — 탭 하나의 가상 콘솔을 쥐고 앱 밖에서 도는 작은 프로세스)가 주고받는 말.
/// 앱과 호스트가 이 파일을 함께 컴파일한다.
/// <para>
/// 통로는 탭마다 하나인 이름 있는 파이프(같은 Windows 사용자만 붙을 수 있다)이고, 틀은 <c>[종류 1바이트][길이 4바이트][내용]</c> 이다.
/// 앱이 붙으면 호스트는 인사(<see cref="Hello"/>) → 지금까지의 화면을 되살릴 출력 → 그 뒤의 출력 순으로 보낸다.
/// </para>
/// <para>
/// <b>호환성</b>: 앱이 업데이트돼도 예전 호스트는 계속 돈다(그러라고 만든 것이다). 그래서 틀의 종류와 뜻을 바꾸지 않는다 —
/// 새 기능은 새 종류로 더하고, 양쪽 모두 모르는 종류는 조용히 건너뛴다.
/// </para>
/// </summary>
public static class HostProtocol
{
    public const int Version = 1;

    /// <summary>호스트 실행 파일 이름. 앱(<c>Claude-Account-Switcher.exe</c>)과 달라야 한다 — 설치 프로그램은 앱을 이름으로 끝낸다.</summary>
    public const string HostFileName = "Claude-Account-Switcher.TerminalHost.exe";

    /// <summary>호스트의 명령줄: <c>--spec &lt;무엇을 띄울지 적은 JSON 파일&gt;</c>.</summary>
    public const string SpecArgument = "--spec";

    // 앱 → 호스트
    public const byte Input = 1;      // 입력(UTF-8)
    public const byte Resize = 2;     // 크기: 열 4바이트 + 행 4바이트
    public const byte Close = 3;      // 프로그램을 끝내라(탭 닫기)

    // 호스트 → 앱
    public const byte Hello = 16;     // HostHello(JSON)
    public const byte Output = 17;    // 화면 출력(VT, UTF-8)
    public const byte Exit = 18;      // 프로그램이 끝났다: 종료 코드 4바이트

    private const int MaxPayload = 16 * 1024 * 1024;

    public static string PipeName(string sessionId) => "ClaudeAccountSwitcher.Terminal." + sessionId;

    /// <summary>틀 하나를 쓴다. 한 통로에 여러 스레드가 쓰면 부른 쪽이 잠가야 한다.</summary>
    public static void Write(Stream stream, byte type, ReadOnlySpan<byte> payload)
    {
        byte[] frame = new byte[5 + payload.Length];
        frame[0] = type;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), payload.Length);
        payload.CopyTo(frame.AsSpan(5));
        stream.Write(frame, 0, frame.Length);
        stream.Flush();
    }

    public static void WriteInt32(Stream stream, byte type, int a, int? b = null)
    {
        Span<byte> payload = stackalloc byte[b is null ? 4 : 8];
        BinaryPrimitives.WriteInt32LittleEndian(payload, a);
        if (b is { } second) BinaryPrimitives.WriteInt32LittleEndian(payload[4..], second);
        Write(stream, type, payload);
    }

    /// <summary>틀 하나를 읽는다. 통로가 닫혔거나 틀이 깨졌으면 null.</summary>
    public static async ValueTask<(byte Type, byte[] Payload)?> ReadAsync(Stream stream, CancellationToken token = default)
    {
        byte[] header = new byte[5];
        if (!await ReadExactlyAsync(stream, header, token).ConfigureAwait(false)) return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (length is < 0 or > MaxPayload) return null;
        byte[] payload = new byte[length];
        if (!await ReadExactlyAsync(stream, payload, token).ConfigureAwait(false)) return null;
        return (header[0], payload);
    }

    private static async ValueTask<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), token).ConfigureAwait(false);
            if (read <= 0) return false;
            offset += read;
        }
        return true;
    }
}

/// <summary>호스트에게 건네는 주문서: 무엇을 어디서 어떤 환경으로 띄울지.</summary>
public sealed class HostSpec
{
    public string PipeName { get; set; } = "";
    public string CommandLine { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";

    /// <summary>호스트의 환경 변수에 덮어쓸 값(null 이면 그 변수를 뺀다).</summary>
    public Dictionary<string, string?> Environment { get; set; } = [];

    public int Columns { get; set; } = 120;
    public int Rows { get; set; } = 30;

    /// <summary>앱이 이 탭을 적어 둔 파일. 호스트가 끝날 때 지운다 — 이 파일이 있으면 앱은 "아직 도는 탭"으로 보고 다시 붙는다.</summary>
    public string? RecordFile { get; set; }
}

/// <summary>호스트의 인사: 붙은 직후에 한 번 온다.</summary>
public sealed class HostHello
{
    public int Protocol { get; set; }

    /// <summary>가상 콘솔에 띄운 프로그램(셸)의 프로세스 번호.</summary>
    public int ProcessId { get; set; }

    /// <summary>프로그램이 이미 끝났는지(끝났으면 곧 <see cref="HostProtocol.Exit"/> 가 온다).</summary>
    public bool Exited { get; set; }
}

[JsonSerializable(typeof(HostSpec))]
[JsonSerializable(typeof(HostHello))]
internal sealed partial class HostJsonContext : JsonSerializerContext;

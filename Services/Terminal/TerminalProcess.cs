using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>탭의 프로그램(가상 콘솔 위의 셸 → claude). 앱 안에서 직접 쥐거나(<see cref="LocalTerminal"/>), 호스트에 맡긴다(<see cref="HostedTerminal"/>).</summary>
public interface ITerminalProcess
{
    /// <summary>앱이 꺼져도 프로그램이 살아 있는지(호스트가 쥐고 있다).</summary>
    bool SurvivesApp { get; }

    /// <summary>띄운 프로그램(셸)의 프로세스 번호. 아직 모르면 0.</summary>
    int ProcessId { get; }

    void Write(ReadOnlySpan<byte> data);

    void Resize(int columns, int rows);

    /// <summary>프로그램을 끝낸다(탭 닫기).</summary>
    void Close();

    /// <summary>앱이 떠난다. 호스트가 쥔 프로그램은 계속 돌고, 앱이 직접 쥔 프로그램은 끝난다.</summary>
    void Detach();
}

/// <summary>앱 프로세스가 가상 콘솔을 직접 쥔다. 앱이 끝나면 프로그램도 끝난다(호스트 실행 파일이 없는 빌드의 예비 길).</summary>
public sealed class LocalTerminal(PseudoConsole console) : ITerminalProcess
{
    public bool SurvivesApp => false;

    public int ProcessId => console.ProcessId;

    public void Write(ReadOnlySpan<byte> data) => console.Write(data);

    public void Resize(int columns, int rows) => console.Resize(columns, rows);

    public void Close() => console.Dispose();

    public void Detach() => console.Dispose();
}

/// <summary>
/// 호스트 프로세스가 쥔 프로그램에 이름 있는 파이프로 붙는다. 붙으면 호스트가 화면을 되살릴 출력부터 보내 주므로,
/// 새로 띄운 탭이든 앱을 다시 켜고 붙은 탭이든 그 뒤는 같다.
/// </summary>
public sealed class HostedTerminal : ITerminalProcess
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan AttachTimeout = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan StartPoll = TimeSpan.FromMilliseconds(100);

    /// <summary>입력 한 틀의 크기. 받는 쪽은 16MB 를 넘는 틀을 깨진 것으로 보고 통로를 끊는다 — 아주 큰 붙여넣기도 나눠 보낸다.</summary>
    private const int InputChunk = 256 * 1024;

    private readonly NamedPipeClientStream _pipe;
    private readonly Action<ReadOnlyMemory<byte>> _onOutput;
    private readonly Action<int> _onExited;
    private readonly Channel<(byte Type, byte[] Payload)> _outbox = Channel.CreateUnbounded<(byte, byte[])>(new UnboundedChannelOptions { SingleReader = true });
    private int _finished;

    private HostedTerminal(NamedPipeClientStream pipe, Action<ReadOnlyMemory<byte>> onOutput, Action<int> onExited)
    {
        _pipe = pipe;
        _onOutput = onOutput;
        _onExited = onExited;
        new Thread(ReadLoop) { IsBackground = true, Name = "Terminal.Host.Read" }.Start();
        _ = Task.Run(WriteLoopAsync);
    }

    public bool SurvivesApp => true;

    public int ProcessId { get; private set; }

    /// <summary>
    /// 호스트를 띄워 프로그램을 시작하고 붙는다.
    /// </summary>
    /// <exception cref="InvalidOperationException">호스트를 띄우지 못했거나 제때 붙지 못했다.</exception>
    public static HostedTerminal Start(string hostPath, HostSpec spec, Action<ReadOnlyMemory<byte>> onOutput, Action<int> onExited)
    {
        string specFile = Path.Combine(Path.GetTempPath(), "cas-terminal-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(specFile, JsonSerializer.Serialize(spec, HostJsonContext.Default.HostSpec));
        try
        {
            nint process = StartDetached($"\"{hostPath}\" {HostProtocol.SpecArgument} \"{specFile}\"", Path.GetDirectoryName(hostPath)!);
            try
            {
                // 프로그램을 띄우지 못한 호스트는 곧바로 끝난다(작업 폴더의 경로가 너무 길다 · 셸 실행이 막혀 있다) — 끝난 호스트를 기다리지 않는다.
                for (var waited = Stopwatch.StartNew(); waited.Elapsed < StartTimeout && NativeMethods.WaitForSingleObject(process, 0) != 0;)
                {
                    if (Connect(spec.PipeName, StartPoll, onOutput, onExited) is { } terminal) return terminal;
                    Thread.Sleep(20);
                }
                NativeMethods.TerminateProcess(process, 1); // 붙지 못했다 — 두면 그 프로그램이 보이지 않게 계속 돈다
                throw new InvalidOperationException("terminal host did not answer");
            }
            finally { NativeMethods.CloseHandle(process); }
        }
        catch
        {
            try { File.Delete(specFile); } catch { /* 호스트가 이미 지웠거나 잠겨 있다 */ }
            throw;
        }
    }

    /// <summary>
    /// 그 이름의 통로를 연 호스트가 있는지(붙지는 않는다). 붙어 보는 것으로 알려 하면 없는 통로에도 기다리는 시간을 다 쓴다 —
    /// PC 를 껐다 켜면 끝난 호스트의 기록이 탭 수만큼 남아 있어, 앱이 켜지다가 그만큼 멈췄다.
    /// </summary>
    public static bool IsListening(string pipeName)
    {
        const int FileNotFound = 2;
        return NativeMethods.WaitNamedPipe(@"\\.\pipe\" + pipeName, 1) || Marshal.GetLastWin32Error() != FileNotFound;
    }

    /// <summary>이미 돌고 있는 호스트에 다시 붙는다. 호스트가 없으면(끝났으면) null.</summary>
    public static HostedTerminal? Attach(string pipeName, Action<ReadOnlyMemory<byte>> onOutput, Action<int> onExited) =>
        Connect(pipeName, AttachTimeout, onOutput, onExited);

    private static HostedTerminal? Connect(string pipeName, TimeSpan timeout, Action<ReadOnlyMemory<byte>> onOutput, Action<int> onExited)
    {
        NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            pipe.Connect(timeout);
            return new HostedTerminal(pipe, onOutput, onExited);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            pipe.Dispose();
            return null;
        }
    }

    // 호스트는 앱과 운명을 같이하면 안 된다: 핸들을 물려주지 않고, 앱이 작업 개체에 들어 있으면 거기서 빼서 띄운다
    // (빼는 것이 허락되지 않으면 그냥 띄운다). 창은 없다. 돌려주는 프로세스 핸들은 부른 쪽이 닫는다.
    private static nint StartDetached(string commandLine, string workingDirectory)
    {
        const uint CreateNoWindow = 0x08000000, CreateBreakawayFromJob = 0x01000000;
        const int AccessDenied = 5;

        foreach (uint flags in new[] { CreateNoWindow | CreateBreakawayFromJob, CreateNoWindow })
        {
            NativeMethods.StartupInfoEx startup = default;
            startup.StartupInfo.Cb = Marshal.SizeOf<NativeMethods.StartupInfo>();
            if (NativeMethods.CreateProcess(null, (commandLine + '\0').ToCharArray(), 0, 0, false, flags, null, workingDirectory, ref startup, out var info))
            {
                NativeMethods.CloseHandle(info.Thread);
                return info.Process;
            }
            int error = Marshal.GetLastWin32Error();
            if (error != AccessDenied) throw new InvalidOperationException(new Win32Exception(error).Message);
        }
        throw new InvalidOperationException(new Win32Exception(AccessDenied).Message);
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        for (; !data.IsEmpty; data = data[Math.Min(InputChunk, data.Length)..])
            _outbox.Writer.TryWrite((HostProtocol.Input, data[..Math.Min(InputChunk, data.Length)].ToArray()));
    }

    public void Resize(int columns, int rows)
    {
        byte[] payload = new byte[8];
        BitConverter.TryWriteBytes(payload.AsSpan(0), columns);
        BitConverter.TryWriteBytes(payload.AsSpan(4), rows);
        _outbox.Writer.TryWrite((HostProtocol.Resize, payload));
    }

    public void Close()
    {
        _outbox.Writer.TryWrite((HostProtocol.Close, []));
        _outbox.Writer.TryComplete();
    }

    public void Detach()
    {
        // 통로만 닫는다. 호스트는 프로그램을 계속 돌리며 다음에 붙을 앱을 기다린다.
        Interlocked.Exchange(ref _finished, 1);
        _outbox.Writer.TryComplete();
        try { _pipe.Dispose(); } catch (IOException) { /* 이미 끊겼다 */ }
    }

    private void ReadLoop()
    {
        int exitCode = -1;
        try
        {
            while (HostProtocol.ReadAsync(_pipe).AsTask().GetAwaiter().GetResult() is var (type, payload))
            {
                if (type == HostProtocol.Output) _onOutput(payload);
                else if (type == HostProtocol.Hello) ProcessId = JsonSerializer.Deserialize(payload, HostJsonContext.Default.HostHello)?.ProcessId ?? 0;
                else if (type == HostProtocol.Exit && payload.Length >= 4)
                {
                    exitCode = BitConverter.ToInt32(payload, 0);
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or JsonException)
        {
            // 통로가 끊겼다: 우리가 떠났거나(Detach), 호스트가 사라졌다
        }

        // 우리가 떠난 것이면 프로그램은 살아 있다 — 끝났다고 알리지 않는다.
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        _outbox.Writer.TryComplete();
        try { _pipe.Dispose(); } catch (IOException) { /* 이미 끊겼다 */ }
        try { _onExited(exitCode); }
        catch { /* 받는 쪽 오류로 읽기 스레드를 죽이지 않는다 */ }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var (type, payload) in _outbox.Reader.ReadAllAsync().ConfigureAwait(false))
                HostProtocol.Write(_pipe, type, payload);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // 통로가 끊겼다 — 읽는 쪽이 마무리한다
        }
    }
}

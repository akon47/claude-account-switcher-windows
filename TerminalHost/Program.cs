using System.IO.Pipes;
using System.Text.Json;
using ClaudeAccountSwitcher.Services.Terminal;

namespace ClaudeAccountSwitcher.TerminalHost;

/// <summary>
/// 터미널 호스트의 본체. 주문서(<see cref="HostSpec"/>)대로 가상 콘솔에 프로그램을 띄우고, 이름 있는 파이프로 붙는 앱 하나와
/// 입력·출력을 주고받는다. 앱이 떨어져 나가도(종료·업데이트) 프로그램은 계속 돌고, 출력은 <see cref="OutputHistory"/> 에 보관된다.
/// <para>
/// 끝나는 때: 앱이 닫으라고 했을 때(탭 닫기) · 프로그램이 끝나고 그 사실을 붙어 있는 앱에 알렸을 때 · 프로그램이 끝났는데
/// 한동안 아무 앱도 붙지 않을 때(<see cref="ExitLinger"/>).
/// </para>
/// </summary>
internal static class Program
{
    /// <summary>보관할 출력의 양. 평소 화면의 스크롤 기록을 되살리는 데 쓴다.</summary>
    private const int HistoryBytes = 2 * 1024 * 1024;

    /// <summary>프로그램이 끝난 뒤 앱이 와서 결과를 보기를 기다려 주는 시간. 지나면 조용히 끝난다.</summary>
    private static readonly TimeSpan ExitLinger = TimeSpan.FromMinutes(10);

    private static readonly Lock Gate = new();
    private static readonly OutputHistory History = new(HistoryBytes);
    private static readonly ManualResetEventSlim Finished = new();
    private static Stream? _client;
    private static bool _exited;
    private static int _exitCode;

    private static int Main(string[] args)
    {
        int at = Array.IndexOf(args, HostProtocol.SpecArgument);
        if (at < 0 || at + 1 >= args.Length) return 2;

        HostSpec spec;
        try
        {
            string path = args[at + 1];
            spec = JsonSerializer.Deserialize(File.ReadAllText(path), HostJsonContext.Default.HostSpec) ?? throw new InvalidDataException();
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {
            return 2;
        }

        // 새 프로세스 그룹으로 띄워진 프로세스는 Ctrl+C 를 무시하고, 그 설정이 자식에게 물려진다 → 풀어 둔다(안 그러면 ^C 가 먹지 않는다).
        NativeMethods.SetConsoleCtrlHandler(0, false);

        PseudoConsole pty;
        try
        {
            pty = PseudoConsole.Start(spec.CommandLine, spec.WorkingDirectory, spec.Environment, spec.Columns, spec.Rows, OnOutput, OnExited);
        }
        catch (InvalidOperationException)
        {
            DeleteRecord(spec);
            return 3;
        }

        Thread server = new(() => Serve(spec, pty)) { IsBackground = true, Name = "TerminalHost.Pipe" };
        server.Start();

        Finished.Wait();
        pty.Dispose();
        DeleteRecord(spec);
        return _exitCode;
    }

    // 읽기 스레드: 보관하고, 앱이 붙어 있으면 보낸다. 보관과 보내기를 한 잠금 안에서 해야 되살리기 출력과 그 뒤 출력의 순서가 맞는다.
    private static void OnOutput(ReadOnlyMemory<byte> data)
    {
        lock (Gate)
        {
            History.Append(data.Span);
            Send(HostProtocol.Output, data.Span);
        }
    }

    private static void OnExited(int exitCode)
    {
        bool delivered;
        lock (Gate)
        {
            _exited = true;
            _exitCode = exitCode;
            delivered = SendExit();
        }

        if (delivered) Finished.Set();
        else _ = Task.Delay(ExitLinger).ContinueWith(_ => Finished.Set(), TaskScheduler.Default);
    }

    private static void Serve(HostSpec spec, PseudoConsole pty)
    {
        while (!Finished.IsSet)
        {
            try
            {
                using NamedPipeServerStream pipe = new(spec.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 64 * 1024, 64 * 1024);
                pipe.WaitForConnection();

                bool exited;
                lock (Gate)
                {
                    _client = pipe;
                    HostHello hello = new() { Protocol = HostProtocol.Version, ProcessId = pty.ProcessId, Exited = _exited };
                    Send(HostProtocol.Hello, JsonSerializer.SerializeToUtf8Bytes(hello, HostJsonContext.Default.HostHello));
                    Send(HostProtocol.Output, History.Replay());
                    exited = _exited && SendExit();
                }

                bool close = exited || ReadCommands(pipe, pty);
                lock (Gate) _client = null;
                if (close)
                {
                    Finished.Set();
                    return;
                }
            }
            catch (IOException) { Thread.Sleep(200); }             // 앱이 도중에 끊었다 — 다시 기다린다
            catch (UnauthorizedAccessException) { Thread.Sleep(1000); }
        }
    }

    /// <summary>앱이 보내는 틀을 처리한다. 닫으라는 말을 들었으면 true, 앱이 그냥 떨어져 나갔으면 false.</summary>
    private static bool ReadCommands(Stream pipe, PseudoConsole pty)
    {
        while (true)
        {
            (byte Type, byte[] Payload)? frame;
            try { frame = HostProtocol.ReadAsync(pipe).AsTask().GetAwaiter().GetResult(); }
            catch (IOException) { return false; }
            if (frame is not var (type, payload)) return false;

            switch (type)
            {
                case HostProtocol.Input:
                    pty.Write(payload);
                    break;
                case HostProtocol.Resize when payload.Length >= 8:
                    pty.Resize(BitConverter.ToInt32(payload, 0), BitConverter.ToInt32(payload, 4));
                    break;
                case HostProtocol.Close:
                    return true;
            }
        }
    }

    /// <summary>붙어 있는 앱에 틀을 보낸다(잠금 안에서 부른다). 보내지 못하면 앱이 떨어져 나간 것으로 본다.</summary>
    private static bool Send(byte type, ReadOnlySpan<byte> payload)
    {
        if (_client is not { } client) return false;
        try
        {
            HostProtocol.Write(client, type, payload);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _client = null;
            return false;
        }
    }

    private static bool SendExit()
    {
        if (_client is not { } client) return false;
        try
        {
            HostProtocol.WriteInt32(client, HostProtocol.Exit, _exitCode);
            // 앱이 마지막 출력과 종료 소식을 다 읽을 때까지 기다린다 — 곧 프로세스가 끝나면서 통로를 끊는데, 끊으면 안 읽은 것이 버려진다.
            (client as NamedPipeServerStream)?.WaitForPipeDrain();
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _client = null;
            return false;
        }
    }

    private static void DeleteRecord(HostSpec spec)
    {
        if (spec.RecordFile is not { Length: > 0 } record) return;
        try { File.Delete(record); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 남으면 앱이 다음에 켜질 때 치운다 */ }
    }
}

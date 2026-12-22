using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using static ClaudeAccountSwitcher.Services.Terminal.NativeMethods;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// Windows 가상 콘솔(ConPTY) 위에서 도는 프로그램 하나(셸 → claude). 입력을 넣고 화면 출력(VT 시퀀스, 항상 UTF-8)을 받는다.
/// <para>
/// 닫을 때 프로세스 트리를 강제로 끝내지 않는다 — 가상 콘솔을 닫으면 그 콘솔에 붙은 프로그램(셸·claude)만 닫기 신호를 받고,
/// claude 가 띄운 브라우저·편집기 같은 창 프로그램은 살아 있다(터미널 창을 닫을 때와 같은 동작). 작업 개체로 트리째 끝내면
/// 탭을 닫을 때 사용자가 쓰던 브라우저까지 꺼질 수 있다.
/// </para>
/// </summary>
public sealed class PseudoConsole : IDisposable
{
    private const int ReadBufferSize = 16 * 1024;
    private static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(3);

    private readonly FileStream _input;
    private readonly FileStream _output;
    private readonly Action<ReadOnlyMemory<byte>> _onOutput;
    private readonly Action<int> _onExited;
    private readonly Channel<byte[]> _inputQueue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _consoleLock = new();
    private readonly nint _process;
    private nint _console;
    private int _disposed;

    private PseudoConsole(nint console, nint process, int processId, SafeFileHandle inputWrite, SafeFileHandle outputRead,
        Action<ReadOnlyMemory<byte>> onOutput, Action<int> onExited)
    {
        _console = console;
        _process = process;
        ProcessId = processId;
        _input = new FileStream(inputWrite, FileAccess.Write, 1, isAsync: false);
        _output = new FileStream(outputRead, FileAccess.Read, 1, isAsync: false);
        _onOutput = onOutput;
        _onExited = onExited;
    }

    /// <summary>가상 콘솔에 띄운 프로그램(셸)의 프로세스 번호.</summary>
    public int ProcessId { get; }

    /// <summary>
    /// 가상 콘솔을 만들고 그 위에 <paramref name="commandLine"/> 을 띄운다. 출력은 읽기 스레드에서 <paramref name="onOutput"/> 으로,
    /// 프로그램이 끝나고 남은 출력까지 다 전달된 뒤 종료 코드가 <paramref name="onExited"/> 로 간다.
    /// </summary>
    /// <param name="environment">앱의 환경 변수에 덮어쓸 값(null 이면 그 변수를 뺀다).</param>
    /// <exception cref="InvalidOperationException">가상 콘솔이나 프로세스를 만들지 못했다.</exception>
    public static PseudoConsole Start(string commandLine, string workingDirectory, IReadOnlyDictionary<string, string?>? environment,
        int columns, int rows, Action<ReadOnlyMemory<byte>> onOutput, Action<int> onExited)
    {
        SecurityAttributes attributes = new() { Length = Marshal.SizeOf<SecurityAttributes>() };
        if (!CreatePipe(out var inputRead, out var inputWrite, ref attributes, 0))
            throw new InvalidOperationException("pipe", new Win32Exception());
        if (!CreatePipe(out var outputRead, out var outputWrite, ref attributes, 0))
        {
            inputRead.Dispose();
            inputWrite.Dispose();
            throw new InvalidOperationException("pipe", new Win32Exception());
        }

        // 플래그는 0: 커서 위치를 물려받게 하면(PSEUDOCONSOLE_INHERIT_CURSOR) 터미널이 응답할 때까지 시작이 멈춘다.
        int result = CreatePseudoConsole(new Coord(columns, rows), inputRead, outputWrite, 0, out nint console);
        // 가상 콘솔이 두 끝을 복제해 가졌으므로 우리 쪽은 닫는다. 그래야 프로그램이 끝날 때 출력 통로가 닫힌다.
        inputRead.Dispose();
        outputWrite.Dispose();
        if (result != 0)
        {
            inputWrite.Dispose();
            outputRead.Dispose();
            throw new InvalidOperationException($"CreatePseudoConsole 0x{result:X8}");
        }

        try
        {
            var info = StartProcess(commandLine, workingDirectory, environment, console);
            CloseHandle(info.Thread);
            PseudoConsole pty = new(console, info.Process, info.ProcessId, inputWrite, outputRead, onOutput, onExited);
            pty.Begin();
            return pty;
        }
        catch
        {
            // 읽는 쪽을 먼저 닫는다: 예전 Windows 는 출력을 읽어 줄 쪽이 없으면 가상 콘솔 닫기가 끝나지 않는다.
            outputRead.Dispose();
            inputWrite.Dispose();
            ClosePseudoConsole(console);
            throw;
        }
    }

    private static ProcessInformation StartProcess(string commandLine, string workingDirectory, IReadOnlyDictionary<string, string?>? environment, nint console)
    {
        nint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        nint list = Marshal.AllocHGlobal(size);
        try
        {
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) throw new InvalidOperationException("attributes", new Win32Exception());
            try
            {
                if (!UpdateProcThreadAttribute(list, 0, ProcThreadAttributePseudoConsole, console, nint.Size, 0, 0))
                    throw new InvalidOperationException("attributes", new Win32Exception());

                StartupInfoEx startup = new() { AttributeList = list };
                startup.StartupInfo.Cb = Marshal.SizeOf<StartupInfoEx>();
                // 표준 핸들을 "없음"으로 명시해 앱의 핸들이 넘어가지 않게 한다 — 프로그램의 입출력은 가상 콘솔에만 묶인다.
                startup.StartupInfo.Flags = StartfUseStdHandles;

                char[] command = (commandLine + '\0').ToCharArray(); // CreateProcessW 는 명령줄 버퍼를 고쳐 쓸 수 있다
                if (!CreateProcess(null, command, 0, 0, false, ExtendedStartupInfoPresent | CreateUnicodeEnvironment,
                        BuildEnvironmentBlock(environment), workingDirectory, ref startup, out var info))
                    throw new InvalidOperationException(new Win32Exception().Message);
                return info;
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
        finally { Marshal.FreeHGlobal(list); }
    }

    /// <summary>앱의 환경 변수에 <paramref name="overrides"/> 를 얹어 CreateProcessW 용 블록(이름순, NUL 구분, 끝에 NUL 하나 더)을 만든다.</summary>
    internal static char[] BuildEnvironmentBlock(IReadOnlyDictionary<string, string?>? overrides)
    {
        SortedDictionary<string, string> variables = new(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string { Length: > 0 } name && entry.Value is string value) variables[name] = value;
        }
        foreach (var (name, value) in overrides ?? new Dictionary<string, string?>())
        {
            if (value is null) variables.Remove(name);
            else variables[name] = value;
        }

        StringBuilder block = new();
        foreach (var (name, value) in variables) block.Append(name).Append('=').Append(value).Append('\0');
        block.Append('\0');
        return block.ToString().ToCharArray();
    }

    private void Begin()
    {
        new Thread(ReadLoop) { IsBackground = true, Name = "Terminal.Output" }.Start();
        _ = Task.Run(WriteLoopAsync);

        // 프로그램이 끝나면 가상 콘솔을 닫는다. 그래야 남은 출력이 다 나온 뒤 출력 통로가 닫혀 읽기가 끝난다.
        ManualResetEvent exited = new(false) { SafeWaitHandle = new SafeWaitHandle(_process, ownsHandle: false) };
        ThreadPool.RegisterWaitForSingleObject(exited, (_, _) =>
        {
            _exited.TrySetResult(GetExitCodeProcess(_process, out uint code) ? unchecked((int)code) : -1);
            CloseConsoleOnce();
        }, null, Timeout.Infinite, executeOnlyOnce: true);
    }

    /// <summary>입력(UTF-8)을 넣는다. 프로그램이 바빠 바로 못 받아도 부른 쪽은 기다리지 않는다.</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || Volatile.Read(ref _disposed) != 0) return;
        _inputQueue.Writer.TryWrite(data.ToArray());
    }

    public void Resize(int columns, int rows)
    {
        lock (_consoleLock)
        {
            if (_console != 0) ResizePseudoConsole(_console, new Coord(columns, rows));
        }
    }

    /// <summary>
    /// 닫는다: 가상 콘솔을 닫아 붙어 있는 프로그램에 닫기 신호를 보내고(claude 가 정리할 틈), 잠시 뒤에도 셸이 남아 있으면 끝낸다.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _inputQueue.Writer.TryComplete();
        CloseConsoleOnce();
        _ = Task.Run(async () =>
        {
            if (await Task.WhenAny(_exited.Task, Task.Delay(CloseGrace)) != _exited.Task) TerminateProcess(_process, 1);
        });
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[ReadBufferSize];
        try
        {
            while (_output.Read(buffer, 0, buffer.Length) is > 0 and var count)
                _onOutput(buffer.AsSpan(0, count).ToArray()); // 받는 쪽이 보관할 수 있게 매번 새 배열로
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // 통로가 닫혔다 = 프로그램이 끝났다
        }

        _output.Dispose();
        _inputQueue.Writer.TryComplete();

        int exitCode = -1;
        if (_exited.Task.Wait(TimeSpan.FromSeconds(5))) exitCode = _exited.Task.Result;
        else TerminateProcess(_process, 1);
        CloseConsoleOnce();
        // 종료를 기다리는 등록이 핸들을 쓰고 있을 수 있어, 끝났음이 확인된 뒤에 닫는다.
        _ = _exited.Task.ContinueWith(_ => CloseHandle(_process), TaskScheduler.Default);

        try { _onExited(exitCode); }
        catch { /* 받는 쪽 오류로 읽기 스레드를 죽이지 않는다 */ }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (byte[] data in _inputQueue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                _input.Write(data, 0, data.Length);
                _input.Flush();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // 프로그램이 끝나 입력 통로가 닫혔다
        }
        finally { _input.Dispose(); }
    }

    /// <summary>가상 콘솔 닫기는 예전 Windows 에서 남은 출력을 다 읽을 때까지 막힐 수 있어 따로 돌린다(읽기는 계속된다).</summary>
    private void CloseConsoleOnce()
    {
        nint handle;
        lock (_consoleLock)
        {
            handle = _console;
            _console = 0;
        }
        if (handle != 0) _ = Task.Run(() => ClosePseudoConsole(handle));
    }
}

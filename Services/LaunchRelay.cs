using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows.Threading;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 탐색기 메뉴가 잠깐 띄우는 실행(<c>--launch</c>)이 트레이에 떠 있는 앱에게 "이 계정으로 이 폴더를 열어 달라"고 넘기는 통로.
/// 앱 안 탭은 상주하는 앱만 품을 수 있고, 새 창으로 열 때도 설정 파일(profiles.json)을 적는 프로세스는 하나여야 서로 덮어쓰지 않는다
/// (상주 앱이 없으면 보내기가 실패하고, 부른 쪽이 스스로 새 창으로 연다).
/// <para>이름 있는 파이프이고 같은 Windows 사용자만 붙을 수 있다(<see cref="PipeOptions.CurrentUserOnly"/>).</para>
/// </summary>
public sealed class LaunchRelay : IDisposable
{
    /// <summary>시험용 실행(--sandbox)이면 통로 이름에 붙는 꼬리 — 쓰고 있는 앱의 통로와 섞이지 않게 한다.</summary>
    public static string Scope { get; set; } = "";

    private static string PipeName => "ClaudeAccountSwitcher.Launch." + Environment.UserName + Scope;

    private readonly CancellationTokenSource _stop = new();

    /// <summary>상주 앱에 실행을 부탁한다. 받아 줄 앱이 없으면(안 떠 있음) false.</summary>
    public static bool TrySend(string profileId, string directory, int timeoutMs = 500)
    {
        try
        {
            using NamedPipeClientStream client = new(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            using StreamWriter writer = new(client, new UTF8Encoding(false));
            writer.WriteLine(profileId);
            writer.WriteLine(directory);
            writer.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>부탁을 기다리다 UI 스레드에서 <paramref name="onRequest"/>(계정 Id, 폴더)를 부른다.</summary>
    public void Listen(Dispatcher dispatcher, Action<string, string> onRequest)
    {
        var token = _stop.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using NamedPipeServerStream server = new(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(token);
                    using StreamReader reader = new(server, Encoding.UTF8);
                    if (await reader.ReadLineAsync(token) is { Length: > 0 } id && await reader.ReadLineAsync(token) is { Length: > 0 } directory)
                        _ = dispatcher.InvokeAsync(() => onRequest(id, directory));
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 상대가 도중에 끊었거나 파이프를 만들지 못했다 — 잠깐 쉬고 다시 기다린다.
                    try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return; }
                }
            }
        }, token);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}

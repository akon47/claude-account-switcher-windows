using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace ClaudeAccountSwitcher.Services.Git;

/// <summary>git 을 한 번 돌린 결과. 출력은 바이트 그대로다(파일의 글은 UTF-8 이 아닐 수 있고, 조각을 다시 git 에 넘길 때 한 바이트도 달라지면 안 된다).</summary>
public sealed record GitResult(int ExitCode, byte[] Output, string Error, bool Truncated = false)
{
    public bool Ok => ExitCode == 0;

    public string Text => Encoding.UTF8.GetString(Output);
}

/// <summary>git 이 하지 못했다고 한 일. 메시지는 git 의 말 그대로다.</summary>
public sealed class GitException(string message) : Exception(message);

/// <summary>git.exe 를 창 없이 돌린다.</summary>
public static class GitRunner
{
    /// <summary>git 이 끝난 뒤 남은 글을 기다리는 시간.</summary>
    private static readonly TimeSpan AfterExit = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan LookAgain = TimeSpan.FromSeconds(30);

    private static string? s_path;
    private static DateTime s_missedAt;

    /// <summary>git.exe 의 전체 경로(이름만으로 띄우면 작업 폴더에 든 같은 이름의 파일이 먼저 잡힌다). 없으면 null.</summary>
    public static string? Locate()
    {
        if (s_path is { } known && File.Exists(known)) return known;
        if (DateTime.UtcNow - s_missedAt < LookAgain) return null; // PATH 에 끊긴 네트워크 폴더가 있으면 한 번 찾는 데도 오래 걸린다
        s_path = ClaudeCli.LocateGit();
        if (s_path is null) s_missedAt = DateTime.UtcNow;
        return s_path;
    }

    /// <param name="folder">이 폴더에서 돌린다.</param>
    /// <param name="write">
    /// 저장소를 바꾸는 명령인지. 보기만 하는 명령은 잠금 파일을 만들지 않게 하고(같은 저장소에서 일하는 claude 의 git 이 "index.lock 이 있다"며
    /// 실패한다), 저장소의 설정이 시키는 프로그램(fsmonitor · 없는 파일 받아 오기)도 띄우지 않는다 — 탭을 보고 있기만 해도 거듭 도는 명령이다.
    /// 남는 것: 저장소의 <c>.git/config</c> 에 적힌 clean 필터는 돈다(git-lfs 를 쓰는 저장소는 그것 없이는 모든 파일이 바뀐 것으로 보인다).
    /// clone 으로는 그 설정이 따라오지 않는다.
    /// </param>
    /// <param name="exact">그 폴더가 저장소의 맨 위일 때만 돌린다. 그 사이 작업 폴더의 <c>.git</c> 이 지워졌으면 git 은 위 폴더의 저장소를 찾아 거기에 일한다.</param>
    /// <param name="maxBytes">출력이 이보다 길면 거기서 그만 읽는다(<see cref="GitResult.Truncated"/>).</param>
    public static async Task<GitResult> RunAsync(string folder, IEnumerable<string> arguments, bool write = false, byte[]? input = null,
        int maxBytes = int.MaxValue, TimeSpan? timeout = null, bool exact = false, CancellationToken ct = default)
    {
        string path = await Task.Run(Locate, ct).ConfigureAwait(false) ?? throw new FileNotFoundException("git.exe");
        ProcessStartInfo psi = new(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        string[] common = ["-C", folder, "--no-pager", "--literal-pathspecs", "-c", "core.quotepath=false", "-c", "color.ui=false"];
        foreach (string a in common) psi.ArgumentList.Add(a);
        if (!write)
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("core.fsmonitor=false");
            psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            psi.Environment["GIT_NO_LAZY_FETCH"] = "1";
        }
        foreach (string a in arguments) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0"; // 물을 터미널이 없다 — 기다리지 말고 실패한다(로그인 창을 띄우는 도우미는 그대로 뜬다)
        psi.Environment["GIT_EDITOR"] = "true";
        psi.Environment["LC_ALL"] = "C.UTF-8";
        if (exact && Path.GetDirectoryName(folder) is { } parent) psi.Environment["GIT_CEILING_DIRECTORIES"] = parent;
        foreach (string inherited in (string[])["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_PREFIX"]) psi.Environment.Remove(inherited);

        Process process;
        try { process = Process.Start(psi) ?? throw new FileNotFoundException(path); }
        catch (Win32Exception ex) { throw new GitException(ex.Message); }
        using var owned = process;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
        try
        {
            Collected output = new(maxBytes), error = new(int.MaxValue);
            var reading = output.ReadAsync(process.StandardOutput.BaseStream, limit.Token);
            var complaining = error.ReadAsync(process.StandardError.BaseStream, limit.Token);
            var feeding = FeedAsync(process, input, limit.Token);
            var exit = process.WaitForExitAsync(limit.Token);
            await Task.WhenAny(reading, exit).ConfigureAwait(false);
            if (output.Truncated)
            {
                Kill(process);
                Forget(complaining, feeding, exit);
                return new(0, output.ToArray(), "", Truncated: true);
            }
            await exit.ConfigureAwait(false);
            // 커밋 훅이 뒤에서 도는 프로그램을 남기면 그것이 출력을 쥐고 있어 끝이 오지 않는다 — git 이 끝났으면 남은 글만 마저 읽는다.
            var rest = Task.WhenAll(reading, complaining, feeding);
            if (await Task.WhenAny(rest, Task.Delay(write ? AfterExit : Timeout.InfiniteTimeSpan, limit.Token)).ConfigureAwait(false) == rest) await rest.ConfigureAwait(false);
            else if (write && !limit.IsCancellationRequested) Forget(reading, complaining, feeding);
            else throw new OperationCanceledException();
            return new(process.ExitCode, output.ToArray(), Encoding.UTF8.GetString(error.ToArray()).Trim(), output.Truncated);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
    }

    private static async Task FeedAsync(Process process, byte[]? input, CancellationToken ct)
    {
        try
        {
            if (input is not null) await process.StandardInput.BaseStream.WriteAsync(input, ct).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException) { /* 다 읽기 전에 끝났다 — 까닭은 종료 코드와 오류 글에 있다 */ }
    }

    // 더 기다리지 않는 일들. 나중에 난 오류는 볼 사람이 없다.
    private static void Forget(params Task[] tasks)
    {
        foreach (var task in tasks) _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>읽은 만큼 모아 둔다(끝까지 오지 않아도 그때까지의 것을 쓴다).</summary>
    private sealed class Collected(int maxBytes)
    {
        private readonly MemoryStream _all = new();

        public bool Truncated { get; private set; }

        public byte[] ToArray() { lock (_all) return _all.ToArray(); }

        public async Task ReadAsync(Stream stream, CancellationToken ct)
        {
            byte[] buffer = new byte[64 * 1024];
            while (!Truncated && await stream.ReadAsync(buffer, ct).ConfigureAwait(false) is > 0 and var read)
            {
                lock (_all)
                {
                    Truncated = _all.Length + read > maxBytes;
                    _all.Write(buffer, 0, Truncated ? (int)(maxBytes - _all.Length) : read);
                }
            }
        }
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { /* 이미 끝났다 */ }
    }
}

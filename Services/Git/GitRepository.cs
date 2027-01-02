using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace ClaudeAccountSwitcher.Services.Git;

public enum GitChangeKind { Modified, Added, Deleted, Renamed, Untracked, Conflicted }

/// <summary>바뀐 파일 하나.</summary>
/// <param name="Path">저장소 맨 위에서부터의 경로(구분자는 /).</param>
/// <param name="OldPath">이름이 바뀌었으면 예전 경로.</param>
/// <param name="Staged">다음 커밋에 들어갈 쪽의 변경인지. 같은 파일이 양쪽에 다 있을 수 있다.</param>
public sealed record GitChange(string Path, GitChangeKind Kind, bool Staged, string? OldPath = null, int? Added = null, int? Removed = null)
{
    /// <summary>안에 든 다른 저장소(서브모듈). 그 안의 변경은 그 저장소에서 다룬다.</summary>
    public bool IsSubmodule { get; init; }
}

/// <summary>저장소의 지금 모습.</summary>
/// <param name="Branch">브랜치 이름. 브랜치에 있지 않으면 null.</param>
/// <param name="Upstream">따라가는 원격 브랜치(origin/main). 없으면 null.</param>
public sealed record GitStatus(string? Branch, string? Head, string? Upstream, int Ahead, int Behind, IReadOnlyList<GitChange> Changes)
{
    /// <summary>git 이 모르는 다른 저장소가 안에 들어 있는지(목록에는 보이지 않는다).</summary>
    public bool HasNested { get; init; }
}

public sealed record GitCommit(string Id, string? Parent, string Author, DateTimeOffset At, string Subject);

/// <summary>작업 폴더 하나(<c>git worktree</c>). 첫째가 원래 저장소다.</summary>
/// <param name="IsBare">원래 저장소에 작업 폴더가 없다(bare) — 그 폴더에서는 일할 수 없다.</param>
public sealed record GitWorktree(string Folder, string? Branch, bool IsMain, bool IsBare = false);

/// <summary>git 저장소(작업 폴더) 하나에 하는 일들. 하지 못하면 <see cref="GitException"/>(git 의 말 그대로).</summary>
public sealed class GitRepository
{
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromMinutes(3);

    /// <summary>커밋할 때 도는 검사(훅)는 오래 걸릴 수 있다.</summary>
    private static readonly TimeSpan CommitTimeout = TimeSpan.FromMinutes(15);

    /// <summary>한 파일에서 읽는 가장 긴 디프.</summary>
    private const int MaxDiffBytes = 2 * 1024 * 1024;

    /// <summary>빈 폴더를 가리키는 git 의 약속된 이름. 부모가 없는 첫 커밋을 견줄 때 쓴다.</summary>
    private const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

    /// <summary>앱이 만드는 작업 폴더의 자리. claude 가 만드는 자리와 같다.</summary>
    private static readonly string WorktreeFolder = Path.Combine(".claude", "worktrees");

    private GitRepository(string root) => Root = root;

    /// <summary>작업 폴더의 맨 위.</summary>
    public string Root { get; }

    /// <summary>파일을 휴지통에 넣는 일(시험에서 바꾼다).</summary>
    public static Action<string> Recycle { get; set; } = path => FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);

    /// <summary>휴지통이 있는 자리인지. 네트워크 폴더와 꽂아 쓰는 드라이브에서는 "휴지통에 넣기"가 그냥 지우기가 된다.</summary>
    public static bool HasRecycleBin(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        try { return new DriveInfo(path[..1]).DriveType == DriveType.Fixed; }
        catch (ArgumentException) { return false; }
    }

    // 휴지통이 없는 자리의 파일은 앱의 백업 폴더에 한 달 동안 둔다.
    private static void KeepCopy(string path)
    {
        var dir = Directory.CreateDirectory(Path.Combine(AppPaths.BackupsDir, "discarded"));
        foreach (var old in dir.EnumerateFiles().Where(f => f.CreationTimeUtc < DateTime.UtcNow.AddDays(-30)))
        {
            try { old.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 읽기 전용이거나 쓰는 중 — 남겨 둔다 */ }
        }
        File.Copy(path, Path.Combine(dir.FullName, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Path.GetFileName(path)}"));
        File.Delete(path);
    }

    /// <summary>작업 폴더가 없는(bare) 원래 저장소. 그 작업 폴더를 지울 때만 쓴다.</summary>
    public static GitRepository Bare(string folder) => new(folder);

    /// <summary>그 폴더가 든 저장소. 저장소가 아니면 null.</summary>
    public static async Task<GitRepository?> OpenAsync(string folder, CancellationToken ct = default)
    {
        var found = await GitRunner.RunAsync(folder, ["rev-parse", "--show-toplevel"], ct: ct);
        if (found.Ok && found.Text.Trim() is { Length: > 0 } root) return new(Path.GetFullPath(root));
        if (found.Ok || found.Error.Contains("not a git repository", StringComparison.Ordinal) || found.Error.Contains("must be run in a work tree", StringComparison.Ordinal)) return null;
        throw new GitException(found.Error);
    }

    public static async Task<GitRepository?> CreateAsync(string folder)
    {
        Check(await GitRunner.RunAsync(folder, ["init"], write: true));
        return await OpenAsync(folder);
    }

    public string FullPath(string path) => Path.GetFullPath(Path.Combine(Root, path));

    // ---------------------------------------------------------------- 보기

    public async Task<GitStatus> StatusAsync(CancellationToken ct = default)
    {
        var status = ReadAsync(["status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all"], ct);
        var unstaged = ReadAsync(["diff", "--numstat", "-z", "--no-ext-diff", "--no-textconv"], ct);
        var staged = ReadAsync(["diff", "--cached", "--numstat", "-z", "--no-ext-diff", "--no-textconv"], ct);
        await Task.WhenAll(status, unstaged, staged);
        return ParseStatus((await status).Text, ParseCounts((await staged).Text), ParseCounts((await unstaged).Text));
    }

    private static GitStatus ParseStatus(string text, Dictionary<string, (int?, int?)> staged, Dictionary<string, (int?, int?)> unstaged)
    {
        string? branch = null, head = null, upstream = null;
        int ahead = 0, behind = 0;
        bool nested = false;
        List<GitChange> changes = [];
        string[] items = text.Split('\0');
        for (int i = 0; i < items.Length; i++)
        {
            string item = items[i];
            if (item.StartsWith("# branch.head ", StringComparison.Ordinal)) branch = item[14..] is "(detached)" ? null : item[14..];
            else if (item.StartsWith("# branch.oid ", StringComparison.Ordinal)) head = item[13..] is "(initial)" ? null : item[13..];
            else if (item.StartsWith("# branch.upstream ", StringComparison.Ordinal)) upstream = item[18..];
            else if (item.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                string[] counts = item[12..].Split(' ');
                (ahead, behind) = (int.Parse(counts[0][1..], CultureInfo.InvariantCulture), int.Parse(counts[1][1..], CultureInfo.InvariantCulture));
            }
            else if (item.StartsWith("? ", StringComparison.Ordinal) && IsNested(item[2..])) nested = true;
            else if (item.StartsWith("? ", StringComparison.Ordinal)) changes.Add(new(item[2..], GitChangeKind.Untracked, Staged: false));
            else if (item.StartsWith("u ", StringComparison.Ordinal)) changes.Add(new(item.Split(' ', 11)[10], GitChangeKind.Conflicted, Staged: false));
            else if (item.StartsWith("1 ", StringComparison.Ordinal) || item.StartsWith("2 ", StringComparison.Ordinal))
            {
                bool renamed = item[0] == '2';
                string path = renamed ? item.Split(' ', 10)[9] : item.Split(' ', 9)[8];
                string? old = renamed ? items[++i] : null;
                bool submodule = item[5] == 'S';
                if (item[2] != '.') Add(path, item[2], true, staged, old, submodule);
                if (item[3] != '.') Add(path, item[3], false, unstaged, item[3] is 'R' or 'C' ? old : null, submodule);
            }
        }
        return new(branch, head, upstream, ahead, behind, changes) { HasNested = nested };

        void Add(string path, char code, bool inIndex, Dictionary<string, (int?, int?)> counts, string? old, bool submodule)
        {
            var (added, removed) = counts.GetValueOrDefault(path);
            changes.Add(new(path, KindOf(code), inIndex, old, added, removed) { IsSubmodule = submodule });
        }
    }

    // 안에 든 다른 저장소(다른 도구가 만든 작업 폴더 등). 파일이 아니라 폴더로 온다 — 커밋에 넣으면 내용 없이 연결만 들어간다.
    private static bool IsNested(string untracked) => untracked.EndsWith('/');

    private static GitChangeKind KindOf(char code) => code switch
    {
        'A' => GitChangeKind.Added, 'D' => GitChangeKind.Deleted, 'R' or 'C' => GitChangeKind.Renamed, 'U' => GitChangeKind.Conflicted, _ => GitChangeKind.Modified,
    };

    // "더한 수 \t 지운 수 \t 경로", 이름이 바뀌었으면 경로 자리가 비고 옛 경로 · 새 경로가 따로 온다. 글이 아닌 파일의 수는 '-'.
    private static Dictionary<string, (int?, int?)> ParseCounts(string text)
    {
        Dictionary<string, (int?, int?)> counts = [];
        string[] items = text.Split('\0');
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Split('\t', 3) is not [var added, var removed, var path]) continue;
            if (path.Length == 0 && i + 2 < items.Length) path = items[i += 2];
            counts[path] = (Count(added), Count(removed));
        }
        return counts;

        static int? Count(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;
    }

    /// <summary>두 모습 사이에 바뀐 파일들. <paramref name="to"/> 가 null 이면 지금 작업 폴더와 견준다.</summary>
    public async Task<IReadOnlyList<GitChange>> ChangesAsync(string from, string? to, CancellationToken ct = default)
    {
        string[] range = to is null ? [from] : [from, to];
        var names = ReadAsync(["diff", "--name-status", "-M", "-z", "--no-ext-diff", .. range], ct);
        var counts = ReadAsync(["diff", "--numstat", "-M", "-z", "--no-ext-diff", "--no-textconv", .. range], ct);
        var untracked = to is null ? ReadAsync(["ls-files", "--others", "--exclude-standard", "-z"], ct) : null;
        var lines = ParseCounts((await counts).Text);
        List<GitChange> changes = [];
        string[] items = (await names).Text.Split('\0');
        for (int i = 0; i + 1 < items.Length; i++)
        {
            char code = items[i][0];
            string? old = code is 'R' or 'C' ? items[++i] : null;
            string path = items[++i];
            var (added, removed) = lines.GetValueOrDefault(path);
            changes.Add(new(path, KindOf(code), Staged: false, old, added, removed));
        }
        if (untracked is not null)
            changes.AddRange((await untracked).Text.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(p => !IsNested(p)).Select(p => new GitChange(p, GitChangeKind.Untracked, Staged: false)));
        return changes;
    }

    /// <summary>
    /// 한 파일의 바뀐 내용. <paramref name="from"/> 이 null 이면 아직 커밋하지 않은 것(다음 커밋에 넣은 쪽인지는 <see cref="GitChange.Staged"/>).
    /// </summary>
    public async Task<FileDiff> DiffAsync(GitChange change, string? from = null, string? to = null, CancellationToken ct = default)
    {
        string[] options = ["diff", "--no-ext-diff", "--no-textconv", "-M", "-U3", "--src-prefix=a/", "--dst-prefix=b/"]; // 사용자의 diff 설정과 상관없이 늘 같은 꼴로
        string[] paths = change.OldPath is { } old ? ["--", old, change.Path] : ["--", change.Path];
        string[] arguments = change switch
        {
            // 아직 git 이 모르는 파일: 빈 것과 견준다(다르면 종료 코드 1)
            { Kind: GitChangeKind.Untracked } => [.. options, "--no-index", "--", "/dev/null", change.Path],
            _ when from is not null => to is null ? [.. options, from, .. paths] : [.. options, from, to, .. paths],
            { Kind: GitChangeKind.Conflicted } => [.. options, "HEAD", .. paths],
            { Staged: true } => [.. options, "--cached", .. paths],
            _ => [.. options, .. paths],
        };
        var result = await GitRunner.RunAsync(Root, arguments, maxBytes: MaxDiffBytes, exact: true, ct: ct);
        if (!result.Ok && !(result.ExitCode == 1 && change.Kind == GitChangeKind.Untracked)) throw new GitException(result.Error);
        return await Task.Run(() => new FileDiff(result.Output, result.Truncated), ct);
    }

    /// <summary>최근 커밋들. 아직 커밋이 없으면 빈 목록.</summary>
    public async Task<IReadOnlyList<GitCommit>> LogAsync(int count, CancellationToken ct = default)
    {
        var log = await RunAsync(["log", "--no-show-signature", "-n", count.ToString(CultureInfo.InvariantCulture), "-z", "--format=%H%x1f%P%x1f%an%x1f%at%x1f%s"], ct: ct);
        if (!log.Ok) return [];
        return [.. log.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\u001f', 5)).Where(f => f.Length == 5).Select(f =>
            new GitCommit(f[0], f[1].Split(' ')[0] is { Length: > 0 } parent ? parent : null, f[2], TimeOf(f[3]), f[4]))];
    }

    // 커밋의 시각은 아무 수나 적을 수 있다.
    private static DateTimeOffset TimeOf(string seconds) =>
        long.TryParse(seconds, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long at) && at is > 0 and < 253_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds(at) : DateTimeOffset.UnixEpoch;

    /// <summary>커밋 하나가 바꾼 것을 볼 때 견줄 앞 모습.</summary>
    public static string Before(GitCommit commit) => commit.Parent ?? EmptyTree;

    /// <summary>
    /// 이 브랜치가 갈라져 나온 기본 브랜치(main 등)와 갈라진 자리. 기본 브랜치를 알 수 없거나 지금 그 브랜치에 있으면 null.
    /// </summary>
    public async Task<(string Name, string Commit)?> BaseAsync(string? branch, CancellationToken ct = default)
    {
        var origin = await RunAsync(["symbolic-ref", "--short", "refs/remotes/origin/HEAD"], ct: ct);
        string[] names = [.. origin.Ok ? [origin.Text.Trim()] : Array.Empty<string>(), "origin/main", "origin/master", "main", "master"];
        foreach (string name in names)
        {
            if (branch == name || "origin/" + branch == name) return null;
            var found = await RunAsync(["merge-base", "HEAD", (name.StartsWith("origin/", StringComparison.Ordinal) ? "refs/remotes/" : "refs/heads/") + name], ct: ct);
            if (found.Ok) return (name, found.Text.Trim());
        }
        return null;
    }

    public async Task<IReadOnlyList<string>> BranchesAsync(CancellationToken ct = default) =>
        (await ReadAsync(["for-each-ref", "--sort=-committerdate", "--format=%(refname:lstrip=2)", "refs/heads"], ct)).Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    // ---------------------------------------------------------------- 커밋에 넣기 · 빼기 · 되돌리기

    public Task StageAsync(GitChange change) => WriteAsync(["add", "-A", "--", change.Path]);

    /// <summary>바뀐 것을 모두 넣는다. 안에 든 다른 저장소는 뺀다.</summary>
    public async Task StageAllAsync()
    {
        string[] paths = [.. (await StatusAsync()).Changes.Where(c => !c.Staged).SelectMany(c => c.OldPath is { } old ? [old, c.Path] : new[] { c.Path }).Distinct()];
        if (paths.Length > 0) await WriteAsync(["add", "-A", .. FromInput], Joined(paths));
    }

    private static readonly string[] FromInput = ["--pathspec-from-file=-", "--pathspec-file-nul"];

    private static byte[] Joined(string[] paths) => new UTF8Encoding(false).GetBytes(string.Join('\0', paths));

    /// <summary>다음 커밋에서 뺀다(파일은 그대로다). 아직 커밋이 없는 저장소에는 돌아갈 모습이 없어 git 이 모르는 파일로 돌린다.</summary>
    public async Task UnstageAsync(GitChange change, bool hasCommits)
    {
        string[] paths = change.OldPath is { } old ? [old, change.Path] : [change.Path];
        await WriteAsync(hasCommits ? ["reset", "-q", "HEAD", "--", .. paths] : ["rm", "-r", "-f", "-q", "--cached", "--", .. paths]);
    }

    /// <summary>넣은 것을 모두 뺀다. 겹친 파일은 두고 온다 — 함께 빼면 겹쳤다는 표시가 사라져, 고치지 않은 채로 커밋된다.</summary>
    public async Task UnstageAllAsync(bool hasCommits)
    {
        string[] paths = [.. (await StatusAsync()).Changes.Where(c => c.Staged).SelectMany(c => c.OldPath is { } old ? [old, c.Path] : new[] { c.Path }).Distinct()];
        if (paths.Length > 0) await WriteAsync(hasCommits ? ["reset", "-q", .. FromInput, "HEAD"] : ["rm", "-r", "-f", "-q", "--cached", .. FromInput], Joined(paths));
    }

    /// <summary>
    /// 아직 커밋에 넣지 않은 변경을 버린다. 지금 파일은 먼저 휴지통(없으면 백업 폴더)에 넣으므로 잘못 눌러도 되찾을 수 있다.
    /// </summary>
    public async Task DiscardAsync(GitChange change)
    {
        string path = FullPath(change.Path);
        await Task.Run(() => { if (!File.Exists(path)) return; if (HasRecycleBin(path)) Recycle(path); else KeepCopy(path); });
        if (change.Kind != GitChangeKind.Untracked) await WriteAsync(["restore", "--worktree", "--", change.Path]);
    }

    /// <summary>덩어리 하나만 다음 커밋에 넣거나(<paramref name="toIndex"/>) 거꾸로 적용한다(<paramref name="reverse"/> — 빼기 · 되돌리기).</summary>
    public Task ApplyAsync(byte[] patch, bool toIndex, bool reverse) =>
        WriteAsync(["apply", "--whitespace=nowarn", "--no-ignore-whitespace", .. toIndex ? ["--cached"] : Array.Empty<string>(), .. reverse ? ["-R"] : Array.Empty<string>(), "-"], patch);

    public Task CommitAsync(string message) => WriteAsync(["commit", "-F", "-"], new UTF8Encoding(false).GetBytes(message), CommitTimeout);

    // ---------------------------------------------------------------- 원격 · 브랜치

    /// <summary>올린다. 따라가는 원격 브랜치가 없으면 같은 이름으로 새로 만든다.</summary>
    public async Task PushAsync(bool hasUpstream)
    {
        if (hasUpstream) { await WriteAsync(["push"], timeout: NetworkTimeout); return; }
        string[] remotes = (await ReadAsync(["remote"], default)).Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string remote = remotes.Contains("origin") || remotes.Length == 0 ? "origin" : remotes[0];
        await WriteAsync(["push", "-u", remote, "HEAD"], timeout: NetworkTimeout);
    }

    /// <summary>받는다. 서로 갈라졌으면 합치지 않고 그만둔다(합치는 것은 사람이나 claude 가 정할 일이다).</summary>
    public Task PullAsync() => WriteAsync(["pull", "--ff-only"], timeout: NetworkTimeout);

    public Task FetchAsync() => WriteAsync(["fetch", "--prune"], timeout: NetworkTimeout);

    public Task SwitchAsync(string branch) => WriteAsync(["switch", "--no-guess", branch]);

    public Task CreateBranchAsync(string branch) => WriteAsync(["switch", "-c", branch]);

    /// <summary>끝내지 않은 합치기가 있는지.</summary>
    public async Task<bool> IsMergingAsync() => (await RunAsync(["rev-parse", "-q", "--verify", "MERGE_HEAD"])).Ok;

    /// <summary>그 브랜치를 지금 브랜치에 합친다. 겹쳐서 안 되면 합치기 전으로 되돌리고 던진다.</summary>
    public async Task MergeAsync(string branch)
    {
        bool others = await IsMergingAsync(); // 사용자가 하던 합치기를 우리 것으로 알고 되돌리면 겹침을 고친 내용이 없어진다
        try { await WriteAsync(["merge", "--no-edit", "refs/heads/" + branch], timeout: CommitTimeout); } // 같은 이름의 태그가 있으면 git 은 태그를 고른다
        catch (Exception ex) when (ex is GitException or TimeoutException)
        {
            // 시작도 못 했으면(커밋하지 않은 파일과 겹침) 되돌릴 것이 없다.
            if (!others && await IsMergingAsync()) await WriteAsync(["merge", "--abort"]);
            throw;
        }
    }

    /// <summary>지금 커밋이 어느 브랜치에도 들어 있지 않은지(브랜치 없이 커밋했다). 그런 작업 폴더를 지우면 커밋도 잃는다.</summary>
    public async Task<bool> IsHeadLooseAsync() =>
        (await ReadAsync(["for-each-ref", "--count=1", "--contains", "HEAD", "--format=x", "refs/heads", "refs/remotes", "refs/tags"], default)).Text.Trim().Length == 0;

    /// <summary>다 합쳐진 브랜치면 지운다. 아직 합쳐지지 않았으면 git 이 거절한다 — 그대로 둔다.</summary>
    public Task DeleteMergedBranchAsync(string branch) => RunAsync(["branch", "-d", branch], write: true);

    /// <summary>git 이 받아 주는 브랜치 이름인지.</summary>
    public async Task<bool> IsBranchNameAsync(string name) => (await RunAsync(["check-ref-format", "--branch", name])).Ok;

    // ---------------------------------------------------------------- 따로 떨어진 작업 폴더

    public async Task<IReadOnlyList<GitWorktree>> WorktreesAsync(CancellationToken ct = default)
    {
        List<GitWorktree> found = [];
        foreach (string item in (await ReadAsync(["worktree", "list", "--porcelain", "-z"], ct)).Text.Split('\0'))
        {
            if (item.StartsWith("worktree ", StringComparison.Ordinal)) found.Add(new(Path.GetFullPath(item[9..]), null, found.Count == 0));
            else if (item.StartsWith("branch refs/heads/", StringComparison.Ordinal)) found[^1] = found[^1] with { Branch = item[18..] };
            else if (item == "bare") found[^1] = found[^1] with { IsBare = true };
        }
        // 서브모듈처럼 .git 이 다른 곳에 있는 저장소에서는 첫 줄이 작업 폴더가 아니라 git 의 내부 폴더다.
        string main = found[0].Folder;
        if (!found[0].IsBare && !string.Equals(main, Root, StringComparison.OrdinalIgnoreCase) && !Path.Exists(Path.Combine(main, ".git")))
        {
            string? real = null;
            try { real = (await OpenAsync(main, ct))?.Root; }
            catch (GitException) { /* safe.bareRepository=explicit 이면 git 이 그 안에서 묻는 것을 거절한다 */ }
            real ??= (await IsMainAsync(ct) ? Root : null);
            found[0] = real is null ? found[0] with { IsBare = true } : found[0] with { Folder = real };
        }
        return found;
    }

    private async Task<bool> IsMainAsync(CancellationToken ct) =>
        (await ReadAsync(["rev-parse", "--path-format=absolute", "--git-dir", "--git-common-dir"], ct)).Text.Split('\n', StringSplitOptions.TrimEntries) is [var own, var common, ..]
        && string.Equals(own, common, StringComparison.OrdinalIgnoreCase);

    /// <summary>안에 다른 저장소가 들어 있는지(git 이 모르거나 무시하는 저장소 · 다른 작업 폴더 · 받아 둔 서브모듈). 폴더를 지우면 거기에만 있는 커밋도 잃는다.</summary>
    public async Task<bool> HasInnerRepositoriesAsync()
    {
        string inside = Root.TrimEnd('\\') + "\\";
        if ((await StatusAsync()).HasNested || (await WorktreesAsync()).Any(t => t.Folder.StartsWith(inside, StringComparison.OrdinalIgnoreCase) && Path.Exists(t.Folder))) return true;
        var ignored = (await ReadAsync(["ls-files", "-z", "-o", "-i", "--exclude-standard", "--directory"], default)).Text.Split('\0').Where(p => p.EndsWith('/')).ToList();
        var tracked = (await ReadAsync(["ls-files", "-s", "-z"], default)).Text.Split('\0').Where(l => l.StartsWith("160000 ", StringComparison.Ordinal)).Select(l => l[(l.IndexOf('\t') + 1)..]).ToList();
        return await Task.Run(() => tracked.Concat(ignored).Any(p => Path.Exists(Path.Combine(FullPath(p), ".git"))));
    }

    /// <summary>
    /// 새 브랜치와 그 작업 폴더를 만든다. 원래 저장소의 <c>.claude\worktrees\</c> 안에 두고, 그 폴더가 "새 파일"로 보이지 않게
    /// 이 PC 에만 있는 제외 목록(<c>info/exclude</c>)에 적는다 — 저장소의 파일은 바꾸지 않는다.
    /// </summary>
    public async Task<GitWorktree> AddWorktreeAsync(string branch)
    {
        int number = 2;
        var main = (await WorktreesAsync())[0];
        string folder = Path.Combine(main.IsBare && !Path.Exists(Path.Combine(main.Folder, ".git")) ? Path.GetDirectoryName(main.Folder) ?? main.Folder : main.Folder, WorktreeFolder, string.Concat(branch.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')).TrimEnd('.'));
        for (string name = folder; Path.Exists(folder);) folder = $"{name}-{number++}"; // 지운 일의 폴더가 남아 있거나, 다른 이름이 같은 폴더 이름이 됐다
        string common = (await ReadAsync(["rev-parse", "--path-format=absolute", "--git-common-dir"], default)).Text.Trim();
        await Task.Run(() => Exclude(Path.Combine(common, "info", "exclude"), "/" + WorktreeFolder.Replace('\\', '/') + "/"));
        await WriteAsync(["worktree", "add", "-b", branch, folder], timeout: CommitTimeout);
        return new(folder, branch, IsMain: false);
    }

    private static void Exclude(string file, string pattern)
    {
        string text = File.Exists(file) ? File.ReadAllText(file) : "";
        if (text.Split('\n').Any(line => line.Trim() == pattern)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(file, (text.Length == 0 || text.EndsWith('\n') ? "" : "\n") + pattern + "\n");
    }

    /// <summary>작업 폴더를 지운다(브랜치와 커밋은 남는다). 커밋하지 않은 것이 있으면 <paramref name="force"/> 일 때만 지운다.</summary>
    public Task RemoveWorktreeAsync(GitWorktree worktree, bool force) =>
        WriteAsync(["worktree", "remove", .. force ? ["--force"] : Array.Empty<string>(), "--", worktree.Folder], timeout: NetworkTimeout);

    // ----------------------------------------------------------------

    private async Task<GitResult> ReadAsync(string[] arguments, CancellationToken ct) => Check(await RunAsync(arguments, ct: ct));

    private async Task WriteAsync(string[] arguments, byte[]? input = null, TimeSpan? timeout = null) =>
        Check(await RunAsync(arguments, write: true, input, timeout));

    private Task<GitResult> RunAsync(string[] arguments, bool write = false, byte[]? input = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
        GitRunner.RunAsync(Root, arguments, write, input, timeout: timeout, exact: true, ct: ct);

    private static GitResult Check(GitResult result) =>
        result.Ok ? result : throw new GitException(result.Error.Length > 0 ? result.Error : result.Text.Trim() is { Length: > 0 } said ? said : $"git: {result.ExitCode}");
}

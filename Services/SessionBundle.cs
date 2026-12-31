using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 세션을 단일 파일(<c>.claudesession</c>, 실체는 zip)로 내보내고 다시 읽는다. 다른 PC 로 옮겨
/// 이 PC 의 계정으로 이어하기(resume) 위한 이식용 번들. 선택 시 각 세션의 작업 폴더(cwd 내용)도 함께 담는다.
/// <para>zip 구조는 실제 저장소(projects\&lt;enc&gt;\)를 그대로 미러링한다:</para>
/// <code>
/// manifest.json
/// projects\&lt;enc&gt;\&lt;id&gt;.jsonl            (본문 트랜스크립트)
/// projects\&lt;enc&gt;\&lt;id&gt;\...              (세션 사이드카: subagents 등)
/// projects\&lt;enc&gt;\agent-*.jsonl        (레거시 평면 서브에이전트)
/// workdirs\&lt;이름&gt;\...                   (작업 폴더 내용, 포함을 택했을 때. 이름은 enc, 다른 cwd 와 겹치면 뒤에 번호 — manifest 의 cwd 로 찾는다)
/// </code>
/// 이렇게 두면 읽을 때 임시폴더에 그대로 풀어 <see cref="SessionStore.ImportInto"/> 가
/// 온디스크 세션과 똑같이 다룰 수 있다.
/// </summary>
public static partial class SessionBundle
{
    public const string FileExtension = ".claudesession";
    private const string ManifestName = "manifest.json";
    private const string FormatId = "claude-account-switcher/session-bundle";
    private const string ProjectsRoot = "projects";
    private const string WorkdirsRoot = "workdirs";
    private const int CurrentVersion = 1;

    /// <summary>
    /// 작업 폴더 포함 시 제외하는, 무겁고 재생성 가능한 디렉터리 이름(대소문자 무시, 모든 깊이).
    /// 소스일 수 있는 애매한 이름(packages=pnpm 워크스페이스 소스, Debug/Release=일반 폴더명 등)은 넣지 않는다.
    /// </summary>
    private static readonly HashSet<string> ExcludedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", "node_modules", "bin", "obj", "dist", "build", "out", "target",
        ".venv", "venv", "__pycache__", ".pytest_cache", ".mypy_cache", ".tox",
        ".next", ".nuxt", ".svelte-kit", ".turbo", ".parcel-cache", ".cache",
        ".gradle", ".idea", ".vs", ".vscode", "coverage", ".nyc_output",
    };

    /// <summary>열쇠를 두는 폴더 이름. 작업 폴더가 사용자 홈이어도 파일에 담기지 않게 한다.</summary>
    private static readonly HashSet<string> SecretDirNames = new(StringComparer.OrdinalIgnoreCase) { ".ssh", ".gnupg", ".aws", ".azure", ".kube" };

    /// <summary>
    /// 담지도 풀지도 않는 파일: claude 의 로그인과 계정 정보(그 백업까지), 그리고 다른 곳을 저장소로 가리키는 <c>.git</c> 파일.
    /// </summary>
    [GeneratedRegex(@"^(\.credentials\.json|\.claude\.json)(\..*)?$|^\.git$", RegexOptions.IgnoreCase)]
    private static partial Regex ExcludedFileRegex();

    // Windows 가 다른 이름으로 읽어 주는 꼴 — 짧은 이름(GIT~1 = .git)과 스트림(.git::$INDEX_ALLOCATION). 받은 파일에 있으면 제외 목록을 피하려는 것이다.
    [GeneratedRegex(@"^[^.]{1,6}~\d+$|:")]
    private static partial Regex AliasRegex();

    /// <summary>내보낸 결과: 담은 대화 수, 읽지 못해 빠진 대화 수와 (대화에 딸린 것·작업 폴더의) 파일 수.</summary>
    public readonly record struct ExportResult(int Sessions, int SkippedSessions, int SkippedFiles);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    /// <summary>
    /// 내보낼 세션들의 작업 폴더(cwd) 중 이 PC 에 실제로 존재하는 것들의 (폴더 수, 포함될 총 바이트).
    /// 제외 목록을 적용해 계산하므로 실제 담길 크기에 가깝다. 포함 여부 확인창에 표시할 값.
    /// </summary>
    public static (int Folders, long Bytes) ComputeWorkdirInfo(IEnumerable<SessionEntry> sessions, CancellationToken ct = default)
    {
        long bytes = 0;
        int folders = 0;
        foreach (string cwd in DistinctExistingCwds(sessions))
        {
            folders++;
            foreach (var file in Walk(cwd, isWorkdir: true, ct: ct)) bytes += file.Length;
        }
        return (folders, bytes);
    }

    /// <summary>
    /// 선택한 세션들을 <paramref name="destPath"/> 번들 파일로 내보낸다(본문 + 사이드카/서브에이전트 + 메타,
    /// <paramref name="includeWorkdirs"/> 면 작업 폴더 내용도). 쓰다가 실패/취소하면 반쪽 파일이 남지 않도록
    /// 임시 파일에 쓴 뒤 옮긴다. 읽지 못한 대화와 파일은 빼고 그 수를 돌려준다. 담을 대화가 하나도 없으면 예외.
    /// </summary>
    public static ExportResult Export(
        IReadOnlyList<SessionEntry> sessions,
        string destPath,
        string? appVersion,
        bool includeWorkdirs,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Manifest manifest = new()
        {
            Format = FormatId,
            Version = CurrentVersion,
            ExportedAt = DateTime.Now.ToString("o"),
            App = appVersion,
            Sessions = [],
            Workdirs = [],
        };

        // 1) 담을 파일 목록을 먼저 만든다 → 진행률 총량 계산. 대화 본문이면 Session 에 그 대화가 있다.
        List<(string Source, string Entry, long Size, SessionEntry? Session)> files = [];
        HashSet<string> addedEntries = new(StringComparer.OrdinalIgnoreCase);
        int skippedFiles = 0, skippedSessions = 0;

        void Plan(FileInfo source, string entry, SessionEntry? session = null)
        {
            if (addedEntries.Add(entry)) files.Add((source.FullName, entry, source.Exists ? source.Length : 0, session));
        }

        foreach (var s in sessions)
        {
            string encDir = $"{ProjectsRoot}/{s.ProjectFolder}";
            Plan(new FileInfo(s.FilePath), $"{encDir}/{s.SessionId}.jsonl", s);

            string? srcDir = Path.GetDirectoryName(s.FilePath);
            if (!Directory.Exists(srcDir)) continue;
            string sidecar = Path.Combine(srcDir, s.SessionId);
            if (Directory.Exists(sidecar))
            {
                foreach (var f in Walk(sidecar, isWorkdir: false, () => skippedFiles++, ct))
                    Plan(f, $"{encDir}/{s.SessionId}/{Rel(sidecar, f.FullName)}");
            }

            foreach (var agent in SessionStore.LinkedSubAgentFiles(srcDir, s.SessionId))
                Plan(new FileInfo(agent), $"{encDir}/{Path.GetFileName(agent)}");
        }

        // 2) 작업 폴더(cwd) 내용 — 제외 목록 적용. enc 이름은 서로 다른 폴더끼리 겹칠 수 있어("C:\a b" 와 "C:\a-b") 겹치면 번호를 붙인다.
        if (includeWorkdirs)
        {
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (string cwd in DistinctExistingCwds(sessions))
            {
                string enc = ProjectFolderEncoder.Encode(cwd), name = enc;
                for (int i = 2; !names.Add(name); i++) name = $"{enc}-{i}";

                foreach (var f in Walk(cwd, isWorkdir: true, () => skippedFiles++, ct))
                    Plan(f, $"{WorkdirsRoot}/{name}/{Rel(cwd, f.FullName)}");

                manifest.Workdirs!.Add(new ManifestWorkdir { ProjectFolder = name, Cwd = cwd, FolderName = FolderNameOf(cwd) });
            }
        }

        long total = Math.Max(1, files.Sum(f => f.Size));
        long written = 0;
        Exception? lastFailure = null;

        string tmp = destPath + ".tmp";
        try
        {
            using (FileStream fs = new(tmp, FileMode.Create, FileAccess.Write))
            using (ZipArchive zip = new(fs, ZipArchiveMode.Create))
            {
                foreach (var (source, entry, size, session) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Add(zip, source, entry, ct) is { } failure)
                    {
                        lastFailure = failure;
                        if (session is null) skippedFiles++;
                        else skippedSessions++;
                    }
                    else if (session is not null)
                    {
                        manifest.Sessions.Add(new ManifestSession
                        {
                            Id = session.SessionId,
                            ProjectFolder = session.ProjectFolder,
                            Cwd = session.Cwd,
                            Name = session.Name,
                            Preview = session.Preview,
                            LastModified = session.LastModified.ToString("o"),
                            SourceProfileName = session.ProfileName,
                            SourceProfileEmail = session.SourceEmail,
                        });
                    }
                    written += size;
                    progress?.Report(Math.Min(99, written * 100.0 / total));
                }
                if (manifest.Sessions.Count == 0 && lastFailure is not null) throw new IOException(lastFailure.Message, lastFailure);

                var manifestEntry = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
                using var ms = manifestEntry.Open();
                JsonSerializer.Serialize(ms, manifest, JsonOpts);
            }

            File.Move(tmp, destPath, overwrite: true);
            progress?.Report(100);
            return new ExportResult(manifest.Sessions.Count, skippedSessions, skippedFiles);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }

        // 파일 하나를 담는다. 읽지 못했으면 그 까닭을 돌려준다. 앞부분만 읽힌 것은 zip 에서 뺄 수 없으므로 "깨진 것"으로 적어 풀 때 건너뛰게 한다.
        Exception? Add(ZipArchive zip, string source, string entry, CancellationToken cancel)
        {
            FileStream from;
            try { from = SharedFile.Open(source); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex; }
            using (from)
            {
                var added = zip.CreateEntry(entry, CompressionLevel.Optimal);
                DateTime modified = File.GetLastWriteTime(source);
                if (modified.Year is >= 1980 and <= 2107) added.LastWriteTime = modified; // zip 이 담을 수 있는 해
                using Stream to = added.Open();
                if (SharedFile.CopyTo(from, to, cancel)) return null;
            }
            (manifest.Broken ??= []).Add(entry);
            return new IOException($"Could not read: {source}");
        }
    }

    /// <summary>
    /// 번들 파일을 임시 폴더에 풀고 안의 세션 목록을 <see cref="SessionEntry"/> 로 돌려준다.
    /// 각 항목의 <see cref="SessionEntry.FilePath"/> 는 풀린 본문 jsonl 을, 작업 폴더가 함께 담겼으면
    /// <see cref="SessionEntry.BundleWorkdirPath"/> 는 풀린 작업 폴더 루트를 가리킨다. 형식이 아니면 예외.
    /// 다 쓴 뒤에는 <see cref="Discard"/> 로 푼 것을 지운다(실패·취소면 여기서 지운다).
    /// </summary>
    public static IReadOnlyList<SessionEntry> Read(string bundlePath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(bundlePath);

        var mEntry = zip.GetEntry(ManifestName)
            ?? throw new InvalidDataException("Not a valid session bundle (manifest.json missing).");

        Manifest? manifest;
        using (var ms = mEntry.Open())
            manifest = JsonSerializer.Deserialize<Manifest>(ms, JsonOpts);

        if (manifest?.Format != FormatId)
            throw new InvalidDataException("Not a valid session bundle (format mismatch).");

        string extractRoot = Path.Combine(ImportRoot, Path.GetRandomFileName());
        OpenImports[extractRoot] = true;
        try
        {
            Directory.CreateDirectory(extractRoot);
            ExtractSafely(zip, extractRoot, manifest.Broken ?? [], progress, ct);
            var result = ReadEntries(manifest, extractRoot);
            if (result.Count == 0) Delete(extractRoot);
            return result;
        }
        catch
        {
            Delete(extractRoot);
            throw;
        }
    }

    // 받은 번들을 푸는 곳. 대화와 작업 폴더가 통째로 들어 있으므로 다 쓰면 지운다.
    private static string ImportRoot => AppPaths.DataOverride is { } data
        ? Path.Combine(data, "import")
        : Path.Combine(Path.GetTempPath(), "ClaudeAccountSwitcher", "import");

    // 지금 열어 둔 것(지우면 안 되는 것).
    private static readonly ConcurrentDictionary<string, bool> OpenImports = new(StringComparer.OrdinalIgnoreCase);

    /// <summary><see cref="Read"/> 가 푼 임시 폴더를 지운다. 번들에서 온 대화가 아니면 아무것도 하지 않는다.</summary>
    public static void Discard(SessionEntry entry)
    {
        // <root>\projects\<enc>\<id>.jsonl
        if (entry.IsFromBundle && SessionRetention.ConfigDirOf(entry.FilePath) is { } root && OpenImports.ContainsKey(root)) Delete(root);
    }

    /// <summary>앱이 도중에 꺼지거나 지우지 못해 남은 임시 폴더를 백그라운드에서 치운다.</summary>
    public static void PruneImports()
    {
        if (AppPaths.IsReadOnly) return;
        string root = ImportRoot; // 자리는 부른 때의 것으로 정한다(시험은 데이터 폴더를 바꿔 가며 돈다)
        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(root)) return;
                foreach (string folder in Directory.GetDirectories(root))
                    if (!OpenImports.ContainsKey(folder)) Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에 */ }
        });
    }

    private static void Delete(string folder)
    {
        try { if (Directory.Exists(folder)) Junction.DeleteTree(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에 PruneImports 가 치운다 */ }
        OpenImports.TryRemove(folder, out _);
    }

    private static List<SessionEntry> ReadEntries(Manifest manifest, string extractRoot)
    {
        // 실제로 풀린 작업 폴더들. 대화와는 원래 경로(cwd)로 짝짓는다 — 이름(enc)은 서로 다른 폴더끼리 겹칠 수 있다.
        List<(string? Cwd, string Name, string Path)> workdirs = [];
        foreach (var w in manifest.Workdirs ?? [])
        {
            if (!ProjectFolderEncoder.IsFolderName(w.ProjectFolder)) continue;
            string dir = Path.Combine(extractRoot, WorkdirsRoot, w.ProjectFolder);
            if (Directory.Exists(dir)) workdirs.Add((w.Cwd, w.ProjectFolder, dir));
        }

        List<SessionEntry> result = [];
        foreach (var ms in manifest.Sessions ?? [])
        {
            // 번들은 남에게서 받은 파일일 수 있다. 대화 ID 는 claude 의 명령줄(--resume)에, 폴더 이름은 계정 폴더 안의 경로에 그대로 쓰이므로
            // claude 가 만드는 꼴(GUID · 영숫자와 '-')이 아니면 받지 않는다 — 셸 명령이나 "..\" 를 끼워 넣지 못하게.
            if (!ProjectFolderEncoder.IsSessionId(ms.Id) || !ProjectFolderEncoder.IsFolderName(ms.ProjectFolder)) continue;

            string file = Path.Combine(extractRoot, ProjectsRoot, ms.ProjectFolder, ms.Id + ".jsonl");
            if (!File.Exists(file)) continue;

            string? workdir = workdirs.FirstOrDefault(w => w.Cwd is null
                ? string.Equals(w.Name, ms.ProjectFolder, StringComparison.OrdinalIgnoreCase)
                : string.Equals(w.Cwd, ms.Cwd, StringComparison.OrdinalIgnoreCase)).Path;

            result.Add(new SessionEntry
            {
                SessionId = ms.Id,
                ProjectFolder = ms.ProjectFolder,
                Cwd = ms.Cwd ?? "",
                FilePath = file,
                ProfileId = "",                       // 번들 출처(다른 PC 계정) → 로컬 계정과 매칭 안 됨
                ProfileName = string.IsNullOrEmpty(ms.SourceProfileName) ? "?" : ms.SourceProfileName,
                SourceEmail = ms.SourceProfileEmail,
                LastModified = ParseDate(ms.LastModified),
                Preview = ms.Preview,
                Name = ms.Name,
                BundleWorkdirPath = workdir,
                IsFromBundle = true,
            });
        }

        return result;
    }

    /// <summary>
    /// 번들에서 풀린 작업 폴더를 대상 폴더로 복사한다(이미 있는 파일은 보존). 옆의 임시 폴더에 다 푼 뒤 옮기므로, 취소하거나 도중에 꺼져도
    /// 반만 든 폴더가 진짜 작업 폴더처럼 남지 않는다. 풀지 못한 파일 수를 돌려준다.
    /// </summary>
    public static int RestoreWorkdir(string sourceRoot, string destFolder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        int failed = 0;
        string staging = destFolder + ".cas-restoring";
        if (Directory.Exists(staging)) Junction.DeleteTree(staging); // 지난번에 풀다 만 것
        try
        {
            Directory.CreateDirectory(staging);
            var all = Walk(sourceRoot, isWorkdir: true, () => failed++, ct).ToList();
            long total = Math.Max(1, all.Sum(f => f.Length)), done = 0;
            foreach (var file in all)
            {
                ct.ThrowIfCancellationRequested();
                string target = Path.Combine(staging, Path.GetRelativePath(sourceRoot, file.FullName));
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    SharedFile.Copy(file.FullName, target, ct);
                }
                catch (Exception ex) when (SharedFile.IsOneFileProblem(ex)) { failed++; }
                done += file.Length;
                progress?.Report(Math.Min(100, done * 100.0 / total));
            }

            if (!Directory.Exists(destFolder))
            {
                Directory.Move(staging, destFolder);
                return failed;
            }
            foreach (string file in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(destFolder, Path.GetRelativePath(staging, file));
                if (File.Exists(target)) continue;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(file, target);
                }
                catch (Exception ex) when (SharedFile.IsOneFileProblem(ex)) { failed++; }
            }
            return failed;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Junction.DeleteTree(staging); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에 풀 때 치운다 */ }
        }
    }

    /// <summary>
    /// 루트 아래 파일을 훑는다. 연결(정션·심볼릭 링크)은 따라가지 않는다 — 작업 폴더 밖의 것이고, 제 윗폴더를 가리키면 끝나지 않는다.
    /// <paramref name="isWorkdir"/> 면 제외 목록의 폴더와 로그인·열쇠를 건너뛴다. 열 수 없는 폴더마다 <paramref name="onUnreadable"/> 를 부른다.
    /// </summary>
    private static IEnumerable<FileInfo> Walk(string root, bool isWorkdir, Action? onUnreadable = null, CancellationToken ct = default)
    {
        Stack<DirectoryInfo> stack = new([new DirectoryInfo(root)]);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            FileSystemInfo[] children;
            try { children = stack.Pop().GetFileSystemInfos(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onUnreadable?.Invoke();
                continue;
            }

            // 저장소의 알맹이(HEAD·config·objects)가 맨몸으로 있으면 git 이 그 폴더를 저장소로 읽고 config 의 명령을 실행한다.
            bool bareRepository = isWorkdir && children.Any(c => c.Name.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
                && children.Any(c => c is DirectoryInfo && c.Name.Equals("objects", StringComparison.OrdinalIgnoreCase));
            foreach (var child in children)
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0 && child.LinkTarget is not null) continue;
                if (child is DirectoryInfo dir)
                {
                    if (!isWorkdir || !IsExcludedDir(dir.Name, dir.FullName)) stack.Push(dir);
                }
                else if (child is FileInfo file && !(isWorkdir && (ExcludedFileRegex().IsMatch(file.Name) || (bareRepository && file.Name.Equals("config", StringComparison.OrdinalIgnoreCase)))))
                {
                    yield return file;
                }
            }
        }
    }

    private static bool IsExcludedDir(string name, string path) =>
        ExcludedDirNames.Contains(name) || SecretDirNames.Contains(name) || PrivateDirs().Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))
        // 다른 곳에 만들어 둔 claude 설정 폴더(로그인이 들어 있다). 프로젝트에 커밋해 두는 .claude 는 로그인이 없으므로 담는다.
        || (name.StartsWith(".claude", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(path, ".credentials.json")));

    // 이 PC 의 claude 설정 · 앱 데이터(계정마다의 로그인) · 다른 프로그램들의 데이터.
    private static string[] PrivateDirs() => [AppPaths.ClaudeHome, AppPaths.AppDataDir, Path.Combine(AppPaths.UserHome, "AppData")];

    // 내보낼 작업 폴더들: 이 PC 에 있고, 그 자체가 로그인이 든 폴더(~/.claude 등)이거나 그 안이 아닌 것.
    private static IEnumerable<string> DistinctExistingCwds(IEnumerable<SessionEntry> sessions)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sessions)
        {
            if (string.IsNullOrEmpty(s.Cwd) || !seen.Add(s.Cwd) || !SessionFolders.Exists(s, []) || IsPrivate(s.Cwd)) continue;
            yield return s.Cwd;
        }
    }

    private static bool IsPrivate(string cwd)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd));
        if (((string[])[AppPaths.ClaudeHome, AppPaths.AppDataDir]).Any(p => (full + '\\').StartsWith(p + '\\', StringComparison.OrdinalIgnoreCase))) return true;
        return full.Split('\\').Any(SecretDirNames.Contains) || IsExcludedDir(Path.GetFileName(full), full) && !ExcludedDirNames.Contains(Path.GetFileName(full));
    }

    private static string Rel(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static string FolderNameOf(string cwd)
    {
        string n = Path.GetFileName(cwd.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(n) ? "project" : n;
    }

    /// <summary>
    /// zip 을 대상 폴더로 푼다. 엔트리 경로가 대상 밖으로 벗어나면(zip slip) 건너뛴다. 내보낼 때 빼는 폴더(.git·.vscode 등)는 받을 때도 풀지
    /// 않는다 — 남이 만든 파일에 들어 있으면 그 폴더에서 git 이나 편집기를 쓰는 순간 안의 설정이 명령을 실행한다.
    /// </summary>
    private static void ExtractSafely(ZipArchive zip, string destRoot, IReadOnlyCollection<string> broken, IProgress<double>? progress, CancellationToken ct)
    {
        string rootFull = Path.GetFullPath(destRoot + Path.DirectorySeparatorChar);
        long total = Math.Max(1, zip.Entries.Sum(e => e.Length));
        long done = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) continue; // 디렉터리 엔트리
            string target = Path.GetFullPath(Path.Combine(destRoot, entry.FullName));
            if (target.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) && !broken.Contains(entry.FullName) && MayExtract(target[rootFull.Length..]))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
            done += entry.Length;
            progress?.Report(Math.Min(100, done * 100.0 / total));
        }
    }

    // 풀릴 자리(정리된 상대 경로)로 본다 — ".git." 처럼 Windows 가 끝을 떼어 읽는 이름은 이미 떼어져 있다.
    private static bool MayExtract(string relative)
    {
        string[] parts = relative.Split('\\');
        if (parts.Any(p => p.Contains(':'))) return false;
        if (!parts[0].Equals(WorkdirsRoot, StringComparison.OrdinalIgnoreCase)) return true;
        return !parts[..^1].Any(p => ExcludedDirNames.Contains(p.TrimEnd(' ', '.')) || AliasRegex().IsMatch(p)) && !ExcludedFileRegex().IsMatch(parts[^1]);
    }

    private static DateTime ParseDate(string? iso) =>
        DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt)
            ? dt : DateTime.MinValue;

    private sealed class Manifest
    {
        public string? Format { get; set; }
        public int Version { get; set; }
        public string? ExportedAt { get; set; }
        public string? App { get; set; }
        public List<ManifestSession>? Sessions { get; set; }
        public List<ManifestWorkdir>? Workdirs { get; set; }

        /// <summary>내보내다 읽기가 끊겨 앞부분만 담긴 엔트리들 — 풀지 않는다.</summary>
        public List<string>? Broken { get; set; }
    }

    private sealed class ManifestSession
    {
        public string? Id { get; set; }
        public string? ProjectFolder { get; set; }
        public string? Cwd { get; set; }
        public string? Name { get; set; }
        public string? Preview { get; set; }
        public string? LastModified { get; set; }
        public string? SourceProfileName { get; set; }
        public string? SourceProfileEmail { get; set; }
    }

    private sealed class ManifestWorkdir
    {
        public string? ProjectFolder { get; set; }
        public string? Cwd { get; set; }
        public string? FolderName { get; set; }
    }
}

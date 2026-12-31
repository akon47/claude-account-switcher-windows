using System.IO;
using System.Text.Json;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>대상 계정에 같은 세션의 '다르게 진행된' 사본이 있을 때 호출부에 넘기는 정보.</summary>
public sealed record SessionConflict(DateTime SourceModified, DateTime DestModified, long SourceBytes, long DestBytes);

/// <summary>
/// 세션 충돌(두 사본이 서로 다른 방향으로 진행됨)을 어떻게 풀지 결정한다.
/// true = 선택한(소스) 세션으로 교체(기존 사본은 백업), false = 대상의 기존 사본을 그대로 이어간다.
/// </summary>
public delegate bool SessionConflictResolver(SessionConflict conflict);

/// <summary>
/// 프로필별 대화 세션(claude 트랜스크립트)을 열거하고, 한 계정의 세션을 다른 계정으로
/// 복사해 <c>claude --resume</c> 로 이어하게 한다.
/// 세션 파일은 <c>&lt;configdir&gt;\projects\&lt;enc&gt;\&lt;id&gt;.jsonl</c> 형태이고, <c>&lt;enc&gt;</c> 는
/// cwd 로만 결정되므로(계정 무관) 복사 시 소스의 폴더명을 그대로 재사용한다.
/// </summary>
public sealed class SessionStore
{
    private const string ProjectsFolder = "projects";
    private const string SessionBackupsFolder = "sessions";
    private const int MaxScanLines = 120; // cwd/미리보기는 앞부분에 있음. 앞선 슬래시 명령·메타 메시지를 건너뛸 여유.
    private const int HugeLine = 64 * 1024;
    // 백업은 "지워진 대화 되살리기"의 원본이기도 하다 → 개수가 아니라 나이로 정리하고, 개수는 넉넉한 상한만 둔다.
    private const int MaxSessionBackups = 300;
    private static readonly TimeSpan SessionBackupMaxAge = TimeSpan.FromDays(365);

    /// <summary>두 트랜스크립트 사본의 관계.</summary>
    private enum TranscriptRelation
    {
        /// <summary>내용이 같다.</summary>
        Identical,

        /// <summary>대상 사본 이후로 소스에서만 대화가 이어졌다(대상이 소스의 앞부분).</summary>
        SourceExtendsDest,

        /// <summary>소스 이후로 대상에서만 대화가 이어졌다(소스가 대상의 앞부분).</summary>
        DestExtendsSource,

        /// <summary>갈라진 뒤 양쪽 모두 진행됐다(어느 쪽도 다른 쪽의 앞부분이 아님).</summary>
        Diverged,
    }

    /// <summary>
    /// 프로필의 세션 목록(최근 수정 순). 활성 프로필이면 실제 라이브 저장소(~/.claude)도 함께 훑는다
    /// (활성 계정은 전환 시 ~/.claude 를 쓰고, 동시 실행 때만 프로필 폴더에 쌓기 때문).
    /// 같은 세션이 두 곳에 있으면 더 최근 것을 택한다.
    /// 세션 자동 유지가 보낸 headless 한마디(sdk 진입점 + KeepAlivePrompt)는 대화가 아니므로 숨긴다.
    /// </summary>
    public IReadOnlyList<SessionEntry> ListForProfile(Profile p, bool isActive) => ListForProfile(p, isActive, int.MaxValue);

    /// <summary>
    /// 최근 세션 <paramref name="max"/>개만 빠르게. 파일을 수정 시각 순으로 정렬해 앞에서부터 필요한 만큼만
    /// 파싱하므로 세션이 수백 개여도 메뉴를 바로 띄울 수 있다(행 우클릭 "최근 세션 이어하기").
    /// </summary>
    public IReadOnlyList<SessionEntry> ListRecentForProfile(Profile p, bool isActive, int max) => ListForProfile(p, isActive, max);

    private IReadOnlyList<SessionEntry> ListForProfile(Profile p, bool isActive, int max)
    {
        List<string> dirs = [p.ConfigDir];
        if (isActive) dirs.Add(AppPaths.ClaudeHome);

        // 두 저장소의 후보 파일을 최근 수정 순으로 한 줄로 세운다. 같은 id 는 가장 최근 것만 남는다.
        List<(string File, DateTime Modified)> candidates = [];
        foreach (string configDir in dirs)
        {
            // 대화 본문은 projects\<enc>\ 바로 아래에 있고 파일 이름이 세션 id(GUID)다. 서브에이전트(agent-*.jsonl)·정리 중 남은 사본
            // (<id>.orphaned-….jsonl)·사이드카 폴더 안의 파일은 이어할 대화가 아니므로 뺀다. 폴더마다 따로 훑는다 — 열 수 없는 폴더가
            // 하나 있다고 다른 프로젝트의 대화까지 빠지지 않게.
            foreach (string folder in Children(Path.Combine(configDir, ProjectsFolder), Directory.EnumerateDirectories))
            {
                foreach (string file in Children(folder, dir => Directory.EnumerateFiles(dir, "*.jsonl")))
                {
                    if (ProjectFolderEncoder.IsSessionId(Path.GetFileNameWithoutExtension(file))) candidates.Add((file, File.GetLastWriteTime(file)));
                }
            }
        }
        candidates.Sort((a, b) => b.Modified.CompareTo(a.Modified));

        List<SessionEntry> result = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, modified) in candidates)
        {
            if (result.Count >= max) break;
            string id = Path.GetFileNameWithoutExtension(file);
            if (seen.Contains(id)) continue; // 프로필 폴더와 ~/.claude 양쪽에 있으면 더 최근 쪽(앞선 것)만

            try
            {
                if (BuildEntry(p, file, id, modified) is { } entry) result.Add(entry);
                seen.Add(id); // 읽은 뒤에 적는다 — 이 사본을 못 읽었으면 다른 쪽 사본이라도 보인다
            }
            catch { /* 한 파일이 깨져도 나머지는 계속 */ }
        }
        return result;
    }

    // 폴더 안의 것들. 없거나 열 수 없는 폴더면 비어 있는 것으로 친다.
    private static List<string> Children(string folder, Func<string, IEnumerable<string>> list)
    {
        try { return Directory.Exists(folder) ? [.. list(folder)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>트랜스크립트 한 파일을 목록 항목으로. 대화가 아닌 파일(sidechain·세션유지 한마디)이면 null.</summary>
    private static SessionEntry? BuildEntry(Profile p, string file, string id, DateTime modified)
    {
        var head = ScanHead(file);
        if (head.IsSidechain) return null; // agent- 규칙을 벗어난 sidechain 까지 방어
        if (head.IsKeepAlive) return null; // 세션 자동 유지의 headless 한마디 → 대화 아님

        // 세션 이름: 사용자가 /rename 으로 붙인 이름(custom-title)이 먼저, 없으면 Claude 가 붙인 이름(ai-title).
        // 둘 다 대화가 진행되며 파일 끝쪽에 다시 적히므로 꼬리의 마지막 값이 현재 이름. 앞부분(FirstTitle)은 폴백.
        string? name = ReadLastTitle(file) ?? head.FirstTitle;

        // 다른 폴더로 옮겨 이어한 대화(다른 PC 에서 가져온 것 등)는 앞부분에 옛 폴더가 적혀 있다. claude 는 지금 폴더의 이름으로 된
        // projects 폴더에서 대화를 찾으므로, 이 파일이 놓인 폴더와 맞는 cwd 를 끝쪽에서 찾는다.
        string projectFolder = Path.GetFileName(Path.GetDirectoryName(file)!);
        string? cwd = head.Cwd is { } first && ProjectFolderEncoder.Matches(first, projectFolder) ? first : ReadLastCwd(file, projectFolder) ?? head.Cwd;

        return new SessionEntry
        {
            SessionId = id,
            ProjectFolder = projectFolder,
            Cwd = cwd ?? "",
            FilePath = file,
            ProfileId = p.Id,
            ProfileName = p.Name,
            SourceEmail = string.IsNullOrEmpty(p.Email) ? null : p.Email,
            LastModified = modified,
            Preview = head.Preview,
            Name = Clean(name),
        };
    }

    /// <summary>
    /// 세션 파일을 대상 프로필의 격리 설정 폴더로 복사한다(projects\&lt;enc&gt; 경로). 실행할 세션 id 를 반환.
    /// <para>
    /// 대상에 같은 세션이 이미 있으면 두 사본을 비교해 정한다(계정을 오가며 이어한 뒤 되돌아오는 경우):
    /// - 같으면 그대로.
    /// - 대상 사본 이후로 소스에서만 대화가 이어졌으면(대상이 소스의 앞부분) 조용히 소스로 교체
    ///   — "1번→2번으로 이어하고 2번에서 더 진행한 뒤 다시 1번으로" 가 최신 상태로 열리게.
    /// - 대상이 이미 더 진행됐으면(소스가 대상의 앞부분) 대상 사본을 그대로 이어간다.
    /// - 갈라졌으면 <paramref name="onConflict"/> 에 묻는다(없으면 더 최근에 수정된 쪽).
    /// 교체할 때 기존 사본은 backups\sessions\ 에 백업한다. 갈라진 사본은 백업하지 못하면 바꾸지 않고 예외를 낸다(그 사본에만 있는 대화다).
    /// </para>
    /// <para>
    /// <paramref name="destIsDefault"/>(대상이 기본 계정)면 평소 <c>claude</c> 가 쓰는 ~/.claude 의 사본도 그 계정의 것으로 함께 본다 —
    /// 거기서 더 진행했으면 그것을 이어간다. ~/.claude 의 파일은 건드리지 않는다.
    /// </para>
    /// <paramref name="overrideProjectFolder"/> 를 주면 소스 폴더명 대신 그걸 대상 enc 폴더로 쓴다
    /// (다른 PC 로 옮겨 작업 폴더가 바뀌었을 때 cwd 로 다시 인코딩한 폴더명 전달).
    /// </summary>
    public string ImportInto(SessionEntry s, Profile dest, string? overrideProjectFolder = null, SessionConflictResolver? onConflict = null, bool destIsDefault = false)
    {
        string projectFolder = string.IsNullOrEmpty(overrideProjectFolder) ? s.ProjectFolder : overrideProjectFolder;
        // 대화 ID 와 폴더 이름은 경로와 명령줄에 그대로 쓰인다. 목록에서 온 것은 늘 이 꼴이고, 아니면 밖에서 꾸며 넣은 것이다.
        if (!ProjectFolderEncoder.IsSessionId(s.SessionId) || !ProjectFolderEncoder.IsFolderName(projectFolder))
            throw new InvalidDataException("Not a Claude Code session: unexpected session id or project folder name.");
        string destProjects = Path.Combine(dest.ConfigDir, ProjectsFolder, projectFolder);
        Directory.CreateDirectory(destProjects);
        string destFile = Path.Combine(destProjects, s.SessionId + ".jsonl");

        string source = s.FilePath;
        bool useSelected = false; // 갈라진 사본을 두고 이미 "고른 대화로"라고 답했다
        string homeFile = Path.Combine(AppPaths.ClaudeHome, ProjectsFolder, projectFolder, s.SessionId + ".jsonl");
        if (destIsDefault && !SamePath(homeFile, source) && File.Exists(homeFile) && IsAheadOf(homeFile, destFile))
        {
            switch (CompareTranscripts(source, homeFile))
            {
                case TranscriptRelation.DestExtendsSource:
                    source = homeFile;
                    break;
                case TranscriptRelation.Diverged when !SamePath(source, destFile):
                    if (UseSource(source, homeFile)) BackupTranscript(homeFile, s.SessionId, required: true); // 이제 목록에는 고른 쪽만 보인다
                    else source = homeFile;
                    useSelected = true;
                    break;
            }
        }

        bool replaced = false;
        if (SamePath(source, destFile))
        {
            // 자기 자신으로 이어하기 — 옮길 것 없음.
        }
        else if (!File.Exists(destFile))
        {
            SharedFile.Copy(source, destFile);
            replaced = true;
        }
        else
        {
            var relation = CompareTranscripts(source, destFile);
            replaced = relation is TranscriptRelation.SourceExtendsDest || (relation is TranscriptRelation.Diverged && (useSelected || UseSource(source, destFile)));
            if (replaced)
            {
                BackupTranscript(destFile, s.SessionId, required: relation is TranscriptRelation.Diverged);
                SharedFile.Copy(source, destFile);
                PruneBackups(); // 복사한 뒤에 — 지금 되살리는 백업이 가장 오래된 것이면 정리가 그것부터 지운다
            }
        }

        // 오래 쓰지 않은 대화(백업에서 되살린 것 등)면 claude 가 이어하자마자 보관 기간이 지났다며 지울 수 있다 — 지금 이어한 것으로 시각을 맞춘다.
        TouchNow(destFile);

        CopyLinkedSubAgents(source, s.SessionId, destProjects, refresh: replaced);
        if (!s.IsFromBundle) CopyAccountSideData(source, s.SessionId, dest, destProjects, refresh: replaced);
        return s.SessionId;

        bool UseSource(string from, string to) =>
            onConflict?.Invoke(new SessionConflict(File.GetLastWriteTime(from), File.GetLastWriteTime(to), new FileInfo(from).Length, new FileInfo(to).Length))
            ?? File.GetLastWriteTimeUtc(from) > File.GetLastWriteTimeUtc(to);
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    // 기본 계정의 두 사본(~/.claude 와 계정 폴더) 가운데 ~/.claude 쪽이 지금 것인지: 더 진행됐거나, 갈라졌으면 더 최근에 쓴 쪽(목록에 보이는 쪽).
    private static bool IsAheadOf(string homeFile, string accountFile) => !File.Exists(accountFile) || CompareTranscripts(homeFile, accountFile) switch
    {
        TranscriptRelation.SourceExtendsDest => true,
        TranscriptRelation.Diverged => File.GetLastWriteTimeUtc(homeFile) > File.GetLastWriteTimeUtc(accountFile),
        _ => false,
    };

    private static void TouchNow(string file)
    {
        try { File.SetLastWriteTime(file, DateTime.Now); }
        catch { /* best effort */ }
    }

    /// <summary>
    /// 앱이 세션을 교체하기 전에 남겨 둔 사본(backups\sessions\&lt;id&gt;-&lt;시각&gt;.jsonl). Claude Code 의 보관 기간 정리는
    /// 이 폴더를 보지 않으므로, 원본이 지워진 대화를 여기서 되살릴 수 있다. 같은 세션은 가장 최근 사본 하나만.
    /// <paramref name="sourceName"/> 은 목록의 출처 표시("백업")다.
    /// </summary>
    public IReadOnlyList<SessionEntry> ListBackups(string sourceName)
    {
        string dir = Path.Combine(AppPaths.BackupsDir, SessionBackupsFolder);
        if (!Directory.Exists(dir)) return [];

        List<SessionEntry> result = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new DirectoryInfo(dir).GetFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (f.Name.Length < 36 || !Guid.TryParse(f.Name[..36], out _)) continue;
            string id = f.Name[..36];
            if (seen.Contains(id)) continue;
            try
            {
                var head = ScanHead(f.FullName);
                seen.Add(id); // 읽은 뒤에 — 못 읽은 사본이 그 앞의 사본까지 가리지 않게
                if (head.IsSidechain || head.IsKeepAlive) continue;
                result.Add(new SessionEntry
                {
                    SessionId = id,
                    ProjectFolder = string.IsNullOrEmpty(head.Cwd) ? "" : ProjectFolderEncoder.Encode(head.Cwd),
                    Cwd = head.Cwd ?? "",
                    FilePath = f.FullName,
                    ProfileId = "",
                    ProfileName = sourceName,
                    LastModified = f.LastWriteTime,
                    Preview = head.Preview,
                    Name = Clean(ReadLastTitle(f.FullName) ?? head.FirstTitle),
                    IsBackup = true,
                });
            }
            catch { /* 깨진 사본은 건너뛴다 */ }
        }
        return result;
    }

    /// <summary>
    /// 두 트랜스크립트의 관계를 판정한다. 트랜스크립트는 추가 전용(append-only)에 가깝기 때문에
    /// 한쪽이 다른 쪽의 앞부분(prefix)이면 그 뒤로 한쪽에서만 대화가 이어진 것이다.
    /// </summary>
    private static TranscriptRelation CompareTranscripts(string source, string dest)
    {
        long ls = new FileInfo(source).Length;
        long ld = new FileInfo(dest).Length;
        if (!PrefixEquals(source, dest, Math.Min(ls, ld))) return TranscriptRelation.Diverged;
        if (ls == ld) return TranscriptRelation.Identical;
        return ls > ld ? TranscriptRelation.SourceExtendsDest : TranscriptRelation.DestExtendsSource;
    }

    /// <summary>두 파일의 앞 <paramref name="length"/> 바이트가 같은지(청크 비교).</summary>
    private static bool PrefixEquals(string a, string b, long length)
    {
        if (length <= 0) return true;
        const int chunk = 64 * 1024;
        byte[] ba = new byte[chunk];
        byte[] bb = new byte[chunk];
        using FileStream fa = SharedFile.Open(a);
        using FileStream fb = SharedFile.Open(b);
        long remaining = length;
        while (remaining > 0)
        {
            int want = (int)Math.Min(chunk, remaining);
            int ra = fa.ReadAtLeast(ba.AsSpan(0, want), want, throwOnEndOfStream: false);
            int rb = fb.ReadAtLeast(bb.AsSpan(0, want), want, throwOnEndOfStream: false);
            if (ra != rb || ra == 0) return false;
            if (!ba.AsSpan(0, ra).SequenceEqual(bb.AsSpan(0, rb))) return false;
            remaining -= ra;
        }
        return true;
    }

    /// <summary>
    /// 교체 전 대상 사본을 backups\sessions\ 에 보관한다. projects 밖이라 claude 는 보지 못한다. <paramref name="required"/> 면(그 사본에만 있는
    /// 대화가 있다) 보관하지 못했을 때 예외로 알려 교체를 막고, 아니면(새 사본이 다 담고 있다) 그냥 넘어간다.
    /// </summary>
    private static void BackupTranscript(string file, string sessionId, bool required)
    {
        try
        {
            string dir = Path.Combine(AppPaths.BackupsDir, SessionBackupsFolder);
            Directory.CreateDirectory(dir);
            string name = Path.Combine(dir, $"{sessionId}-{DateTime.Now:yyyyMMdd-HHmmss}"), target = name + ".jsonl";
            for (int i = 2; File.Exists(target); i++) target = $"{name}-{i}.jsonl"; // 같은 초에 둘을 바꿔도 앞의 것을 덮지 않는다
            SharedFile.Copy(file, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (required) throw new IOException(LocalizationManager.Instance.Tr("SessBackupFailed", ex.Message), ex);
        }
    }

    /// <summary>오래된 백업과 상한을 넘은 백업을 지운다.</summary>
    private static void PruneBackups()
    {
        try
        {
            DateTime cutoff = DateTime.UtcNow - SessionBackupMaxAge;
            var files = new DirectoryInfo(Path.Combine(AppPaths.BackupsDir, SessionBackupsFolder)).GetFiles("*.jsonl").OrderByDescending(f => f.CreationTimeUtc).ToList();
            foreach (var f in files.Where((f, i) => i >= MaxSessionBackups || f.CreationTimeUtc < cutoff))
                f.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에 */ }
    }

    /// <summary>
    /// 이 세션에 연결된 서브에이전트(sidechain) 트랜스크립트도 대상 폴더로 함께 복사한다.
    /// 두 구조를 모두 다룬다:
    /// (신) 세션별 사이드카 폴더 <c>&lt;enc&gt;\&lt;id&gt;\</c>(subagents\agent-*.jsonl 등)를 통째로 복사.
    /// (구) <c>&lt;enc&gt;</c> 에 평평하게 놓인 agent-*.jsonl 중 내부 sessionId 가 이 세션인 것.
    /// (이어하기 자체엔 없어도 되지만, 대상 계정에서 서브에이전트 상세까지 온전히 재현되도록 가져온다.)
    /// <paramref name="refresh"/> 면 본문을 교체한 경우라, 대상에 이미 있어도 소스가 더 새로우면 덮어쓴다.
    /// </summary>
    private static void CopyLinkedSubAgents(string source, string sessionId, string destProjects, bool refresh)
    {
        try
        {
            if (Path.GetDirectoryName(source) is not { } srcDir) return;

            string sidecar = Path.Combine(srcDir, sessionId);
            if (Directory.Exists(sidecar))
                CopyDirectory(sidecar, Path.Combine(destProjects, sessionId), overwriteOlder: refresh);

            foreach (string agentFile in LinkedSubAgentFiles(srcDir, sessionId))
            {
                try { CopyFile(agentFile, Path.Combine(destProjects, Path.GetFileName(agentFile)), overwriteOlder: refresh); }
                catch { /* 개별 서브에이전트 복사 실패는 무시(이어하기엔 필수 아님) */ }
            }
        }
        catch { /* best effort */ }
    }

    /// <summary>
    /// 대화 본문 밖에 있지만 이어서 쓰는 데 필요한 것도 함께 옮긴다:
    /// <c>file-history\&lt;id&gt;\</c>(되감기 /rewind 체크포인트 — 없으면 이어한 대화에서 파일을 되돌릴 수 없다)와
    /// 프로젝트 메모리 <c>projects\&lt;enc&gt;\memory\</c>(대상에 이미 있는 메모는 덮지 않는다). 이 PC 의 계정에서 온 대화만 —
    /// 번들은 남이 만든 파일일 수 있고, 거기서 온 메모는 그 프로젝트의 다른 대화까지 읽게 된다.
    /// </summary>
    private static void CopyAccountSideData(string source, string sessionId, Profile dest, string destProjects, bool refresh)
    {
        try
        {
            if (SessionRetention.ConfigDirOf(source) is not { } srcConfig) return; // 백업 — 옮길 것이 없다
            if (string.Equals(Path.GetFullPath(srcConfig).TrimEnd('\\'), Path.GetFullPath(dest.ConfigDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;

            string history = Path.Combine(srcConfig, "file-history", sessionId);
            if (Directory.Exists(history))
                CopyDirectory(history, Path.Combine(dest.ConfigDir, "file-history", sessionId), overwriteOlder: refresh);

            string memory = Path.Combine(Path.GetDirectoryName(source)!, "memory");
            if (Directory.Exists(memory)) CopyDirectory(memory, Path.Combine(destProjects, "memory"));
        }
        catch { /* best effort — 이어하기 자체는 본문만 있으면 된다 */ }
    }

    /// <summary>
    /// 세션 폴더(enc)에 평평하게 놓인 레거시 서브에이전트(agent-*.jsonl) 중 내부 sessionId 가
    /// <paramref name="sessionId"/> 인 파일들의 경로. 내보내기·복사에서 공용으로 쓴다.
    /// </summary>
    internal static IEnumerable<string> LinkedSubAgentFiles(string sessionDir, string sessionId)
    {
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(sessionDir, "agent-*.jsonl"); }
        catch { yield break; }

        foreach (string f in files)
        {
            string? sid = null;
            try { sid = ReadSessionId(f); }
            catch { /* 다음 파일 */ }
            if (sid == sessionId) yield return f;
        }
    }

    /// <summary>
    /// 디렉터리 트리를 재귀 복사한다. 기본은 대상에 이미 있는 파일 보존;
    /// <paramref name="overwriteOlder"/> 면 소스가 더 새로운 파일은 덮어쓴다.
    /// </summary>
    internal static void CopyDirectory(string src, string dest, bool overwriteOlder = false)
    {
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(dest, Path.GetRelativePath(src, file));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                CopyFile(file, target, overwriteOlder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 딸린 파일 하나 때문에 나머지를 그만두지 않는다 */ }
        }
    }

    private static void CopyFile(string src, string dest, bool overwriteOlder)
    {
        if (!File.Exists(dest) || (overwriteOlder && File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(dest))) SharedFile.Copy(src, dest);
    }

    /// <summary>트랜스크립트 앞부분에서 sessionId 필드를 읽는다(없으면 null).</summary>
    private static string? ReadSessionId(string file)
    {
        using StreamReader reader = new(SharedFile.Open(file));
        for (int i = 0; i < 5; i++)
        {
            string? line = reader.ReadLine();
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && Str(doc.RootElement, "sessionId") is { } id) return id;
            }
            catch { /* 다음 줄 시도 */ }
        }
        return null;
    }

    /// <summary>파일 앞부분을 훑어 얻은 메타.</summary>
    private sealed record HeadInfo(string? Cwd, string? Preview, bool IsSidechain, string? FirstTitle, bool IsKeepAlive);

    /// <summary>
    /// 파일 앞부분만 훑어 (cwd, 미리보기, sidechain 여부, 앞쪽 세션이름, 세션유지 한마디 여부)를 뽑는다.
    /// 미리보기는 summary 우선, 없으면 첫 사용자 메시지. 세션이름은 처음 만난 ai-title(폴백용).
    /// </summary>
    private static HeadInfo ScanHead(string file)
    {
        string? cwd = null;
        string? summary = null;
        string? firstUser = null;
        string? firstTitle = null;
        bool isSidechain = false;
        bool isKeepAlive = false;

        using StreamReader reader = new(SharedFile.Open(file));
        for (int i = 0; i < MaxScanLines; i++)
        {
            string? line = reader.ReadLine();
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            // 요즘 트랜스크립트는 앞부분에 수백 KB 짜리 요청 기록 줄이 섞인다 — cwd 를 이미 알면 이런 줄은 파싱하지 않는다.
            if (line.Length > HugeLine && cwd is not null) continue;

            JsonElement root;
            try { using var doc = JsonDocument.Parse(line); root = doc.RootElement.Clone(); }
            catch { continue; }

            if (root.ValueKind != JsonValueKind.Object) continue;

            isSidechain |= root.TryGetProperty("isSidechain", out var scEl) && scEl.ValueKind == JsonValueKind.True;
            cwd ??= Str(root, "cwd") is { Length: > 0 } c ? c : null;

            string? type = Str(root, "type");
            if (type == "custom-title" && Str(root, "customTitle") is { Length: > 0 } ct) firstTitle = ct; // 사용자가 붙인 이름이 이긴다
            else if (firstTitle is null && type == "ai-title") firstTitle = Str(root, "aiTitle");
            if (summary is null && type == "summary") summary = Str(root, "summary");

            if (firstUser is null && type == "user"
                // 메타(caveat 등 하네스 주입) 메시지는 건너뛴다.
                && !(root.TryGetProperty("isMeta", out var metaEl) && metaEl.ValueKind == JsonValueKind.True)
                && root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object
                && msg.TryGetProperty("content", out var content))
            {
                string? txt = ExtractText(content);
                // 슬래시 명령 래퍼(<command-name>…)·시스템 리마인더(<system-reminder>)·명령 출력
                // (<local-command-stdout>) 등 <태그>로 시작하는 합성 메시지는 미리보기로 부적합 → 건너뛴다.
                if (!IsSynthetic(txt))
                {
                    firstUser = txt;
                    // 세션 자동 유지가 headless(`claude -p`)로 보낸 한마디: sdk 진입점 + 고정 프롬프트.
                    isKeepAlive = IsSdkEntry(root)
                        && string.Equals(txt!.Trim(), Launcher.KeepAlivePrompt, StringComparison.OrdinalIgnoreCase);
                }
            }

            // cwd·미리보기(요약)·세션이름을 확보했으면 조기 종료.
            if (cwd is not null && summary is not null && firstTitle is not null) break;
        }

        return new HeadInfo(cwd, Clean(summary ?? firstUser), isSidechain, firstTitle, isKeepAlive);
    }

    /// <summary>사용자 메시지가 대화형 REPL 이 아니라 sdk/headless(`claude -p`)로 들어왔는지.</summary>
    private static bool IsSdkEntry(JsonElement root) =>
        Str(root, "entrypoint")?.StartsWith("sdk", StringComparison.OrdinalIgnoreCase) == true
        || Str(root, "promptSource") == "sdk";

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? JsonText.Of(v) : null;

    /// <summary>
    /// 파일 끝쪽 일부만 읽어 현재 세션 이름을 찾는다: 마지막 <c>custom-title</c>(사용자가 /rename 으로 붙인 이름)이 있으면 그것,
    /// 없으면 마지막 <c>ai-title</c>. 파일 크기와 무관하게 상수 시간에 가깝다. 꼬리에 둘 다 없으면 null(앞쪽 값으로 폴백).
    /// </summary>
    internal static string? ReadLastTitle(string file)
    {
        try
        {
            string? aiTitle = null;
            foreach (string line in LastLines(file, 128 * 1024))
            {
                bool custom = line.Contains("\"custom-title\"", StringComparison.Ordinal);
                if (!custom && (aiTitle is not null || !line.Contains("\"ai-title\"", StringComparison.Ordinal))) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (custom && Str(root, "type") == "custom-title" && Str(root, "customTitle") is { Length: > 0 } ct) return ct;
                    if (Str(root, "type") == "ai-title" && Str(root, "aiTitle") is { } title) aiTitle ??= title;
                }
                catch { /* 잘린/깨진 줄 — 계속 위로 */ }
            }
            return aiTitle;
        }
        catch { /* best effort */ }
        return null;
    }

    /// <summary>파일 끝쪽에서, 이 projects 폴더에 놓이는 작업 폴더(cwd)를 찾는다. 없으면 null.</summary>
    private static string? ReadLastCwd(string file, string projectFolder)
    {
        try
        {
            foreach (string line in LastLines(file, 1024 * 1024))
            {
                if (!line.Contains("\"cwd\"", StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && Str(doc.RootElement, "cwd") is { } cwd && ProjectFolderEncoder.Matches(cwd, projectFolder)) return cwd;
                }
                catch (JsonException) { /* 잘린 줄 — 계속 위로 */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 못 읽으면 앞부분의 값을 쓴다 */ }
        return null;
    }

    // 파일 끝쪽 일부의 줄(JSON 객체만)을 뒤에서부터. 중간에서 시작했으면 첫 줄은 잘렸을 수 있어 버린다.
    private static IEnumerable<string> LastLines(string file, int bytes)
    {
        using FileStream stream = SharedFile.Open(file);
        long start = Math.Max(0, stream.Length - bytes);
        stream.Seek(start, SeekOrigin.Begin);
        using StreamReader reader = new(stream);
        string[] lines = reader.ReadToEnd().Split('\n');
        for (int i = lines.Length - 1; i >= (start > 0 ? 1 : 0); i--)
        {
            string line = lines[i].Trim();
            if (line.StartsWith('{')) yield return line;
        }
    }

    /// <summary>메시지 content(문자열 또는 파트 배열)에서 첫 텍스트를 뽑는다.</summary>
    private static string? ExtractText(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return JsonText.Of(content);
        if (content.ValueKind != JsonValueKind.Array) return null;

        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object && Str(part, "type") == "text" && Str(part, "text") is { } text)
                return text;
        }
        return null;
    }

    /// <summary>합성/주입 메시지(슬래시 명령 래퍼·시스템 리마인더·명령 출력 등 &lt;태그&gt;로 시작)인지.</summary>
    private static bool IsSynthetic(string? s) => string.IsNullOrWhiteSpace(s) || s.TrimStart().StartsWith('<');

    /// <summary>미리보기 텍스트를 한 줄로 정리하고 길이를 제한한다.</summary>
    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = string.Join(' ', s.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        const int max = 140;
        if (s.Length <= max) return s;
        return s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)] + "…"; // 이모지 가운데에서 자르지 않는다
    }
}

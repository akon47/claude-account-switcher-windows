using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClaudeAccountSwitcher.Services;

/// <summary>claude 가 권한을 묻는 일 하나: 무엇을 하려는지(도구 이름 · 한 줄 설명 · 실제로 실행될 내용 전부).</summary>
public sealed partial class ApprovalRequest(TerminalSession session, string id, string tool, string? summary, string detail, DateTime at) : ObservableObject
{
    public TerminalSession Session { get; } = session;
    public string Id { get; } = id;

    /// <summary>이 카드의 답을 기다리는 훅들의 번호. claude 가 같은 물음에 훅을 두 번 부를 때가 있다(2.1.358, 하위 작업에서) — 그때는 둘 이상이다.</summary>
    public List<string> Ids { get; } = [id];

    /// <summary>누가(하위 작업) 무엇을 하려는지. 번호만 다르고 이것이 같으면 같은 물음이다.</summary>
    private string? Key { get; init; }

    public bool IsSameAs(ApprovalRequest other) => Session == other.Session && Key is not null && Key == other.Key;

    public string Tool { get; } = tool;

    /// <summary>claude 가 덧붙인 설명("테스트 실행" 등). 실제 내용과 다를 수 있어 <see cref="Detail"/> 을 늘 함께 보인다.</summary>
    public string? Summary { get; } = summary;

    /// <summary>실행될 명령이나 고칠 파일·내용. 줄이지 않는다 — 보지 못한 것을 허용하게 하면 안 된다.</summary>
    public string Detail { get; } = detail;

    public DateTime At { get; } = at;

    public string AccountName => Session.Profile.Name;
    public string TabName => Session.TabDetail;

    /// <summary>창이 뜨자마자 눌리는 것을 막는다: 다른 것을 누르려던 순간에 창이 떠도 허용되지 않게 잠깐 뒤에 켠다.</summary>
    [ObservableProperty] private bool _canAnswer;

    /// <summary>훅이 넘긴 JSON 을 읽는다. 읽을 수 없으면 null.</summary>
    public static ApprovalRequest? Parse(TerminalSession session, string id, byte[] json, DateTime at)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.GetProperty("tool_name").GetString() is not { Length: > 0 } tool) return null;
            JsonElement input = root.TryGetProperty("tool_input", out var value) ? value : default;
            string? summary = Text(input, "description");
            string detail = Text(input, "command") is { } command && OnlyKnown(input) ? command : Describe(input);
            return detail.Length == 0 ? null : new ApprovalRequest(session, id, tool, summary, detail, at)
            {
                Key = string.Join('\n', Text(root, "session_id"), Text(root, "agent_id"), tool, input.GetRawText()),
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    // 명령 하나와 설명뿐이면 명령만 보인다. 다른 값(샌드박스 끄기 등)이 섞여 있으면 전부 적는다.
    private static bool OnlyKnown(JsonElement input) => input.EnumerateObject().All(p => p.Name is "command" or "timeout" || IsSummary(p));

    // 따로 보여 주는 설명(글). 설명이라는 이름에 다른 꼴이 들어 있으면(MCP 도구) 요청 내용의 하나다 — 감추지 않는다.
    private static bool IsSummary(JsonProperty p) => p.Name == "description" && p.Value.ValueKind == JsonValueKind.String;

    private static string Describe(JsonElement input) => input.ValueKind != JsonValueKind.Object ? ""
        : string.Join('\n', input.EnumerateObject().Where(p => !IsSummary(p))
            .Select(p => $"{p.Name}: {(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText())}"));

    private static string? Text(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// 보고 있지 않은 탭의 권한 확인에 그 자리에서 답한다(화면 구석의 창 — <c>Views/ApprovalWindow</c>). 훅(<see cref="AttentionHooks"/>)이 claude 에
/// 결정을 돌려주는 방식이라 화면에 글자를 쳐 넣지 않는다 — 어느 요청에 대한 답인지가 번호로 정해져 있어 다른 물음에 답할 일이 없다.
/// 터미널에서 먼저 답하면(그 탭에서 무엇이든 하면) 여기 것은 사라진다.
/// </summary>
public sealed class ApprovalService
{
    private static readonly TimeSpan AnswerDelay = TimeSpan.FromMilliseconds(700);

    private readonly TerminalService _terminals;
    private readonly DispatcherTimer _timer;
    private DateTime _answerableAt;
    private bool _enabled;

    public ApprovalService(TerminalService terminals)
    {
        _terminals = terminals;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Tick();
        terminals.PermissionRequested += OnRequested;
        terminals.Tracked += WriteOwner;
    }

    /// <summary>답을 기다리는 요청(오래된 것부터).</summary>
    public ObservableCollection<ApprovalRequest> Requests { get; } = [];

    /// <summary>이 요청을 화면에 띄워도 되는지(그 탭을 보고 있으면 터미널에서 답하면 된다). 앱이 정한다.</summary>
    public Func<TerminalSession, bool>? ShouldShow { get; set; }

    /// <summary>켜면 앞으로의 권한 확인을 앱이 받는다. 끄면 기다리던 것을 모두 터미널에 맡긴다.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            foreach (var session in _terminals.Sessions) WriteOwner(session);
            if (!value) foreach (var request in Requests.ToList()) Dismiss(request);
        }
    }

    /// <summary>답한다. 그 요청을 기다리는 훅이 읽어 claude 에 돌려준다.</summary>
    public void Answer(ApprovalRequest request, bool allow)
    {
        if (!request.CanAnswer || !Requests.Remove(request)) return;
        LockAll();
        Write(request, allow ? "allow" : "deny");
        if (!Requests.Any(r => r.Session == request.Session)) request.Session.ClearWaiting();
    }

    /// <summary>답하지 않고 닫는다. 터미널의 확인 창은 그대로 남아 거기서 답하면 된다.</summary>
    public void Dismiss(ApprovalRequest request)
    {
        if (!Requests.Remove(request)) return;
        LockAll();
        Write(request, "pass");
    }

    private void OnRequested(TerminalSession session, string id)
    {
        ApprovalRequest? request = null;
        string ask = AttentionHooks.AskFile(session.StatusFile, id);
        try
        {
            if (_enabled && ShouldShow?.Invoke(session) == true) request = ApprovalRequest.Parse(session, id, File.ReadAllBytes(ask), DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 이미 끝난 요청 */ }

        if (request is null) { Write(session, id, "pass"); return; }
        // 같은 물음이 이미 떠 있으면 카드를 더하지 않고, 그 카드의 답을 이 훅에도 준다.
        if (Requests.FirstOrDefault(request.IsSameAs) is { } shown) { shown.Ids.Add(id); return; }
        Requests.Add(request);
        LockAll();
        _timer.Start();
    }

    // 요청이 늘거나 줄면 카드들이 밀려 자리가 바뀐다 — 방금까지 다른 요청이 있던 자리를 눌러 엉뚱한 것을 허용하지 않게, 남은 것도 잠깐 잠근다.
    private void LockAll()
    {
        _answerableAt = DateTime.Now + AnswerDelay;
        foreach (var request in Requests) request.CanAnswer = false;
    }

    private void Tick()
    {
        var now = DateTime.Now;
        foreach (var request in Requests.ToList())
        {
            // 터미널에서 답했거나(기다림이 풀렸다) 탭이 끝났거나, 훅이 곧 포기할 때가 됐다.
            if (!request.Session.NeedsAttention || request.Session.IsExited || !_terminals.Sessions.Contains(request.Session)
                || now - request.At > TimeSpan.FromSeconds(AttentionHooks.AnswerWaitSeconds - 20)) Dismiss(request);
            else if (now > _answerableAt) request.CanAnswer = true;
        }
        if (Requests.Count == 0) _timer.Stop();
    }

    private void WriteOwner(TerminalSession session)
    {
        string file = AttentionHooks.OwnerFile(session.StatusFile);
        try
        {
            if (_enabled && session.HasAttentionHooks)
            {
                Directory.CreateDirectory(AppPaths.TerminalStatusDir);
                File.WriteAllText(file, Environment.ProcessId.ToString());
            }
            else File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 훅은 알리기만 한다 */ }
    }

    private static void Write(ApprovalRequest request, string answer)
    {
        foreach (string id in request.Ids) Write(request.Session, id, answer);
    }

    // 훅이 반쯤 쓰인 답을 읽지 않게 다른 이름으로 쓴 뒤 바꾼다. 훅이 이미 끝났으면 요청 파일이 없다 — 답을 남기지 않는다.
    private static void Write(TerminalSession session, string id, string answer)
    {
        try
        {
            if (!File.Exists(AttentionHooks.AskFile(session.StatusFile, id))) return;
            string file = AttentionHooks.AnswerFile(session.StatusFile, id), temp = file + ".tmp";
            File.WriteAllText(temp, answer);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 터미널의 확인 창이 남아 있다 */ }
    }
}

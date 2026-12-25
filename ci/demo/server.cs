// README 의 대화 창 그림·움직이는 그림을 찍을 때 쓰는 로컬 응답 서버. 예시 계정의 탭에서 진짜 claude 가 이 서버와 대화한다
// (앱을 --demo --demo-api http://127.0.0.1:<포트> 로 띄운다 — record.ps1). 정해 둔 질문에 정해 둔 답을 한 낱말씩 흘려보낼 뿐이고
// 바깥과는 아무것도 주고받지 않는다.   dotnet run ci\demo\server.cs -- <포트> [받은 요청을 적어 둘 폴더]
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

int port = args.Length > 0 ? int.Parse(args[0]) : 8765;
string? logDir = args.Length > 1 ? args[1] : null;
if (logDir is not null) Directory.CreateDirectory(logDir);
int count = 0;

// 질문에 든 낱말 → 답. 위에서부터 처음 맞는 것을 쓴다.
(string Key, string Title, string Reply)[] script =
[
    ("redirect", "Fix login redirect",
        "The redirect loses the original page because `returnTo` is read after the session cookie is cleared.\n\n" +
        "I moved the read before the reset and covered it with a test:\n\n" +
        "- `src/auth/redirect.ts` keeps `returnTo` until sign-in finishes\n" +
        "- `tests/redirect.test.ts` checks that you land back on the page you came from\n\n" +
        "To run the tests yourself, paste this into PowerShell:\n\n```powershell\nnpm test -- redirect\n```"),
    ("checkout", "Speed up checkout",
        "Checkout has three slow spots, in order of impact:\n\n" +
        "1. The cart is fetched twice on load\n2. Product images are not lazy-loaded\n3. The price formatter is rebuilt on every render\n\n" +
        "Fixing the first one alone should save about a third of the load time. Want me to start there?"),
    ("release notes", "Draft release notes",
        "Here is a draft for the release notes:\n\n**Fixed**\n- Signing in returns you to the page you came from\n\n" +
        "**Improved**\n- Checkout loads the cart once instead of twice"),
    ("리다이렉트", "로그인 리다이렉트 수정",
        "로그인한 뒤 원래 페이지로 돌아가지 못하는 까닭은 세션 쿠키를 지운 다음에 `returnTo` 를 읽기 때문이에요.\n\n" +
        "읽는 순서를 앞으로 옮기고 시험을 더했어요:\n\n" +
        "- `src/auth/redirect.ts` 로그인이 끝날 때까지 `returnTo` 를 둡니다\n" +
        "- `tests/redirect.test.ts` 떠나온 페이지로 돌아오는지 확인합니다\n\n" +
        "직접 돌려 보려면 PowerShell 에 붙여 넣으세요:\n\n```powershell\nnpm test -- redirect\n```"),
    ("결제", "결제 페이지 속도 개선",
        "결제 페이지가 느린 곳은 세 군데예요. 영향이 큰 순서로:\n\n" +
        "1. 장바구니를 두 번 불러옵니다\n2. 상품 그림을 한꺼번에 받습니다\n3. 가격 표시 함수를 그릴 때마다 새로 만듭니다\n\n" +
        "첫째만 고쳐도 불러오는 시간이 3분의 1쯤 줄어요. 거기부터 시작할까요?"),
    ("릴리스 노트", "릴리스 노트 초안",
        "릴리스 노트 초안이에요:\n\n**고친 것**\n- 로그인하면 떠나온 페이지로 돌아옵니다\n\n" +
        "**나아진 것**\n- 결제 페이지가 장바구니를 한 번만 불러옵니다"),
];

HttpListener listener = new();
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
Console.WriteLine($"listening on http://127.0.0.1:{port}");
while (true)
{
    var context = await listener.GetContextAsync();
    _ = Task.Run(() => Handle(context));
}

async Task Handle(HttpListenerContext context)
{
    try
    {
        using StreamReader reader = new(context.Request.InputStream, Encoding.UTF8);
        string body = await reader.ReadToEndAsync();
        string path = context.Request.Url!.AbsolutePath;
        int n = Interlocked.Increment(ref count);
        if (logDir is not null) await File.WriteAllTextAsync(Path.Combine(logDir, $"{n:000}{path.Replace('/', '-')}.json"), body, Encoding.UTF8);

        if (!path.EndsWith("/v1/messages") || JsonNode.Parse(body) is not JsonObject request)
        {
            await Json(context, path.EndsWith("/count_tokens") ? """{"input_tokens":1200}""" : "{}");
            return;
        }

        string asked = LastUserText(request);
        string system = request["system"]?.ToJsonString() ?? "";
        var match = script.FirstOrDefault(s => asked.Contains(s.Key, StringComparison.OrdinalIgnoreCase));
        // 대화 주제를 묻는 요청(짧은 답 · 도구 없음)에는 주제만 답한다.
        bool wantsTitle = request["tools"] is not JsonArray { Count: > 0 } && (system.Contains("title", StringComparison.OrdinalIgnoreCase) || asked.Contains("title", StringComparison.OrdinalIgnoreCase));
        string reply = match.Key is null ? "Done." : wantsTitle ? TitleReply(system + asked, match.Title) : match.Reply;
        string model = request["model"]?.GetValue<string>() ?? "claude-opus-5-6";

        if (request["stream"]?.GetValue<bool>() != true)
        {
            await Json(context, new JsonObject
            {
                ["id"] = $"msg_demo{n}", ["type"] = "message", ["role"] = "assistant", ["model"] = model,
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply }),
                ["stop_reason"] = "end_turn", ["stop_sequence"] = null,
                ["usage"] = new JsonObject { ["input_tokens"] = 1200, ["output_tokens"] = 60 },
            }.ToJsonString());
            return;
        }

        context.Response.ContentType = "text/event-stream";
        context.Response.SendChunked = true;
        var output = context.Response.OutputStream;
        async Task Send(string type, JsonObject data)
        {
            data["type"] = type;
            await output.WriteAsync(Encoding.UTF8.GetBytes($"event: {type}\ndata: {data.ToJsonString()}\n\n"));
            await output.FlushAsync();
        }
        await Send("message_start", new()
        {
            ["message"] = new JsonObject
            {
                ["id"] = $"msg_demo{n}", ["type"] = "message", ["role"] = "assistant", ["model"] = model, ["content"] = new JsonArray(),
                ["stop_reason"] = null, ["stop_sequence"] = null,
                ["usage"] = new JsonObject { ["input_tokens"] = 30000, ["output_tokens"] = 1 },
            },
        });
        await Send("content_block_start", new() { ["index"] = 0, ["content_block"] = new JsonObject { ["type"] = "text", ["text"] = "" } });
        if (!wantsTitle) await Task.Delay(900); // 생각하는 틈
        foreach (string word in Words(reply))
        {
            await Send("content_block_delta", new() { ["index"] = 0, ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = word } });
            if (!wantsTitle) await Task.Delay(55);
        }
        await Send("content_block_stop", new() { ["index"] = 0 });
        await Send("message_delta", new() { ["delta"] = new JsonObject { ["stop_reason"] = "end_turn", ["stop_sequence"] = null }, ["usage"] = new JsonObject { ["output_tokens"] = 60 } });
        await Send("message_stop", new());
        context.Response.Close();
    }
    catch (Exception e)
    {
        Console.WriteLine(e.Message);
        try { context.Response.Abort(); } catch { }
    }
}

// 주제를 JSON 으로 달라고 했으면 그 꼴로.
static string TitleReply(string asked, string title) =>
    asked.Contains("JSON", StringComparison.Ordinal) ? new JsonObject { ["title"] = title }.ToJsonString() : title;

static IEnumerable<string> Words(string text)
{
    int start = 0;
    for (int i = 1; i <= text.Length; i++)
    {
        if (i < text.Length && !(text[i - 1] == ' ' || text[i - 1] == '\n')) continue;
        yield return text[start..i];
        start = i;
    }
}

// 마지막 사용자 메시지에서 사람이 쓴 글(끼워 넣은 안내 <…> 는 뺀다).
static string LastUserText(JsonObject request)
{
    if (request["messages"] is not JsonArray messages) return "";
    foreach (var message in messages.Reverse())
    {
        if (message?["role"]?.GetValue<string>() != "user") continue;
        if (message["content"] is JsonValue value) return value.GetValue<string>();
        if (message["content"] is not JsonArray blocks) continue;
        string text = string.Join("\n", blocks.Where(b => b?["type"]?.GetValue<string>() == "text")
            .Select(b => b!["text"]!.GetValue<string>()).Where(t => !t.TrimStart().StartsWith("<system-reminder>")));
        if (text.Length > 0) return text;
    }
    return "";
}

static async Task Json(HttpListenerContext context, string json)
{
    context.Response.ContentType = "application/json";
    byte[] bytes = Encoding.UTF8.GetBytes(json);
    context.Response.ContentLength64 = bytes.Length;
    await context.Response.OutputStream.WriteAsync(bytes);
    context.Response.Close();
}

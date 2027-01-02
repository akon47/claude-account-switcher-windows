using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 셸에서 실행할 명령 한 벌. <paramref name="BinDir"/> 은 claude 가 있는 폴더 — 띄우는 쪽이 그 셸의 PATH 앞에 붙인다
/// (명령 안에서 이미 붙였으면 null).
/// </summary>
public sealed record ShellCommand(string FileName, string Arguments, string WorkingDirectory, string? BinDir)
{
    /// <summary>CreateProcess 에 그대로 넘기는 한 줄 명령.</summary>
    public string CommandLine => $"\"{FileName}\" {Arguments}";

    /// <summary>claude 폴더를 앞에 붙인 PATH. 붙일 것이 없으면 null(앱의 PATH 그대로).</summary>
    public string? PathWithBin => BinDir is null ? null : BinDir + ";" + Environment.GetEnvironmentVariable("PATH");
}

/// <summary>claude 에게 시킬 일: 탭의 이름과 처음 할 말(없으면 이름만 붙인다).</summary>
public sealed record TaskStart(string Name, string? Prompt);

/// <summary>
/// 프로필의 격리 설정(CLAUDE_CONFIG_DIR)으로 claude 를 띄우는 셸 명령을 만들고(<see cref="ShellCommand"/>), 새 창으로 실행한다.
/// 셸(PowerShell/cmd) · --dangerously-skip-permissions 부여 여부 · 관리자 권한 승격을 선택할 수 있다.
/// </summary>
public static partial class Launcher
{
    /// <summary>
    /// 세션 자동 유지가 headless 로 보내는 한마디. 이 프롬프트로 시작된 sdk 트랜스크립트는 세션 브라우저에서 숨긴다
    /// (SessionStore 가 참조). 바꾸면 예전 기록은 다시 보이게 되므로 함부로 바꾸지 말 것.
    /// </summary>
    public const string KeepAlivePrompt = "hi";

    /// <summary>
    /// 이 계정으로 claude 를 띄울 명령을 만든다(계정 폴더·상태줄 준비 포함). 새 창(<see cref="Start"/>)과 앱 안 탭
    /// (<see cref="Terminal.TerminalService"/>)이 같은 명령을 쓴다.
    /// </summary>
    /// <param name="allowAccountSwitch">
    /// 다른 계정에서 시작된 대화를 이어할 때 true. Claude Code 2.1.341+ 는 대화마다 시작한 계정(session-owner)을 적어 두고,
    /// 다른 계정으로 이어하면 확인을 받거나(대화형) 멈춘다(-p). 앱이 이미 확인을 받았으므로 <c>--allow-account-switch</c> 로
    /// 같은 대화를 그대로 잇는다(지원하지 않는 버전이면 붙이지 않는다).
    /// </param>
    /// <param name="statusBridge">앱 안 탭이 claude 의 상태(모델·한도)를 받아 볼 수 있게 상태줄 스크립트를 깔아 둘지.</param>
    /// <param name="worktree">같은 저장소의 따로 떨어진 작업 폴더(git worktree)에서 시작할지. 만들고 치우는 일은 claude 가 한다.</param>
    /// <param name="closeOnExit">
    /// claude 가 정상으로 끝나면(종료 코드 0 — exit · Ctrl+C 두 번) 셸도 끝낼지. 탭은 그러면 함께 닫힌다. 오류로 끝나면 셸이 남아 까닭을 읽을 수 있다.
    /// </param>
    /// <param name="runAsAdmin">관리자 권한으로 띄울 명령이면 true(환경 변수를 넘길 수 없어 PATH 를 명령 안에서 붙인다).</param>
    public static ShellCommand PrepareInProfile(Profile p, string? workingDir, ShellKind shell, bool skipPermissions, bool statusLine,
        string? resumeSessionId = null, bool allowAccountSwitch = false, bool statusBridge = false, bool runAsAdmin = false, bool worktree = false, bool closeOnExit = false, string? prompt = null)
    {
        Directory.CreateDirectory(p.ConfigDir);
        // 이 계정으로 띄운 claude 하단의 계정 상태줄: 설정이 켜져 있으면 설치/갱신, 꺼져 있으면 우리 것 제거.
        StatusLineProvisioner.Ensure(p, statusLine, statusBridge);

        string cwd = workingDir is not null && Directory.Exists(workingDir) ? workingDir : AppPaths.UserHome;
        // cmd 는 네트워크 폴더(\\서버\공유)를 작업 폴더로 쓰지 못해 C:\Windows 로 가 버린다 — 그 폴더에서는 PowerShell 로 띄운다.
        // 처음 시킬 말도 PowerShell 로만 넘긴다: cmd 는 줄바꿈과 % · 따옴표를 제 것으로 읽는다.
        if (IsNetworkPath(cwd) || prompt is not null) shell = ShellKind.PowerShell;
        string command = skipPermissions ? " --dangerously-skip-permissions" : "";
        if (worktree) command += " --worktree";
        // 특정 세션 이어하기(--resume <id>): 세션 파일은 호출 측에서 이 프로필 폴더로 복사해 둔다.
        if (!string.IsNullOrEmpty(resumeSessionId))
        {
            // 명령줄에 그대로 들어간다: 대화 ID 의 꼴(GUID)이 아니면 띄우지 않는다(남에게 받은 번들·손댄 기록의 값이 셸 명령이 되지 않게).
            if (!ProjectFolderEncoder.IsSessionId(resumeSessionId)) throw new ArgumentException("Not a session id.", nameof(resumeSessionId));
            command += " --resume " + resumeSessionId;
            if (allowAccountSwitch) command += " --allow-account-switch";
        }

        string before = "";
        if (prompt is not null) (before, command) = (ReadPrompt(SavePrompt(prompt)), command + " $casTask");

        // 띄우지 못했으면 $LASTEXITCODE 가 비어 있다 — 그때도 셸이 남는다.
        if (closeOnExit) command += shell == ShellKind.PowerShell ? "; if ($LASTEXITCODE -eq 0) { exit }" : " && exit";
        // npm 설치의 claude.cmd 를 cmd 가 call 없이 돌리면 배치가 어떻게 끝났든 && 가 성공으로 읽는다.
        string call = closeOnExit && shell == ShellKind.Cmd && ClaudeCli.Locate() is { } exe && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? "call " : "";
        return Build(p.ConfigDir, cwd, shell, before + call + ClaudeIn(shell) + command, "Claude: " + p.Name, runAsAdmin);
    }

    /// <summary>처음 시킬 말을 명령줄로 그대로 넘길 수 있는 claude 인지(배치 파일이면 아니다).</summary>
    public static bool CanPassPrompt => ClaudeCli.Locate()?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true;

    // 시킨 말은 셸 명령에 적지 않고 파일로 건넨다 — 무엇이 들었든 명령으로 읽히지 않는다. 읽으면 지운다.
    private static string SavePrompt(string prompt)
    {
        Directory.CreateDirectory(PromptDir);
        string file = Path.Combine(PromptDir, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, AsArgument(prompt));
        return file;
    }

    /// <summary>넘길 수 있는 길이인지(Windows 의 명령줄은 32,767자까지다. 따옴표는 바꿔 적으며 길어진다).</summary>
    public static bool FitsPrompt(string prompt) => AsArgument(prompt).Length <= 30_000;

    /// <summary>탭이 곧바로 닫혀 읽히지 않은 것을 치운다(앱이 켜질 때).</summary>
    public static void PrunePrompts()
    {
        try
        {
            foreach (FileInfo old in new DirectoryInfo(PromptDir).EnumerateFiles("*.txt").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))) old.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 없거나 쓰는 중 — 다음에 */ }
    }

    private static string PromptDir => Path.Combine(AppPaths.AppDataDir, "terminal", "tasks");

    private static string ReadPrompt(string file) => $"$casTask=[IO.File]::ReadAllText('{PsQuote(file)}'); [IO.File]::Delete('{PsQuote(file)}'); ";

    /// <summary>
    /// Windows PowerShell 은 프로그램에 넘기는 값 안의 따옴표를 그대로 이어 붙여 값이 쪼개진다 — 받는 쪽이 읽는 규칙(\")으로 미리 바꿔 둔다.
    /// 맨 앞의 빈칸은 PowerShell 이 값을 늘 따옴표로 감싸게 하고, "-" 로 시작하는 말이 옵션으로 읽히지 않게 한다.
    /// </summary>
    private static string AsArgument(string text) => " " + TrailingSlashes().Replace(SlashesBeforeQuote().Replace(text.Replace("\0", ""), "$1$1\\\""), "$1$1");

    [System.Text.RegularExpressions.GeneratedRegex(@"(\\*)""")]
    private static partial System.Text.RegularExpressions.Regex SlashesBeforeQuote();

    [System.Text.RegularExpressions.GeneratedRegex(@"(\\+)\z")]
    private static partial System.Text.RegularExpressions.Regex TrailingSlashes();

    /// <summary>
    /// 이 프로필로 로그인만 시키는 명령(`claude auth login`). REPL 로 들어가지 않으므로 자격증명이 비어 있어도
    /// "로그인하라"는 에러 대신 로그인 화면이 곧바로 뜬다(= claude 안에서 /login 을 친 것과 같음).
    /// 새 계정 추가·다시 로그인에서 사용. 브라우저 인증이 끼어들므로 관리자 권한으로는 승격하지 않는다
    /// (승격된 셸에서 브라우저를 띄우면 로그인 세션이 없는 별도 인스턴스가 열릴 수 있음).
    /// </summary>
    /// <param name="configDir">
    /// 로그인을 치를 폴더. 계정 폴더가 아닌 임시 폴더를 주면(다시 로그인 — <see cref="ProfileStore.BeginRelogin"/>) 로그인이 끝날 때까지
    /// 계정의 지금 로그인은 그대로 남는다.
    /// </param>
    public static ShellCommand PrepareLogin(Profile p, ShellKind shell, string? configDir = null)
    {
        Directory.CreateDirectory(configDir ?? p.ConfigDir);
        // 다시 로그인이면 원래 이메일을 미리 채워 다른 계정으로 잘못 로그인하는 일을 막는다(--email, 로그인 화면에서 바꿀 수 있다).
        string command = ClaudeIn(shell) + " auth login";
        if (p.Email is { Length: > 0 } email && EmailRegex().IsMatch(email)) command += " --email " + email;
        return Build(configDir ?? p.ConfigDir, AppPaths.UserHome, shell, command, "Claude login: " + p.Name, runAsAdmin: false);
    }

    // 돌고 있는 동안의 창 제목. 이 제목이면 그 셸은 아직 앞 명령을 돌리는 중이다(다음 명령을 거기에 쳐 넣지 않는다).
    private const string CommandRunningTitle = "Claude: running";

    private const string CommandReadyTitle = "Claude: ready";

    /// <summary>명령 탭의 셸이 프롬프트를 내고 기다리는 동안의 창 제목(뒤에 번호가 붙는다).</summary>
    public const string PromptTitle = CommandReadyTitle + " ";

    /// <summary>
    /// 셸에 치다 만 글을 지우는 Esc 키(누름 · 뗌, win32 입력 방식). 날것(0x1B)으로 보내면 바로 뒤의 글자와 묶여 Alt+글자로 읽힌다 —
    /// PowerShell 은 Alt+. 을 "지난 명령의 마지막 값 붙이기"로 받아 명령이 깨졌다.
    /// </summary>
    public const string ClearTypedKeys = "\u001b[27;1;27;1;0;1_\u001b[27;1;27;0;0;1_";

    // 명령 탭의 PowerShell 에 심어 두는 함수. 다음 명령부터는 ". claude-run <번호>" 한 줄만 치면 되어 화면이 어지럽지 않다.
    // 점(.)으로 부르므로 명령이 만든 변수와 cd 가 창에 남고, 도는 동안만 창 제목이 바뀐다.
    private static string RunFunction =>
        $"function global:claude-run($id) {{ $Host.UI.RawUI.WindowTitle='{CommandRunningTitle}'; "
        + $"try {{ $casRun=[IO.File]::ReadAllText((Join-Path '{PsQuote(CommandBlocks.Folder)}' ($id + '.txt'))); Write-Host $casRun -ForegroundColor DarkGray; . ([scriptblock]::Create($casRun)) }} "
        + $"finally {{ $Host.UI.RawUI.WindowTitle='{CommandReadyTitle}' }} }}; "
        + PromptFunction;

    /// <summary>
    /// 셸이 프롬프트를 낼 때마다 창 제목에 다른 번호를 단다("Claude: ready 3") — 앱은 이것으로 셸이 쉬고 있는지 안다
    /// (<see cref="Terminal.TerminalSession.IsAtPrompt"/>). 사용자의 프롬프트를 먼저 불러 그 안에서 보는 지난 명령의 결과($?)를 지킨다.
    /// </summary>
    private static string PromptFunction =>
        "$global:casPrompt=$function:prompt; $global:casPrompts=0; "
        + $"function global:prompt {{ & $global:casPrompt; $global:casPrompts++; $Host.UI.RawUI.WindowTitle='{PromptTitle}'+$global:casPrompts }}; ";

    /// <summary>
    /// 이 계정의 설정 폴더로 셸만 열어 명령 한 줄을 돌린다(<see cref="CommandBlocks.Prepare"/>). 셸은 남아 있어 결과를 읽고 이어서 칠 수 있다.
    /// 계정 폴더를 걸어 두므로 "claude mcp add …" 같은 명령도 이 계정에 적용된다.
    /// </summary>
    public static ShellCommand PrepareShell(Profile p, string workingDir, ShellKind shell, string line) =>
        Build(p.ConfigDir, workingDir, shell,
            shell == ShellKind.PowerShell ? RunFunction + line
            : IsNetworkPath(workingDir) ? $"pushd \"{workingDir}\" & {line}" // cmd 는 네트워크 폴더에서 시작하지 못한다 — 드라이브로 붙여 들어간다
            : line,
            CommandReadyTitle, runAsAdmin: false);

    /// <summary>명령 없이 셸만 연다([+] 메뉴의 "명령 탭"). 나중에 Claude 가 적어 준 명령도 이 탭에서 이어 돌릴 수 있다.</summary>
    public static ShellCommand PrepareShell(Profile p, string workingDir, ShellKind shell) => PrepareShell(p, workingDir, shell, "cd .");

    /// <summary>이보다 긴 명령은 관리자 권한으로 돌리지 않는다(명령줄에 통째로 싣는다).</summary>
    private const int MaxAdminCommandLine = 16000;

    /// <summary>
    /// Claude 가 적어 준 명령 하나를 관리자 권한의 새 창에서 돌리는 명령. 끝나면 결과를 읽고 Enter 로 닫는다 — 관리자 셸을 남겨 두지 않는다.
    /// 너무 길면 null.
    /// <para>
    /// 명령을 파일에 적어 넘기지 않고 명령줄에 싣는다: 앱의 폴더는 일반 권한으로도 고칠 수 있어, 사용자가 승인 창을 보는 사이에 다른 프로그램이
    /// 내용을 바꿔치기할 수 있다. 같은 까닭으로 사용자 프로필을 읽지 않고, 시스템 폴더에서 시작해 작업 폴더로 들어간다. 그 폴더에 들어가지
    /// 못하면(관리자에게는 보이지 않는 네트워크 드라이브 등) 돌리지 않는다 — 엉뚱한 폴더에서 돌게 된다.
    /// </para>
    /// </summary>
    public static ShellCommand? PrepareAdmin(Profile p, string workingDir, CommandBlock block)
    {
        string run = ". ([scriptblock]::Create($casRun))";
        string text = block.Text;
        string? bash = block.Shell == CommandShell.Bash ? ClaudeCli.LocateGitBash() : null;
        if (block.Shell == CommandShell.Cmd)
        {
            text = CommandBlocks.BatchText(block.Text);
            run = InAdminFile(".cmd", $"& '{PsQuote(SystemTools.Cmd)}' /D /C $casFile");
        }
        else if (bash is not null)
        {
            text += "\n";
            run = InAdminFile(".sh", $"& '{PsQuote(bash)}' -l $casFile.Replace('\\', '/')");
        }

        // 끝의 빈 표: 표로 나올 결과는 화면에 쓰는 것이 미뤄져 "끝났어요" 뒤에 나온다 — 다른 표를 하나 내보내면 앞의 것이 먼저 나온다.
        string script = $"$Host.UI.RawUI.WindowTitle='{PsQuote(CleanTitle("Claude: " + p.Name))}'; $env:CLAUDE_CONFIG_DIR='{PsQuote(p.ConfigDir)}'; "
            + (ClaudeCli.Locate() is { } exe ? $"$env:Path+=';{PsQuote(Path.GetDirectoryName(exe)!)}'; " : "")
            + $"$casRun='{PsQuote(text)}'; Write-Host '{PsQuote(block.Text)}' -ForegroundColor DarkGray; "
            + $"try {{ Set-Location -LiteralPath '{PsQuote(workingDir)}' -ErrorAction Stop; {run} }} catch {{ Write-Host ($_ | Out-String) -ForegroundColor Red }}; "
            + $"[pscustomobject]@{{ a=' ' }} | Format-Table -HideTableHeaders; Write-Host '{PsQuote(L["TermRunAdminDone"])}' -ForegroundColor DarkGray; [void][Console]::ReadLine()";
        string arguments = $"-NoProfile -Command {QuoteArgument(script)}";
        return arguments.Length > MaxAdminCommandLine ? null : new(SystemTools.PowerShell, arguments, Environment.SystemDirectory, null);
    }

    // 파일이라야 돌릴 수 있는 명령(cmd · Git Bash)은 관리자 쪽에서 적는다: Windows\Temp 에 관리자가 만든 파일은 일반 권한으로 고치지 못한다.
    private static string InAdminFile(string extension, string run)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
        return $"& {{ $casFile='{PsQuote(folder)}\\cas-'+[guid]::NewGuid().ToString('N')+'{extension}'; [IO.File]::WriteAllText($casFile,$casRun); "
            + $"try {{ {run} }} finally {{ Remove-Item -LiteralPath $casFile }} }}";
    }

    /// <summary>프로그램이 인자 하나로 읽게 큰따옴표로 감싼다(따옴표 앞의 역슬래시는 두 배로 — Windows 의 명령줄 규칙).</summary>
    private static string QuoteArgument(string s) =>
        "\"" + System.Text.RegularExpressions.Regex.Replace(s, @"(\\*)(""|\z)", m => m.Groups[1].Value + m.Groups[1].Value + (m.Groups[2].Length > 0 ? "\\\"" : "")) + "\"";

    private static LocalizationManager L => LocalizationManager.Instance;

    private static bool IsNetworkPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>
    /// 셸 명령에 적을 claude. 이름만 적으면 셸이 고른다 — cmd 는 작업 폴더의 <c>claude.bat</c> 을 먼저 실행하고(내려받은 저장소에 들어 있을 수
    /// 있다), PowerShell 은 npm 설치의 <c>claude.ps1</c> 을 골라 스크립트 실행을 막아 둔 PC(기본값)에서 뜨지 않는다. 그래서 찾은 파일을 그대로 적는다.
    /// </summary>
    private static string ClaudeIn(ShellKind shell) => ClaudeCli.Locate() is not { } exe ? "claude"
        : shell == ShellKind.Cmd ? $"\"{exe}\""
        : $"& '{PsQuote(exe)}'";

    // 셸 명령줄에 그대로 들어가므로 따옴표·공백·셸 메타문자가 없는 평범한 주소만 넘긴다.
    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+$")]
    private static partial System.Text.RegularExpressions.Regex EmailRegex();

    /// <summary>
    /// 격리 설정(CLAUDE_CONFIG_DIR)을 건 셸 명령을 만든다.
    /// CLAUDE_CONFIG_DIR 은 ProcessStartInfo 가 아니라 셸 명령 안에서 설정한다 — 관리자 승격(runas)은
    /// ShellExecute 경로라 EnvironmentVariables 를 쓸 수 없기 때문에 두 경우를 같은 방식으로 통일한다.
    /// </summary>
    private static ShellCommand Build(string configDir, string cwd, ShellKind shell, string command, string title, bool runAsAdmin)
    {
        // claude 가 있는 폴더를 셸의 PATH 앞에 둔다: 앱이 켜진 뒤 설치됐거나(앱의 환경 변수는 시작 시점 그대로) PATH 에 안 들어간
        // 네이티브 설치(~/.local/bin)도 바로 실행되고, 그 창에서 claude 를 다시 칠 때도 찾아진다.
        string? binDir = ClaudeCli.Locate() is { } exe ? Path.GetDirectoryName(exe) : null;

        // 일반 실행은 PATH 를 시작 정보의 환경 변수로 넘긴다(명령줄에 %PATH% 를 펼치면 따옴표가 섞인 PATH·8191자 제한에 깨질 수 있다).
        // 관리자 승격(ShellExecute)은 환경 변수를 넘길 수 없으므로 그때만 셸 명령 안에서 붙인다.
        string? pathInCommand = runAsAdmin ? binDir : null;
        title = CleanTitle(title);

        // 셸은 전체 경로로 띄운다 — 이름만 주면 Windows 가 작업 폴더에서 먼저 찾는다(SystemTools).
        return shell switch
        {
            ShellKind.Cmd => new(SystemTools.Cmd,
                $"/K set \"CLAUDE_CONFIG_DIR={configDir}\""
                + (pathInCommand is null ? "" : $" & set \"PATH={pathInCommand};%PATH%\"")
                + $" & title {EscapeCmdTitle(title)} & {command}",
                cwd, runAsAdmin ? null : binDir),
            _ => new(SystemTools.PowerShell,
                // PowerShell 은 물려받은 작업 폴더의 [ ] 를 와일드카드로 읽어 엉뚱한 폴더에서 시작한다 — 글자 그대로 다시 들어간다.
                $"-NoExit -Command \"Set-Location -LiteralPath '{PsQuote(cwd)}'; $env:CLAUDE_CONFIG_DIR='{PsQuote(configDir)}'; "
                + (pathInCommand is null ? "" : $"$env:Path='{PsQuote(pathInCommand)};'+$env:Path; ")
                + $"$Host.UI.RawUI.WindowTitle='{PsQuote(title)}'; {command}\"",
                cwd, runAsAdmin ? null : binDir),
        };
    }

    /// <summary>명령을 새 셸 창에서 실행한다. 사용자가 관리자 권한을 묻는 창(UAC)에서 취소했으면 false.</summary>
    public static bool Start(ShellCommand command, bool runAsAdmin)
    {
        ProcessStartInfo psi = new() { FileName = command.FileName, Arguments = command.Arguments, WorkingDirectory = command.WorkingDirectory };
        if (command.PathWithBin is { } path) psi.Environment["PATH"] = path;

        // UAC 승격은 ShellExecute 로만 가능하다(앱 자신은 일반 권한이므로 실행할 때마다 UAC 창이 뜬다).
        psi.UseShellExecute = runAsAdmin;
        if (runAsAdmin) psi.Verb = "runas";

        try
        {
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED — 사용자가 UAC 창에서 취소. 오류로 취급하지 않는다.
            return false;
        }
    }

    /// <summary>
    /// 창 없이 claude 에 한마디(`claude -p "hi"`)를 보내 5시간 세션 창을 시작/갱신한다(세션 자동 유지).
    /// <paramref name="useHome"/> 이면 ~/.claude(라이브 토큰)로, 아니면 CLAUDE_CONFIG_DIR=프로필폴더(격리 보관본)로
    /// 실행한다. 호출부는 활성 프로필이라도 ~/.claude 가 정말 그 계정일 때만 useHome 을 준다.
    /// 보이는 창/콘솔 없이 조용히 돌리고(fire-and-forget), 실패해도 앱에는 영향 없다. 보냈으면 true.
    /// </summary>
    public static bool FireKeepAlive(Profile p, bool useHome)
    {
        if (ClaudeCli.Locate() is not { } claude) return false; // 설치돼 있지 않으면 보낼 수 없다(감시는 계속)
        try
        {
            // 창 없이(CreateNoWindow) 사용자 홈에서(이미 신뢰된 폴더라 폴더 신뢰 프롬프트가 끼어들지 않는다).
            // --no-session-persistence: 대화 기록을 남기지 않는다(예전엔 한마디마다 작은 기록이 쌓였다).
            // --safe-mode: 훅·플러그인·MCP 를 띄우지 않는다(로그인은 그대로). --model haiku: 모델별 주간 한도를 아낀다.
            // (--bare 는 claude.ai 로그인을 쓰지 않아 안 된다.)
            var psi = ClaudeCli.StartInfo(claude, $"-p --no-session-persistence --safe-mode --model haiku \"{KeepAlivePrompt}\"");

            // 라이브(~/.claude) 자격증명을 쓸 때만 오버라이드하지 않는다(앱 자체가 격리 폴더를 물려받았어도 지운다).
            if (useHome) psi.Environment.Remove("CLAUDE_CONFIG_DIR");
            else psi.Environment["CLAUDE_CONFIG_DIR"] = p.ConfigDir;

            using var _ = Process.Start(psi);
            return true;
        }
        catch { return false; } // best effort — 일시 오류여도 감시는 계속
    }

    /// <summary>cmd 의 `title` 명령에 안전하게 넘기도록 메타문자를 캐럿 이스케이프한다.</summary>
    private static string EscapeCmdTitle(string s) =>
        s.Replace("^", "^^").Replace("&", "^&").Replace("<", "^<").Replace(">", "^>").Replace("|", "^|");

    /// <summary>
    /// 창 제목(계정 이름이 들어간다)을 셸 명령에 실어도 되게 다듬는다: 큰따옴표는 명령줄의 인자를 끊고 cmd 의 따옴표 상태를 뒤집어
    /// 뒤의 <c>&amp; claude</c> 가 실행되지 않게 만들므로 작은따옴표로 바꾸고, 줄바꿈 같은 제어 문자는 뺀다.
    /// </summary>
    internal static string CleanTitle(string title) =>
        new(title.Replace('"', '\'').Where(c => !char.IsControl(c)).ToArray());

    /// <summary>
    /// PowerShell 작은따옴표 리터럴에 넣도록 작은따옴표를 이중화한다. PowerShell 은 굽은 따옴표(‘ ’ ‚ ‛)도 작은따옴표로 읽으므로
    /// 그것들도 함께 — 안 그러면 "Kim’s" 같은 이름에서 글이 끊겨 뒤가 명령으로 읽힌다.
    /// </summary>
    internal static string PsQuote(string s)
    {
        System.Text.StringBuilder quoted = new(s.Length + 8);
        foreach (char c in s)
        {
            quoted.Append(c);
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') quoted.Append(c);
        }
        return quoted.ToString();
    }
}

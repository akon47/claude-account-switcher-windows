using ClaudeAccountSwitcher.Services.Terminal;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 터미널 화면의 글자에서 파일·폴더 경로 찾기. 디스크 대신 "있는 것"의 목록을 주고 본다 — 경로처럼 생겼어도 없는 것은 경로가 아니다.
/// </summary>
public class TerminalPathTests
{
    private const string Work = @"C:\work\shop";

    private static readonly Dictionary<string, bool> Disk = new(StringComparer.OrdinalIgnoreCase)
    {
        [@"C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad\sheet1.png"] = false,
        [@"C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad"] = true,
        [@"C:\Program Files\My App\read me.txt"] = false,
        [@"C:\Program Files"] = true,
        [@"C:\work\shop\Views\Main.xaml"] = false,
        [@"C:\work\shop\README.md"] = false,
        [@"C:\work\shop\src"] = true,
        [@"C:\work\shop\tools\run.ps1"] = false,
        [@"\\nas\share\report.pdf"] = false,
    };

    private static string? Find(string line, string clicked, string? previous = null, string? next = null)
    {
        int index = line.IndexOf(clicked, StringComparison.Ordinal);
        Assert.True(index >= 0, "the clicked text must be in the line");
        return TerminalPaths.Find(line, index, previous, next, Work, path => Disk.TryGetValue(path, out bool directory) ? directory : null)?.FullPath;
    }

    [Theory]
    // 문장 속의 절대 경로(끝의 마침표·따옴표·괄호는 경로가 아니다)
    [InlineData(@"- 상태별 모습: `C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad\sheet1.png`", "sheet1", @"C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad\sheet1.png")]
    [InlineData(@"saved to C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad\sheet1.png.", "Temp", @"C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad\sheet1.png")]
    [InlineData(@"(C:/Users/me/AppData/Local/Temp/claude/s/418024697232/scratchpad)", "claude", @"C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad")]
    // 빈칸이 든 경로: 실제로 있는 것 가운데 가장 긴 것
    [InlineData(@"open C:\Program Files\My App\read me.txt and look", "My App", @"C:\Program Files\My App\read me.txt")]
    [InlineData(@"open C:\Program Files\My App\read me.txt and look", "me.txt", @"C:\Program Files\My App\read me.txt")]
    [InlineData(@"the folder C:\Program Files is big", "Program", @"C:\Program Files")]
    // 작업 폴더 기준의 상대 경로, 줄 번호가 붙은 것, 도구 이름의 괄호 안
    [InlineData("  Views/Main.xaml:120 — the binding", "Main", @"C:\work\shop\Views\Main.xaml")]
    [InlineData("● Update(Views\\Main.xaml)", "Views", @"C:\work\shop\Views\Main.xaml")]
    [InlineData("see README.md for details", "README", @"C:\work\shop\README.md")]
    [InlineData("diff --git a/README.md b/README.md", "b/README", @"C:\work\shop\README.md")]
    public void A_click_on_a_path_that_exists_finds_it(string line, string clicked, string expected) =>
        Assert.Equal(expected, Find(line, clicked));

    [Theory]
    [InlineData(@"saved to C:\nowhere\missing.png", "missing")]           // 없는 경로
    [InlineData("the src folder holds the code", "src")]                    // 폴더 이름과 같을 뿐인 낱말
    [InlineData(@"open C:\Program Files\My App\read me.txt and look", "look")] // 경로 뒤의 다른 낱말
    [InlineData("go to https://example.com/README.md now", "README")]       // 웹 주소의 한 토막
    [InlineData(@"see \\nas\share\report.pdf", "report")]              // 쓰고 있지 않은 네트워크 경로: 있는지 묻는 것만으로 그 서버에 로그인 정보를 내민다
    [InlineData("plain words only", "words")]
    public void A_click_elsewhere_finds_nothing(string line, string clicked) =>
        Assert.Null(Find(line, clicked));

    [Fact]
    public void A_long_path_broken_across_lines_is_put_back_together()
    {
        const string first = @"  - 상태별 모습: `C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratch";
        const string second = @"    pad\sheet1.png`";
        const string whole = @"C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad\sheet1.png";

        Assert.Equal(whole, Find(first, "Temp", next: second));        // 윗줄을 눌렀다
        Assert.Equal(whole, Find(second, "sheet1", previous: first));  // 아랫줄을 눌렀다
    }

    [Fact]
    public void A_path_cut_right_after_a_folder_opens_the_file_not_the_folder()
    {
        const string first = @"wrote C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad\";
        Assert.Equal(@"C:\Users\me\AppData\Local\Temp\claude\s\418024697232\scratchpad\sheet1.png", Find(first, "Temp", next: "sheet1.png"));
    }

    [Fact]
    public void Only_files_that_are_just_viewed_open_directly()
    {
        Assert.True(TerminalPaths.OpensDirectly(new TerminalPath(@"C:\a\sheet.png", false)));
        Assert.True(TerminalPaths.OpensDirectly(new TerminalPath(@"C:\a\Main.xaml", false)));
        Assert.True(TerminalPaths.OpensDirectly(new TerminalPath(@"C:\a\folder", true)));
        // 누르는 것만으로 무언가 실행되면 안 된다: 실행 파일·스크립트·바로 가기·모르는 종류는 탐색기에서 보이기만 한다.
        foreach (string name in (string[])["setup.exe", "run.ps1", "build.bat", "x.lnk", "a.js", "tool.py", "data.unknown", "noextension"])
            Assert.False(TerminalPaths.OpensDirectly(new TerminalPath(@"C:\a\" + name, false)), name);
    }
}

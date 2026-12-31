using System.IO;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>화면의 글자에서 링크와 경로를 맞게 찾는 것 — 글자가 같은 다른 링크, 보통 글, 넓은 창, 이름 끝의 괄호.</summary>
public sealed class TerminalReadingTests
{
    private const string Esc = "\u001b";

    private static string Link(string uri, string text) => $"{Esc}]8;;{uri}{Esc}\\{text}{Esc}]8;;{Esc}\\";

    [Fact]
    public void Links_with_the_same_text_keep_their_own_addresses()
    {
        TerminalOutputScanner scanner = new();
        scanner.Scan($"fix: {Link("https://example.com/1", "PR")}\r\ntest: {Link("https://example.com/2", "PR")}\r\n");
        Assert.Equal("https://example.com/1", scanner.HyperlinkAt("fix: PR", 5));
        Assert.Equal("https://example.com/2", scanner.HyperlinkAt("test: PR", 6));
        Assert.Null(scanner.HyperlinkAt("other: PR", 7)); // 그 줄은 링크로 적힌 적이 없다
    }

    [Fact]
    public void Links_that_cannot_be_told_apart_are_not_opened()
    {
        TerminalOutputScanner scanner = new();
        scanner.Scan($"- {Link("https://example.com/1", "Source")}\r\n- {Link("https://example.com/2", "Source")}\r\n");
        Assert.Null(scanner.HyperlinkAt("- Source", 3));
        scanner.Scan($"- {Link("https://example.com/3", "Other")}\r\n");
        Assert.Equal("https://example.com/3", scanner.HyperlinkAt("- Other", 3));
    }

    [Fact]
    public void Two_links_on_one_line_are_told_apart()
    {
        TerminalOutputScanner scanner = new();
        scanner.Scan($"see {Link("https://example.com/1", "here")} and {Link("https://example.com/2", "here")}.\r\n");
        Assert.Equal("https://example.com/1", scanner.HyperlinkAt("see here and here.", 5));
        Assert.Equal("https://example.com/2", scanner.HyperlinkAt("see here and here.", 14));
    }

    [Fact]
    public void Plain_text_that_contains_a_link_text_is_not_a_link()
    {
        TerminalOutputScanner scanner = new();
        scanner.Scan($"see {Link("https://example.com/docs", "docs")}\r\n");
        Assert.Equal("https://example.com/docs", scanner.HyperlinkAt("see docs", 5));
        Assert.Null(scanner.HyperlinkAt(@"wrote C:\work\docs\plan.md", 15));
        Assert.Null(scanner.HyperlinkAt("docs", 1));
    }

    [Theory]
    [InlineData("\u25CF Read(a.txt)", "  Read(a.txt)")] // 줄 앞의 점은 깜빡인다
    [InlineData("\u25CF Read(a.txt)", "\u25CF Read(a.txt)   ")]
    public void A_blinking_mark_before_the_line_does_not_lose_the_link(string drawn, string row)
    {
        TerminalOutputScanner scanner = new();
        scanner.Scan(drawn.Replace("a.txt", Link("https://example.com/a", "a.txt")) + $"{Esc}[K\r\n");
        Assert.Equal("https://example.com/a", scanner.HyperlinkAt(row, row.IndexOf("a.txt", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_link_drawn_after_skipped_blanks_is_found()
    {
        TerminalOutputScanner scanner = new();
        scanner.Scan($"name{Esc}[6X{Esc}[6C{Link("https://example.com/a", "open")}\r\n{Esc}[9;20H{Link("https://example.com/b", "jump")}");
        Assert.Equal("https://example.com/a", scanner.HyperlinkAt("name      open", 11));
        Assert.Equal("https://example.com/b", scanner.HyperlinkAt("left              jump right", 19));
        Assert.Null(scanner.HyperlinkAt(@"C:\jump\x", 4));
    }

    [Fact]
    public void A_link_on_a_line_longer_than_the_screen_is_found_on_its_row()
    {
        TerminalOutputScanner scanner = new();
        scanner.Scan(new string('a', 40) + " " + Link("https://example.com/a", "here") + " tail\r\n");
        Assert.Equal("https://example.com/a", scanner.HyperlinkAt("a here tail", 3, columns: 39));
        Assert.Null(scanner.HyperlinkAt("a here tail", 3, columns: 120));
    }

    [Theory]
    [InlineData("file:///C:/work/my%20shop/Main.xaml", @"C:\work\my shop\Main.xaml")]
    [InlineData("file://localhost/C:/work/Main.xaml#L12", @"C:\work\Main.xaml")]
    [InlineData("file://server/share/a.txt", @"\\server\share\a.txt")] // 여기에 물어봐도 되는지는 TerminalPaths 가 정한다
    [InlineData("https://example.com/a", null)]
    [InlineData("vscode://file/C:/a.txt", null)]
    public void File_links_become_paths(string uri, string? path) => Assert.Equal(path, TerminalLinks.FilePath(uri));

    [Fact]
    public void A_linked_file_is_found_but_an_unknown_server_is_never_asked()
    {
        string file = Path.GetTempFileName();
        try { Assert.Equal(file, TerminalPaths.FromLink(file, @"C:\")?.FullPath, ignoreCase: true); }
        finally { File.Delete(file); }
        Assert.Null(TerminalPaths.FromLink(file, @"C:\"));
        Assert.Null(TerminalPaths.FromLink(@"\\cas-no-such-server\share\a.txt", @"C:\"));
    }

    private static string? Find(string line, string clicked, string? previous, string? next, params string[] disk) =>
        TerminalPaths.Find(line, line.IndexOf(clicked, StringComparison.Ordinal), previous, next, @"C:\work\shop",
            path => disk.Contains(path, StringComparer.OrdinalIgnoreCase) ? !Path.HasExtension(path) : null)?.FullPath;

    [Theory]
    [InlineData(5)]
    [InlineData(22)]
    [InlineData(30)]
    [InlineData(45)]
    public void A_path_in_a_paragraph_is_found_however_wide_the_window_is(int words)
    {
        string prose = string.Join(' ', Enumerable.Repeat("a few", words));
        Assert.Equal(@"C:\work\shop\out\report.pdf", Find(@"Saved to C:\work\shop\out\report.pdf and " + prose, "report", prose, prose, @"C:\work\shop\out\report.pdf"));
    }

    [Fact]
    public void A_screen_full_of_paths_does_not_ask_the_disk_without_end()
    {
        string line = string.Concat(Enumerable.Repeat(@"C:\a ", 400));
        int asked = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(TerminalPaths.Find(line, line.Length - 2, line, line, @"C:\work", _ => { asked++; return null; }));
        Assert.True(asked <= 400 && watch.Elapsed.TotalSeconds < 3, $"asked {asked} times, {watch.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData(@"- C:\work\shop (1)", @"C:\work\shop (1)")]
    [InlineData(@"저장했어요 (C:\work\shop (1)).", @"C:\work\shop (1)")]
    [InlineData(@"C:\work\shop [old]", @"C:\work\shop [old]")]
    [InlineData(@"(C:\work\shop)", @"C:\work\shop")]
    [InlineData(@"C:\work\shop: done", @"C:\work\shop")]
    public void A_name_that_ends_with_a_bracket_is_the_name(string line, string expected) =>
        Assert.Equal(expected, Find(line, "shop", null, null, @"C:\work\shop", @"C:\work\shop (1)", @"C:\work\shop [old]"));

    [Theory]
    [InlineData("App.cs", true)]
    [InlineData("App.csproj", false)]
    [InlineData("App.sln", false)]
    [InlineData("Directory.Build.props", false)]
    public void Project_files_are_only_shown_in_their_folder(string name, bool opens) =>
        Assert.Equal(opens, TerminalPaths.OpensDirectly(new TerminalPath(@"C:\work\" + name, false)));

    [Fact]
    public void A_very_long_word_is_wrapped_without_measuring_every_length()
    {
        int measured = 0;
        string text = "토큰 " + new string('x', 3000);
        string wrapped = WordWrap.Wrap(text, 60, line => { measured++; return line.Length; });
        Assert.All(wrapped.Split('\n'), line => Assert.True(line.Length <= 60));
        Assert.Equal(text.Replace(" ", ""), wrapped.Replace("\n", "").Replace(" ", ""));
        Assert.True(measured < 1500, $"measured {measured} times");
    }

    [Theory]
    [InlineData(@"C:\a\b.txt", @"C:\a\b.txt ", @"C:\a\b.txt ")]
    [InlineData(@"C:\a\보고서.txt", @"C:\a\보고서.txt ", @"C:\a\보고서.txt ")]
    [InlineData(@"C:\a\R&D.txt", @"'C:\a\R&D.txt' ", "\"C:\\a\\R&D.txt\" ")]
    [InlineData(@"C:\a\it's.txt", @"'C:\a\it''s.txt' ", "\"C:\\a\\it's.txt\" ")]
    [InlineData(@"C:\a\x $(md 1).txt", @"'C:\a\x $(md 1).txt' ", "\"C:\\a\\x $(md 1).txt\" ")]
    public void Dropped_files_are_plain_text_to_the_shell(string path, string powerShell, string cmd)
    {
        Assert.Equal(powerShell, TerminalSession.ShellPaths([path], powerShell: true));
        Assert.Equal(cmd, TerminalSession.ShellPaths([path], powerShell: false));
    }
}

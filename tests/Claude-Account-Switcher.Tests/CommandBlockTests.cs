using System.Diagnostics;
using System.IO;
using ClaudeAccountSwitcher.Services;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>Claude 의 답에서 실행할 명령을 골라내기.</summary>
[Collection("AppPaths")]
public class CommandBlockTests
{
    private static string[] Parse(string markdown) => [.. CommandBlocks.Parse(markdown).Select(b => b.Text)];

    [Fact]
    public void An_example_inside_another_block_is_not_a_command()
    {
        Assert.Equal(["echo real"], Parse("```\n보기:\n```powershell 는 이렇게 적어요\n```\n\n```powershell\necho real\n```"));
        Assert.Equal(["echo real"], Parse("````markdown\n```powershell\nRemove-Item x\n```\n````\n```powershell\necho real\n```"));
        Assert.Equal(["echo one", "echo two"], Parse("```powershell\necho one\n```\n글\n~~~powershell\necho two\n~~~"));
    }

    [Fact]
    public void A_block_that_was_never_closed_is_not_run() =>
        Assert.Equal(["echo ok"], Parse("```powershell\necho ok\n```\n```powershell\nRemove-Item -Recurse"));

    // 대화형으로 적어 준 for 를 배치 파일로 돌려도 같은 결과가 나온다.
    [Theory]
    [InlineData("for %f in (a b) do @echo [%f]", "[a][b]")]
    [InlineData("for %%f in (a b) do @echo [%%f]", "[a][b]")] // 이미 배치 파일의 방식으로 적었다
    [InlineData("for %f in (x.txt) do @echo [%~nf][%OS%]", "[x][Windows_NT]")]
    [InlineData("for /f \"tokens=1,2\" %a in (\"p q\") do @echo [%a][%b]", "[p][q]")]
    [InlineData("@echo [%OS%]", "[Windows_NT]")] // for 가 없으면 손대지 않는다
    public void A_for_loop_runs_the_same_from_a_file(string command, string expected)
    {
        using FakeHome home = new();
        string file = Path.Combine(home.Root, "t.cmd");
        File.WriteAllText(file, "@echo off\r\n" + CommandBlocks.ForBatchFile(command).Replace("\n", "\r\n") + "\r\n");
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/D /C \"{file}\"") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        Assert.Equal(expected, p.StandardOutput.ReadToEnd().ReplaceLineEndings(""));
    }

    // claude 가 자기 상태 파일을 고쳐 쓰는 순간에 걸려도 "끝났다"로 읽지 않는다.
    [Theory]
    [InlineData("whole", 1)]
    [InlineData("half", 1)]
    [InlineData("locked", 1)]
    [InlineData("other pid", 0)]
    public void A_running_claude_is_counted_while_its_file_is_being_written(string how, int live)
    {
        using FakeHome home = new();
        string dir = Directory.CreateDirectory(Path.Combine(home.Root, "cfg", "sessions")).FullName;
        using var me = Process.GetCurrentProcess();
        string file = Path.Combine(dir, (how == "other pid" ? int.MaxValue - 3 : me.Id) + ".json");
        string whole = $"{{\"pid\":{me.Id},\"procStart\":\"{me.StartTime.ToUniversalTime().ToFileTimeUtc()}\",\"sessionId\":\"s\"}}";
        File.WriteAllText(file, how is "half" or "other pid" ? whole[..20] : whole);
        using var hold = how == "locked" ? new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        Assert.Equal(live, ClaudeSessions.LiveCount(Path.GetDirectoryName(dir)!));
    }
}

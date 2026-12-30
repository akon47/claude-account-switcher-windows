using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>"모든 계정에 같은 설정"이 원본·사용자의 글을 잃지 않는지, 도중에 꺼지거나 기록이 깨져도 스스로 되찾는지.</summary>
[Collection("AppPaths")]
public sealed class SharedConfigTests : IDisposable
{
    private readonly FakeHome _home = new();
    private readonly Profile _account = new() { Id = "p1", Name = "A" };
    private readonly string _claude;
    private readonly string _manifest;

    public SharedConfigTests()
    {
        _claude = Path.Combine(_home.Home, ".claude");
        Write(Path.Combine(_claude, "CLAUDE.md"), "common memory");
        Write(Path.Combine(_claude, "skills", "mine", "SKILL.md"), "skill");
        Write(Path.Combine(_claude, "agents", "helper.md"), "agent v1");
        Write(Path.Combine(_home.Home, ".claude.json"), """{"mcpServers":{"files":{"command":"files.exe"}}}""");
        Write(_account.ClaudeJsonPath, "{}");
        _manifest = Path.Combine(_account.ConfigDir, ".cas-shared.json");
    }

    public void Dispose() => _home.Dispose();

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Own(params string[] parts) => Path.Combine([_account.ConfigDir, .. parts]);

    private string Original(params string[] parts) => Path.Combine([_claude, .. parts]);

    private string? Server() => (string?)JsonNode.Parse(File.ReadAllText(_account.ClaudeJsonPath))!["mcpServers"]?["files"]?["command"];

    [Fact]
    public void A_folder_replaced_by_a_link_after_sharing_keeps_the_originals()
    {
        SharedConfig.Apply(_account, true);
        Junction.DeleteTree(Own("agents"));
        Junction.Create(Own("agents"), Original("agents"));
        Junction.DeleteTree(Own("skills"));
        Junction.Create(Own("skills"), Original("skills"));

        SharedConfig.Apply(_account, false);

        Assert.Equal("agent v1", File.ReadAllText(Original("agents", "helper.md")));
        Assert.Equal("skill", File.ReadAllText(Original("skills", "mine", "SKILL.md")));
        Assert.True(Junction.IsLink(Own("agents")));
        Assert.False(File.Exists(_manifest));
    }

    [Fact]
    public void Memory_linked_to_the_common_file_is_left_alone()
    {
        Assert.True(CreateHardLink(Own("CLAUDE.md"), Original("CLAUDE.md"), 0), new Win32Exception().Message);
        SharedConfig.Apply(_account, true);
        Assert.Equal("common memory", File.ReadAllText(Original("CLAUDE.md")));
        SharedConfig.Apply(_account, false);
        Assert.Equal("common memory", File.ReadAllText(Own("CLAUDE.md")));
    }

    [Theory]
    [InlineData("cp949")]
    [InlineData("utf-8 bom")]
    [InlineData("utf-16")]
    public void Memory_keeps_every_byte_in_any_encoding(string kind)
    {
        // "한글 지침"을 CP949 로 적은 바이트(UTF-8 로는 읽을 수 없다).
        byte[] mine = kind switch
        {
            "cp949" => [0xC7, 0xD1, 0xB1, 0xDB, 0x20, 0xC1, 0xF6, 0xC4, 0xA7, 0x0D, 0x0A],
            "utf-16" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("한글 지침\n")],
            _ => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("한글 지침\n")],
        };
        File.WriteAllBytes(Own("CLAUDE.md"), mine);

        SharedConfig.Apply(_account, true);
        byte[] shared = File.ReadAllBytes(Own("CLAUDE.md"));
        Assert.True(shared.Length > mine.Length);
        if (kind != "cp949") Assert.Contains("CLAUDE.md", File.ReadAllText(Own("CLAUDE.md")).Split('\n')[0]);

        SharedConfig.Apply(_account, false);
        Assert.Equal(mine, File.ReadAllBytes(Own("CLAUDE.md")));
    }

    [Fact]
    public void Turning_off_removes_our_line_not_the_same_words_in_a_sentence()
    {
        SharedConfig.Apply(_account, true);
        string line = File.ReadAllText(Own("CLAUDE.md")).Trim();
        File.WriteAllText(Own("CLAUDE.md"), $"Rules live in {line} (do not edit)\n{line}\n\nmine");
        SharedConfig.Apply(_account, false);
        Assert.Equal($"Rules live in {line} (do not edit)\nmine", File.ReadAllText(Own("CLAUDE.md")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"Links\":[\"ski")]
    [InlineData("\0\0\0\0")]
    [InlineData("{\"Working\":true}")]
    public void An_interrupted_or_broken_record_recovers(string record)
    {
        SharedConfig.Apply(_account, true);
        File.WriteAllText(_manifest, record);

        SharedConfig.Apply(_account, false);

        Assert.False(File.Exists(Own("agents", "helper.md")));
        Assert.False(Path.Exists(Own("skills", "mine")));
        Assert.False(File.Exists(Own("CLAUDE.md")));
        Assert.Null(Server());
        Assert.False(File.Exists(_manifest));
    }

    [Fact]
    public void After_an_interruption_changes_are_followed_again()
    {
        SharedConfig.Apply(_account, true);
        File.WriteAllText(_manifest, "{\"Working\":true}");
        SharedConfig.Apply(_account, true);
        File.WriteAllText(Original("agents", "helper.md"), "agent v2");
        SharedConfig.Apply(_account, true);
        Assert.Equal("agent v2", File.ReadAllText(Own("agents", "helper.md")));
        Assert.DoesNotContain("\"Working\":true", File.ReadAllText(_manifest));
    }

    [Fact]
    public void The_record_is_written_before_anything_is_added()
    {
        Directory.CreateDirectory(_manifest); // 기록을 적을 수 없다
        SharedConfig.Apply(_account, true);
        Assert.False(File.Exists(Own("agents", "helper.md")));
        Assert.Null(Server());
    }

    [Fact]
    public void An_empty_skill_folder_left_by_an_interruption_is_linked()
    {
        Directory.CreateDirectory(Own("skills", "mine"));
        SharedConfig.Apply(_account, true);
        Assert.Equal("skill", File.ReadAllText(Own("skills", "mine", "SKILL.md")));
    }

    [Fact]
    public void A_read_only_original_can_be_followed_and_removed()
    {
        FileInfo original = new(Original("agents", "helper.md")) { IsReadOnly = true };
        try
        {
            SharedConfig.Apply(_account, true);
            Assert.False(new FileInfo(Own("agents", "helper.md")).IsReadOnly);
            SharedConfig.Apply(_account, false);
            Assert.False(File.Exists(Own("agents", "helper.md")));
        }
        finally { original.IsReadOnly = false; }
    }

    [Fact]
    public async Task What_could_not_be_removed_when_turned_off_is_removed_later()
    {
        ProfileStore store = new();
        store.Load();
        store.Data.Profiles.Add(_account);
        store.Data.ShareConfig = true;
        SharedConfig.Apply(_account, true);

        string hold = _account.ClaudeJsonPath + ".lock"; // claude 가 .claude.json 을 쥐고 있다
        Directory.CreateDirectory(hold);
        store.Data.ShareConfig = false;
        SharedConfig.Apply(_account, false);
        Assert.Equal("files.exe", Server());
        Directory.Delete(hold);

        using TerminalService terminals = new();
        using McpWatchService watch = new(terminals, store);
        await watch.CheckAsync();
        Assert.Null(Server());
        Assert.False(File.Exists(_manifest));
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, nint security);
}

namespace ClaudeAccountSwitcher.Models;

/// <summary>"이 폴더는 이 계정으로": 폴더 경로와 계정 Id.</summary>
public sealed class FolderAccount
{
    public string Path { get; set; } = "";
    public string ProfileId { get; set; } = "";
}

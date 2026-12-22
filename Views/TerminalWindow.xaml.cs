using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.ViewModels;

namespace ClaudeAccountSwitcher.Views;

/// <summary>대화 창: 계정별 claude 탭과 아래 상태 막대.</summary>
public sealed partial class TerminalWindow : ThemedWindow
{
    public TerminalWindow(TerminalWindowViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}

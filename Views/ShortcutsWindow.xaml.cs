using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.ViewModels;

namespace ClaudeAccountSwitcher.Views;

public sealed partial class ShortcutsWindow : ThemedWindow
{
    public ShortcutsWindow()
    {
        InitializeComponent();
        LocalizationManager.Instance.LanguageChanged += Relist;
        Closed += (_, _) => LocalizationManager.Instance.LanguageChanged -= Relist;

        void Relist() => DataContext = new ShortcutsViewModel(); // 글은 만들 때의 언어로 적힌다
    }
}

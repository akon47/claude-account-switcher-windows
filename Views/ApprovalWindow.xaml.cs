using System.Windows;
using System.Windows.Media;
using ClaudeAccountSwitcher.Controls;

namespace ClaudeAccountSwitcher.Views;

public sealed partial class ApprovalWindow : Window
{
    public ApprovalWindow() => InitializeComponent();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TextClarity.Apply(this, VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        TextClarity.Apply(this, newDpi);
    }
}

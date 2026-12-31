using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.ViewModels;

namespace ClaudeAccountSwitcher.Views;

/// <summary>업데이트 창. 열리면 뷰모델이 시작하고, 어떻게 닫히든 받던 것을 취소한다.</summary>
public partial class UpdateWindow : ThemedWindow
{
    public UpdateWindow(UpdateWindowViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        viewModel.CloseRequested += Close;
        Loaded += async (_, _) => await viewModel.StartAsync();
        Closing += (_, _) => viewModel.OnClosing();
        LocalizationManager.Instance.LanguageChanged += viewModel.RefreshTexts;
        Closed += (_, _) =>
        {
            viewModel.CloseRequested -= Close;
            LocalizationManager.Instance.LanguageChanged -= viewModel.RefreshTexts;
        };
    }
}

/// <summary>글이 비어 있으면 자리를 차지하지 않게 한다.</summary>
public sealed class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

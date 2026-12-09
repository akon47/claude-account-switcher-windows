using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>
/// Window 가 닫힐 때 바인딩된 ICommand 를 실행하는 첨부 동작. 예: 진행률 창을 닫으면 작업을 취소.
/// 명령을 지금 실행할 수 없으면(CanExecute false — 끊으면 안 되는 단계) 닫기 자체를 막는다.
/// 코드비하인드 Closing 핸들러를 대체한다.
/// </summary>
public static class WindowClosingCommandBehavior
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command", typeof(ICommand), typeof(WindowClosingCommandBehavior),
        new PropertyMetadata(null, OnCommandChanged));

    public static ICommand? GetCommand(DependencyObject o) => (ICommand?)o.GetValue(CommandProperty);

    public static void SetCommand(DependencyObject o, ICommand? value) => o.SetValue(CommandProperty, value);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window) return;

        window.Closing -= OnClosing;
        if (e.NewValue is ICommand) window.Closing += OnClosing;
    }

    private static void OnClosing(object? sender, CancelEventArgs e)
    {
        if (GetCommand((DependencyObject)sender!) is not { } command) return;
        if (command.CanExecute(null)) command.Execute(null);
        else e.Cancel = true;
    }
}

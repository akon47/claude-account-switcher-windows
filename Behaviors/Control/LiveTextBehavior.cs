using System.Windows;
using System.Windows.Controls;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>
/// 조합 중인 글자도 곧바로 바인딩에 넘기는 첨부 동작(치는 대로 찾는 칸). WPF 는 입력기로 글자를 조합하는 동안
/// <c>UpdateSourceTrigger=PropertyChanged</c> 여도 값을 넘기지 않는다 — 한글은 마지막 글자가 늘 조합 중이라 그 글자가 빠진 채 찾게 된다.
/// </summary>
public static class LiveTextBehavior
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(LiveTextBehavior), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject o) => (bool)o.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject o, bool value) => o.SetValue(IsEnabledProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;

        box.TextChanged -= OnTextChanged;
        if ((bool)e.NewValue) box.TextChanged += OnTextChanged;
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e) =>
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
}

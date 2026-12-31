using System.Windows;
using System.Windows.Controls;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>이 ScrollViewer 의 가로 자리를 다른 ScrollViewer(<see cref="SourceProperty"/>)에 맞추는 첨부 동작 — 목록의 머리줄이 본문을 따라간다.</summary>
public static class HorizontalScrollSyncBehavior
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(ScrollViewer), typeof(HorizontalScrollSyncBehavior), new PropertyMetadata(null, OnSourceChanged));

    public static ScrollViewer? GetSource(DependencyObject o) => (ScrollViewer?)o.GetValue(SourceProperty);

    public static void SetSource(DependencyObject o, ScrollViewer? value) => o.SetValue(SourceProperty, value);

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // 둘은 한 템플릿 안에 있어 수명이 같다 — 떼어 낼 일이 없다.
        if (d is ScrollViewer follower && e.NewValue is ScrollViewer source)
            source.ScrollChanged += (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, source)) follower.ScrollToHorizontalOffset(source.HorizontalOffset);
            };
    }
}

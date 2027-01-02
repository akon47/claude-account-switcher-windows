using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClaudeAccountSwitcher.Behaviors;

/// <summary>글과 그 안에서 칠해 보일 자리.</summary>
public sealed record TextSpan(string Text, int Start, int Length);

/// <summary>
/// 글 상자에 글을 넣고 그 안의 한 자리를 칠해, 그 자리가 보이게 굴리는 첨부 동작(찾은 글을 보일 때).
/// 글 상자의 선택으로 칠하지 않는다 — WPF 는 포커스를 받은 적이 없는 상자의 선택을 그리지 않고, 잠깐 포커스를 줬다 빼면 찾을 글을 치던
/// 한글 조합이 끊긴다. 덧그리므로 상자를 <see cref="AdornerDecorator"/> 로 감싸 둔다.
/// </summary>
public static class TextSpanBehavior
{
    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(TextSpan), typeof(TextSpanBehavior), new PropertyMetadata(null, OnChanged));

    private static readonly DependencyProperty MarkProperty = DependencyProperty.RegisterAttached(
        "Mark", typeof(SpanMark), typeof(TextSpanBehavior), new PropertyMetadata(null));

    public static TextSpan? GetSpan(DependencyObject o) => (TextSpan?)o.GetValue(SpanProperty);

    public static void SetSpan(DependencyObject o, TextSpan? value) => o.SetValue(SpanProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;

        var span = e.NewValue as TextSpan;
        if (!ReferenceEquals((e.OldValue as TextSpan)?.Text, span?.Text)) box.Text = span?.Text ?? "";
        // 글이 놓인 뒤에야 그 자리가 몇 줄째인지 안다.
        box.Dispatcher.InvokeAsync(() => Show(box, span), DispatcherPriority.Background);
    }

    private static void Show(TextBox box, TextSpan? span)
    {
        if (!ReferenceEquals(GetSpan(box), span)) return;
        if (box.GetValue(MarkProperty) is not SpanMark mark)
        {
            if (AdornerLayer.GetAdornerLayer(box) is not { } layer) return;
            box.SetValue(MarkProperty, mark = new SpanMark(box));
            layer.Add(mark);
        }
        if (span is not null && box.GetRectFromCharacterIndex(span.Start) is { IsEmpty: false } at)
            box.ScrollToVerticalOffset(box.VerticalOffset + at.Top - (box.ViewportHeight / 3));
        mark.InvalidateVisual();
    }

    private sealed class SpanMark : Adorner
    {
        private readonly TextBox _box;

        public SpanMark(TextBox box) : base(box)
        {
            _box = box;
            IsHitTestVisible = false;
            ClipToBounds = true;
            box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
        }

        protected override void OnRender(DrawingContext drawing)
        {
            if (GetSpan(_box) is not { } span || TryFindResource("AmberBrush") is not Brush color) return;
            var brush = color.CloneCurrentValue();
            brush.Opacity = 0.35;
            Rect line = Rect.Empty;
            for (int i = span.Start; i < span.Start + span.Length && i < _box.Text.Length; i++)
            {
                Rect left = _box.GetRectFromCharacterIndex(i), right = _box.GetRectFromCharacterIndex(i, trailingEdge: true);
                if (left.IsEmpty || right.IsEmpty) continue;
                Rect letter = new(left.TopLeft, right.BottomRight);
                if (!line.IsEmpty && Math.Abs(line.Top - letter.Top) > 1) // 줄이 바뀌었다
                {
                    drawing.DrawRectangle(brush, null, line);
                    line = Rect.Empty;
                }
                line.Union(letter);
            }
            if (!line.IsEmpty) drawing.DrawRectangle(brush, null, line);
        }
    }
}

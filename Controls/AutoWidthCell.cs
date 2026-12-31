using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 폭이 Auto 인 목록 칸의 내용을 감싼다. GridView 는 Auto 폭을 처음 한 번만 재므로, 나중에 넓어진 내용(새로 생긴 행 · 나타난 버튼 ·
/// 언어를 바꿔 길어진 글)은 칸에 잘린다. 내용이 칸보다 넓어지면 칸의 폭을 다시 재게 한다.
/// </summary>
public sealed class AutoWidthCell : Decorator
{
    private bool _refitting;

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null) return default;
        Child.Measure(new Size(double.PositiveInfinity, constraint.Height));
        var wanted = Child.DesiredSize;
        if (wanted.Width > constraint.Width + 0.5 && !_refitting)
        {
            // 재는 도중에는 칸의 폭을 바꿀 수 없다.
            _refitting = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Refit);
        }
        return new Size(Math.Min(wanted.Width, constraint.Width), wanted.Height);
    }

    private void Refit()
    {
        _refitting = false;
        DependencyObject? node = this;
        while (node is not null and not GridViewRowPresenter) node = VisualTreeHelper.GetParent(node);
        if (node is not GridViewRowPresenter { Columns: { } columns }) return;
        foreach (var column in columns.Where(c => double.IsNaN(c.Width)))
        {
            column.Width = column.ActualWidth; // 값이 바뀌어야 다시 잰다
            column.Width = double.NaN;
        }
    }
}

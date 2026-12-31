using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using ClaudeAccountSwitcher.ViewModels;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 둘로 나눈 칸(<see cref="PaneSplit"/>)의 화면: 첫째 칸 · 끌 수 있는 경계 · 둘째 칸. 좌우냐 상하냐는 모델이 정한다.
/// 경계를 끌면 두 칸의 비율이 바뀌고(한쪽이 너무 작아지지 않게 막는다), 두 번 누르면 반반으로 돌아간다.
/// 칸의 내용은 모델 종류에 맞는 템플릿이 그린다(나눈 칸 안에 또 나눈 칸이 올 수 있다).
/// </summary>
public sealed class PaneSplitView : Grid
{
    /// <summary>경계의 두께(DIP). 가운데 1px 만 선으로 보이고 나머지는 잡기 쉽게 넓힌 자리다.</summary>
    private const double SplitterSize = 5;

    /// <summary>칸 하나의 가장 작은 크기(DIP). 탭 줄과 터미널 몇 줄은 보여야 한다.</summary>
    private const double MinPaneSize = 120;

    private PaneSplit? _split;

    public PaneSplitView()
    {
        DataContextChanged += (_, _) => Build();
    }

    private void Build()
    {
        if (_split is not null) _split.PropertyChanged -= OnSplitChanged;
        Children.Clear();
        ColumnDefinitions.Clear();
        RowDefinitions.Clear();

        _split = DataContext as PaneSplit;
        if (_split is null) return;
        _split.PropertyChanged += OnSplitChanged;
        bool sideBySide = _split.Orientation == Orientation.Horizontal;

        if (sideBySide)
        {
            ColumnDefinitions.Add(new ColumnDefinition { MinWidth = MinPaneSize });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SplitterSize) });
            ColumnDefinitions.Add(new ColumnDefinition { MinWidth = MinPaneSize });
        }
        else
        {
            RowDefinitions.Add(new RowDefinition { MinHeight = MinPaneSize });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(SplitterSize) });
            RowDefinitions.Add(new RowDefinition { MinHeight = MinPaneSize });
        }
        ApplyRatio();

        Add(Pane(nameof(PaneSplit.First)), 0, sideBySide);
        Add(Splitter(sideBySide), 1, sideBySide);
        Add(Pane(nameof(PaneSplit.Second)), 2, sideBySide);
    }

    private void Add(UIElement element, int index, bool sideBySide)
    {
        if (sideBySide) SetColumn(element, index);
        else SetRow(element, index);
        Children.Add(element);
    }

    private static ContentPresenter Pane(string path)
    {
        ContentPresenter presenter = new();
        presenter.SetBinding(ContentPresenter.ContentProperty, new Binding(path));
        return presenter;
    }

    private GridSplitter Splitter(bool sideBySide)
    {
        GridSplitter splitter = new()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = sideBySide ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Cursor = sideBySide ? Cursors.SizeWE : Cursors.SizeNS,
            Focusable = false,
            SnapsToDevicePixels = true,
        };
        splitter.SetResourceReference(BackgroundProperty, "CharcoalGrayBrush");
        splitter.DragCompleted += OnDragCompleted;
        splitter.MouseDoubleClick += (_, _) =>
        {
            if (_split is not null) _split.Ratio = 0.5;
        };
        return splitter;
    }

    // 끄는 동안에는 화면만 따라가고(터미널은 크기 바꿈을 모아서 한 번만 알린다), 놓을 때 비율을 모델에 적는다.
    private void OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_split is null) return;
        bool sideBySide = _split.Orientation == Orientation.Horizontal;
        double first = sideBySide ? ColumnDefinitions[0].ActualWidth : RowDefinitions[0].ActualHeight;
        double second = sideBySide ? ColumnDefinitions[2].ActualWidth : RowDefinitions[2].ActualHeight;
        if (first + second <= 0) return;
        _split.Ratio = Math.Clamp(first / (first + second), TerminalWorkspace.MinRatio, TerminalWorkspace.MaxRatio);
        ApplyRatio(); // 비율이 그대로면(이미 끝까지 간 경계를 더 끌었다) 바뀌었다는 소식이 없다 — 끌린 화면을 되돌린다
    }

    private void OnSplitChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaneSplit.Ratio)) ApplyRatio();
    }

    private void ApplyRatio()
    {
        if (_split is null) return;
        GridLength first = new(_split.Ratio, GridUnitType.Star), second = new(1 - _split.Ratio, GridUnitType.Star);
        if (_split.Orientation == Orientation.Horizontal)
        {
            ColumnDefinitions[0].Width = first;
            ColumnDefinitions[2].Width = second;
        }
        else
        {
            RowDefinitions[0].Height = first;
            RowDefinitions[2].Height = second;
        }
    }
}

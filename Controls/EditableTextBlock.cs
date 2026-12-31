using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ClaudeAccountSwitcher.Controls;

/// <summary>
/// 더블클릭하면 인라인 편집(TextBox)으로 전환되는 텍스트 컨트롤.
/// Enter 또는 포커스 잃음 = 확정(AcceptCommand 실행), Esc = 취소(원래 값 복원).
/// </summary>
[TemplatePart(Name = PartTextBlock, Type = typeof(TextBlock))]
[TemplatePart(Name = PartTextBox, Type = typeof(TextBox))]
public sealed class EditableTextBlock : Control
{
    private const string PartTextBlock = "PART_TextBlock";
    private const string PartTextBox = "PART_TextBox";

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(EditableTextBlock),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>고치는 중인지. 이 컨트롤만 바꾸지만, VM 이 받아 보게(OneWayToSource) 읽기 전용으로 두지 않는다 — 읽기 전용 속성에는 바인딩을 걸 수 없다.</summary>
    public static readonly DependencyProperty IsEditingProperty = DependencyProperty.Register(
        nameof(IsEditing), typeof(bool), typeof(EditableTextBlock), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty AcceptCommandProperty = DependencyProperty.Register(
        nameof(AcceptCommand), typeof(ICommand), typeof(EditableTextBlock), new PropertyMetadata(null));

    public static readonly DependencyProperty AcceptCommandParameterProperty = DependencyProperty.Register(
        nameof(AcceptCommandParameter), typeof(object), typeof(EditableTextBlock), new PropertyMetadata(null));

    /// <summary>더블클릭으로 편집을 시작할지(기본 true). 관리 창 목록은 행 더블클릭이 전환이라 끄고 F2·메뉴로만 편집한다.</summary>
    public static readonly DependencyProperty EditOnDoubleClickProperty = DependencyProperty.Register(
        nameof(EditOnDoubleClick), typeof(bool), typeof(EditableTextBlock), new PropertyMetadata(true));

    /// <summary>true 가 되면 편집을 시작하고 스스로 false 로 되돌린다(VM 의 "이름 바꾸기" 메뉴가 켠다).</summary>
    public static readonly DependencyProperty IsEditRequestedProperty = DependencyProperty.Register(
        nameof(IsEditRequested), typeof(bool), typeof(EditableTextBlock),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsEditRequestedChanged));

    public bool EditOnDoubleClick
    {
        get => (bool)GetValue(EditOnDoubleClickProperty);
        set => SetValue(EditOnDoubleClickProperty, value);
    }

    public bool IsEditRequested
    {
        get => (bool)GetValue(IsEditRequestedProperty);
        set => SetValue(IsEditRequestedProperty, value);
    }

    private static void OnIsEditRequestedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not EditableTextBlock etb || e.NewValue is not true) return;
        // 메뉴가 닫히며 포커스가 돌아온 뒤에 편집을 시작해야 TextBox 가 포커스를 잃고 곧바로 확정되지 않는다.
        etb.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            etb.BeginEdit();
            etb.SetCurrentValue(IsEditRequestedProperty, false);
        });
    }

    private TextBox? _textBox;
    private string? _originalText;
    private bool _committing;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsEditing
    {
        get => (bool)GetValue(IsEditingProperty);
        set => SetCurrentValue(IsEditingProperty, value);
    }

    public ICommand? AcceptCommand
    {
        get => (ICommand?)GetValue(AcceptCommandProperty);
        set => SetValue(AcceptCommandProperty, value);
    }

    public object? AcceptCommandParameter
    {
        get => GetValue(AcceptCommandParameterProperty);
        set => SetValue(AcceptCommandParameterProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (_textBox is not null)
        {
            _textBox.LostKeyboardFocus -= OnTextBoxLostFocus;
            _textBox.KeyDown -= OnTextBoxKeyDown;
        }

        _textBox = GetTemplateChild(PartTextBox) as TextBox;

        if (_textBox is not null)
        {
            _textBox.LostKeyboardFocus += OnTextBoxLostFocus;
            _textBox.KeyDown += OnTextBoxKeyDown;
        }
    }

    // 셀 전체(투명 배경 포함)에서 더블클릭을 받아 편집을 시작한다. 글자 위만 반응하던 기존 동작의 사각지대를 없앤다.
    // (행 더블클릭=전환과의 충돌은 DoubleClickCommandBehavior 가 이름 셀 출처를 보고 막는다 — Handled 로는 못 막음.)
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2 && !IsEditing && EditOnDoubleClick)
        {
            e.Handled = true;
            BeginEdit();
        }
    }

    /// <summary>편집 모드로 들어간다(더블클릭 또는 F2). 이미 편집 중이면 무시.</summary>
    public void BeginEdit()
    {
        if (IsEditing) return;
        _originalText = Text;
        IsEditing = true;

        // 템플릿 트리거로 TextBox가 보이게 된 뒤 포커스/전체선택
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _textBox?.Focus();
            _textBox?.SelectAll();
        });
    }

    private void OnTextBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!IsOwnMenu(e.NewFocus)) Commit();
    }

    // 입력칸의 우클릭 메뉴(잘라내기 · 붙여넣기)가 포커스를 가져간 것은 고치기를 끝낸 것이 아니다. 메뉴가 닫히면 돌아온다.
    private bool IsOwnMenu(IInputElement? focus)
    {
        for (var node = focus as DependencyObject; node is not null; node = LogicalTreeHelper.GetParent(node))
            if (node is ContextMenu menu) return ReferenceEquals(menu.PlacementTarget, _textBox);
        return false;
    }

    private void OnTextBoxKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                Commit();
                e.Handled = true;
                break;
            case Key.Escape:
                CancelEdit();
                e.Handled = true;
                break;
        }
    }

    private void Commit()
    {
        if (!IsEditing || _committing) return;
        _committing = true;
        try
        {
            // 값이 바뀐 경우에만 확정 커맨드 실행 (Text는 양방향 바인딩으로 이미 최신). 끝났다고 알리기 전에 한다 — 그 소식에 VM 이 고친 글을 비운다.
            if (Text != _originalText && AcceptCommand?.CanExecute(AcceptCommandParameter) == true)
                AcceptCommand.Execute(AcceptCommandParameter);
        }
        finally
        {
            _committing = false;
            IsEditing = false;
        }
    }

    private void CancelEdit()
    {
        if (!IsEditing) return;
        SetCurrentValue(TextProperty, _originalText); // 원래 값 복원
        IsEditing = false;
    }
}

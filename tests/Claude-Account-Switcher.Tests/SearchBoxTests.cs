using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>검색 칸: 안내 글은 친 글과 같은 자리에서 시작하고, 조합 중인 한글도 곧바로 찾는다.</summary>
[Collection("AppPaths")]
public sealed class SearchBoxTests(ITestOutputHelper output)
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static Task WithBox(Func<TextBox, FindViewModel, Task> check) => UiThread.Run(async () =>
    {
        FindViewModel vm = new("t", () => [new ChatText(true, DateTime.Now, "안녕하세요")]);
        TextBox box = new() { Style = (Style)Application.Current.FindResource("SearchBoxStyle"), Tag = "안녕", DataContext = vm, Width = 300 };
        box.SetBinding(TextBox.TextProperty, new Binding("SearchText") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        using HwndSource window = new(new HwndSourceParameters("search") { WindowStyle = 0, Width = 320, Height = 60 });
        window.RootVisual = new Grid { Children = { box } };
        box.UpdateLayout();
        await check(box, vm);
    });

    [Fact]
    public Task The_hint_starts_where_the_typed_text_starts() => WithBox((box, _) =>
    {
        var hint = (TextBlock)box.Template.FindName("Tb_Placeholder", box);
        Assert.True(hint.IsVisible || hint.Visibility == Visibility.Visible);
        Point at = hint.TranslatePoint(new(0, 0), box);
        double height = hint.ActualHeight;
        box.Text = "안녕";
        box.UpdateLayout();
        Rect typed = box.GetRectFromCharacterIndex(0);
        output.WriteLine($"hint={at} h={height} typed={typed}");
        Assert.Equal(typed.Left, at.X, 1);
        Assert.Equal(typed.Top, at.Y, 1);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_letter_still_being_composed_is_searched() => WithBox(async (box, vm) =>
    {
        Keyboard.Focus(box);
        await UiThread.Settle(); // 입력기와 이어지는 일은 한가할 때 된다
        object editor = typeof(System.Windows.Controls.Primitives.TextBoxBase).GetProperty("TextEditor", Any)!.GetValue(box)!;
        object store = editor.GetType().GetProperty("TextStore", Any)!.GetValue(editor)!;
        FieldInfo composing = store.GetType().GetField("_isComposing", Any)!;
        composing.SetValue(store, true); // 입력기가 글자를 조합하는 중
        try
        {
            box.Text = "안녕";
            Assert.Equal("안녕", vm.SearchText);

            Behaviors.LiveTextBehavior.SetIsEnabled(box, false); // 이 동작이 없으면 WPF 는 넘기지 않는다
            box.Text = "안녕하";
            Assert.Equal("안녕", vm.SearchText);
        }
        finally { composing.SetValue(store, false); }
    });
}

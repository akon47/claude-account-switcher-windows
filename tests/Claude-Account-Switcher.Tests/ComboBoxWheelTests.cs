using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Xml.Linq;
using ClaudeAccountSwitcher.Behaviors;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>펼침 목록에서 값을 고른 뒤 휠을 굴려도 값이 바뀌지 않는 것.</summary>
public sealed class ComboBoxWheelTests
{
    [Theory]
    [InlineData(-120)]
    [InlineData(120)]
    public void Wheel_over_a_closed_list_keeps_the_value_and_scrolls_the_page(int delta)
    {
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() =>
        {
            try { Check(delta); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    // 시험 프로그램 안에서는 앱의 스타일 사전을 불러올 수 없어 파일에서 확인한다: 모든 펼침 목록이 쓰는 스타일이 이 동작을 켠다.
    [Fact]
    public void Every_list_uses_it()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var style = XDocument.Load(Path.Combine(Root(), "Theme", "Controls", "ComboBox.xaml")).Root!.Elements()
            .Single(e => e.Attribute(x + "Key") is null && (string?)e.Attribute("TargetType") == "{x:Type ComboBox}");
        Assert.Contains(style.Elements(), e =>
            (string?)e.Attribute("Property") == "behaviors:ComboBoxWheelBehavior.IsIgnoredWhenClosed" && (string?)e.Attribute("Value") == "True");
    }

    private static string Root([CallerFilePath] string thisFile = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    private static void Check(int delta)
    {
        ComboBox box = new() { ItemsSource = new[] { 24, 30, 60 }, SelectedItem = 30 };
        ComboBoxWheelBehavior.SetIsIgnoredWhenClosed(box, true);
        StackPanel page = new();
        page.Children.Add(box);
        int scrolled = 0;
        page.MouseWheel += (_, _) => scrolled++;

        using HwndSource window = new(new HwndSourceParameters("combo") { WindowStyle = 0, Width = 200, Height = 100 }); // 보이지 않는 창
        window.RootVisual = page;
        Keyboard.Focus(box);
        Assert.True(box.IsKeyboardFocusWithin);

        // 진짜 입력처럼: 앞 단계에서 아무도 처리하지 않았을 때만 다음 단계가 온다.
        MouseWheelEventArgs preview = new(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        box.RaiseEvent(preview);
        if (!preview.Handled) box.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });

        Assert.Equal(30, box.SelectedItem);
        Assert.Equal(1, scrolled);
    }
}

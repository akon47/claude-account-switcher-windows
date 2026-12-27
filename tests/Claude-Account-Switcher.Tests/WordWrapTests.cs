using Xunit;
using System.Windows;
using ClaudeAccountSwitcher.Controls;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>글을 낱말 사이에서만 줄 바꾸는 것과, 줄을 바꾼 글에서 복사한 글이 원래 글 그대로인 것.</summary>
public sealed class WordWrapTests
{
    // 글자 하나의 폭을 1 로 친다.
    private static string Wrap(string text, double width) => WordWrap.Wrap(text, width, line => line.Length);

    [Theory]
    [InlineData("계정과 설정은 그대로예요.", 8, "계정과 설정은\n그대로예요.")] // 낱말 가운데("그대로/예요")에서 끊지 않는다
    [InlineData("짧은 글", 10, "짧은 글")]
    [InlineData("첫 줄\r\n둘째 줄", 10, "첫 줄\n둘째 줄")]
    [InlineData("\n\n앞의 빈 줄", 20, "\n\n앞의 빈 줄")]
    [InlineData("띄어쓰지않은긴낱말", 4, "띄어쓰지\n않은긴낱\n말")]
    [InlineData("", 10, "")]
    public void Breaks_only_between_words(string text, double width, string expected) => Assert.Equal(expected, Wrap(text, width));

    [Theory]
    [InlineData("한글이 들어 있는 글", true)]
    [InlineData("Claude 설정", true)]
    [InlineData("アカウントを追加すると、ここに表示されます。", false)]
    [InlineData("添加账户后会显示在这里。", false)]
    [InlineData("Plain English text", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Applies_only_to_korean(string? text, bool expected) => Assert.Equal(expected, WordWrap.Applies(text));

    [Fact]
    public void Copying_from_wrapped_text_gives_back_the_original()
    {
        const string text = "터미널에서  이 명령을 돌려 주세요:\nirm https://example.com/install.ps1 | iex \n\n 끝나면 다시 눌러요.";
        for (int width = 1; width <= 60; width++)
        {
            string wrapped = Wrap(text, width);
            Assert.Equal(text.Trim(), WordWrap.SourceRange(text, wrapped, 0, wrapped.Length).Trim());

            // 일부만 골라도 우리가 넣은 줄바꿈은 섞이지 않는다.
            int start = wrapped.IndexOf("irm", StringComparison.Ordinal), end = wrapped.IndexOf("iex", StringComparison.Ordinal);
            if (start >= 0 && end >= 0) Assert.Equal("irm https://example.com/install.ps1 | iex", WordWrap.SourceRange(text, wrapped, start, end + 3 - start));
        }
        Assert.Equal("", WordWrap.SourceRange(text, text, 3, 0));
    }

    [Fact]
    public void Text_box_wraps_words_and_copies_the_original()
    {
        const string text = "이 명령을 터미널에 붙여 넣어 주세요: irm https://example.com/install.ps1 | iex";
        string? shown = null, copied = null;
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                WordWrapTextBox box = new() { Source = text, Width = 160 };
                box.Measure(new Size(160, double.PositiveInfinity));
                box.Arrange(new Rect(box.DesiredSize));
                box.UpdateLayout();
                shown = box.Text;
                box.SelectAll();
                DataObject data = new();
                box.RaiseEvent(new DataObjectCopyingEventArgs(data, isDragDrop: false)); // 클립보드는 건드리지 않는다
                copied = (string)data.GetData(DataFormats.UnicodeText);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Contains('\n', shown!);
        Assert.Equal(text, copied);
    }
}

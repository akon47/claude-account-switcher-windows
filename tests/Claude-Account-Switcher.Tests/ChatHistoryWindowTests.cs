using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>대화 기록 창의 글과 버튼이 14개 언어에서 잘리지 않는지 진짜 창으로 잰다.</summary>
[Collection("AppPaths")]
public class ChatHistoryWindowTests
{
    private static LocalizationManager L => LocalizationManager.Instance;

    private static void InEveryLanguage(Action<SessionBrowserWindow, string> check) => WpfHost.Run(() =>
    {
        using var h = new FakeHome();
        string was = L.Culture;
        try
        {
            ProfileStore store = new();
            Profile a = store.SignedIn("a");
            foreach (int days in (int[])[0, 21, 27, 29]) // 보관 기간 30일: 21일 뒤부터 "N일 후 삭제"
                File.SetLastWriteTime(Chats.Write(a.ConfigDir, Chats.NewId(), Chats.Folder, Chats.User("hello")), DateTime.Now.AddDays(-days).AddMinutes(-1));
            foreach (var language in LocalizationManager.Available)
            {
                L.Culture = language.Culture;
                SessionBrowserViewModel vm = new(store, new SessionStore(), null!, null!);
                var window = WpfHost.Show(new SessionBrowserWindow { DataContext = vm });
                for (int i = 0; i < 100 && (vm.IsBusy || vm.Sessions.Count == 0); i++) WpfHost.Wait(20);
                WpfHost.Wait(100);
                check(window, language.Culture);
                window.Close();
            }
        }
        finally { L.Culture = was; }
    });

    private static double WidthOf(TextBlock text)
    {
        FormattedText full = new(text.Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, null, TextFormatting(text), 1);
        return full.WidthIncludingTrailingWhitespace;
    }

    private static TextFormattingMode TextFormatting(TextBlock text) => TextOptions.GetTextFormattingMode(text);

    [Fact]
    public void Nothing_is_cut_off_in_any_language()
    {
        List<string> cut = [];
        InEveryLanguage((window, language) =>
        {
            var rows = WpfHost.All<ListViewItem>(window).ToList();
            Assert.Equal(4, rows.Count);
            foreach (var row in rows)
            {
                var cell = (FrameworkElement)VisualTreeHelper.GetChild(WpfHost.All<GridViewRowPresenter>(row).First(), 2);
                double needs = WpfHost.All<TextBlock>(cell).Where(t => t.IsVisible).Sum(t => WidthOf(t) + t.Margin.Left);
                if (needs > cell.ActualWidth) cut.Add($"{language}: last used needs {needs:0} of {cell.ActualWidth:0}");
            }
            var search = (TextBox)window.FindName("Search");
            var hint = WpfHost.All<TextBlock>(search).First(t => t.Text == L["SessSearchHint"]);
            double room = search.ActualWidth - hint.TranslatePoint(default, search).X;
            if (WidthOf(hint) > room) cut.Add($"{language}: search hint needs {WidthOf(hint):0} of {room:0}");

            // 가장 좁은 창에서도 버튼이 창 안에 있다
            window.Width = window.MinWidth;
            WpfHost.Wait(100);
            foreach (string text in (string[])[L["SessResume"], L["SessImportMenu"]])
            {
                var button = WpfHost.All<Button>(window).First(b => b.Content as string == text || WpfHost.All<TextBlock>(b).Any(t => t.Text == text));
                double right = button.TranslatePoint(new Point(button.ActualWidth, 0), window).X;
                if (right > window.ActualWidth - 15) cut.Add($"{language}: [{text}] ends at {right:0} of {window.ActualWidth - 16:0}");
            }
            foreach (var box in WpfHost.All<ComboBox>(window))
                if (box.ActualWidth < 60) cut.Add($"{language}: account box is {box.ActualWidth:0} wide");
        });
        Assert.Empty(cut);
    }

    /// <summary>설정 창에서 나란히 고르는 단추(테마 · 창 배경 · 권한 확인 등)가 가장 좁은 창에서도 끝까지 보인다.</summary>
    [Fact]
    public void No_choice_in_the_settings_is_cut_off_in_any_language() => WpfHost.Run(() =>
    {
        using var h = new FakeHome();
        string was = L.Culture;
        List<string> cut = [];
        try
        {
            ProfileStore store = new();
            store.SignedIn("a");
            foreach (var language in LocalizationManager.Available)
            {
                L.Culture = language.Culture;
                using var provider = Services(store);
                var window = WpfHost.Show(new SettingsWindow { DataContext = provider.GetRequiredService<SettingsViewModel>() });
                window.Width = window.MinWidth;
                WpfHost.Wait(100);
                var choices = WpfHost.All<RadioButton>(window).Where(b => b.IsVisible).ToList();
                Assert.True(choices.Count >= 6);
                foreach (var choice in choices)
                {
                    // 잘린 것은 배치 자리(clip)나 바깥 칸보다 넓다
                    var clip = LayoutInformation.GetLayoutClip(choice)?.Bounds.Width ?? choice.ActualWidth;
                    for (DependencyObject? up = VisualTreeHelper.GetParent(choice); up is FrameworkElement box and not ScrollContentPresenter; up = VisualTreeHelper.GetParent(up))
                    {
                        double right = choice.TranslatePoint(new Point(choice.ActualWidth, 0), box).X;
                        double room = LayoutInformation.GetLayoutClip(box)?.Bounds.Right ?? box.ActualWidth;
                        if (right > room + 0.5 || clip < choice.ActualWidth - 0.5) { cut.Add($"{language.Culture}: {choice.Content} {right:0} of {room:0}"); break; }
                    }
                }
                window.Close();
            }
        }
        finally { L.Culture = was; }
        Assert.True(cut.Count == 0, string.Join("\n", cut));
    });

    private static ServiceProvider Services(ProfileStore store) => new ServiceCollection()
        .AddSingleton(store).AddSingleton<ClaudeCliService>().AddSingleton<SessionStore>().AddSingleton<UsageService>().AddSingleton<TerminalService>()
        .AddSingleton<LaunchService>().AddSingleton<UpdateCoordinator>().AddSingleton<ApprovalService>().AddSingleton(ScriptedDialogs.Create().Service).AddSingleton<SettingsViewModel>()
        .BuildServiceProvider();

    /// <summary>설정 창의 보관 기간: 적용하지 못한 계정이 있으면 "모든 계정에 적용했어요"라고 하지 않는다. 연달아 바꾸면 마지막 것이 남는다.</summary>
    [Theory]
    [InlineData("{}", true)]
    [InlineData("{ \"model\": \"opus\" \"theme\": \"dark\" }", false)]
    public void The_settings_window_tells_whether_the_period_was_applied(string settings, bool applied) => WpfHost.Run(() =>
    {
        using var h = new FakeHome();
        ProfileStore store = new();
        Profile a = store.SignedIn("a");
        store.Data.SessionRetentionDays = 45; // 선택지에 없는 값
        File.WriteAllText(Path.Combine(a.ConfigDir, "settings.json"), settings);
        using var provider = Services(store);
        SettingsViewModel vm = provider.GetRequiredService<SettingsViewModel>();
        Assert.Equal(45, vm.SelectedRetention!.Days);
        Assert.Contains(vm.SelectedRetention, vm.RetentionOptions);

        foreach (int days in (int[])[90, 180, 365]) vm.SelectedRetention = vm.RetentionOptions.Single(o => o.Days == days);
        for (int i = 0; i < 200 && vm.RetentionStatus == L["SetApplying"]; i++) WpfHost.Wait(20);

        Assert.Equal(applied ? L["RetentionApplied"] : L.Tr("RetentionFailed", "a"), vm.RetentionStatus);
        Assert.Equal(applied ? 365 : SessionRetention.ClaudeDefaultDays, SessionRetention.EffectiveDays(a.ConfigDir));
    });
}

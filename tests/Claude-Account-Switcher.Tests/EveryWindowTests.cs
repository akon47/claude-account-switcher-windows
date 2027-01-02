using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>모든 창을 14개 언어로, 처음 크기와 가장 좁은 크기로 띄워 글과 단추가 잘리거나 서로 겹치지 않는지 그려진 자리로 잰다.</summary>
[Collection("AppPaths")]
public sealed class EveryWindowTests
{
    private static LocalizationManager L => LocalizationManager.Instance;

    public static TheoryData<string> Pages =>
    [
        "main", "settings", "sessions", "keepalive", "skip", "confirm", "choose", "input", "progress", "find", "shortcuts", "usage", "approval", "apikey", "apikey-edit",
        "update", "update-downloading", "update-applying", "update-uptodate", "update-error", "pill", "tabs", "terminal-tasks", "terminal-new", "terminal-changes", "terminal-nogit",
    ];

    [Theory]
    [MemberData(nameof(Pages))]
    public void Nothing_is_cut_off_or_overlaps(string page) => WpfHost.Run(() =>
    {
        using FakeHome home = new();
        using var git = page.StartsWith("terminal-") ? new GitRig() : null;
        string was = L.Culture, cli = Path.Combine(home.Root, "claude.cmd");
        File.WriteAllText(cli, "@echo 2.1.400\r\n");
        ClaudeCli.PathOverride = cli;
        SortedSet<string> problems = [];
        try
        {
            git?.Write("a.txt", "changed\n");
            git?.Write("folder/with/a/rather/long/path/to/a-new-file-with-a-long-name.txt", "new\n");
            foreach (var language in LocalizationManager.Available)
            {
                L.Culture = language.Culture;
                using var services = (ServiceProvider)typeof(App).GetMethod("BuildServiceProvider", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
                var store = services.GetRequiredService<ProfileStore>();
                store.Load();
                DemoData.Fill(store, services.GetRequiredService<UsageService>());
                (store.Data.ShareConfig, store.Data.AutoUpdateCli) = (false, false);
                var window = WpfHost.Show(Create(page, services, git?.Work ?? home.Root));
                if (window is MainWindow) services.GetRequiredService<MainViewModel>().ReloadFromStore();
                WpfHost.Wait(page.StartsWith("terminal-") ? 900 : 200);
                WpfHost.Wait(page.StartsWith("terminal-") ? 400 : 0); // 밀려 들어오는 움직임이 끝나게
                foreach (bool narrow in (bool[])[false, true])
                {
                    if (narrow)
                    {
                        if (window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize || window.SizeToContent != SizeToContent.Manual) break;
                        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
                        WpfHost.Wait(150);
                    }
                    foreach (string p in Problems(window)) problems.Add($"{p}  [{language.Culture}{(narrow ? " 좁게" : "")}]");
                }
                window.Close();
            }
        }
        finally { (L.Culture, ClaudeCli.PathOverride) = (was, null); }
        Assert.True(problems.Count == 0, page + "\n" + string.Join("\n", problems));
    });

    private static Window Create(string page, ServiceProvider services, string repository)
    {
        var store = services.GetRequiredService<ProfileStore>();
        switch (page)
        {
            case "settings": return new SettingsWindow { DataContext = services.GetRequiredService<SettingsViewModel>() };
            case "sessions":
                foreach (int days in (int[])[0, 21, 27, 29])
                    File.SetLastWriteTime(Chats.Write(store.Data.Profiles[0].ConfigDir, Chats.NewId(), Chats.Folder, Chats.User("Fix the login redirect after signing in")), DateTime.Now.AddDays(-days));
                return new SessionBrowserWindow { DataContext = services.GetRequiredService<SessionBrowserViewModel>() };
            case "keepalive":
                KeepAliveDialogViewModel keep = new() { ProfileName = "Claude" };
                keep.LoadFrom(true, new KeepAliveSchedule { FirstResetAt = new TimeSpan(11, 0, 0), WindowsPerDay = 3 });
                return new KeepAliveDialog { DataContext = keep };
            case "skip": return new SkipPermissionsDialog { DataContext = new SkipPermissionsDialogViewModel { ProfileName = "Personal" } };
            case "confirm":
                return new MessageDialog { DataContext = new MessageDialogViewModel { Title = L["SessResumeTitle"], Kind = MessageDialogKind.Question, OkTextOverride = L["SessReplaceUseSelected"], CancelTextOverride = L.Tr("SessReplaceKeep", "Work"), Message = L.Tr("SessReplaceAsk", "Work", "1", "2") } };
            case "choose":
                return new MessageDialog { DataContext = new MessageDialogViewModel { Title = L["TermRunTitle"], Kind = MessageDialogKind.Question, OkTextOverride = L["TermRunOk"], OtherText = L["TermRunAdmin"], Message = L.Tr("TermRunAskReuse", L.Tr("TermRunAdminNote", @"C:\work\shop") + "\n\nnpm test", L["TermShellTab"]) } };
            case "input": return new InputDialog { DataContext = new InputDialogViewModel { Title = L["CtxRename"], Message = L["ColName"], Hint = L["TipRename"] } };
            case "progress": return new ProgressDialog { DataContext = new ProgressDialogViewModel { Status = L["UpdDownloadingTitle"], Progress = 43, Detail = "123 MB / 287 MB" } };
            case "find": return new FindWindow { DataContext = new FindViewModel("Work · shop", () => []) };
            case "shortcuts": return new ShortcutsWindow();
            case "usage": return new UsageHistoryWindow { DataContext = services.GetRequiredService<UsageHistoryViewModel>() };
            case "approval":
                TerminalSession asking = new(store.Data.Profiles[0], new ShellCommand("cmd.exe", "", repository, null), TerminalKind.Chat);
                services.GetRequiredService<ApprovalService>().Requests.Add(new ApprovalRequest(asking, "0", "Bash", "Run the unit tests", "dotnet test tests/App.Tests --configuration Release", DateTime.Now) { CanAnswer = true });
                return new ApprovalWindow { DataContext = services.GetRequiredService<ApprovalViewModel>() };
            case "apikey": return new ApiKeyDialog { DataContext = new ApiKeyDialogViewModel() };
            case "apikey-edit":
                ApiKeyDialogViewModel edit = new();
                edit.LoadFrom(new Profile { Name = "Gateway", Kind = AccountKind.ApiKey }, new ApiKeySettings("sk-sample-0000000000000000ab12", UseBearer: true, "https://gateway.example.com", "claude-sonnet-5-5"));
                return new ApiKeyDialog { DataContext = edit };
            case "pill":
                for (int i = 0; i < 4; i++)
                {
                    TerminalSession tab = new(store.Data.Profiles[i], new ShellCommand("cmd.exe", "", repository, null), TerminalKind.Chat);
                    if (i == 0) (tab.IsBusy, tab.WorkingSince) = (true, DateTime.Now.AddMinutes(-12));
                    if (i == 1) tab.Program = new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null);
                    if (i == 2) tab.HasUnread = true;
                    services.GetRequiredService<TerminalService>().Sessions.Add(tab);
                }
                var pill = services.GetRequiredService<StatusPillViewModel>();
                pill.Refresh();
                pill.IsExpanded = true;
                return new StatusPillWindow { DataContext = pill, Placement = new() };
            case "main": return services.GetRequiredService<MainWindow>();
        }
        if (page.StartsWith("update"))
        {
            var updates = services.GetRequiredService<UpdateCoordinator>();
            AppPaths.IsReadOnly = true; // 서버에 묻지 않는다
            try
            {
                updates.Available = new UpdateInfo(new Version(9, 9, 0), "v9.9.0", 58_419_555, "- feat: one (7e31edc)\n- fix: two (4402bcd)", new Dictionary<string, string>());
                var vm = services.GetRequiredService<UpdateWindowViewModel>();
                UpdateWindow window = new(vm);
                if (page.Contains('-')) typeof(App).GetMethod("ShowSampleStage", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [vm, page["update-".Length..]]);
                return window;
            }
            finally { AppPaths.IsReadOnly = false; }
        }

        var main = services.GetRequiredService<TerminalWorkspace>().Main;
        var terminals = services.GetRequiredService<TerminalService>();
        string folder = page == "terminal-nogit" ? AppPaths.UserHome : repository;
        for (int i = 0; i < 3; i++)
        {
            var tab = terminals.OpenPending(store.Data.Profiles[i], new ShellCommand("cmd.exe", "/D /C exit", folder, null), new RememberedTab { ProfileId = store.Data.Profiles[i].Id, WorkingDirectory = folder });
            TabRig.NoStart(tab);
            if (i == 1) tab.Program = new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null);
            if (i == 2) tab.HasUnread = true;
        }
        if (page == "terminal-tasks") (main.Panel.Page, main.Panel.IsOpen) = (WorkPage.Tasks, true);
        if (page == "terminal-new") main.Panel.Tasks.ComposeCommand.Execute(null);
        if (page is "terminal-changes" or "terminal-nogit") (main.Panel.Page, main.Panel.IsOpen) = (WorkPage.Changes, true);
        return new TerminalWindow(main);
    }

    private sealed record Drawn(FrameworkElement Element, string Name, Rect Ink, bool IsText);

    /// <summary>창에 그려진 것 가운데 잘린 것과 겹친 것.</summary>
    private static IEnumerable<string> Problems(Window window)
    {
        var all = (Dictionary<string, Dictionary<string, string>>)typeof(LocalizationManager).GetField("_all", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(L)!;
        HashSet<string> words = [.. all[L.Culture].Values.Where(t => t.Length > 1)];
        List<Drawn> drawn = [];
        foreach (var e in UiThread.All<FrameworkElement>(window))
        {
            bool isText = e is TextBlock { Text.Length: > 0 }; // WordWrapTextBlock 도 안에 TextBlock 을 둔다
            if (e is ToggleButton { Name: "Cmb_ToggleButton" }) continue; // 펼침 목록의 몸통(고른 값은 그 위에 놓인다)
            if (!isText && e is not (TextBoxBase or ButtonBase or ComboBox) || !IsSeen(e)) continue;
            string name = e switch { TextBlock t => t.Text, ContentControl { Content: string c } => $"[{c}]", _ => $"<{e.GetType().Name} {e.Name}>" };
            name = name.ReplaceLineEndings(" ");
            if (name.Length > 60) name = name[..60] + "…";
            var ink = isText ? VisualTreeHelper.GetContentBounds(e) : new Rect(e.RenderSize);
            if (ink.IsEmpty || ink.Width < 1 || ink.Height < 1) continue;

            // 잘림: 어느 조상이라도 그 밖을 그리지 않게 해 둔 자리보다 넓은지
            bool vertical = true, horizontal = true, gone = false;
            var seen = e.TransformToAncestor(window).TransformBounds(ink);
            for (DependencyObject? up = e; up is not null and not Window; up = VisualTreeHelper.GetParent(up))
            {
                if (up is not FrameworkElement box) continue;
                if (box is ScrollContentPresenter && !ReferenceEquals(box, e))
                {
                    if (box.TemplatedParent is ScrollViewer view)
                    {
                        vertical &= view.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled;
                        horizontal &= view.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled;
                    }
                }
                Rect? room = LayoutInformation.GetLayoutClip(box)?.Bounds;
                if (box.ClipToBounds || box is ScrollContentPresenter) room = Rect.Intersect(room ?? new Rect(box.RenderSize), new Rect(box.RenderSize));
                if (room is not { } r) continue;
                if (box is ItemsControl && VisualTreeHelper.GetParent(e) is not null && Above<ShrinkingTabPanel>(e) && (gone = seen.IsEmpty || !new Rect(box.RenderSize).Contains(e.TransformToAncestor(box).TransformBounds(ink)))) break; // 넘친 탭은 줄 밖으로 밀리고 ▾ 목록에 있다
                if (r.IsEmpty || r.Width < 1 || r.Height < 1 || (ReferenceEquals(box, e) && !isText)) { if (r.Width < 1 || r.Height < 1) { gone = true; break; } continue; } // 접어 둔 것 · 바깥 여백을 음수로 준 단추
                var at = e.TransformToAncestor(box).TransformBounds(ink);
                if (horizontal && (at.Left < r.Left - 1.5 || at.Right > r.Right + 1.5)) { yield return $"잘림(가로): {name} {at.Left:0.#}~{at.Right:0.#} / {r.Left:0.#}~{r.Right:0.#} <{box.GetType().Name} {box.Name}>"; horizontal = false; }
                if (vertical && (at.Top < r.Top - 1.5 || at.Bottom > r.Bottom + 1.5)) { yield return $"잘림(세로): {name} {at.Top:0.#}~{at.Bottom:0.#} / {r.Top:0.#}~{r.Bottom:0.#} <{box.GetType().Name} {box.Name}>"; vertical = false; }
                seen.Intersect(box.TransformToAncestor(window).TransformBounds(r));
                if (seen.IsEmpty || seen.Width < 1 || seen.Height < 1) { gone = true; break; }
            }
            if (gone) continue;
            if (seen.Right > window.ActualWidth + 0.8 || seen.Left < -0.8) yield return $"창 밖: {name} {seen.Left:0}~{seen.Right:0} / {window.ActualWidth:0}";
            // 말줄임: 우리 문구는 줄여 보이면 안 된다(경로 · 이름처럼 사용자의 글은 괜찮다)
            if (e is TextBlock { TextTrimming: not TextTrimming.None } text && words.Contains(text.Text) && WidthOf(text) > text.ActualWidth + 1)
                yield return $"줄임표: {name} {WidthOf(text):0} / {text.ActualWidth:0}";
            drawn.Add(new(e, name, seen, isText));
        }

        for (int i = 0; i < drawn.Count; i++)
            for (int j = i + 1; j < drawn.Count; j++)
            {
                var (a, b) = (drawn[i], drawn[j]);
                if (a.Element.IsAncestorOf(b.Element) || b.Element.IsAncestorOf(a.Element)) continue;
                var both = Rect.Intersect(a.Ink, b.Ink);
                if (both.IsEmpty || both.Width <= 1 || both.Height <= 1) continue;
                if (IsHint(a, b) || IsHint(b, a) || IsBadge(a.Element) || IsBadge(b.Element)) continue;
                yield return $"겹침: {a.Name} × {b.Name} {both.Width:0.#}x{both.Height:0.#}";
            }
    }

    // 빈 입력칸 위의 안내 글, 도구 줄 그림 위의 배지는 겹치라고 둔 것이다.
    private static bool IsHint(Drawn box, Drawn hint) => box.Element is TextBox { Text: "" } && hint.IsText;

    private static bool IsBadge(FrameworkElement e) => e is TextBlock t && int.TryParse(t.Text, out _) && Above<ToolRail>(e);

    private static bool Above<T>(DependencyObject e)
    {
        for (var up = VisualTreeHelper.GetParent(e); up is not null; up = VisualTreeHelper.GetParent(up)) if (up is T) return true;
        return false;
    }

    private static bool IsSeen(FrameworkElement e)
    {
        if (!e.IsVisible) return false;
        for (DependencyObject? up = e; up is UIElement or Visual; up = VisualTreeHelper.GetParent(up)) if (up is UIElement { Opacity: < 0.05 }) return false;
        return true;
    }

    // 같은 글꼴 · 언어의 TextBlock 으로 잰다(언어가 다르면 일본어 가나의 폭이 달라진다)
    private static double WidthOf(TextBlock t)
    {
        TextBlock full = new() { Text = t.Text, FontFamily = t.FontFamily, FontStyle = t.FontStyle, FontWeight = t.FontWeight, FontStretch = t.FontStretch, FontSize = t.FontSize, Language = t.Language };
        TextOptions.SetTextFormattingMode(full, TextOptions.GetTextFormattingMode(t));
        full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return full.DesiredSize.Width;
    }
}

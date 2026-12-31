using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using ClaudeAccountSwitcher.Behaviors;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>관리 창 · 설정 창 · 다이얼로그: 진짜 창을 화면 밖에 띄워 보이는 것과 눌리는 것을 본다(진짜 입력은 쓰지 않는다).</summary>
[Collection("AppPaths")]
public sealed class ManagerWindowTests
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    private static LocalizationManager L => LocalizationManager.Instance;

    /// <summary>가짜 홈 위의 앱. 이 PC 의 claude 를 찾지도 띄우지도, 서버에 묻지도 않는다.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly string _culture = L.Culture;
        private readonly List<Window> _windows = [];

        public FakeHome Home { get; } = new();
        public ProfileStore Store { get; } = new();
        public UsageService Usage { get; } = new();
        public TerminalService Terminals { get; } = new();
        public LaunchService Launch { get; }
        public ClaudeCliService Cli { get; }
        public UpdateCoordinator Updates { get; }
        public MainViewModel Main { get; }
        public IDialogService Dialogs { get; }
        public UsageResult Answer { get; set; } = Left(80);

        public static UsageResult Left(double percent) =>
            new(new SessionUsage(new UsageWindow(percent, DateTimeOffset.Now.AddHours(3)), new UsageWindow(90, DateTimeOffset.Now.AddDays(3)), []), UsageState.Ok);

        public Rig(params string[] accounts)
        {
            SimulateMissing(true);
            Assert.Null(ClaudeCli.Locate());
            Store.Load();
            (Store.Data.OpenInApp, Store.Data.ShareConfig) = (false, false); // 안내 띠 없이
            Usage.SampleSource = _ => Answer;
            var dialogs = Dialogs = DispatchProxy.Create<IDialogService, UpdateWindowTests.NoDialogs>();
            SessionStore sessions = new();
            Cli = new ClaudeCliService(dialogs, Store);
            Launch = new LaunchService(Store, sessions, dialogs, Cli, Terminals) { CanHostTabs = true };
            Updates = new UpdateCoordinator(Store, dialogs, Terminals);
            Main = new MainViewModel(Store, dialogs, Usage, sessions, Launch, Cli, Updates, Terminals);
            foreach (string name in accounts) Add(name);
            Main.ReloadFromStore();
        }

        private static void SimulateMissing(bool on) => typeof(ClaudeCli).GetProperty("SimulateMissing", Any)!.SetValue(null, on);

        /// <summary>이 PC 의 로그인을 계정으로 더한다. 마지막에 더한 것이 기본 계정이 된다.</summary>
        public Profile Add(string name)
        {
            Home.LoginHome("tok-" + name, name.ToLowerInvariant() + "@example.com");
            return Store.CaptureCurrent(name);
        }

        public ProfileItemViewModel Row(string name) => Main.Profiles.Single(r => r.Profile.Name == name);

        public T Show<T>(T window, object? data = null) where T : Window
        {
            if (data is not null) window.DataContext = data;
            _windows.Add(window);
            WpfHost.Show(window);
            WpfHost.Wait(200);
            return window;
        }

        public void Dispose()
        {
            foreach (var w in _windows) w.Close();
            Terminals.Dispose();
            SimulateMissing(false);
            L.Culture = _culture;
            Home.Dispose();
        }
    }

    private static string? PathOf(DependencyObject o, DependencyProperty p) => BindingOperations.GetBindingExpression(o, p)?.ParentBinding.Path?.Path;

    private static Button ButtonOf(DependencyObject root, string command, Func<Button, bool>? when = null) =>
        WpfHost.All<Button>(root).First(b => PathOf(b, ButtonBase.CommandProperty)?.Split('.')[^1] == command && when?.Invoke(b) != false);

    private static void Press(Button b) => ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();

    private static EditableTextBlock NameOf(Window w, string name) => WpfHost.All<EditableTextBlock>(w).First(e => ((ProfileItemViewModel)e.DataContext).Profile.Name == name);

    private static void MouseDown(UIElement on, int clicks)
    {
        MouseButtonEventArgs e = new(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(e.ClickCount))!.SetValue(e, clicks, Any, null, null, null);
        on.RaiseEvent(e);
        Mouse.Capture(null);
    }

    // ── 목록

    [Fact]
    public void The_switch_button_that_appears_after_switching_works() => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        var w = r.Show(new MainWindow(r.Main));
        Button Of(string name) => ButtonOf(w, "SwitchCommand", b => b.CommandParameter == r.Row(name));

        Assert.True(r.Main.DoSwitch(r.Row("B").Profile));
        WpfHost.Wait(50);

        Assert.True(Of("A").IsVisible && Of("A").IsEnabled);
        Assert.False(Of("B").IsVisible);
    });

    [Fact]
    public void An_account_is_not_chosen_again_after_the_user_cleared_the_choice() => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        Assert.Equal("A", r.Main.SelectedProfile?.Name); // 처음에는 기본 계정
        r.Main.SelectedProfile = null;
        r.Main.ReloadFromStore();
        Assert.Null(r.Main.SelectedProfile);
    });

    [Fact]
    public void The_list_shows_the_limit_the_monitor_or_a_tab_learned() => WpfHost.Run(() =>
    {
        using Rig r = new("A");
        WpfHost.Wait(100);
        var a = r.Row("A").Profile;
        int told = 0;
        r.Main.UsageUpdated += () => told++; // 트레이 풍선
        a.LastUsage = Rig.Left(4).Usage;

        r.Main.ShowUsage(a);

        Assert.Equal(UsageFormatter.Inline(a.LastUsage), r.Row("A").SessionRemaining);
        Assert.Equal(1, told);

        a.NeedsRelogin = true;
        r.Main.ShowUsage(a);
        Assert.Equal(AccountStatus.Expired, r.Row("A").StatusKind);
    });

    [Fact]
    public void Double_clicking_a_row_switches_to_that_row_but_not_from_its_buttons() => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        r.Show(new MainWindow(r.Main));
        ListViewItem Item(string name) => (ListViewItem)WpfHost.All<ListView>(Application.Current.Windows.OfType<MainWindow>().First()).First().ItemContainerGenerator.ContainerFromItem(r.Row(name));

        r.Main.SelectedProfile = r.Row("B");
        MouseDown(WpfHost.All<Button>(Item("B")).First(b => b.IsVisible), 2);
        Assert.Equal("A", r.Store.Active!.Name); // 버튼을 두 번 누른 것은 전환이 아니다

        r.Main.SelectedProfile = r.Row("A");
        MouseDown(WpfHost.All<Border>(Item("B")).First(), 2); // 골라 둔 것이 아니라 누른 행
        Assert.Equal("B", r.Store.Active!.Name);
    });

    [Fact]
    public void Only_a_row_that_is_being_dragged_can_be_dropped_on_the_list() => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        var list = WpfHost.All<ListView>(r.Show(new MainWindow(r.Main))).First();
        var e = (DragEventArgs)typeof(DragEventArgs).GetConstructors(Any).Single().Invoke([new DataObject(DataFormats.FileDrop, new[] { @"C:\a.txt" }),
            DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy | DragDropEffects.Move, list, new Point(5, 5)]);
        e.RoutedEvent = DragDrop.DragOverEvent;

        list.RaiseEvent(e);

        Assert.Equal(DragDropEffects.None, e.Effects); // 밖에서 끌어온 파일
    });

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void Row_buttons_are_not_cut_when_they_get_wider_later(string culture) => WpfHost.Run(() =>
    {
        L.Culture = "ko-KR";
        using Rig r = new("A"); // 기본 계정 하나: [전환] 버튼이 없어 칸이 좁게 재어진다
        var w = r.Show(new MainWindow(r.Main));

        r.Store.Reorder([]);
        r.Add("B");
        L.Culture = culture;
        r.Main.ReloadFromStore();
        WpfHost.Wait(200);

        foreach (var cell in WpfHost.All<AutoWidthCell>(w))
            Assert.True(cell.Child.DesiredSize.Width <= cell.ActualWidth + 0.5, $"{cell.Child.DesiredSize.Width} > {cell.ActualWidth}");
        Assert.NotEmpty(WpfHost.All<AutoWidthCell>(w));
    });

    [Fact]
    public void The_header_follows_the_list_sideways() => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        MainWindow w = new(r.Main) { MinWidth = 0, Width = 420 };
        r.Show(w);
        var body = WpfHost.All<ScrollViewer>(w).Single(s => s.Name == "Lst_Scroll" && s.IsVisible);
        Assert.True(body.ScrollableWidth > 50);
        var header = WpfHost.All<GridViewHeaderRowPresenter>(w).Single(h => h.IsVisible);
        var name = NameOf(w, "A");
        double Gap() => header.TranslatePoint(default, w).X - name.TranslatePoint(default, w).X;
        double before = Gap();

        body.ScrollToHorizontalOffset(50);
        WpfHost.Wait(80);

        Assert.Equal(50, body.HorizontalOffset);
        Assert.Equal(before, Gap(), 1);
    });

    // ── 이름 바꾸기

    [Theory]
    [InlineData(" Work ")]
    [InlineData("Work")]
    public void A_renamed_row_shows_the_saved_name_and_follows_later_changes(string typed) => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        var w = r.Show(new MainWindow(r.Main));
        var cell = NameOf(w, "A");
        cell.BeginEdit();
        WpfHost.Wait(50);
        cell.SetCurrentValue(EditableTextBlock.TextProperty, typed);
        typeof(EditableTextBlock).GetMethod("Commit", Any)!.Invoke(cell, null); // Enter · 포커스 잃음이 부르는 것
        WpfHost.Wait(50);
        Assert.Equal("Work", cell.Text);

        r.Store.Rename(r.Store.Active!, "Later"); // API 키 창 · 자동 이름이 하는 일
        r.Main.ReloadFromStore();
        Assert.Equal("Later", cell.Text);
    });

    [Fact]
    public void Escape_shows_the_name_the_app_gave_meanwhile() => WpfHost.Run(() =>
    {
        using Rig r = new("A");
        var cell = NameOf(r.Show(new MainWindow(r.Main)), "A");
        cell.BeginEdit();
        WpfHost.Wait(50);
        cell.SetCurrentValue(EditableTextBlock.TextProperty, "typing");
        r.Store.Rename(r.Store.Active!, "me@example.com"); // 로그인이 끝나 이름이 정해졌다
        r.Main.ReloadFromStore();
        Assert.Equal("typing", cell.Text); // 고치는 중에는 건드리지 않는다

        typeof(EditableTextBlock).GetMethod("CancelEdit", Any)!.Invoke(cell, null);

        Assert.Equal("me@example.com", cell.Text);
        Assert.Equal("me@example.com", r.Store.Active!.Name);
    });

    [Fact]
    public void The_menu_of_the_name_box_does_not_end_the_editing() => WpfHost.Run(() =>
    {
        using Rig r = new("A");
        var cell = NameOf(r.Show(new MainWindow(r.Main)), "A");
        cell.BeginEdit();
        WpfHost.Wait(50);
        var box = WpfHost.All<TextBox>(cell).Single();
        ContextMenu menu = new() { PlacementTarget = box, Items = { new MenuItem() } };
        void Lose(IInputElement to) => typeof(EditableTextBlock).GetMethod("OnTextBoxLostFocus", Any)!
            .Invoke(cell, [box, new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, to)]);

        Lose((MenuItem)menu.Items[0]!);
        Assert.True(cell.IsEditing);
        Lose(new Button());
        Assert.False(cell.IsEditing);
    });

    [Fact]
    public void Renaming_a_row_that_is_off_screen_scrolls_to_it() => WpfHost.Run(() =>
    {
        using Rig r = new([.. Enumerable.Range(0, 30).Select(i => "Acc" + i)]);
        var w = r.Show(new MainWindow(r.Main));
        var last = r.Main.Profiles[^1];
        Assert.DoesNotContain(WpfHost.All<EditableTextBlock>(w), e => e.DataContext == last);

        for (int again = 0; again < 2; again++)
        {
            r.Main.BeginRenameCommand.Execute(last); // [이름 바꾸기] 토스트 · 메뉴
            WpfHost.Wait(250);
            var cell = WpfHost.All<EditableTextBlock>(w).Single(e => e.DataContext == last);
            Assert.True(cell.IsEditing);
            typeof(EditableTextBlock).GetMethod("CancelEdit", Any)!.Invoke(cell, null);
            WpfHost.All<ListView>(w).First().ScrollIntoView(r.Main.Profiles[0]);
            WpfHost.Wait(100);
        }
    });

    // ── 안내와 토스트

    [Fact]
    public void The_empty_screen_keeps_its_buttons_inside_with_a_long_email() => WpfHost.Run(() =>
    {
        using Rig r = new();
        r.Home.LoginHome("tok", "firstname.lastname.of.somebody@department.company.example.com");
        r.Main.ReloadFromStore();
        MainWindow w = new(r.Main);
        r.Show(w);
        Assert.True(r.Main.IsEmpty && r.Main.HasHomeLogin);
        foreach (var culture in LocalizationManager.Available)
        {
            L.Culture = culture.Culture;
            r.Main.ReloadFromStore();
            WpfHost.Wait(30);
            var capture = ButtonOf(w, "CaptureCommand", b => b.IsVisible && b.Parent is WrapPanel);
            var panel = (FrameworkElement)capture.Parent;
            var area = (FrameworkElement)panel.Parent;
            foreach (var b in WpfHost.All<Button>(panel).Where(b => b.IsVisible))
            {
                var at = b.TransformToAncestor(area).TransformBounds(new Rect(b.RenderSize));
                Assert.True(at.Left >= -0.5 && at.Right <= area.ActualWidth + 0.5, $"{culture.Culture} {at} of {area.ActualWidth}");
                Assert.True(LayoutInformation.GetLayoutClip(b) is null, culture.Culture);
            }
        }
    });

    [Fact]
    public void A_toast_that_is_gone_leaves_no_button_to_press() => WpfHost.Run(() =>
    {
        using Rig r = new("A", "B");
        var w = r.Show(new MainWindow(r.Main));
        Button Action() => ButtonOf(w, "ToastAction");
        Assert.False(Action().IsVisible);

        r.Main.DeleteProfileCommand.Execute(r.Row("A"));
        WpfHost.Wait(300);
        Assert.True(Action().IsVisible);

        typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsToastVisible))!.SetValue(r.Main, false); // 시간이 지났다
        for (int i = 0; i < 50 && Action().IsVisible; i++) WpfHost.Wait(100);
        Assert.False(Action().IsVisible);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // 관리자 권한으로 띄우는 대화는 늘 새 창이다
    public void Turning_tabs_on_only_says_so_when_chats_open_in_tabs(bool asAdmin) => WpfHost.Run(() =>
    {
        using Rig r = new("A");
        (r.Store.Data.OpenInApp, r.Store.Data.RunAsAdmin) = (null, asAdmin);
        r.Main.EnableTabsCommand.Execute(null);
        Assert.Equal(r.Launch.OpensTabs, r.Main.Toast == L["ToastTabsOn"]);
        Assert.Equal(asAdmin, r.Main.Toast == L["SetOpenInAppAdmin"]);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sharing_settings_names_the_account_that_did_not_get_them(bool locked) => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        string skill = Path.Combine(AppPaths.ClaudeHome, "skills", "mine");
        Directory.CreateDirectory(skill);
        File.WriteAllText(Path.Combine(skill, "SKILL.md"), "x");
        using (locked ? new FileStream(Path.Combine(r.Row("B").Profile.ConfigDir, ".cas-shared.json"), FileMode.Create, FileAccess.ReadWrite, FileShare.None) : null)
        {
            r.Main.EnableShareCommand.Execute(null);
            for (int i = 0; i < 100 && r.Main.EnableShareCommand.IsRunning; i++) WpfHost.Wait(50);
        }
        Assert.Equal(locked ? L.Tr("SharePartial", "B") : L["ToastShareOn"], r.Main.Toast);
    });

    [Fact]
    public void Texts_made_by_the_app_follow_the_language() => WpfHost.Run(() =>
    {
        L.Culture = "ko-KR";
        using Rig r = new();
        r.Home.LoginHome("tok", "me@example.com");
        r.Main.ReloadFromStore();
        SettingsViewModel settings = new(r.Store, r.Updates, r.Dialogs, r.Cli, r.Launch, r.Terminals, new ApprovalService(r.Terminals));
        UpdateWindowViewModel update = new(r.Updates, r.Dialogs);
        string[] Texts() => [r.Main.CaptureButtonText, settings.Shells[1].Display, settings.TerminalFonts[0].Display, settings.DiagnosticsText, update.Headline];
        WpfHost.Wait(1500); // 글꼴 목록
        var korean = Texts();
        settings.SelectedShell = settings.Shells[1];
        int fonts = settings.TerminalFonts.Length;

        settings.SelectedLanguage = settings.Languages.Single(l => l.Culture == "en-US");
        r.Main.ReloadFromStore();
        update.RefreshTexts();

        var english = Texts();
        for (int i = 0; i < korean.Length; i++) Assert.NotEqual(korean[i], english[i]);
        Assert.Equal((settings.Shells[1], ShellKind.Cmd, fonts), (settings.SelectedShell, r.Store.Data.Shell, settings.TerminalFonts.Length));
    });

    /// <summary>폴더를 고르는 창에 답하는 다이얼로그.</summary>
    public class PickingDialogs : DispatchProxy
    {
        public string? Folder { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IDialogService.PickFolder) ? Folder : throw new InvalidOperationException($"Unexpected dialog: {targetMethod.Name}");
    }

    [Fact]
    public void A_folder_of_a_deleted_account_can_be_given_to_another_one() => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        string folder = Directory.CreateDirectory(Path.Combine(r.Home.Root, "work")).FullName;
        r.Store.Data.FolderAccounts.Add(new FolderAccount { Path = folder, ProfileId = "deleted" });
        var dialogs = DispatchProxy.Create<IDialogService, PickingDialogs>();
        ((PickingDialogs)(object)dialogs).Folder = folder;
        SettingsViewModel settings = new(r.Store, r.Updates, dialogs, r.Cli, r.Launch, r.Terminals, new ApprovalService(r.Terminals));

        settings.AddFolderAccountCommand.Execute(null);
        WpfHost.Wait(100);

        Assert.Contains(r.Store.Data.Profiles, p => p.Id == FolderAccounts.Exact(r.Store.Data, folder)!.ProfileId);
    });

    // ── 창의 자리와 크기

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(100, -500, false)]     // 위쪽 모니터를 뗐다
    [InlineData(2000, 1200, false)]    // 높이가 다른 모니터 옆의 빈 곳(두 모니터를 두른 네모 안이다)
    [InlineData(100, 1045, false)]     // 작업 표시줄 밑
    [InlineData(2100, 300, true)]
    public void A_window_is_put_back_only_where_its_title_bar_can_be_grabbed(double left, double top, bool ok) =>
        Assert.Equal(ok, WindowPlacementBehavior.IsTitleVisible(new Rect(left, top, 700, 600), [new Rect(0, 0, 1920, 1040), new Rect(1920, 200, 1280, 700)]));

    [Fact]
    public void Dialogs_that_do_not_fit_scroll_and_keep_their_buttons() => WpfHost.Run(() =>
    {
        using Rig r = new();
        foreach (var w in (Window[])[new ApiKeyDialog { DataContext = new ApiKeyDialogViewModel() }, new UpdateWindow(new UpdateWindowViewModel(r.Updates, r.Dialogs))])
        {
            w.MaxHeight = 260;
            r.Show(w);
            Assert.True(w.ActualHeight <= 261, $"{w.ActualHeight}");
            var root = (FrameworkElement)w.Content;
            var buttons = WpfHost.All<Button>(root).Where(b => b.IsVisible && !IsScrolled(b)).ToList();
            Assert.NotEmpty(buttons);
            foreach (var b in buttons) Assert.True(b.TranslatePoint(new Point(0, b.ActualHeight), root).Y <= root.ActualHeight + 0.5, $"{w.GetType().Name} {b.Content}");
        }

        static bool IsScrolled(DependencyObject o)
        {
            for (var p = VisualTreeHelper.GetParent(o); p is not null; p = VisualTreeHelper.GetParent(p)) if (p is ScrollViewer) return true;
            return false;
        }
    });

    [Theory]
    [InlineData(MessageDialogKind.Info, true)]
    [InlineData(MessageDialogKind.Error, true)]
    [InlineData(MessageDialogKind.Question, false)] // 묻는 창의 Esc 는 [취소]
    public void Escape_presses_the_only_button_of_a_message(MessageDialogKind kind, bool ok)
    {
        MessageDialogViewModel vm = new() { Kind = kind };
        Assert.Equal(ok, vm.OkIsCancel);
        Assert.NotEqual(vm.ShowCancel, vm.OkIsCancel);
    }

    // ── 스타일(파일에서 본다)

    private static string Root([CallerFilePath] string thisFile = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    /// <summary>글의 밑줄(_)을 단축 글자로 읽으면 "my_app" 이 "myapp" 으로 보인다 — 이 앱에는 단축 글자가 없다.</summary>
    [Fact]
    public void Underscores_in_names_are_shown_as_typed() => WpfHost.Run(() =>
    {
        foreach (string file in Directory.GetFiles(Path.Combine(Root(), "Theme"), "*.xaml", SearchOption.AllDirectories))
            Assert.DoesNotContain("RecognizesAccessKey=\"True\"", File.ReadAllText(file));

        using Rig r = new();
        Window w = new() { Width = 200, Height = 100, Content = new Button { Content = "my_app_v2" } };
        r.Show(w);
        Assert.Contains(WpfHost.All<TextBlock>(w), t => t.Text == "my_app_v2");
    });

    [Theory]
    [InlineData("Colors.xaml")]
    [InlineData("Colors.Light.xaml")]
    public void The_caret_of_the_name_box_can_be_seen(string colors)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        string theme = Path.Combine(Root(), "Theme");
        var box = XDocument.Load(Path.Combine(theme, "Controls", "EditableTextBlock.xaml")).Descendants().Single(e => (string?)e.Attribute(x + "Name") == "PART_TextBox");
        var palette = XDocument.Load(Path.Combine(theme, colors)).Root!.Elements().Where(e => e.Name.LocalName == "Color").ToDictionary(e => (string)e.Attribute(x + "Key")!, e => e.Value);
        string Color(string attribute) => palette[((string)box.Attribute(attribute)!).Replace("{DynamicResource ", "").Replace("Brush}", "Color")];
        Assert.NotEqual(Color("Background"), Color("CaretBrush"));
    }

    [Fact]
    public void Icon_and_link_buttons_show_where_the_keyboard_is() => WpfHost.Run(() =>
    {
        using Rig r = new("B", "A");
        var w = r.Show(new MainWindow(r.Main));
        foreach (string style in (string[])["IconButtonStyle", "LinkButtonStyle"])
            Assert.NotNull(new Button { Style = (Style)w.FindResource(style) }.FocusVisualStyle);
    });
}

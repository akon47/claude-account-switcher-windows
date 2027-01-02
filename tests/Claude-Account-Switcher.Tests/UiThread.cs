using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.Theming;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 앱의 테마를 얹은 UI 스레드 하나(시험이 끝날 때까지 산다). 창은 화면에 보이지 않는 따로 만든 데스크톱에 뜨므로, 쓰고 있는 화면과 포커스를 건드리지 않는다.
/// </summary>
internal static class UiThread
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private sealed class QuietApp : App { protected override void OnStartup(StartupEventArgs e) { } }

    private delegate uint ThreadStart(nint arg);
    [DllImport("kernel32.dll")] private static extern nint CreateThread(nint security, nint stack, ThreadStart start, nint arg, int flags, out int id);
    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateDesktopW(string name, nint device, nint mode, int flags, uint access, nint security);
    [DllImport("user32.dll")] private static extern bool SetThreadDesktop(nint desktop);

    private static ThreadStart? s_start; // 네이티브가 쥔 함수라 쓰레기로 치워지지 않게

    private static readonly Lazy<Dispatcher> Thread0 = new(() =>
    {
        TaskCompletionSource<Dispatcher> ready = new();
        s_start = _ =>
        {
            try
            {
                nint desktop = CreateDesktopW("cas-tests", 0, 0, 0, 0x10000000, 0);
                if (desktop == 0 || !SetThreadDesktop(desktop)) throw new InvalidOperationException("보이지 않는 데스크톱을 만들지 못했다");
                _ = OleInitialize(0);
                // 시험 실행기의 것이 먼저 들어 있어 속성으로는 못 바꾼다
                var product = typeof(MainWindow).Assembly;
                foreach (var type in new[] { typeof(Application), typeof(Application).Assembly.GetType("System.Windows.Navigation.BaseUriHelper"), typeof(Visual).Assembly.GetType("System.Windows.Navigation.BaseUriHelper") })
                    type?.GetField("_resourceAssembly", Any)?.SetValue(null, product);
                QuietApp app = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Theme/Theme.xaml") });
                ThemeManager.Apply(AppTheme.Dark);
                // 터미널 화면(DirectX 자식 창)은 만들지 않는다
                EventManager.RegisterClassHandler(typeof(Controls.TerminalViewHost), FrameworkElement.LoadedEvent, new RoutedEventHandler((_, e) => e.Handled = true));
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                ready.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception ex) { ready.SetException(ex); return 0; }
            Dispatcher.Run();
            return 0;
        };
        CreateThread(0, 0, s_start, 0, 0, out _); // .NET 이 만든 STA 스레드에는 이미 숨은 창이 있어 데스크톱을 바꿀 수 없다
        return ready.Task.GetAwaiter().GetResult();
    });

    public static Dispatcher Dispatcher => Thread0.Value;

    public static Task Run(Func<Task> act) => Thread0.Value.InvokeAsync(act).Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(60));

    public static async Task Until(Func<bool> done, int seconds = 20)
    {
        for (var w = Stopwatch.StartNew(); !done(); await Task.Delay(20)) if (w.Elapsed.TotalSeconds > seconds) Assert.Fail("기다린 일이 오지 않았다");
    }

    /// <summary>배치와 그리기가 끝날 때까지.</summary>
    public static Task Settle() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in All<T>(c)) yield return x;
        }
    }

    public static void Press(Button b) => ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();

    public static nint Handle(Window w) => new WindowInteropHelper(w).Handle;
}

/// <summary>묻는 말을 적어 두고 정해 둔 답을 하는 다이얼로그.</summary>
public class AskedDialogs : DispatchProxy
{
    public List<string> Asked { get; } = [];
    public Func<string, bool> Answer { get; set; } = _ => true;
    public string? OtherText { get; private set; }
    public Func<string?> Input { get; set; } = () => null;

    protected override object? Invoke(MethodInfo? m, object?[]? args)
    {
        switch (m!.Name)
        {
            case nameof(IDialogService.Confirm): Asked.Add((string)args![1]!); return Answer((string)args[1]!);
            case nameof(IDialogService.Choose): Asked.Add((string)args![1]!); OtherText = (string?)args[3]; return Answer((string)args[1]!) ? DialogChoice.Ok : DialogChoice.Cancel;
            case nameof(IDialogService.ShowInput): return Input();
            case nameof(IDialogService.ShowError): Asked.Add("ERROR " + args![0]); return null;
            case nameof(IDialogService.ShowInfo): Asked.Add("INFO " + args![1]); return null;
        }
        return m.ReturnType == typeof(Task<bool>) ? Task.FromResult(false) : m.ReturnType == typeof(bool) ? false : null;
    }
}

/// <summary>가짜 홈 위의 계정 하나와 대화 창(모델). 탭의 프로그램은 띄우지 않는다.</summary>
internal sealed class TabRig : IDisposable
{
    public FakeHome Home { get; } = new();
    public ProfileStore Store { get; } = new();
    public TerminalService Terminals { get; } = new();
    public IDialogService Dialogs { get; } = DispatchProxy.Create<IDialogService, AskedDialogs>();
    public AskedDialogs Script => (AskedDialogs)(object)Dialogs;
    public Profile P { get; }
    public UsageService Usage { get; }
    public LaunchService Launch { get; }
    public TerminalWorkspace Workspace { get; }
    public TerminalWindowViewModel Main => Workspace.Main;

    public TabRig()
    {
        // 진짜 claude 를 찾거나 띄우지 않는다
        string cli = Path.Combine(Home.Root, "claude.cmd");
        File.WriteAllText(cli, "@echo 2.1.400\r\n");
        PretendCli(cli);
        Assert.Equal(cli, ClaudeCli.Locate());

        Store.Load();
        (Store.Data.AutoUpdateCli, Store.Data.SkipPermissions, Store.Data.OpenInApp, Store.Data.ShareConfig) = (false, false, true, false);
        P = Account("A");
        SessionStore sessions = new();
        Usage = new UsageService { SampleSource = _ => UsageResult.Unavailable };
        Launch = new LaunchService(Store, sessions, Dialogs, new ClaudeCliService(Dialogs, Store), Terminals) { CanHostTabs = true };
        Assert.True(Launch.OpensTabs);
        Workspace = new TerminalWorkspace(Terminals, Store, Launch, Usage, Dialogs, sessions);
    }

    private static void PretendCli(string? path) => ClaudeCli.PathOverride = path;

    public Profile Account(string name)
    {
        var p = Store.CreateForLogin(name);
        FakeHome.LoginIsolated(p, "tok-" + name, name.ToLowerInvariant() + "@example.com");
        Store.RefreshMetadata(p);
        return p;
    }

    public string Dir(string name) => Directory.CreateDirectory(Path.Combine(Home.Root, name)).FullName;

    public TerminalSession Chat(string dir = "work", Profile? p = null) => Terminals.OpenPending(p ?? P, new ShellCommand("cmd.exe", "/D /C exit", Dir(dir), null),
        new RememberedTab { ProfileId = (p ?? P).Id, WorkingDirectory = Dir(dir) });

    public TerminalSession Open(TerminalKind kind, string dir = "work", bool hooks = false)
    {
        var s = Terminals.Open(P, new ShellCommand(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile", Dir(dir), null), kind, attentionHooks: hooks);
        NoStart(s);
        return s;
    }

    public static void NoStart(TerminalSession s) =>
        ((DispatcherTimer?)typeof(TerminalSession).GetField("_startTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(s))?.Stop();

    public void Dispose()
    {
        foreach (var s in Terminals.Sessions) NoStart(s);
        Terminals.Dispose();
        PretendCli(null);
        Home.Dispose();
    }
}

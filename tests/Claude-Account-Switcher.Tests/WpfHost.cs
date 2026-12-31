using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Theming;
using ClaudeAccountSwitcher.Views;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>앱의 테마를 얹은 UI 스레드 하나. 진짜 창을 화면 밖에, 포커스 없이 띄워 크기와 자리를 잰다.</summary>
internal static class WpfHost
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;

    private static readonly Lazy<Dispatcher> Ui = new(() =>
    {
        if (Application.Current is { } running) return running.Dispatcher; // 한 프로세스에 하나뿐이다
        TaskCompletionSource<Dispatcher> ready = new();
        Thread thread = new(() =>
        {
            try
            {
                // 창의 리소스 주소(pack://application)가 시험 실행기가 아니라 앱의 것을 가리키게 한다.
                foreach (var type in new[] { typeof(Application), typeof(Application).Assembly.GetType("System.Windows.Navigation.BaseUriHelper"), typeof(Visual).Assembly.GetType("System.Windows.Navigation.BaseUriHelper") })
                    type?.GetField("_resourceAssembly", Any)?.SetValue(null, typeof(MainWindow).Assembly);
                Application app = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Theme/Theme.xaml") });
                ThemeManager.Apply(AppTheme.Dark);
                ready.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception ex) { ready.SetException(ex); return; }
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    public static void Run(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        Ui.Value.Invoke(() => { try { body(); } catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); } });
        failure?.Throw();
    }

    /// <summary>창을 화면 밖에 띄우고 배치가 끝나기를 기다린다.</summary>
    public static T Show<T>(T window) where T : Window
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.ShowActivated, window.ShowInTaskbar, window.Left, window.Top) = (false, false, -20000, -20000);
        window.Show();
        Wait(50);
        return window;
    }

    /// <summary>그동안 화면의 일(배치 · 바인딩 · 타이머)이 돌게 둔다.</summary>
    public static void Wait(int milliseconds)
    {
        DispatcherFrame frame = new();
        DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    public static IEnumerable<T> All<T>(DependencyObject from) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
        {
            var child = VisualTreeHelper.GetChild(from, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }
}

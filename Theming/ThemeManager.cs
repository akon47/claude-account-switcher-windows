using System.Collections;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ClaudeAccountSwitcher.Theming;

/// <summary>앱의 테마. <see cref="System"/> 은 Windows 의 "앱 모드"(밝게·어둡게)를 따라간다.</summary>
public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>창 뒤에 까는 유리 배경(Windows 11 22H2 이상).</summary>
public enum WindowGlass
{
    /// <summary>불투명한 테마 배경.</summary>
    None,

    /// <summary>은은하게: 바탕 화면의 색이 옅게 배어난다(Mica).</summary>
    Mica,

    /// <summary>유리: 창 뒤에 있는 것이 흐리게 비친다(아크릴).</summary>
    Acrylic,
}

/// <summary>
/// 밝은 테마와 어두운 테마를 오간다. 스타일과 뷰는 테마의 브러시를 모두 <c>DynamicResource</c> 로 쓰고, 여기서는 고른 테마의 색으로 만든
/// 브러시 묶음을 앱의 리소스 맨 뒤에 갈아 끼운다(뒤에 끼운 것이 먼저 찾아진다) — 열려 있는 창까지 그 자리에서 다 바뀐다.
/// <para>
/// 색은 <c>Theme/Colors.xaml</c>(어두운 테마)과 <c>Theme/Colors.Light.xaml</c>(밝은 테마)에 같은 이름으로 있다. 색 토큰 <c>XxxColor…</c> 의
/// 짝은 브러시 <c>XxxBrush…</c> 다. 브러시가 아닌 것(창의 시스템 테두리 · 유리의 밝기 등)은 <see cref="Changed"/> 를 듣고 스스로 맞춘다.
/// </para>
/// <para>
/// <b>테마의 브러시를 StaticResource 로 쓰면 그곳은 테마를 따라오지 않는다</b>(처음 값 = 어두운 테마에 머문다). 브러시의 색을 그 자리에서
/// 바꾸는 방식은 안 된다 — WPF 가 앱 리소스의 브러시를 얼리고, 얼지 않게 해 두어도 스타일이 값을 복사해 쥐어서 일부만 바뀐다(해 보고 확인).
/// </para>
/// </summary>
public static class ThemeManager
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static ResourceDictionary? _brushes, _palette;
    private static bool _applied, _watching;

    /// <summary>스타일 사전들이 같이 끼워 넣는 브러시 사전(처음 값 = 어두운 테마. <see cref="SharedBrushes"/>).</summary>
    public static ResourceDictionary Brushes => _brushes ??= Load("Brushes");

    /// <summary>사용자가 고른 것.</summary>
    public static AppTheme Preference { get; private set; } = AppTheme.Dark;

    /// <summary>지금 밝은 테마인지(고른 것이 "시스템"이면 Windows 의 설정대로).</summary>
    public static bool IsLight { get; private set; }

    /// <summary>테마가 바뀌었다(밝게 ↔ 어둡게 · 유리 배경).</summary>
    public static event Action? Changed;

    /// <summary>시스템이 유리 배경을 그려 줄 수 있는 Windows 인지(11 22H2 이상).</summary>
    public static bool SupportsGlass { get; } = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    /// <summary>창 뒤에 깔 유리 배경(지원하지 않는 Windows 에서는 늘 없음). 바꾸면 열려 있는 창이 따라온다.</summary>
    public static WindowGlass Glass
    {
        get;
        set
        {
            value = SupportsGlass ? value : WindowGlass.None;
            if (field == value) return;
            field = value;
            Changed?.Invoke();
        }
    }

    private static ResourceDictionary Load(string name) =>
        new() { Source = new Uri($"pack://application:,,,/Theme/{name}.xaml", UriKind.Absolute) };

    /// <summary>테마를 정한다(앱을 켤 때 · 설정에서 바꿀 때). "시스템"이면 Windows 의 설정이 바뀔 때도 따라간다.</summary>
    public static void Apply(AppTheme preference)
    {
        Preference = preference;
        if (preference == AppTheme.System) WatchSystem();
        bool light = preference == AppTheme.Light || (preference == AppTheme.System && SystemUsesLight());
        if (_applied && light == IsLight) return;
        (_applied, IsLight) = (true, light);
        if (Application.Current is not { } app) return;

        // 고른 테마의 색 + 그 색의 브러시를 한 묶음으로 만들어 한 번에 갈아 끼운다(리소스가 바뀌었다는 소식이 한 번만 나간다).
        ResourceDictionary palette = [];
        foreach (DictionaryEntry entry in Load(light ? "Colors.Light" : "Colors"))
        {
            if (entry is not { Key: string key, Value: Color color }) continue;
            palette[key] = color;
            SolidColorBrush brush = new(color);
            brush.Freeze();
            palette[key.Replace("Color", "Brush")] = brush;
        }
        var merged = app.Resources.MergedDictionaries;
        merged.Add(palette);
        if (_palette is not null) merged.Remove(_palette);
        _palette = palette;
        Changed?.Invoke();
    }

    /// <summary>Windows 의 "앱 모드"가 밝게인지. 그 설정이 없는 Windows 면 어둡게(이 앱의 원래 모습)로 친다.</summary>
    public static bool SystemUsesLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    // Windows 의 설정이 바뀌면(개인 설정 > 색) 다시 본다. 소식은 다른 스레드에서 오므로 UI 스레드로 넘긴다.
    private static void WatchSystem()
    {
        if (_watching) return;
        _watching = true;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General) return;
            dispatcher.BeginInvoke(() =>
            {
                if (Preference == AppTheme.System) Apply(AppTheme.System);
            });
        };
    }
}

/// <summary>
/// 테마의 브러시 사전을 끼워 넣는 자리(<c>&lt;theming:SharedBrushes /&gt;</c>). 스타일 사전마다 따로 불러오지 않고 한 벌을 같이 쓴다.
/// 스타일 안에 남은 StaticResource(애니메이션의 값처럼 DynamicResource 를 쓸 수 없는 곳)가 여기서 처음 값을 찾는다.
/// </summary>
public sealed class SharedBrushes : ResourceDictionary
{
    public SharedBrushes() => MergedDictionaries.Add(ThemeManager.Brushes);
}

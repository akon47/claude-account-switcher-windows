using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ClaudeAccountSwitcher.Behaviors;

public enum RevealFrom { None, Top, Bottom, Right }

/// <summary>
/// 무엇이 달라졌는지 눈으로 따라가게 하는 짧은 움직임(첨부 동작). Windows 에서 애니메이션을 꺼 두었으면 움직이지 않고 곧바로 끝 모습이 된다.
/// 끝나면 변형을 남기지 않는다 — 남으면 글자가 픽셀에서 어긋나 흐려진다.
/// </summary>
public static class MotionBehavior
{
    public static bool IsOn => SystemParameters.ClientAreaAnimation;

    private static readonly CircleEase Ease = Frozen();

    private static CircleEase Frozen()
    {
        CircleEase ease = new() { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    // ---------------------------------------------------------------- 나타나기: 보이게 될 때 그쪽에서 살짝 밀려 들어온다

    public static readonly DependencyProperty RevealProperty = DependencyProperty.RegisterAttached(
        "Reveal", typeof(RevealFrom), typeof(MotionBehavior), new PropertyMetadata(RevealFrom.None, OnRevealChanged));

    public static RevealFrom GetReveal(DependencyObject o) => (RevealFrom)o.GetValue(RevealProperty);

    public static void SetReveal(DependencyObject o, RevealFrom value) => o.SetValue(RevealProperty, value);

    private static void OnRevealChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.IsVisibleChanged -= OnVisibleChanged;
        if (e.NewValue is RevealFrom.None) return;
        element.IsVisibleChanged += OnVisibleChanged;
        if (element.IsVisible) Play(element); // 이미 보이는 것에 뒤늦게 걸었다(목록에 새로 든 줄)
    }

    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) Play((FrameworkElement)sender);
    }

    private static void Play(FrameworkElement element)
    {
        if (!IsOn) return;
        var (x, y) = GetReveal(element) switch { RevealFrom.Top => (0, -8), RevealFrom.Bottom => (0, 8), _ => (16, 0) };
        TranslateTransform move = new();
        element.RenderTransform = move;
        element.BeginAnimation(UIElement.OpacityProperty, From(0, 1, 200));
        var slide = From(x + y, 0, 200);
        slide.Completed += (_, _) => { if (element.RenderTransform == move) element.ClearValue(UIElement.RenderTransformProperty); };
        move.BeginAnimation(x != 0 ? TranslateTransform.XProperty : TranslateTransform.YProperty, slide);
    }

    // ---------------------------------------------------------------- 맥박: 일하는 중

    public static readonly DependencyProperty PulseProperty = DependencyProperty.RegisterAttached(
        "Pulse", typeof(bool), typeof(MotionBehavior), new PropertyMetadata(false, OnPulseChanged));

    public static bool GetPulse(DependencyObject o) => (bool)o.GetValue(PulseProperty);

    public static void SetPulse(DependencyObject o, bool value) => o.SetValue(PulseProperty, value);

    private static void OnPulseChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        if (e.NewValue is not true || !IsOn)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            return;
        }
        DoubleAnimation pulse = new(1, 0.3, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(pulse, 20); // 몇 시간씩 떠 있는 창이라 초당 20장으로만 그린다
        element.BeginAnimation(UIElement.OpacityProperty, pulse);
    }

    // ---------------------------------------------------------------- 번쩍임: 상태가 바뀐 곳을 두 번 비춘다(평소에는 안 보이는 덮개에 건다)

    public static readonly DependencyProperty FlashProperty = DependencyProperty.RegisterAttached(
        "Flash", typeof(bool), typeof(MotionBehavior), new PropertyMetadata(false, OnFlashChanged));

    public static bool GetFlash(DependencyObject o) => (bool)o.GetValue(FlashProperty);

    public static void SetFlash(DependencyObject o, bool value) => o.SetValue(FlashProperty, value);

    private static void OnFlashChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not true || !IsOn) return;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 0.25, TimeSpan.FromMilliseconds(250))
            { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2), FillBehavior = FillBehavior.Stop });
    }

    // ---------------------------------------------------------------- 톡: 수가 늘면 배지가 한 번 튄다

    public static readonly DependencyProperty PopOnProperty = DependencyProperty.RegisterAttached(
        "PopOn", typeof(int), typeof(MotionBehavior), new PropertyMetadata(0, OnPopOnChanged));

    public static int GetPopOn(DependencyObject o) => (int)o.GetValue(PopOnProperty);

    public static void SetPopOn(DependencyObject o, int value) => o.SetValue(PopOnProperty, value);

    private static void OnPopOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || (int)e.NewValue <= (int)e.OldValue || !IsOn) return;
        ScaleTransform scale = new();
        (element.RenderTransform, element.RenderTransformOrigin) = (scale, new(0.5, 0.5));
        DoubleAnimation pop = new(0.4, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = new BackEase { Amplitude = 0.6 }, FillBehavior = FillBehavior.Stop };
        pop.Completed += (_, _) => { if (element.RenderTransform == scale) element.ClearValue(UIElement.RenderTransformProperty); };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>거기서부터 여기까지. 끝나면 놓아준다(속성의 본래 값이 끝 모습이어야 한다).</summary>
    public static DoubleAnimation From(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop };
}

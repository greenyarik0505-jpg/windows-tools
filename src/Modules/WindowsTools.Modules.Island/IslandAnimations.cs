using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Composition animations shared by the Island views. Every helper is a no-op when Windows animations are turned off.
/// </summary>
internal static class IslandAnimations
{
    private static readonly TimeSpan _pulsePeriod = TimeSpan.FromMilliseconds(1600);
    private static readonly TimeSpan _breathingPeriod = TimeSpan.FromMilliseconds(2200);
    private static readonly TimeSpan _attentionPeriod = TimeSpan.FromMilliseconds(2400);
    private static readonly TimeSpan _fadeDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan _textMorphDuration = TimeSpan.FromMilliseconds(190);
    private static readonly TimeSpan _popDuration = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan _pressDuration = TimeSpan.FromMilliseconds(210);
    private static readonly TimeSpan _hoverDuration = TimeSpan.FromMilliseconds(160);
    private static readonly Lazy<UISettings?> _uiSettings = new(CreateUiSettings);

    /// <summary>
    /// Gets or sets the user-selected animation style for Island transitions and ambient effects.
    /// </summary>
    public static IslandAnimationStyle Style { get; set; } = IslandAnimationStyle.Dynamic;

    /// <summary>
    /// Gets a value indicating whether Island animations are currently enabled by both settings and Windows preferences.
    /// </summary>
    public static bool AreEnabled
    {
        get
        {
            if (Style == IslandAnimationStyle.Off)
            {
                return false;
            }

            try
            {
                return _uiSettings.Value?.AnimationsEnabled ?? true;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Starts an endless soft "breathing" halo on <paramref name="halo"/>: it grows and fades out.
    /// Runs on the compositor thread, so it costs no UI-thread work per frame.
    /// </summary>
    public static void StartPulse(UIElement halo)
    {
        var visual = ElementCompositionPreview.GetElementVisual(halo);
        if (!AreEnabled)
        {
            StopPulse(halo);
            return;
        }

        var compositor = visual.Compositor;
        // Halos have a fixed size, so the center is known before the first layout pass.
        var width = halo is FrameworkElement { Width: > 0 } sized ? sized.Width : halo.RenderSize.Width;
        var height = halo is FrameworkElement { Height: > 0 } sizedH ? sizedH.Height : halo.RenderSize.Height;
        visual.CenterPoint = new Vector3((float)(width / 2), (float)(height / 2), 0);

        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, Vector3.One);
        scale.InsertKeyFrame(0.7f, new Vector3(2.6f, 2.6f, 1f), easing);
        scale.InsertKeyFrame(1f, new Vector3(2.6f, 2.6f, 1f));
        scale.Duration = _pulsePeriod;
        scale.IterationBehavior = AnimationIterationBehavior.Forever;

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 0.55f);
        opacity.InsertKeyFrame(0.7f, 0f, easing);
        opacity.InsertKeyFrame(1f, 0f);
        opacity.Duration = _pulsePeriod;
        opacity.IterationBehavior = AnimationIterationBehavior.Forever;

        visual.StartAnimation(nameof(Visual.Scale), scale);
        visual.StartAnimation(nameof(Visual.Opacity), opacity);
    }

    /// <summary>
    /// Stops the halo started by <see cref="StartPulse"/> and hides it.
    /// </summary>
    public static void StopPulse(UIElement halo)
    {
        var visual = ElementCompositionPreview.GetElementVisual(halo);
        visual.StopAnimation(nameof(Visual.Scale));
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.Scale = Vector3.One;
        visual.Opacity = 0f;
    }

    /// <summary>
    /// Fades <paramref name="element"/> in while sliding it by <paramref name="fromOffsetY"/> and <paramref name="fromOffsetX"/> DIPs into place.
    /// </summary>
    public static void FadeIn(
        UIElement element,
        float fromOffsetY = 0f,
        TimeSpan? delay = null,
        TimeSpan? duration = null,
        float fromOffsetX = 0f)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!AreEnabled)
        {
            visual.StopAnimation(nameof(Visual.Opacity));
            visual.Opacity = 1f;
            return;
        }

        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));
        var length = duration ?? _fadeDuration;

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 0f);
        opacity.InsertKeyFrame(1f, 1f, easing);
        opacity.Duration = length;
        opacity.DelayTime = delay ?? TimeSpan.Zero;
        opacity.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation(nameof(Visual.Opacity), opacity);

        if (fromOffsetY != 0f || fromOffsetX != 0f)
        {
            // Translation (not Offset) is animated because XAML layout owns the element's Offset.
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var translation = compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0f, new Vector3(fromOffsetX, fromOffsetY, 0f));
            translation.InsertKeyFrame(1f, Vector3.Zero, easing);
            translation.Duration = length;
            translation.DelayTime = delay ?? TimeSpan.Zero;
            translation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation("Translation", translation);
        }
    }

    /// <summary>
    /// Staggers <see cref="FadeIn"/> across a collection of elements so rows and indicator chips cascade in smoothly.
    /// </summary>
    public static void FadeSlideStagger(
        IEnumerable<UIElement> elements,
        float fromOffsetY = 8f,
        float fromOffsetX = 0f,
        TimeSpan? baseDelay = null,
        TimeSpan? duration = null)
    {
        var index = 0;
        foreach (var element in elements)
        {
            if (element.Visibility != Visibility.Visible)
            {
                continue;
            }

            var delay = IslandMotion.StaggerDelay(index++, baseDelay);
            FadeIn(element, fromOffsetY, delay, duration, fromOffsetX);
        }
    }

    /// <summary>
    /// Attaches lightweight hover scale and press squish feedback to a button inside Island cards.
    /// </summary>
    public static void AttachTactileFeedback(Button button, float hoverScale = 1.04f, float pressScale = 0.94f)
    {
        button.PointerEntered += (_, _) => SetHoverScale(button, isHovered: true, hoverScale: hoverScale);
        button.PointerExited += (_, _) => SetHoverScale(button, isHovered: false);
        button.Click += (_, _) => PlayPressSquish(button, squishScale: pressScale);
    }

    /// <summary>
    /// Pops <paramref name="element"/> into view with an elastic scale overshoot and fade.
    /// </summary>
    public static void PopIn(
        UIElement element,
        float fromScale = 0.84f,
        float overshootScale = 1.08f,
        TimeSpan? duration = null,
        TimeSpan? delay = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!AreEnabled)
        {
            visual.StopAnimation(nameof(Visual.Scale));
            visual.StopAnimation(nameof(Visual.Opacity));
            visual.Scale = Vector3.One;
            visual.Opacity = 1f;
            return;
        }

        EnsureCenterPoint(element, visual);
        var compositor = visual.Compositor;
        var length = duration ?? _popDuration;
        var startDelay = delay ?? TimeSpan.Zero;
        var effectiveOvershoot = Style == IslandAnimationStyle.Dynamic ? overshootScale : Math.Min(overshootScale, 1.02f);
        var springEase = compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 1.24f), new Vector2(0.32f, 1f));
        var fadeEase = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, new Vector3(fromScale, fromScale, 1f));
        scale.InsertKeyFrame(0.65f, new Vector3(effectiveOvershoot, effectiveOvershoot, 1f), fadeEase);
        scale.InsertKeyFrame(1f, Vector3.One, springEase);
        scale.Duration = length;
        scale.DelayTime = startDelay;
        scale.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 0f);
        opacity.InsertKeyFrame(1f, 1f, fadeEase);
        opacity.Duration = TimeSpan.FromMilliseconds(Math.Max(120, length.TotalMilliseconds * 0.7));
        opacity.DelayTime = startDelay;
        opacity.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        visual.StartAnimation(nameof(Visual.Scale), scale);
        visual.StartAnimation(nameof(Visual.Opacity), opacity);
    }

    /// <summary>
    /// Plays a brief elastic bounce on <paramref name="element"/> to highlight status changes or clicks.
    /// </summary>
    public static void BounceScale(UIElement element, float peakScale = 1.12f, TimeSpan? duration = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!AreEnabled)
        {
            visual.StopAnimation(nameof(Visual.Scale));
            visual.Scale = Vector3.One;
            return;
        }

        EnsureCenterPoint(element, visual);
        var compositor = visual.Compositor;
        var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, Vector3.One);
        scale.InsertKeyFrame(0.38f, new Vector3(peakScale, peakScale, 1f), easeOut);
        scale.InsertKeyFrame(0.72f, new Vector3(0.96f, 0.96f, 1f), easeOut);
        scale.InsertKeyFrame(1f, Vector3.One, easeOut);
        scale.Duration = duration ?? _popDuration;

        visual.StartAnimation(nameof(Visual.Scale), scale);
    }

    /// <summary>
    /// Smoothly scales an inner anchor element on pointer hover without changing layout bounds.
    /// </summary>
    public static void SetHoverScale(UIElement element, bool isHovered, float hoverScale = 1.08f)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var target = isHovered ? hoverScale : 1f;
        if (!AreEnabled)
        {
            visual.StopAnimation(nameof(Visual.Scale));
            visual.Scale = new Vector3(target, target, 1f);
            return;
        }

        EnsureCenterPoint(element, visual);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.3f, 1f));

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(1f, new Vector3(target, target, 1f), easing);
        scale.Duration = _hoverDuration;
        visual.StartAnimation(nameof(Visual.Scale), scale);
    }

    /// <summary>
    /// Plays a tactile inward squish-and-rebound on <paramref name="element"/> when pressed.
    /// </summary>
    public static void PlayPressSquish(UIElement element, float squishScale = 0.985f)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!AreEnabled)
        {
            visual.StopAnimation(nameof(Visual.Scale));
            visual.Scale = Vector3.One;
            return;
        }

        EnsureCenterPoint(element, visual);
        var compositor = visual.Compositor;
        var rebound = compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 1.24f), new Vector2(0.32f, 1f));

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, Vector3.One);
        scale.InsertKeyFrame(0.3f, new Vector3(squishScale, squishScale, 1f));
        scale.InsertKeyFrame(1f, Vector3.One, rebound);
        scale.Duration = _pressDuration;
        visual.StartAnimation(nameof(Visual.Scale), scale);
    }

    /// <summary>
    /// Starts a gentle periodic attention pulse on a waiting badge so pending actions stay noticeable.
    /// </summary>
    public static void StartAttentionNudge(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!AreEnabled || Style != IslandAnimationStyle.Dynamic)
        {
            StopAttentionNudge(element);
            return;
        }

        EnsureCenterPoint(element, visual);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, Vector3.One);
        scale.InsertKeyFrame(0.12f, new Vector3(1.06f, 1.06f, 1f), easing);
        scale.InsertKeyFrame(0.24f, new Vector3(0.98f, 0.98f, 1f), easing);
        scale.InsertKeyFrame(0.34f, Vector3.One, easing);
        scale.InsertKeyFrame(1f, Vector3.One);
        scale.Duration = _attentionPeriod;
        scale.IterationBehavior = AnimationIterationBehavior.Forever;

        visual.StartAnimation(nameof(Visual.Scale), scale);
    }

    /// <summary>
    /// Stops the periodic attention pulse started by <see cref="StartAttentionNudge"/>.
    /// </summary>
    public static void StopAttentionNudge(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation(nameof(Visual.Scale));
        visual.Scale = Vector3.One;
    }

    /// <summary>
    /// Smoothly morphs a title or status text block upward with fade when its caption updates in place.
    /// </summary>
    public static void CrossSlideText(UIElement element, float fromOffsetY = -6f, TimeSpan? duration = null)
    {
        FadeIn(element, fromOffsetY: fromOffsetY, duration: duration ?? _textMorphDuration);
    }

    /// <summary>
    /// Starts a gentle ambient breathing scale and opacity loop on <paramref name="element"/> for active work.
    /// </summary>
    public static void StartBreathingGlow(UIElement element, float minOpacity = 0.62f, float peakScale = 1.14f)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!AreEnabled || Style != IslandAnimationStyle.Dynamic)
        {
            StopBreathingGlow(element);
            return;
        }

        EnsureCenterPoint(element, visual);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0f), new Vector2(0.55f, 1f));

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, Vector3.One);
        scale.InsertKeyFrame(0.5f, new Vector3(peakScale, peakScale, 1f), ease);
        scale.InsertKeyFrame(1f, Vector3.One, ease);
        scale.Duration = _breathingPeriod;
        scale.IterationBehavior = AnimationIterationBehavior.Forever;

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 1f);
        opacity.InsertKeyFrame(0.5f, minOpacity, ease);
        opacity.InsertKeyFrame(1f, 1f, ease);
        opacity.Duration = _breathingPeriod;
        opacity.IterationBehavior = AnimationIterationBehavior.Forever;

        visual.StartAnimation(nameof(Visual.Scale), scale);
        visual.StartAnimation(nameof(Visual.Opacity), opacity);
    }

    /// <summary>
    /// Stops the ambient breathing glow started by <see cref="StartBreathingGlow"/> and restores steady appearance.
    /// </summary>
    public static void StopBreathingGlow(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation(nameof(Visual.Scale));
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.Scale = Vector3.One;
        visual.Opacity = 1f;
    }

    /// <summary>
    /// Stops all active composition animations on <paramref name="element"/> and restores neutral transforms.
    /// </summary>
    public static void StopAllAnimations(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation(nameof(Visual.Scale));
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.StopAnimation(nameof(Visual.RotationAngleInDegrees));
        visual.StopAnimation("Translation");
        visual.Scale = Vector3.One;
        visual.Opacity = 1f;
        visual.RotationAngleInDegrees = 0f;
    }

    private static void EnsureCenterPoint(UIElement element, Visual visual)
    {
        double width = 0;
        double height = 0;
        if (element is FrameworkElement fe)
        {
            width = fe.ActualWidth > 0 ? fe.ActualWidth : (fe.Width > 0 ? fe.Width : element.RenderSize.Width);
            height = fe.ActualHeight > 0 ? fe.ActualHeight : (fe.Height > 0 ? fe.Height : element.RenderSize.Height);
        }
        else
        {
            width = element.RenderSize.Width;
            height = element.RenderSize.Height;
        }

        visual.CenterPoint = new Vector3((float)(width / 2), (float)(height / 2), 0f);
    }

    private static UISettings? CreateUiSettings()
    {
        try
        {
            return new UISettings();
        }
        catch (Exception)
        {
            return null;
        }
    }
}

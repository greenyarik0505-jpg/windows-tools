using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Composition animations shared by the Island views. Every helper is a no-op when Windows animations are turned off.
/// </summary>
internal static class IslandAnimations
{
    private static readonly TimeSpan _pulsePeriod = TimeSpan.FromMilliseconds(1600);
    private static readonly TimeSpan _fadeDuration = TimeSpan.FromMilliseconds(220);
    private static readonly Lazy<UISettings?> _uiSettings = new(CreateUiSettings);

    /// <summary>
    /// Gets a value indicating whether the user allows animations ("Animation effects" in Windows settings).
    /// </summary>
    public static bool AreEnabled
    {
        get
        {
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
    /// Fades <paramref name="element"/> in while sliding it by <paramref name="fromOffsetY"/> DIPs into place.
    /// </summary>
    public static void FadeIn(UIElement element, float fromOffsetY = 0f, TimeSpan? delay = null, TimeSpan? duration = null)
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

        if (fromOffsetY != 0f)
        {
            // Translation (not Offset) is animated because XAML layout owns the element's Offset.
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var translation = compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0f, new Vector3(0f, fromOffsetY, 0f));
            translation.InsertKeyFrame(1f, Vector3.Zero, easing);
            translation.Duration = length;
            translation.DelayTime = delay ?? TimeSpan.Zero;
            translation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation("Translation", translation);
        }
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

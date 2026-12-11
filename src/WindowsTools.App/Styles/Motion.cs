using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace WindowsTools.App.Styles;

/// <summary>
/// Small Fluent-style motion helpers shared by the settings window and the tray flyout.
/// Every animation is skipped when the user turned off "Animation effects" in Windows.
/// </summary>
internal static class Motion
{
    /// <summary>Duration of page and flyout entrances.</summary>
    public static readonly TimeSpan EntranceDuration = TimeSpan.FromMilliseconds(260);

    /// <summary>Duration of exits: shorter than entrances, so dismissing never feels sluggish.</summary>
    public static readonly TimeSpan ExitDuration = TimeSpan.FromMilliseconds(120);

    /// <summary>Delay between neighbouring items of a staggered list.</summary>
    public static readonly TimeSpan StaggerStep = TimeSpan.FromMilliseconds(35);

    // Long lists would otherwise keep the last items invisible for too long.
    private const int _maxStaggeredItems = 8;

    private static readonly UISettings _uiSettings = new();

    /// <summary>
    /// Gets whether Windows "Animation effects" are on. Read on every call: the user can change it at any time.
    /// </summary>
    public static bool IsEnabled
    {
        get
        {
            try
            {
                return _uiSettings.AnimationsEnabled;
            }
            catch (COMException)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Fades the element in while it slides from <paramref name="offsetY"/> to its place (Fluent "decelerate" curve).
    /// </summary>
    public static void PlayEntrance(UIElement target, double offsetY, TimeSpan delay = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var translate = EnsureTranslate(target);
        if (!IsEnabled)
        {
            target.Opacity = 1;
            translate.Y = 0;
            return;
        }

        var storyboard = new Storyboard();
        storyboard.Children.Add(CreateAnimation(target, "Opacity", 0, 1, delay, EntranceDuration, decelerate: true));
        storyboard.Children.Add(CreateAnimation(translate, "Y", offsetY, 0, delay, EntranceDuration, decelerate: true));
        storyboard.Completed += (_, _) =>
        {
            // Hand the final values back to the element so later layout or animations start from a clean state.
            target.Opacity = 1;
            translate.Y = 0;
            storyboard.Stop();
        };
        storyboard.Begin();
    }

    /// <summary>
    /// Plays <see cref="PlayEntrance"/> on each element with a growing delay, so a list "flows" in.
    /// </summary>
    public static void PlayStaggeredEntrance(IEnumerable<UIElement> targets, double offsetY)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var index = 0;
        foreach (var target in targets)
        {
            var step = Math.Min(index, _maxStaggeredItems);
            PlayEntrance(target, offsetY, StaggerStep * step);
            index++;
        }
    }

    /// <summary>
    /// Fades the element out while it slides by <paramref name="offsetY"/> ("accelerate" curve), then runs
    /// <paramref name="completed"/>. Without animations the callback runs at once.
    /// </summary>
    public static void PlayExit(UIElement target, double offsetY, Action completed)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(completed);
        var translate = EnsureTranslate(target);
        if (!IsEnabled)
        {
            completed();
            return;
        }

        var storyboard = new Storyboard();
        storyboard.Children.Add(CreateAnimation(target, "Opacity", target.Opacity, 0, TimeSpan.Zero, ExitDuration, decelerate: false));
        storyboard.Children.Add(CreateAnimation(translate, "Y", translate.Y, offsetY, TimeSpan.Zero, ExitDuration, decelerate: false));
        storyboard.Completed += (_, _) =>
        {
            target.Opacity = 0;
            translate.Y = offsetY;
            storyboard.Stop();
            completed();
        };
        storyboard.Begin();
    }

    /// <summary>
    /// Rotates an element (for example a chevron) to <paramref name="angle"/> degrees around its centre.
    /// </summary>
    public static void RotateTo(UIElement target, double angle)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.RenderTransformOrigin = new Point(0.5, 0.5);
        if (target.RenderTransform is not RotateTransform rotate)
        {
            rotate = new RotateTransform();
            target.RenderTransform = rotate;
        }

        if (!IsEnabled)
        {
            rotate.Angle = angle;
            return;
        }

        var storyboard = new Storyboard();
        storyboard.Children.Add(CreateAnimation(rotate, "Angle", rotate.Angle, angle, TimeSpan.Zero, ExitDuration * 2, decelerate: true));
        storyboard.Completed += (_, _) =>
        {
            rotate.Angle = angle;
            storyboard.Stop();
        };
        storyboard.Begin();
    }

    private static TranslateTransform EnsureTranslate(UIElement target)
    {
        if (target.RenderTransform is TranslateTransform translate)
        {
            return translate;
        }

        translate = new TranslateTransform();
        target.RenderTransform = translate;
        return translate;
    }

    // Key frames instead of From/To + BeginTime: the start value is held during the delay, so staggered items
    // do not flash at full opacity before their turn.
    private static DoubleAnimationUsingKeyFrames CreateAnimation(
        DependencyObject target,
        string property,
        double from,
        double to,
        TimeSpan delay,
        TimeSpan duration,
        bool decelerate)
    {
        var animation = new DoubleAnimationUsingKeyFrames();
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        if (delay > TimeSpan.Zero)
        {
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = delay, Value = from });
        }

        // Fluent motion curves: decelerate (0,0,0,1) for things arriving, accelerate (0.7,0,1,0.5) for things leaving.
        var spline = decelerate
            ? new KeySpline { ControlPoint1 = new Point(0, 0), ControlPoint2 = new Point(0, 1) }
            : new KeySpline { ControlPoint1 = new Point(0.7, 0), ControlPoint2 = new Point(1, 0.5) };
        animation.KeyFrames.Add(new SplineDoubleKeyFrame { KeyTime = delay + duration, Value = to, KeySpline = spline });

        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }
}
